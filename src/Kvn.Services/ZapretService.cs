using Kvn.Cores;
using Kvn.Runtime;
using Kvn.Zapret;
namespace Kvn.Services;

public sealed class ZapretException(string message) : Exception(message);

/// The Zapret rule for the selected VPN server, kept in step with the connection (port of `application/server_bypass.py` and `zapret_conflict.py`). Before a VPN core may start, this brings
/// winws2 to the rule the server needs: the server's name is resolved afresh by the trusted path, the plan (preset + the server's rule) is applied and PROVEN by a started process.
/// What the rule is comes from `Strategies.ForServer`: the chosen strategy when bypass is on for the server's kind; `pass` for a UDP server with bypass off (preset fakes must not hit
/// the tunnel); nothing for a TCP server with bypass off (the preset decides). Zapret that is not running is never started just to say `pass`.
/// Safety rules kept from Python: a rule is never started on a stale DNS answer; if winws2 dies while a session depends on its rule, the VPN is stopped (fail closed).
public sealed class ZapretService : IAsyncDisposable
{
    public ZapretManager Manager { get; }
    readonly string _dir; readonly BootstrapDns _dns; readonly Func<ZapretTargetSettings> _targets; readonly Func<string> _preset; readonly Action<string> _setPreset;
    readonly SemaphoreSlim _gate = new(1, 1); ServerRule? _sessionRule; bool _sessionDepends;
    public const string ForeignNotice = "Рядом запущен Zapret из другой папки ({0}), возможно Zapret 2 GUI. В режиме VPN (TUN) две программы перехватывают одни и те же пакеты, и трафик через туннель может не идти. Если на «Панели» трафик нулевой или сайты открываются с перебоями, закройте тот Zapret или переключитесь на режим «Прокси». ZapretKVN чужие процессы сам не останавливает.";
    public const string ConflictNotice = "Встроенный Zapret мешал туннелю: через VPN ничего не открывалось, а без Zapret открывается. Zapret остановлен, его автозапуск выключен, и сам он не включится. Включить снова можно на странице Zapret.";

    /// Server addresses whose connection the bypass rule broke (field data 2026-12-18: the entry tihonest connected in 16-23 % of Windows tries against 89-98 % on Android; on win10 16 of 16 without the
    /// rule, 2 of 16 with alt9: the path to that hoster loses the split ClientHello). Such an address goes without the rule until the date; kept on disk so a restart does not break it again.
    public const int HurtDays = 7;
    readonly string? _hurtFile; readonly Dictionary<string, DateTime> _hurt = new();
    /// The other way round (owner 2026-12-18: the bypass is off by default and goes on «только если реально не работает»): server addresses whose tunnel answered only with the rule. They get the rule
    /// although the setting is off, until the date.
    public const int NeededDays = 30;
    readonly Dictionary<string, DateTime> _needed = new(); string? NeededFile => _hurtFile is null ? null : Path.Combine(Path.GetDirectoryName(_hurtFile)!, "zapret-bypass-needed.json");

    public ZapretService(string zapretDirectory, BootstrapDns dns, Func<ZapretTargetSettings> targets, Func<string> preset, Action<string> setPreset, Func<PlanNode, bool>? ownDesync = null, string? hurtFile = null)
    {
        _hurtFile = hurtFile; LoadMarks(_hurtFile, _hurt); LoadMarks(NeededFile, _needed);
        _ownDesync = ownDesync ?? (_ => false); _dir = zapretDirectory; _dns = dns; _targets = targets; _preset = preset; _setPreset = setPreset; Manager = new ZapretManager(zapretDirectory);
        Manager.Stopped += () => { if (_sessionDepends) RuleLost?.Invoke("winws2 остановился, а правило Zapret нужно этому серверу: VPN остановлен"); };
        Manager.Error += e => Log?.Invoke("[zapret] " + e); Manager.LogLine += l => Log?.Invoke(l);
    }

