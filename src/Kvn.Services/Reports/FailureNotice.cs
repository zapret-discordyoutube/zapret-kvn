namespace Kvn.Services.Reports;

/// What the person is told about a failed line (owner order 2026-12-03 via the vpnbot coordinator: «show whether the server broke or the internet»; owner decision in this chat: split by sensitivity, «everything is checked on the server
/// anyway»). The app decides at once ONLY what reveals nothing about how blocks are told apart: no internet at all, the core did not start, the key was refused. Everything else is first the neutral «server did not answer, we are checking»
/// with the stage the core stopped at, and then vpnbot's verdict for the report replaces it with the full text (the rules stay private on the server, owner 2026-11-19). The codes go into the report as `notice` / `notice_stage`.
public sealed record Notice(string Code, string Stage, string Text);

public static class FailureNotice
{
    public const string NoInternet = "no_internet", CoreFailed = "core_failed", KeyRefused = "key_refused", ServerSilent = "server_silent", Verdict = "verdict", None = "none";
    public static readonly HashSet<string> Codes = new() { NoInternet, CoreFailed, KeyRefused, ServerSilent, Verdict, None };

    /// The stage the core stopped at, in the contract's step words, from the core's own code (a fact of the attempt).
    public static string StageOf(ReportContract.AttemptFacts facts)
    {
        if (facts.HandshakeSilent) return "handshake";   // WireGuard/AmneziaWG: asked, and no answer came
        if (facts.TrafficFailed) return "request";
        return ReportChecks.CoreCodeOf(facts.CoreCode) switch
        {
            "TARGET_NETWORK_TIMEOUT" or "TARGET_CONNECTION_REFUSED" or "TARGET_DESTINATION_UNREACHABLE" => "connect",
            "TARGET_TLS_INTERNAL" or "TARGET_TLS_REJECTED" or "TARGET_TLS_UNKNOWN_AUTHORITY" or "TARGET_PIN_MISMATCH" => "handshake",
            "TARGET_AUTH_REJECTED" or "TARGET_OBFS_REJECTED" => "auth",
            "TARGET_CONNECTION_CLOSED" => "tunnel",
            _ => "",
        };
    }

    static string StageWords(string stage) => stage switch
    {
        "resolve" => "поиск адреса сервера", "connect" => "подключение к серверу", "handshake" => "защищённое соединение TLS", "auth" => "проверка ключа", "tunnel" => "туннель через сервер", "request" => "передача данных через сервер", _ => "",
    };

    /// The notice of a failure from what the app knows by itself. `checks`: the probes that ran (the neutral site of the path check proves the person's own internet); `verdictText`: vpnbot's text, when it has come.
    public static Notice Of(string line, ReportContract.AttemptFacts facts, IReadOnlyDictionary<string, Check> checks, string? verdictText)
    {
        var name = line.Length > 0 ? $"«{line}»: " : "";
        var code = ReportContract.AttemptCoreCode(facts);
        // the person's own internet: the network went away, or the neutral Russian site of the path check did not open either (it runs only when our front was silent too). `unknown` = the check did not run (no address of the site, no road):
        // it proves nothing, and nothing is claimed from it (owner 2026-12-25)
        bool asked = checks.TryGetValue("control_neutral", out var neutral), noInternet = code == ReportChecks.NetworkLost || asked && neutral!.R is not (ReportChecks.Answered or ReportChecks.Unknown), notChecked = asked && neutral!.R == ReportChecks.Unknown;
        if (noInternet) return new(NoInternet, "connect", name + "нет интернета у вас: не открывается и обычный сайт мимо VPN. Проверьте подключение к сети.");
        if (code == ReportBridge.ConfigRefused) return new(CoreFailed, "", name + "ядро не приняло настройки этого сервера, до подключения не дошло. Обновите подписку или выберите другой сервер.");
        if (code == ConnectionSupervisor.LocalTrouble) return new(CoreFailed, "", name + "сервер отвечает, а соединение внутри программы сбилось. Программа запускает его заново.");
        if (code.StartsWith("LOCAL_", StringComparison.Ordinal)) return new(CoreFailed, "", name + "приложение не смогло запустить ядро на этом компьютере. Сервер тут ни при чём.");
        if (code == "TARGET_AUTH_REJECTED") return new(KeyRefused, "auth", name + "сервер не принял ключ. Обновите подписку; если не поможет, ключ отозван или устарел.");
        var stage = StageOf(facts);
        if (!string.IsNullOrWhiteSpace(verdictText)) return new(Verdict, stage, name + verdictText!.Trim());
        var where = facts.HandshakeSilent ? "рукопожатие с сервером WireGuard" : StageWords(stage);
        return new(ServerSilent, stage, name + "сервер не ответил" + (where.Length > 0 ? $" (этап: {where})" : "") + "." + (notChecked ? " Проверить вашу сеть не удалось." : "") + " Проверяем на сервере, в чём причина…");
    }
}
