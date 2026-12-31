using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Kvn.Import;
using Kvn.Services.Subscriptions;
namespace Kvn.Services;

public sealed class StoredServer
{
    public string Id { get; set; } = "";
    /// What the user sees (the provider's name unless the user renamed the server).
    public string Name { get; set; } = "";
    /// What the provider calls it: a refresh renames the server only while the user has not.
    public string ProviderName { get; set; } = "";
    public string Scheme { get; set; } = "";
    public string Server { get; set; } = "";
    public int Port { get; set; }
    public string Link { get; set; } = "";
    public string OutboundJson { get; set; } = "{}";
    /// A folder the importer chose for the server (NaiveProxy keys); empty = by subscription.
    public string Group { get; set; } = "";
    /// Id of the subscription it came from; empty for a hand-added link.
    public string SubscriptionId { get; set; } = "";
    public bool Favorite { get; set; }
    /// The last measured latency (ms; 9999 = no answer; 0 = never measured), the last speed (MB/s; negative = no answer; 0 = never) and when: kept so that a restart, a reconnect or a subscription refresh does not empty the table of what was measured.
    public int PingMs { get; set; }
    /// That ping was taken through the tunnel that was up (see `ProbeResult.ViaTunnel`).
    public bool PingViaTunnel { get; set; }
    /// With `PingViaTunnel`: the active line's own trip to the same target, measured in the same round (`ProbeResult.LegMs`); 0 = not measured.
    public int PingLegMs { get; set; }
    /// The last «До сервера» (ms, read from the kernel's statistics of the tunnel's own connection; 0 = never read).
    public int ToServerMs { get; set; }
    public double SpeedMbps { get; set; }
    public DateTime? MeasuredAt { get; set; }
    /// Set on a row that a refresh replaced: the catalogue server it was. A running connection holds this object until it is made again, and its old name may be gone from the new map or belong to another line
    /// (vpnbot renames its lines, 2026-12-27); without this our own line would be reported as somebody else's server.
    [System.Text.Json.Serialization.JsonIgnore] public Kvn.Services.Reports.ServerRef? WasLine { get; set; }
    public JsonObject Outbound => (JsonObject)JsonNode.Parse(OutboundJson)!;
    public ImportedNode ToImported() => new(Name, Scheme, Server, Port, Link, Outbound, Group);
}

public sealed class StoredSubscription
{
    /// The name `server` has in the maps of the last reply: its own, or for a row that a refresh replaced the present name of the same catalogue server.
    public string NameNow(StoredServer server) => server.WasLine is not { } line ? server.ProviderName : ServerIds.FirstOrDefault(kv => kv.Value == line).Key ?? "";
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Url { get; set; } = "";
    public DateTime? UpdatedAt { get; set; }
    public string LastError { get; set; } = "";
    public long UsedBytes { get; set; }
    public long TotalBytes { get; set; }
    public DateTime? ExpiresAt { get; set; }
    /// The update interval the provider asked for (`profile-update-interval`), hours; 0 = none.
    public int UpdateHours { get; set; }
    /// The user's own interval, hours; 0 = use the provider's or 24.
    public int UserIntervalHours { get; set; }
    public bool AutoUpdate { get; set; } = true;
    /// `zapret-server-ids` of the last reply: the link name -> the catalogue server (a relay line carries `Via`). Empty = the header did not come.
    public Dictionary<string, Kvn.Services.Reports.ServerRef> ServerIds { get; set; } = new();
    /// How much of the load the service wants on a line, by the line's name (`LineWeights`); a line without an entry is chosen as before.
    public Dictionary<string, int> LineWeights { get; set; } = new();
    /// Where a line leads, by the line's name (`LineNote`): the lines only the person may choose, and the words about them.
    public Dictionary<string, LineNote> LineNotes { get; set; } = new();
    /// `zapret-row-caps` of the last reply: the catalogue server ids whose row carries IPv6. Empty = the header did not come (every row IPv4 only).
    public HashSet<string> RowsWithIpv6 { get; set; } = new();
    /// `zapret-check-sites` of the last reply of our own service: the sites a line is checked by (`CheckSites`); "" = the built-in ones.
    public string CheckSites { get; set; } = "";
    /// zapret | happ | incy | v2raytun | custom: the headers the request imitates.
    public string ClientProfile { get; set; } = "zapret";
    public string UserAgent { get; set; } = "";
    public bool SendHwid { get; set; }
    public string Hwid { get; set; } = "";
    public string Etag { get; set; } = "";
    public string LastModified { get; set; } = "";
    /// The parser that produced the stored servers: a newer one refetches unconditionally.
    public int ParserRevision { get; set; }
    public int SkippedCount { get; set; }
    public List<string> Warnings { get; set; } = new();
    public DateTime? LastCheckedAt { get; set; }
    public DateTime? LastSuccessAt { get; set; }
    public int FailureCount { get; set; }
    public DateTime? BackoffUntil { get; set; }
    /// The last refusal knew only the direct route (the VPN was off): retry through the tunnel as soon as there is one.
    public bool RetryViaTunnel { get; set; }
    public string WebPageUrl { get; set; } = "";
    public string SupportUrl { get; set; } = "";
    /// Our service said that the access ended (its own word, not a date that passed); null while it lives. The next good answer takes it away. `Renew*`: where the person pays.
    public DateTime? EndedAt { get; set; }
    public string RenewUrl { get; set; } = "";
    public string RenewWebUrl { get; set; } = "";
    /// Kept only so older state files still load; a move is now applied by itself (owner 2026-12-13), see `MovedTo`.
    public string PendingUrl { get; set; } = "";
    /// The provider's notice (`announce`), shown on the subscription's card.
    public string Announce { get; set; } = "";
    /// Backup links tried in order when the link itself fails: the provider's `fallback-url` and the old link after a move. They carry the token like `Url`.
    public List<string> FallbackUrls { get; set; } = new();
    /// The host the subscription moved to by itself and when (shown for three days).
    public string MovedTo { get; set; } = "";
    public DateTime? MovedAt { get; set; }
    /// The answers carry the header of our own service.
    public bool Service { get; set; }
    /// `zapret-devices` of the last reply: the devices the tariff allows, the PC included (null = the header did not come: no cap on the phones that use this PC).
    public int? Devices { get; set; }
    /// `LinkDevices`: the credential of this device for the links of the person this subscription belongs to (the state file is encrypted), and the slot of the link among the person's links of the same product.
    public string DeviceCredential { get; set; } = "";
    public int? LinkSlot { get; set; }
    /// The link by which the service refused this device (`LinkDevices.MarkOf`): no new binding by the same link.
    public string DeviceRefusedLink { get; set; } = "";
    public int EffectiveIntervalHours => Math.Max(1, UserIntervalHours > 0 ? UserIntervalHours : UpdateHours > 0 ? UpdateHours : 24);
}