    /// Zapret for sites: the user started it (button or autostart). Off, winws2 runs the VPN-server rule alone: a preset the user did not ask for must neither touch their traffic
    /// nor break the VPN start.
    public bool SitesOn { get; private set; }
    public bool Available => File.Exists(Manager.Exe);
    public event Action<string>? Log;
    /// winws2 died while a session depends on its rule: the connection must be stopped (fail closed).
    public event Action<string>? RuleLost;
    /// Something to tell the person (a foreign Zapret next to ours, a conflict with the tunnel).
    public event Action<string>? Notice;

    string SitePreset => SitesOn ? _preset() : "";

    /// The user starts Zapret on a preset (a running connection keeps its server rule in the same plan).
    public async Task<bool> StartSitesAsync(string preset, CancellationToken ct = default)
    {
        if (preset.Length == 0 || !File.Exists(Manager.Presets.PathOf(preset))) throw new ZapretException($"Пресет не найден: {preset}");
        _setPreset(preset); SitesOn = true;
        var ok = await Manager.ApplyAsync(new ZapretPlan(preset, _sessionRule), ct); if (!ok) SitesOn = false; return ok;
    }

    /// The user stops Zapret for sites: winws2 stays only if the running session needs its rule.
    public async Task StopSitesAsync(CancellationToken ct = default)
    {
        SitesOn = false;
        if (_sessionRule is not null && _sessionDepends) await Manager.ApplyAsync(new ZapretPlan("", _sessionRule), ct); else await Manager.StopAsync();
    }

    Strategy? StrategyFor(ServerEndpoint endpoint) => Strategies.ForServer(_dir, _targets(), endpoint);
    readonly Func<PlanNode, bool> _ownDesync;
    bool BypassOn(ServerEndpoint endpoint) => _targets().Enabled(endpoint.Kind);
    /// Bypass is on for the server's kind AND the app does not run its own packet tricks on it: one desync per flow, while sing-box fakes or reorders the server's first packet winws2 leaves it alone (owner 2026-11-16).
    bool Bypass(PlanNode node, ServerEndpoint endpoint) => BypassOn(endpoint) && !_ownDesync(node);

    /// winws2 plays no part: nothing runs and there is no plan, so a server may be changed under a running tunnel without a rule following it (with a rule or a preset the full path prepares the new server's rule).
    public bool IdleForSwitch => !Manager.Running && Manager.Plan is null;

    /// The server's kind has bypass on: the VPN must not start without it.
    public bool Required(PlanNode node) => Endpoints.ForNode(node) is { } e && Bypass(node, e);