public sealed class LibraryState
{
    /// The cap on the phones that use this PC: the smallest `zapret-devices` any subscription sent (one number for everyone today, owner 2026-12-17), or null when none did.
    [System.Text.Json.Serialization.JsonIgnore] public int? PhoneShareDevices => Subscriptions.Where(s => s.Devices is > 0).Select(s => s.Devices).Min();
    public List<StoredSubscription> Subscriptions { get; set; } = new();
    public List<StoredServer> Servers { get; set; } = new();
    public string SelectedServerId { get; set; } = "";
    /// The server the person chose themselves; an automatic switch changes only `SelectedServerId` (owner 2026-12-11: return to it once it works again, see `FailbackPlan`).
    public string PickedServerId { get; set; } = "";
    /// Since when the app waits to return to the pick (UTC; null = not waiting) and the server it moved to meanwhile.
    public DateTime? PickLeftAt { get; set; }
    public string PickAwayOn { get; set; } = "";
}

public sealed record UpdateOutcome(string SubscriptionId, bool Success, string Message, int Added = 0, int Updated = 0, int Removed = 0, int Skipped = 0, IReadOnlyList<string>? Warnings = null, bool NotModified = false, bool ReconnectRequired = false)
{
    /// The row the person had chosen is gone and nothing like it is left (`Library.InPlaceOf`): its name, for a word to the person. Empty = not so.
    public string LostRow { get; init; } = "";
}

/// The user's subscriptions and servers: one in-memory model, saved encrypted after every change. A refresh keeps what the user did to the servers that are
/// still there (favorites, renames, the selection): servers are matched like `subscription_service.reconcile_subscription` does.
public sealed class Library
{
    /// The headers of every answered subscription request (also a 304): the service puts the WARP account and the extra edges there.
    public event Action<IReadOnlyDictionary<string, string>>? HeadersReceived;
    /// One subscription answered: its name, the route that carried it, how long the request took and how many servers it holds (the app writes it to the journal; before this a fetch left no trace unless it took 12 s).
    public event Action<SubscriptionFetched>? Fetched;
    public const int ParserRevision = 2;   // SUBSCRIPTION_PARSER_REVISION
    public const string AwaitingName = "Подписка (ждёт VPN)";
    readonly StateStore _store; readonly SubscriptionService _fetch; readonly object _gate = new();
    public LibraryState State { get; private set; }
    public event Action? Changed;

    public Library(StateStore store, SubscriptionService fetch) { _store = store; _fetch = fetch; State = store.Load<LibraryState>(); if (RepairDuplicateIds(State) > 0) Save(); }

    /// Gives every stored server after the first one with an already used id a fresh id (state written by 0.9.47 and older, see `Reconcile`): the first keeps the id, so the selected server, its pins and its
    /// measurements stay where they were. Returns the number of servers that got a new id.
    public static int RepairDuplicateIds(LibraryState state)
    {
        var seen = new HashSet<string>(); int fixedCount = 0;
        foreach (var s in state.Servers)
        {
            if (seen.Add(s.Id)) continue;
            var baseId = s.Id; int i = 2; while (state.Servers.Any(x => x.Id == baseId + i) || seen.Contains(baseId + i)) i++;
            s.Id = baseId + i; seen.Add(s.Id); fixedCount++;
        }
        return fixedCount;
    }