    /// Before any core starts: bring winws2 to the rule this server needs and wait until a process of exactly this plan is up. Throws ZapretException when a required rule cannot be had
    /// (the VPN must not start without it).
    public async Task PrepareAsync(PlanNode node, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            _sessionDepends = false;
            var endpoint = Endpoints.ForNode(node);
            if (endpoint is null) { await DropRuleAsync(ct); return; }
            bool own = _ownDesync(node); if (own) Log?.Invoke("[zapret] у сервера свои пакеты-обманки маскировки: Zapret его пакеты не трогает" + (Manager.Running ? "" : " (Zapret не запущен)"));
            Strategy? strategy; try { strategy = own ? Strategies.Pass(endpoint.Transport) : StrategyFor(endpoint); } catch (ArgumentException e) { throw new ZapretException("Zapret: " + e.Message); }
            if (SitesOn && Bypass(node, endpoint) && !EnsurePreset()) throw new ZapretException("Для обхода выбранного сервера сначала выберите пресет Zapret");
            if (strategy is null && endpoint.Transport == Transport.Tcp && !own && _needed.Count > 0)
            {
                ResolvedEndpoint early; try { early = await Endpoints.ResolveAsync(endpoint, _dns, ct); } catch (IOException e) { throw new ZapretException("Zapret: " + e.Message); }
                if (early.Ips.FirstOrDefault(Needed) is { } needed)
                {
                    Strategy chosen; try { chosen = Strategies.Chosen(_dir, _targets(), endpoint.Kind); } catch (ArgumentException e) { throw new ZapretException("Zapret: " + e.Message); }
                    Log?.Invoke($"[zapret] обход для этого сервера включён: без него сервер не отвечал (до {_needed[needed]:dd.MM})");
                    var neededRule = new ServerRule(early, chosen); var neededPlan = new ZapretPlan(SitePreset, neededRule);
                    if (!Manager.IsApplied(neededPlan) && !await Manager.ApplyAsync(neededPlan, ct)) throw new ZapretException("winws2 не запустился: правило Zapret для выбранного сервера не применено");
                    _sessionRule = neededRule; _sessionDepends = true; Report(neededRule); return;
                }
            }
            if (strategy is null) { ReportState = "off"; await DropRuleAsync(ct); return; }
            if (!Bypass(node, endpoint) && !Manager.Running && Manager.Plan is null) { _sessionRule = null; ReportState = "off"; return; }   // `pass` with no winws2 at all: nothing touches the server
            // Fresh name resolution on every connect: a previous answer is never proof of readiness (the trusted path teaches the log masking the server's IPs too).
            ResolvedEndpoint resolved; try { resolved = await Endpoints.ResolveAsync(endpoint, _dns, ct); } catch (IOException e) { throw new ZapretException("Zapret: " + e.Message); }
            if (!strategy.IsPass && resolved.Ips.FirstOrDefault(Hurts) is { } hurt)
            {
                Log?.Invoke($"[zapret] обход для этого сервера выключен до {_hurt[hurt]:dd.MM}: с ним сервер не отвечал");
                strategy = Strategies.Pass(endpoint.Transport);
                if (!Manager.Running && Manager.Plan is null) { _sessionRule = null; ReportState = "dropped"; return; }   // nothing runs: nothing touches the server
            }
            var rule = new ServerRule(resolved, strategy); var plan = new ZapretPlan(SitePreset, rule);
            if (!Manager.IsApplied(plan) && !await Manager.ApplyAsync(plan, ct)) throw new ZapretException("winws2 не запустился: правило Zapret для выбранного сервера не применено");
            _sessionRule = rule; _sessionDepends = true; if (rule.Strategy.IsPass && _hurt.Count > 0 && resolved.Ips.Any(Hurts)) ReportState = "dropped"; else Report(rule);
        }
        finally { _gate.Release(); }
    }

    /// The running session has a real bypass rule on its server (not `pass`): what `DropBypassForSessionAsync` can take away.
    /// What the attempt report says about the server's rule (`settings.server_bypass`): the strategy id when a rule is on, "dropped" when the app took it away for this server (now or remembered),
    /// "off" when none is set. Kept in step with every change of the session rule.
    public string ReportState { get; private set; } = "off";
    void Report(ServerRule? rule) => ReportState = rule is { Strategy.IsPass: false } r ? r.Strategy.StrategyId.ToLowerInvariant() : "off";

    public bool BypassRuleActive => _sessionRule is { Strategy.IsPass: false } && _sessionDepends;
    public string BypassStrategyName => _sessionRule?.Strategy.Name ?? "";

    bool Hurts(string ip) { lock (_hurt) return _hurt.TryGetValue(ip, out var until) && until > DateTime.UtcNow; }

    static void LoadMarks(string? file, Dictionary<string, DateTime> into)
    {
        if (file is null || !File.Exists(file)) return;
        try { var saved = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, DateTime>>(File.ReadAllText(file)) ?? new(); lock (into) foreach (var (ip, until) in saved) if (until > DateTime.UtcNow) into[ip] = until; }
        catch (Exception e) when (e is IOException or System.Text.Json.JsonException or UnauthorizedAccessException) { }
    }

    static void SaveMarks(string? file, Dictionary<string, DateTime> marks)
    {
        if (file is null) return;
        try { Dictionary<string, DateTime> copy; lock (marks) copy = marks.Where(kv => kv.Value > DateTime.UtcNow).ToDictionary(kv => kv.Key, kv => kv.Value); Directory.CreateDirectory(Path.GetDirectoryName(file)!); File.WriteAllText(file, System.Text.Json.JsonSerializer.Serialize(copy)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
    void SaveHurt() => SaveMarks(_hurtFile, _hurt);
    bool Needed(string ip) { lock (_needed) return _needed.TryGetValue(ip, out var until) && until > DateTime.UtcNow; }

    /// The setting is off for this server's kind, the server is TCP and nothing else plays with its packets: the rule may be tried when its tunnel does not answer.
    public bool CanTryBypass(PlanNode node) => Available && Endpoints.ForNode(node) is { Transport: Transport.Tcp } e && !BypassOn(e) && !_ownDesync(node) && _sessionRule is null;

    /// The tunnel through the session's server did not answer without a rule: the server's rule (the strategy chosen for its kind) goes on live; the cores keep running. Returns the addresses it covers, or
    /// null when it could not be put on.
    public async Task<IReadOnlyList<string>?> TryBypassForSessionAsync(PlanNode node, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (Endpoints.ForNode(node) is not { } endpoint) return null;
            Strategy strategy; try { strategy = Strategies.Chosen(_dir, _targets(), endpoint.Kind); } catch (ArgumentException) { return null; }
            if (strategy.IsPass) return null;
            ResolvedEndpoint resolved; try { resolved = await Endpoints.ResolveAsync(endpoint, _dns, ct); } catch (IOException) { return null; }
            var rule = new ServerRule(resolved, strategy);
            if (!await Manager.ApplyAsync(new ZapretPlan(SitePreset, rule), ct)) return null;
            _sessionRule = rule; _sessionDepends = true; Report(rule);
            Log?.Invoke($"[zapret] сервер не отвечал без обхода: пробую «{strategy.Name}» ({string.Join(", ", resolved.Ips)})");
            return resolved.Ips;
        }
        finally { _gate.Release(); }
    }

    /// The try worked: these addresses get the rule for `NeededDays` although the setting is off.
    public void ConfirmNeeded(IEnumerable<string> ips) { var until = DateTime.UtcNow.AddDays(NeededDays); lock (_needed) foreach (var ip in ips) _needed[ip] = until; SaveMarks(NeededFile, _needed); }

    /// The try did not help: the rule goes again (the server is simply not answering).
    public async Task UndoTryAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            _sessionDepends = false;
            if (SitePreset.Length > 0) { _sessionRule = null; await Manager.ApplyAsync(new ZapretPlan(SitePreset), ct); } else { _sessionRule = null; await Manager.StopAsync(); }
            ReportState = "off"; Log?.Invoke("[zapret] с обходом сервер тоже не отвечает: обход снят, дело не в нём");
        }
        finally { _gate.Release(); }
    }

    /// The server did not answer without the rule either: the rule was not the cause, the mark goes.
    public void ForgetHurt(IEnumerable<string> ips) { lock (_hurt) foreach (var ip in ips) _hurt.Remove(ip); SaveHurt(); }
    public IReadOnlyList<string> LastDropped { get; private set; } = Array.Empty<string>();

    /// The tunnel through the session's server did not answer with the bypass rule on: the rule goes (the server's packets are left alone at once, the running cores keep going) and the server's addresses
    /// go without it for `HurtDays`. Returns false when there was no real rule to take away.
    public async Task<bool> DropBypassForSessionAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (_sessionRule is not { Strategy.IsPass: false } rule || !_sessionDepends) return false;
            var until = DateTime.UtcNow.AddDays(HurtDays); lock (_hurt) foreach (var ip in rule.Target.Ips) _hurt[ip] = until; SaveHurt(); LastDropped = rule.Target.Ips.ToList();
            var pass = new ServerRule(rule.Target, Strategies.Pass(rule.Strategy.Transport));
            _sessionDepends = false;
            if (SitePreset.Length > 0) { _sessionRule = pass; await Manager.ApplyAsync(new ZapretPlan(SitePreset, pass), ct); } else { _sessionRule = null; await Manager.StopAsync(); }
            ReportState = "dropped";
            Log?.Invoke($"[zapret] обход «{rule.Strategy.Name}» мешал серверу ({string.Join(", ", rule.Target.Ips)}): для него выключен на {HurtDays} дней");
            return true;
        }
        finally { _gate.Release(); }
    }

    /// A rule-only winws2 has nothing to protect once there is no session: it stops; a preset the user runs keeps going (its rule stays so the next connection needs no restart).
    public async Task ReleaseAsync()
    {
        await _gate.WaitAsync();
        try
        {
            _sessionDepends = false; var plan = Manager.Plan; if (plan is not null && plan.Preset.Length == 0) { Log?.Invoke("[zapret] VPN отключён: правило только для сервера снято"); _sessionRule = null; await Manager.StopAsync(); }
        }
        finally { _gate.Release(); }
    }

    async Task DropRuleAsync(CancellationToken ct)
    {
        _sessionRule = null; var plan = Manager.Plan; if (plan?.Rule is null) return;
        if (plan.Preset.Length > 0) await Manager.ApplyAsync(new ZapretPlan(plan.Preset), ct); else await Manager.StopAsync();   // a running winws2 keeps its preset but loses a stale rule
    }

    /// A required rule needs a preset to ride on: fall back to the default one.
    bool EnsurePreset()
    {
        var chosen = _preset(); if (chosen.Length > 0 && File.Exists(Manager.Presets.PathOf(chosen))) return true;
        var fallback = Manager.Presets.Default(); if (fallback.Length == 0) return false;
        Log?.Invoke($"[zapret] Пресет {chosen} не найден, взят «{fallback}»"); _setPreset(fallback); return true;
    }

    /// After a TUN connect, once: Zapret and the tunnel capture the same packets, and on some PCs (above all with Zapret 2 GUI next to us) the traffic through the tunnel stops.
    /// 1. A Zapret from another folder is only warned about (foreign processes are not touched). 2. If our own winws2 runs WITHOUT a rule for the VPN server (stopping it is safe for
    /// the session), the tunnel is checked with a real request; if it fails twice, our winws2 is stopped and the tunnel checked again. It opens now: Zapret was in the way, so its
    /// autostart is switched off and the person is told. It does not open without Zapret either: not Zapret's fault, winws2 comes back. Returns the outcome word.
    public async Task<string> CheckTunnelConflictAsync(Func<Task<bool>> tunnelOpens, Func<bool> stillValid, Action disableAutostart, TimeSpan? settle = null, TimeSpan? retryPause = null, TimeSpan? stopPause = null, CancellationToken ct = default)
    {
        await Task.Delay(settle ?? TimeSpan.FromSeconds(3), ct); if (!stillValid()) return "cancelled";
        var foreign = Manager.ForeignProcesses().Select(f => f.Path.Length > 0 ? Path.GetFileName(f.Path) : "winws").Distinct().ToList();
        if (foreign.Count > 0 && !_warnedForeign) { _warnedForeign = true; var text = string.Format(ForeignNotice, string.Join(", ", foreign)); Log?.Invoke("[zapret] " + text); Notice?.Invoke(text); }
        var plan = Manager.Plan; string state = !Manager.Running || plan is null ? "not-running" : (plan.Rule is not null || _sessionDepends) ? "carries-rule" : "stoppable";
        if (state != "stoppable") return $"own-{state}" + (foreign.Count > 0 ? "+foreign" : "");
        if (await tunnelOpens()) return "ok"; await Task.Delay(retryPause ?? TimeSpan.FromSeconds(2), ct); if (await tunnelOpens()) return "ok";
        if (!stillValid()) return "cancelled";
        Log?.Invoke("[zapret] проверка туннеля не прошла: свой winws2 остановлен на время проверки"); await Manager.StopAsync(); bool conflict = false;
        try { await Task.Delay(stopPause ?? TimeSpan.FromSeconds(2), ct); conflict = stillValid() && await tunnelOpens(); }
        finally { if (!conflict && stillValid()) { Log?.Invoke("[zapret] туннель не открывается и без Zapret: winws2 возвращён"); await Manager.ApplyAsync(plan!, CancellationToken.None); } }   // whatever happened, the winws2 stopped for the check must not stay stopped
        if (conflict) { SitesOn = false; disableAutostart(); Log?.Invoke("[zapret] Zapret мешал туннелю: автозапуск выключен"); Notice?.Invoke(ConflictNotice); return "conflict"; }
        return "not-zapret";
    }
    bool _warnedForeign;

    public async ValueTask DisposeAsync() { _sessionDepends = false; await Manager.DisposeAsync(); }
}