    public static string IdOf(ImportedNode n) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{n.Scheme}|{n.Server}|{n.Port}|{n.Link}"))).ToLowerInvariant()[..12];
    static string NewId(string seed) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(seed + Guid.NewGuid()))).ToLowerInvariant()[..10];

    /// The permanent HWID of this installation, used when a subscription sends one and has none of its own (set by the app from the data folder).
    public Func<string>? DefaultHwid { get; set; }
    SubscriptionRequest RequestOf(StoredSubscription s, bool force) => new(s.Url, s.ClientProfile, s.UserAgent, s.SendHwid, s.Hwid.Trim().Length > 0 ? s.Hwid : DefaultHwid?.Invoke() ?? "", s.Etag, s.LastModified, force || s.ParserRevision != ParserRevision, s.Service);

    /// Adds a subscription: it is fetched first, and a link that does not work is never stored. The exception: nothing reached the server and the VPN is
    /// off, so the answer is not final: the subscription is kept without servers and loads through the VPN as soon as there is one.
    public async Task<StoredSubscription> AddSubscriptionAsync(string name, string url, int proxyPort = 0, CancellationToken ct = default, Action<StoredSubscription>? configure = null)
    {
        var sub = new StoredSubscription { Id = NewId(url), Name = (name ?? "").Trim(), Url = (url ?? "").Trim() }; configure?.Invoke(sub);
        FetchResult result;
        try { result = await _fetch.FetchAsync(RequestOf(sub, true), FetchMode.Auto, proxyPort, ct: ct); HeadersReceived?.Invoke(result.Headers); NoteReportHeaders(sub, result.Headers); NoteFetched(sub, result); result = await ProvenMoveAsync(sub, RequestOf(sub, true), result, FetchMode.Auto, proxyPort, ct); }
        catch (SubscriptionUnreachableException e) when (e.TunnelUntried && proxyPort <= 0)
        {
            Tell(sub, e, "none"); lock (_gate)
            {
                if (sub.Name.Length == 0) sub.Name = UniqueName(AwaitingName);
                MarkFailure(sub, e.Message + (e.BypassFailure.Length > 0 ? ". Обход блокировки (адрес через DoH, TLS по частям) тоже не помог: " + e.BypassFailure : ""), retryViaTunnel: true); State.Subscriptions.Add(sub);
            }
            Save(); return sub;
        }
        lock (_gate)
        {
            if (sub.Name.Length == 0) sub.Name = UniqueName(result.Title.Length > 0 ? result.Title : SubscriptionLabels.DefaultName(result.Nodes.Select(n => n.Scheme)));
            State.Subscriptions.Add(sub); Reconcile(sub, result);
        }
        Save(); await BindLinkAsync(sub, proxyPort, ct); return sub;
    }

    void NoteFetched(StoredSubscription sub, FetchResult r) => Fetched?.Invoke(new SubscriptionFetched(sub.Name.Length > 0 ? sub.Name : "новая подписка", r.Route, r.Elapsed, r.Nodes.Count, r.NotModified));

    string UniqueName(string wanted) { var name = wanted; for (int i = 2; State.Subscriptions.Any(s => s.Name == name); i++) name = $"{wanted} {i}"; return name; }

    /// Whether a refresh is due now: auto-update on, the failure pause over, and the interval since the last success elapsed.
    public static bool IsDue(StoredSubscription s, DateTime nowUtc)
    {
        if (!s.AutoUpdate) return false;
        if (s.BackoffUntil is { } b && b > nowUtc) return false;
        if (s.ParserRevision != ParserRevision) return true;
        return s.LastSuccessAt is not { } last || last + TimeSpan.FromHours(s.EffectiveIntervalHours) <= nowUtc;
    }

    /// How old our own service's list may get before opening the app refetches it. The service changes its list on the server (an outage published a one-row list for two hours on
    /// 2026-12-07, and the row that stayed kept working, so no failed line ever triggered a refetch): with only the 6 h interval people stayed on that list until it aged out. A 304 costs the
    /// server nothing (ETag), and the floor keeps many opens of the window from becoming many requests.
    public static readonly TimeSpan ServiceFreshness = TimeSpan.FromHours(1);

    /// Due when the app is started, its window opened or a connection made: everything `IsDue` says, plus our own service's list once it is older than `ServiceFreshness`.
    public static bool IsDueOnOpen(StoredSubscription s, DateTime nowUtc)
    {
        if (IsDue(s, nowUtc)) return true;
        // ended: it may have been paid from the phone, so every opening asks again, without the pause of a failure (owner 2026-12-26: the lines come back by themselves); a minute between two questions
        if (s is { EndedAt: not null, Service: true, AutoUpdate: true }) return s.LastCheckedAt is not { } asked || asked + TimeSpan.FromMinutes(1) <= nowUtc || asked > nowUtc;
        if (!s.Service || !s.AutoUpdate || s.BackoffUntil is { } b && b > nowUtc) return false;
        return s.LastSuccessAt is not { } last || last + ServiceFreshness <= nowUtc;
    }

    /// A failed refresh pauses the next try: 15 minutes, then an hour, then six.
    static void MarkFailure(StoredSubscription s, string message, bool retryViaTunnel)
    {
        var now = DateTime.UtcNow; s.LastCheckedAt = now; s.RetryViaTunnel = retryViaTunnel; s.FailureCount++;
        s.BackoffUntil = now + TimeSpan.FromMinutes(s.FailureCount == 1 ? 15 : s.FailureCount == 2 ? 60 : 360); s.LastError = FetchFailure.Sanitize(message);
    }

    static void NoteEnded(StoredSubscription s, SubscriptionEndedException e) { s.EndedAt ??= DateTime.UtcNow; s.RenewUrl = e.Renew; s.RenewWebUrl = e.RenewWeb; }

    /// What the reply says about the catalogue ids of the service's servers (`Service`, whether it is the project's own, is set by the fetch) (`zapret-server-ids`, also on a 304: an unchanged subscription still refreshes the map).
    static void NoteReportHeaders(StoredSubscription sub, IReadOnlyDictionary<string, string> headers)
    {
        string? Get(string name) => headers.FirstOrDefault(kv => string.Equals(kv.Key, name, StringComparison.OrdinalIgnoreCase)).Value;
        var ids = Get(Kvn.Services.Reports.ReportContract.ServerIdsHeader); if (ids is not null) { sub.ServerIds = Kvn.Services.Reports.ReportContract.ParseServerIds(ids); sub.LineWeights = Get(SubscriptionService.ServiceHeader) is not null ? Kvn.Services.Reports.ReportContract.ParseLineWeights(ids) : new(); sub.LineNotes = Get(SubscriptionService.ServiceHeader) is not null ? Kvn.Services.Reports.ReportContract.ParseLineNotes(ids) : new(); }
        sub.RowsWithIpv6 = Kvn.Services.Reports.ReportContract.ParseRowCaps(Get(Kvn.Services.Reports.ReportContract.RowCapsHeader));   // absent = no row carries IPv6
        if (Get(SubscriptionService.ServiceHeader) is not null) { sub.CheckSites = Get(Kvn.Cores.CheckSites.Header) is { Length: <= Kvn.Cores.CheckSites.MaxLength } sites ? sites : ""; Kvn.Cores.CheckSites.Use(sub.CheckSites); }
    }

    /// Whether the row of `server` carries IPv6 (`zapret-row-caps` of its subscription, joined through `zapret-server-ids` by the link name). A server without both headers, of another provider or
    /// added by hand: false (IPv4 only, the safe default).
    public bool RowHasIpv6(StoredServer server)
    {
        lock (_gate)
        {
            var sub = State.Subscriptions.FirstOrDefault(s => s.Id == server.SubscriptionId);
            return sub is not null && sub.RowsWithIpv6.Count > 0 && sub.ServerIds.TryGetValue(sub.NameNow(server), out var entry) && sub.RowsWithIpv6.Contains(entry.ServerId);
        }
    }

    /// Refreshes one subscription. `proxyPort` > 0 = a VPN is connected and its HTTP port can carry the request (the second route).
    public async Task<UpdateOutcome> UpdateSubscriptionAsync(string id, int proxyPort = 0, FetchMode mode = FetchMode.Auto, bool force = false, CancellationToken ct = default)
    {
        StoredSubscription sub; SubscriptionRequest request; lock (_gate) sub = State.Subscriptions.First(s => s.Id == id);
        var refusal = await FollowLinkAsync(sub, proxyPort, ct); lock (_gate) request = RequestOf(sub, force);
        List<(StoredServer Row, Kvn.Services.Reports.ServerRef? Line)> before = new();
        FetchResult result; using var whole = Kvn.Domain.Tracing.Timed("подписки", $"обновление подписки «{sub.Name}»", detailMs: 0, slowMs: 15000);
        try { using var net = Kvn.Domain.Tracing.Timed("подписки", $"загрузка «{sub.Name}»", detailMs: 0, slowMs: 12000); result = await FetchWithFallbacks(sub, request, mode, proxyPort, ct); HeadersReceived?.Invoke(result.Headers);
            if (!result.NotModified) lock (_gate) before = State.Servers.Where(s => s.SubscriptionId == sub.Id).Select(s => (s, Kvn.Services.Reports.ReportBridge.ServerRefFor(s, State.Subscriptions))).ToList();   // by the names these rows came with
            NoteReportHeaders(sub, result.Headers); NoteFetched(sub, result); result = await ProvenMoveAsync(sub, request, result, mode, proxyPort, ct); }
        catch (Exception e) when (e is SubscriptionFetchException)
        {
            // an ended subscription still says where the service answers: without it a person who has not paid would stay on a dead name
            if (e is SubscriptionEndedException { Headers.Count: > 0 } last) { var said = SubscriptionMetadata.Parse(last.Headers, sub.Url); if (said.MovedPermanentlyTo.Length > 0 && !await AnswersAsync(sub, request, said.MovedPermanentlyTo, mode, proxyPort, ct)) said = said with { MovedPermanentlyTo = "" }; lock (_gate) TakeNames(sub, said); }
            bool retry = e is SubscriptionUnreachableException { TunnelUntried: true };
            // the word of the key service, or of its doors when the stored link was refused too
            var ended = e as SubscriptionEndedException ?? (refusal == LinkDevices.AccessEnded && !retry ? new SubscriptionEndedException() : null); if (ended is not null) refusal = "";
            lock (_gate) { if (ended is not null) NoteEnded(sub, ended); MarkFailure(sub, ended?.Message ?? (refusal.Length > 0 && !retry ? refusal : e.Message), retry); } Save(); if (ended is not null) throw ended; if (refusal.Length > 0 && !retry) throw new SubscriptionFetchException(refusal); throw;
        }
        UpdateOutcome outcome;
        using (Kvn.Domain.Tracing.Timed("подписки", $"разбор и слияние «{sub.Name}»", detailMs: 0, slowMs: 1000)) lock (_gate) { outcome = result.NotModified ? NotModified(sub, result) : Reconcile(sub, result, before.FirstOrDefault(b => b.Row.Id == State.SelectedServerId).Line); foreach (var (row, line) in before) row.WasLine = line; }
        using (Kvn.Domain.Tracing.Timed("подписки", "запись состояния на диск", detailMs: 10, slowMs: 500)) Save();
        await BindLinkAsync(sub, proxyPort, ct); return outcome;
    }

    LinkDevicesClient? _devices; LinkDevicesClient Devices => _devices ??= new LinkDevicesClient(_fetch.Http);

    /// Before a refresh of a subscription of our service: the working link of the same person, if this one was changed in the bot. Returns what to tell the person should the stored link fail too (empty = nothing special). Never throws for the network's sake.
    async Task<string> FollowLinkAsync(StoredSubscription sub, int proxyPort, CancellationToken ct)
    {
        if (!LinkDevices.Live || !sub.Service || OurLink.Of(sub.Url) is null) return "";
        if (sub.DeviceCredential.Length == 0) return sub.DeviceRefusedLink == LinkDevices.MarkOf(sub.Url) ? LinkDevices.BindAgain : "";
        var answer = await Devices.LinksAsync(OriginsOf(sub), sub.DeviceCredential, proxyPort, ct);
        lock (_gate)
        {
            if (answer.Reply == DevicesReply.Refused) { foreach (var s in State.Subscriptions.Where(s => s.DeviceCredential == sub.DeviceCredential && s != sub)) Refuse(s); Refuse(sub); return LinkDevices.BindAgain; }
            if (answer.Reply == DevicesReply.Unknown) { foreach (var s in State.Subscriptions.Where(s => s.DeviceCredential == sub.DeviceCredential && s != sub)) s.DeviceCredential = ""; sub.DeviceCredential = ""; return LinkDevices.BindAgain; }   // forgotten: a link that still works binds this PC again right after the refresh
            if (answer.Reply == DevicesReply.AccessLost) return LinkDevices.AccessEnded;
            if (answer.Reply == DevicesReply.Ok) ApplyLink(sub, answer);
        }
        return "";
        static void Refuse(StoredSubscription s) { s.DeviceCredential = ""; s.DeviceRefusedLink = LinkDevices.MarkOf(s.Url); }
    }

    static bool ApplyLink(StoredSubscription sub, DevicesAnswer answer)
    {
        if (LinkDevices.Choose(sub.Url, sub.LinkSlot, answer.Links) is not { } link) return false;
        sub.LinkSlot = link.Slot; if (LinkDevices.SameLink(link.Url, sub.Url)) return true;
        sub.FallbackUrls = sub.FallbackUrls.Where(u => u != sub.Url).ToList(); sub.Url = link.Url; sub.Etag = ""; sub.LastModified = "";   // the old link is dead by the person's own will: it is no backup
        Kvn.Domain.Tracing.Write("INFO", "подписки", $"«{sub.Name}»: ссылку сменили в боте, программа взяла новую сама"); return true;
    }

    /// After a refresh that worked: binds this device to the person, once. A credential another subscription already has is tried first (two subscriptions of one person are one device); a family's subscriptions get one each.
    async Task BindLinkAsync(StoredSubscription sub, int proxyPort, CancellationToken ct)
    {
        if (!LinkDevices.Live || !sub.Service || sub.DeviceCredential.Length > 0 || OurLink.Of(sub.Url) is not { } our || sub.DeviceRefusedLink == LinkDevices.MarkOf(sub.Url)) return;
        List<string> known; lock (_gate) known = State.Subscriptions.Where(s => s.DeviceCredential.Length > 0 && OurLink.Of(s.Url)?.Origin == our.Origin).Select(s => s.DeviceCredential).Distinct().ToList();
        foreach (var credential in known)
            if (await Devices.LinksAsync(OriginsOf(sub), credential, proxyPort, ct) is { Reply: DevicesReply.Ok } mine && mine.Links.Any(l => LinkDevices.SameLink(l.Url, sub.Url))) { lock (_gate) { sub.DeviceCredential = credential; ApplyLink(sub, mine); } Save(); return; }
        var bound = await Devices.BindAsync(sub.Url, proxyPort, ct, OriginsOf(sub)[0]); if (bound.Reply != DevicesReply.Ok || bound.Credential.Length == 0) return;
        lock (_gate) { sub.DeviceCredential = bound.Credential; sub.DeviceRefusedLink = ""; } Save(); Kvn.Domain.Tracing.Write("INFO", "подписки", $"«{sub.Name}»: если ссылку сменят в боте, программа возьмёт новую сама");
    }

    /// The link that answered last instead of the stored one, by the subscription's id: asked first the next time. For the life of the process.
    readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> _answered = new();
    /// A subscription did not answer under its own link (told also when another name helped: otherwise nobody would see that a name is blocked).
    public event Action<FetchTrouble>? FetchTroubled;

    /// Where the doors of the service are: the name that answered last, the link's own, the spare ones.
    List<string> OriginsOf(StoredSubscription sub) { List<string> links; lock (_gate) links = LinksOf(sub, sub.Url); return links.Select(l => OurLink.Of(l)?.Origin ?? "").Where(o => o.Length > 0).Distinct().ToList(); }

    List<string> LinksOf(StoredSubscription sub, string url)
    {
        var spare = sub.FallbackUrls.Where(u => u != url).ToList(); var links = new List<string>(); if (_answered.TryGetValue(sub.Id, out var last) && spare.Contains(last)) links.Add(last);
        links.Add(url); links.AddRange(spare); return links.Distinct().ToList();
    }

    void Tell(StoredSubscription sub, Exception error, string spare, string spareLink = "")
    {
        if (error is SubscriptionEndedException || FetchTroubled is not { } tell) return; string kind = "timeout", route = "direct", direct = "skipped"; int? status = null;
        if (error is SubscriptionUnreachableException { Failures.Count: > 0 } none) { kind = none.Failures.OrderByDescending(f => f.ViaProxy).First().Kind; if (none.Failures.Any(f => f.ViaProxy)) route = "tunnel"; direct = none.Failures.FirstOrDefault(f => !f.ViaProxy)?.Kind ?? "skipped"; }
        else if (error is SubscriptionFetchException { AnswerStatus: { } answered } refused) { status = answered; route = refused.AnswerViaProxy ? "tunnel" : "direct"; if (!refused.AnswerViaProxy) direct = status is >= 400 and <= 499 ? "http_4xx" : status is >= 500 ? "http_5xx" : "other"; }
        else if (error is not TimeoutException) kind = FetchFailure.KindOf(error);
        tell(new FetchTrouble(sub.Service, SpareNames.HostOf(sub.Url), status, kind, route, direct, spare, spareLink.Length > 0 ? SpareNames.HostOf(spareLink) : ""));
    }

    /// Whether this link answers here: servers, «not modified» or the plain word that the subscription ended.
    async Task<bool> AnswersAsync(StoredSubscription sub, SubscriptionRequest request, string link, FetchMode mode, int proxyPort, CancellationToken ct)
    {
        try { await _fetch.FetchAsync(request with { Url = link, StoredUrl = link, Etag = "", LastModified = "", Force = true }, mode, proxyPort, ct: ct); return true; }
        catch (SubscriptionEndedException) { return true; }
        catch (SubscriptionFetchException) { Kvn.Domain.Tracing.Write("INFO", "подписки", $"«{sub.Name}»: новый адрес подписки отсюда не отвечает, остаюсь на прежнем"); return false; }
    }

    /// A move counts only when the new name has answered this PC: the old one may be the only one that works here.
    async Task<FetchResult> ProvenMoveAsync(StoredSubscription sub, SubscriptionRequest request, FetchResult result, FetchMode mode, int proxyPort, CancellationToken ct)
    {
        if (result.Metadata is not { MovedPermanentlyTo: { Length: > 0 } target } said || _answered.TryGetValue(sub.Id, out var last) && last == target || await AnswersAsync(sub, request, target, mode, proxyPort, ct)) return result;
        return result with { Metadata = said with { MovedPermanentlyTo = "" } };
    }

    /// The names of an answer. A list is the whole truth: what it leaves out is dead. True = the link of the subscription has changed.
    static bool TakeNames(StoredSubscription sub, SubscriptionMetadata m)
    {
        if (m.SpareNames is { } names) sub.FallbackUrls = SpareNames.Links(sub.Url, names);
        else if (m.FallbackUrl.Length > 0 && !sub.FallbackUrls.Contains(m.FallbackUrl)) sub.FallbackUrls = sub.FallbackUrls.Prepend(m.FallbackUrl).Take(4).ToList();
        if (m.MovedPermanentlyTo.Length == 0) return false;
        // Owner 2026-12-13: switch by itself like Happ (the same provider could already send any servers, so following it adds no risk); the old link stays a backup unless the service names its living ones.
        // Until then a move to another host was kept in PendingUrl and never shown or applied.
        var old = sub.Url; sub.Url = m.MovedPermanentlyTo; sub.PendingUrl = "";
        sub.FallbackUrls = m.SpareNames is { } living ? SpareNames.Links(sub.Url, living) : sub.FallbackUrls.Prepend(old).Where(u => u != sub.Url).Distinct().Take(4).ToList();
        if (sub.DeviceRefusedLink.Length > 0 && sub.DeviceRefusedLink == LinkDevices.MarkOf(old)) sub.DeviceRefusedLink = LinkDevices.MarkOf(sub.Url);   // the same link under another name does not bind a device the person took off
        sub.MovedTo = new Uri(sub.Url).Host; sub.MovedAt = DateTime.UtcNow; sub.Etag = ""; sub.LastModified = ""; return true;
    }

    /// The stored link and its other names (`SpareNames`): whatever name answers, the reply belongs to the subscription. The stored link changes only by a move or by the person.
    async Task<FetchResult> FetchWithFallbacks(StoredSubscription sub, SubscriptionRequest request, FetchMode mode, int proxyPort, CancellationToken ct)
    {
        List<string> links; lock (_gate) links = LinksOf(sub, request.Url);
        try
        {
            // the same link under another name of ours has the same validators; a link of another shape is asked for the whole list
            var won = await SpareNames.RaceAsync(links, (link, token) => _fetch.FetchAsync(link == request.Url ? request : LinkDevices.SameLink(link, request.Url) ? request with { Url = link, StoredUrl = request.Url } : request with { Url = link, StoredUrl = request.Url, Etag = "", LastModified = "", Force = true }, mode, proxyPort, ct: token), e => e is SubscriptionEndedException, ct,
                late: (winner, link, error) => { if (link != request.Url) return; if (error is null or SubscriptionEndedException) _answered.TryRemove(new KeyValuePair<string, string>(sub.Id, winner)); else Tell(sub, error, "helped", winner); });   // slower than the head start and it works: asked first again
            if (won.Link == request.Url) { _answered.TryRemove(sub.Id, out _); return won.Value; }
            _answered[sub.Id] = won.Link; Kvn.Domain.Tracing.Write("INFO", "подписки", $"«{sub.Name}»: основной адрес не ответил, ответил запасной"); if (won.Failed.TryGetValue(request.Url, out var why)) Tell(sub, why, "helped", won.Link);
            return won.Value;
        }
        catch (SubscriptionFetchException e) { Tell(sub, e, links.Count > 1 ? "failed" : "none"); throw; }
    }

    UpdateOutcome NotModified(StoredSubscription sub, FetchResult r)
    {
        var now = DateTime.UtcNow; sub.LastCheckedAt = now; sub.LastSuccessAt = now; sub.FailureCount = 0; sub.BackoffUntil = null; sub.RetryViaTunnel = false; sub.LastError = ""; sub.EndedAt = null; sub.RenewUrl = sub.RenewWebUrl = "";
        ApplyCacheHeaders(sub, r); sub.UpdatedAt = DateTime.Now;
        return new UpdateOutcome(sub.Id, true, "Подписка не изменилась", Skipped: sub.SkippedCount, Warnings: sub.Warnings.ToList(), NotModified: true);
    }

    static void ApplyCacheHeaders(StoredSubscription sub, FetchResult r) { if (r.Headers.TryGetValue("etag", out var e)) sub.Etag = e; if (r.Headers.TryGetValue("last-modified", out var m)) sub.LastModified = m; }

    static string Fallback(StoredServer s) => $"{s.Scheme.ToLowerInvariant()}|{s.Server.ToLowerInvariant()}|{s.Port}|{(s.ProviderName.Length > 0 ? s.ProviderName : s.Name).ToLowerInvariant()}";
    static string FallbackOf(ImportedNode n) => $"{n.Scheme.ToLowerInvariant()}|{n.Server.ToLowerInvariant()}|{n.Port}|{(n.Name.Length > 0 ? n.Name : n.Server).ToLowerInvariant()}";
    static string ProviderNameOf(ImportedNode n) => n.Name.Length > 0 ? n.Name : n.Server.Length > 0 ? n.Server : n.Scheme;

    /// `reconcile_subscription`: the incoming servers are matched to the stored ones of this subscription (same outbound, then same name, then the
    /// only server that is the same address under the same name) and take over what the user did to them; the rest are added, the missing removed.
    /// The chosen row is gone from the subscription (2026-12-29: the app silently took the first row, perhaps in another country). In its place: the same line of the service (exit and entry) in another form, the same exit through another entry, the same country;
    /// null = nothing like it. A line only the person may choose is never taken. The same order as Android `ManagedProfileEditor.inPlaceOf`.
    public static StoredServer? InPlaceOf(StoredServer gone, Kvn.Services.Reports.ServerRef? line, IReadOnlyList<StoredServer> rows, StoredSubscription sub, IReadOnlyList<StoredSubscription> all)
    {
        var free = rows.Where(s => !LineNote.OnlyByHand(s, all)).ToList(); Kvn.Services.Reports.ServerRef? Of(StoredServer s) => sub.ServerIds.GetValueOrDefault(s.ProviderName); var flag = FlagOf(gone.ProviderName);
        return (line is null ? null : free.FirstOrDefault(s => Of(s) is { } r && r.ServerId == line.ServerId && r.Via == line.Via) ?? free.FirstOrDefault(s => Of(s)?.ServerId == line.ServerId)) ?? (flag.Length == 0 ? null : free.FirstOrDefault(s => FlagOf(s.ProviderName) == flag));
    }
    /// The flag at the head of a row's name, "" without one.
    static string FlagOf(string name) { var two = name.TrimStart().EnumerateRunes().Take(2).ToArray(); return two.Length == 2 && two.All(r => r.Value is >= 0x1F1E6 and <= 0x1F1FF) ? two[0].ToString() + two[1] : ""; }

    UpdateOutcome Reconcile(StoredSubscription sub, FetchResult fetch, Kvn.Services.Reports.ServerRef? selectedLine = null)
    {
        var old = State.Servers.Where(s => s.SubscriptionId == sub.Id).ToList(); var others = State.Servers.Where(s => s.SubscriptionId != sub.Id).ToList();
        var bySource = old.GroupBy(s => SubscriptionPayload.SourceKeyOf(s.Outbound)).ToDictionary(g => g.Key, g => g.ToList());
        var byFallback = old.GroupBy(Fallback).ToDictionary(g => g.Key, g => g.ToList());
        // A new server never takes the id of ANY server stored before, this subscription's own included (0.9.47 field log 2026-12-18: a provider that rotates servers sent back a link
        // whose id an older server of the same subscription still carried while that server was matched to another line; two servers with one id stopped every connect until the subscription was re-added).
        var used = new HashSet<string>(); var taken = new HashSet<string>(others.Concat(old).Select(s => s.Id)); var reconciled = new List<StoredServer>();
        var selectedBefore = old.FirstOrDefault(s => s.Id == State.SelectedServerId); bool selectedChanged = false; int added = 0, updated = 0;
        foreach (var incoming in fetch.Nodes)
        {
            var providerName = ProviderNameOf(incoming); var fingerprint = SubscriptionPayload.FingerprintOf(incoming.Link);
            var candidates = bySource.GetValueOrDefault(SubscriptionPayload.SourceKeyOf(incoming.Outbound))?.Where(s => !used.Contains(s.Id)).ToList() ?? new();
            string NameOf(StoredServer s) => s.ProviderName.Length > 0 ? s.ProviderName : s.Name;
            var match = candidates.FirstOrDefault(s => string.Equals(NameOf(s), providerName, StringComparison.OrdinalIgnoreCase) && SubscriptionPayload.FingerprintOf(s.Link) == fingerprint)
                ?? candidates.FirstOrDefault(s => string.Equals(NameOf(s), providerName, StringComparison.OrdinalIgnoreCase))
                ?? candidates.FirstOrDefault();
            if (match is null && byFallback.GetValueOrDefault(FallbackOf(incoming))?.Where(s => !used.Contains(s.Id)).ToList() is { Count: 1 } single) match = single[0];
            if (match is null)
            {
                var newId = IdOf(incoming); for (int i = 2; !taken.Add(newId); i++) newId = IdOf(incoming) + i;
                reconciled.Add(new StoredServer { Id = newId, Name = incoming.Name, ProviderName = providerName, Scheme = incoming.Scheme, Server = incoming.Server, Port = incoming.Port, Link = incoming.Link, OutboundJson = incoming.Outbound.ToJsonString(), Group = incoming.Group, SubscriptionId = sub.Id });
                added++; continue;
            }
            used.Add(match.Id); var before = NameOf(match); bool renamedByUser = match.Name.Length > 0 && match.Name != before;
            if (match.Id == State.SelectedServerId && (SubscriptionPayload.CanonicalOutbound(match.Outbound) != SubscriptionPayload.CanonicalOutbound(incoming.Outbound) || SubscriptionPayload.FingerprintOf(match.Link) != fingerprint)) selectedChanged = true;
            reconciled.Add(new StoredServer { Id = match.Id, Name = renamedByUser ? match.Name : incoming.Name, ProviderName = providerName, Scheme = incoming.Scheme, Server = incoming.Server, Port = incoming.Port, Link = incoming.Link, OutboundJson = incoming.Outbound.ToJsonString(), Group = incoming.Group, SubscriptionId = sub.Id, Favorite = match.Favorite, PingMs = match.PingMs, ToServerMs = match.ToServerMs, SpeedMbps = match.SpeedMbps, MeasuredAt = match.MeasuredAt });
            updated++;
        }
        var removed = old.Where(s => !used.Contains(s.Id)).ToList(); bool selectedRemoved = selectedBefore is not null && removed.Any(s => s.Id == selectedBefore.Id);
        State.Servers = others.Concat(reconciled).ToList();
        var instead = selectedRemoved ? InPlaceOf(selectedBefore!, selectedLine, reconciled, sub, State.Subscriptions) : null; var lost = selectedRemoved && instead is null ? selectedBefore!.Name : "";
        if (selectedRemoved) State.SelectedServerId = (instead ?? reconciled.FirstOrDefault(s => !LineNote.OnlyByHand(s, State.Subscriptions)) ?? others.FirstOrDefault(s => !LineNote.OnlyByHand(s, State.Subscriptions)))?.Id ?? "";   // a line only the person may choose is not where the app puts them
        ApplySuccess(sub, fetch);
        return new UpdateOutcome(sub.Id, true, $"Серверов: {reconciled.Count}", added, updated, removed.Count, fetch.Skipped, fetch.Warnings.Take(20).ToList(), false, selectedChanged || selectedRemoved) { LostRow = lost };
    }

    void ApplySuccess(StoredSubscription sub, FetchResult fetch)
    {
        var now = DateTime.UtcNow; sub.LastCheckedAt = now; sub.LastSuccessAt = now; sub.FailureCount = 0; sub.BackoffUntil = null; sub.RetryViaTunnel = false; sub.LastError = ""; sub.EndedAt = null; sub.RenewUrl = sub.RenewWebUrl = "";
        sub.Service = fetch.OurService; sub.ParserRevision = ParserRevision; sub.SkippedCount = Math.Max(0, fetch.Skipped); sub.Warnings = fetch.Warnings.Take(20).ToList(); sub.UpdatedAt = DateTime.Now;
        // A subscription nobody named is called after its protocols; one stored under the old generic «Подписка» gets them on its next update.
        if (sub.Name.Length == 0 || sub.Name == AwaitingName || sub.Name == SubscriptionLabels.Generic)
        {
            var wanted = fetch.Title.Length > 0 ? fetch.Title : SubscriptionLabels.DefaultName(fetch.Nodes.Select(n => n.Scheme));
            if (wanted != sub.Name) sub.Name = UniqueName(wanted);
        }
        if (fetch.Metadata is { } m)
        {
            sub.UpdateHours = m.ProviderIntervalHours ?? 0; sub.UsedBytes = m.Used; sub.TotalBytes = m.Total; sub.ExpiresAt = m.ExpiresAt; sub.WebPageUrl = m.WebPageUrl; sub.SupportUrl = m.SupportUrl; sub.Announce = m.Announce; sub.Devices = m.Devices;
            if (!TakeNames(sub, m)) ApplyCacheHeaders(sub, fetch);
        }
        else { sub.UpdateHours = fetch.UpdateHours; sub.UsedBytes = fetch.UsedBytes; sub.TotalBytes = fetch.TotalBytes; sub.ExpiresAt = fetch.ExpiresAt; ApplyCacheHeaders(sub, fetch); }
    }

    /// One pasted link or a WireGuard/AWG config text.
    public StoredServer AddLink(string text)
    {
        var n = LinkParser.ParseSingle(text.Trim());
        if (NodeValidation.Problem(n) is { } problem) throw new LinkParseException(problem);
        StoredServer s;
        lock (_gate)
        {
            var id = IdOf(n); State.Servers.RemoveAll(x => x.Id == id && x.SubscriptionId.Length == 0);
            var taken = State.Servers.Select(x => x.Id).ToHashSet(); var baseId = id; for (int i = 2; taken.Contains(id); i++) id = baseId + i;   // the same link inside a subscription keeps its own id
            s = new StoredServer { Id = id, Name = n.Name, ProviderName = n.Name, Scheme = n.Scheme, Server = n.Server, Port = n.Port, Link = n.Link, OutboundJson = n.Outbound.ToJsonString(), Group = n.Group };
            State.Servers.Add(s);
        }
        Save(); return s;
    }

    public void RemoveSubscription(string id) { lock (_gate) { State.Subscriptions.RemoveAll(s => s.Id == id); State.Servers.RemoveAll(s => s.SubscriptionId == id); if (State.Servers.All(s => s.Id != State.SelectedServerId)) State.SelectedServerId = ""; } Save(); }
    public void RemoveServer(string id) { lock (_gate) { State.Servers.RemoveAll(s => s.Id == id); if (State.SelectedServerId == id) State.SelectedServerId = ""; } Save(); }
    public void SetFavorite(string id, bool on) { lock (_gate) { var s = State.Servers.FirstOrDefault(x => x.Id == id); if (s is null) return; s.Favorite = on; } Save(); }
    public void Rename(string id, string name) { lock (_gate) { var s = State.Servers.FirstOrDefault(x => x.Id == id); if (s is null) return; s.Name = string.IsNullOrWhiteSpace(name) ? s.ProviderName : name.Trim(); } Save(); }
    public void Select(string id) { lock (_gate) State.SelectedServerId = id; Save(); }
    /// The way back to the person's own server, kept across restarts.
    public void SetPick(string pickId, DateTime? leftAt, string awayOn) { lock (_gate) { if (State.PickedServerId == pickId && State.PickLeftAt == leftAt && State.PickAwayOn == awayOn) return; State.PickedServerId = pickId; State.PickLeftAt = leftAt; State.PickAwayOn = awayOn; } Save(); }
    public StoredServer? Selected { get { lock (_gate) return State.Servers.FirstOrDefault(s => s.Id == State.SelectedServerId); } }
    /// Settings of a subscription the user may change (profile, interval, auto-update, HWID).
    public void Edit(string id, Action<StoredSubscription> change) { lock (_gate) { var s = State.Subscriptions.FirstOrDefault(x => x.Id == id); if (s is null) return; change(s); } Save(); }
    /// The state file is written OFF the caller's thread (2026-12-04: a click on «Подключить» selected the server and wrote the whole encrypted list of 1400+ servers on the window's thread: 340-430 ms
    /// of a frozen window on every connect in a field journal). Saves that come while a write runs are merged into one more write; `Flush` waits until everything asked so far is on disk (exit, tests).
    void Save() { Schedule(); Changed?.Invoke(); }
    readonly object _writeGate = new(); bool _dirty, _writing; Task _writer = Task.CompletedTask;
    void Schedule() { lock (_writeGate) { _dirty = true; if (_writing) return; _writing = true; _writer = Task.Run(WriteLoop); } }
    void WriteLoop()
    {
        while (true)
        {
            lock (_writeGate) { if (!_dirty) { _writing = false; return; } _dirty = false; }
            try { byte[] json; lock (_gate) json = StateStore.Serialize(State); _store.Write(json); }   // only the JSON is made under the lock; encryption and the disk happen outside it
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException) { SaveFailed?.Invoke(e); }
        }
    }
    /// A write of the state file failed (the disk, the rights): the next change tries again; the app writes it to the journal.
    public event Action<Exception>? SaveFailed;
    /// Everything changed so far is on disk when this returns (a measurement still in its few-second delay included).
    public void Flush()
    {
        if (_saveTimer is { } t) { t.Change(Timeout.Infinite, Timeout.Infinite); bool late; lock (_gate) { late = _measuredPending; _measuredPending = false; } if (late) Schedule(); }
        if (_slowTimer is { } st) { st.Change(Timeout.Infinite, Timeout.Infinite); bool slow; lock (_gate) { slow = _slowPending; _slowPending = false; _slowArmed = false; } if (slow) Schedule(); }
        Task w; lock (_writeGate) w = _writer; w.Wait();
    }
    bool _measuredPending;
    void ScheduleMeasured() { _measuredPending = true; _saveTimer ??= new Timer(_ => { lock (_gate) _measuredPending = false; Schedule(); }, null, Timeout.Infinite, Timeout.Infinite); _saveTimer.Change(3000, Timeout.Infinite); }

    /// Remember what a check just measured (ping and/or speed of one server). The state file is written a few seconds later, once, however many servers were measured in between (a sweep of 100 servers is one write, not 100).
    public void SetMeasured(string id, int? pingMs, double? speedMbps, bool viaTunnel = false, int legMs = 0)
    {
        lock (_gate)
        {
            var s = State.Servers.FirstOrDefault(x => x.Id == id); if (s is null) return;
            if (pingMs is { } p) { s.PingMs = p; s.PingViaTunnel = viaTunnel; s.PingLegMs = viaTunnel ? legMs : 0; } if (speedMbps is { } v) s.SpeedMbps = v; s.MeasuredAt = DateTime.UtcNow;
            ScheduleMeasured();
        }
    }
    /// Remember the passively read round trip to the server (the file is written a few seconds later, like the other measurements).
    public void SetToServer(string id, int ms)
    {
        lock (_gate)
        {
            var s = State.Servers.FirstOrDefault(x => x.Id == id); if (s is null || s.ToServerMs == ms) return;
            // The value changes a little on every reading (every 20-40 s), and each save rewrote the whole encrypted list (6 MB on the owner's PC, audit 2026-12-07): the new figure is kept in memory at
            // once, and the file follows at most every ten minutes; a real change (by more than 10 % and 5 ms) is the only thing that arms that write.
            int old = s.ToServerMs; s.ToServerMs = ms;
            if (old > 0 && Math.Abs(ms - old) < Math.Max(5, old / 10)) return;
            _slowPending = true; _slowTimer ??= new Timer(_ => { lock (_gate) { _slowArmed = false; if (!_slowPending) return; _slowPending = false; } Schedule(); }, null, Timeout.Infinite, Timeout.Infinite);
            if (!_slowArmed) { _slowArmed = true; _slowTimer.Change(SlowSaveEvery, Timeout.InfiniteTimeSpan); }
        }
    }
    Timer? _saveTimer, _slowTimer; bool _slowPending, _slowArmed;
    public static readonly TimeSpan SlowSaveEvery = TimeSpan.FromMinutes(10);
}

public sealed record SubscriptionFetched(string Name, string Route, TimeSpan Elapsed, int Nodes, bool NotModified);
