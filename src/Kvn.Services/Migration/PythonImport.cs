using System.Text.Json.Nodes;
using Kvn.Import;
namespace Kvn.Services.Migration;

/// What the person's old (Python) app held, as the new app takes it over. Servers are re-parsed from their LINKS by the new app's own parser (so they are what the new app would have made of the same link); the stored outbound of the old app is
/// used only when a node has no usable link. Nothing is deleted from the old data, and the import can be repeated (it replaces what an earlier import brought, never what the person added since).
public sealed record PythonImportPlan(IReadOnlyList<StoredSubscription> Subscriptions, IReadOnlyList<StoredServer> Servers, string SelectedServerId, IReadOnlyList<string> Skipped)
{
    public int Manual => Servers.Count(s => s.SubscriptionId.Length == 0);
}

public static class PythonImport
{
    public static PythonImportPlan Plan(JsonObject state)
    {
        var skipped = new List<string>(); var subs = new List<StoredSubscription>(); var servers = new List<StoredServer>(); var knownSubs = new HashSet<string>();
        foreach (var node in (state["subscriptions"] as JsonArray ?? new()).OfType<JsonObject>())
        {
            var url = Str(node, "url"); if (url.Length == 0) { skipped.Add("подписка без адреса пропущена"); continue; }
            var id = Str(node, "id").Length > 0 ? Str(node, "id") : Guid.NewGuid().ToString("N")[..10]; knownSubs.Add(id);
            subs.Add(new StoredSubscription
            {
                Id = id, Name = Str(node, "name"), Url = url, UserAgent = Str(node, "user_agent"), ClientProfile = Str(node, "client_profile") is { Length: > 0 } p ? p : "zapret", SendHwid = Bool(node, "send_hwid", false), Hwid = Str(node, "hwid"),
                AutoUpdate = Bool(node, "auto_update", true), UserIntervalHours = Math.Max(0, Int(node, "update_interval_hours")), UpdateHours = Math.Max(0, Int(node, "provider_interval_hours")),
                // the answer's cache marks and the parser revision are NOT carried over: the first refresh in the new app is a full one and makes the servers the new parser's own
                ParserRevision = 0,
            });
        }
        int skippedNodes = 0, reparsed = 0, kept = 0;
        foreach (var node in (state["nodes"] as JsonArray ?? new()).OfType<JsonObject>())
        {
            var link = Str(node, "link"); ImportedNode? imported = null;
            if (link.Length > 0) { try { imported = LinkParser.ParseSingle(link); } catch (Exception e) when (e is LinkParseException or FormatException or ArgumentException) { imported = null; } }
            var sub = Str(node, "subscription_id"); if (sub.Length > 0 && !knownSubs.Contains(sub)) sub = "";   // the subscription is gone from the old data: the server stays as one added by hand
            StoredServer s;
            if (imported is not null && NodeValidation.Problem(imported) is null)
            {
                s = new StoredServer { Id = Str(node, "id").Length > 0 ? Str(node, "id") : Library.IdOf(imported), Name = Str(node, "name").Length > 0 ? Str(node, "name") : imported.Name, ProviderName = Str(node, "provider_name").Length > 0 ? Str(node, "provider_name") : imported.Name,
                    Scheme = imported.Scheme, Server = imported.Server, Port = imported.Port, Link = imported.Link, OutboundJson = imported.Outbound.ToJsonString(), Group = Str(node, "group") is { Length: > 0 } g ? g : imported.Name, SubscriptionId = sub, Favorite = Bool(node, "is_favorite", false) };
                reparsed++;
            }
            else if (node["outbound"] is JsonObject outbound && outbound.Count > 0 && Str(node, "server").Length > 0)
            {
                s = new StoredServer { Id = Str(node, "id").Length > 0 ? Str(node, "id") : Guid.NewGuid().ToString("N")[..12], Name = Str(node, "name"), ProviderName = Str(node, "provider_name").Length > 0 ? Str(node, "provider_name") : Str(node, "name"), Scheme = Str(node, "scheme"),
                    Server = Str(node, "server"), Port = Int(node, "port"), Link = link, OutboundJson = outbound.ToJsonString(), Group = Str(node, "group"), SubscriptionId = sub, Favorite = Bool(node, "is_favorite", false) };
                kept++;
            }
            else { skippedNodes++; continue; }
            servers.Add(s);
        }
        if (skippedNodes > 0) skipped.Add($"серверов без ссылки и без настроек подключения: {skippedNodes}");
        var selected = Str(state, "selected_node_id"); if (!servers.Any(s => s.Id == selected)) selected = "";
        foreach (var line in PythonSettings.NotCarried(state)) skipped.Add(line);
        return new PythonImportPlan(subs, servers, selected, skipped);
    }

    /// Puts the plan into the library. A second import replaces the subscriptions and servers an earlier import brought (same ids) and leaves everything else alone.
    public static (int Subscriptions, int Servers) Apply(Library library, PythonImportPlan plan)
    {
        lock (library.Gate)
        {
            var subIds = plan.Subscriptions.Select(s => s.Id).ToHashSet(); var serverIds = plan.Servers.Select(s => s.Id).ToHashSet();
            library.State.Subscriptions.RemoveAll(s => subIds.Contains(s.Id)); library.State.Servers.RemoveAll(s => serverIds.Contains(s.Id));
            library.State.Subscriptions.AddRange(plan.Subscriptions); library.State.Servers.AddRange(plan.Servers);
            if (plan.SelectedServerId.Length > 0 && library.State.SelectedServerId.Length == 0) library.State.SelectedServerId = plan.SelectedServerId;
        }
        library.SaveNow(); return (plan.Subscriptions.Count, plan.Servers.Count);
    }

    internal static string Str(JsonObject o, string key) => o[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s ?? "" : "";
    internal static bool Bool(JsonObject o, string key, bool fallback) => o[key] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : fallback;
    internal static int Int(JsonObject o, string key) => o[key] is JsonValue v && v.TryGetValue<int>(out var n) ? n : 0;
}

/// The settings of the old app that the new one has too (the mapping is applied by `Kvn.Core.PythonSettingsImport`, which knows the new app's `Settings`), and the list of those it does not carry over, with the reason, so nothing is dropped silently.
public static class PythonSettings
{
    static readonly (string Key, string Why)[] NotKept =
    {
        ("proxy_engine", "выбор движка: теперь у каждого протокола свой родной движок"), ("tun_engine", "выбор движка TUN: теперь им владеет sing-box"), ("xray_path", "пути к ядрам задаёт само приложение"), ("singbox_path", "пути к ядрам задаёт само приложение"),
        ("xray_config_file", "файлы настроек ядер хранятся иначе"), ("singbox_config_file", "файлы настроек ядер хранятся иначе"), ("xray_template_file", "шаблоны маршрутизации хранятся иначе"), ("singbox_template_file", "шаблоны маршрутизации хранятся иначе"),
        ("rotation_enabled", "ротация серверов в новом приложении не нужна: замена идёт по состоянию линии"), ("release_channel", "канал обновлений задаёт сборка"), ("update_feed_url", "адрес обновлений задаёт сборка"), ("xray_update_feed_url", "ядра обновляются вместе с приложением"),
        ("xray_auto_update", "ядра обновляются вместе с приложением"),
    };
    /// What of this state the new app will not take, one line each.
    public static IEnumerable<string> NotCarried(JsonObject state)
    {
        var settings = state["settings"] as JsonObject ?? new JsonObject();
        foreach (var (key, why) in NotKept) if (settings.ContainsKey(key) && !(settings[key] is JsonValue v && (v.TryGetValue<string>(out var s) && s.Length == 0 || v.TryGetValue<bool>(out var b) && !b))) yield return $"{key}: {why}";
        if (state["routing"] is JsonObject r && (r["direct_domains"] as JsonArray)?.Count + (r["proxy_domains"] as JsonArray)?.Count + (r["block_domains"] as JsonArray)?.Count + (r["process_rules"] as JsonArray)?.Count > 0)
            yield return "правила маршрутизации (списки доменов и программ): в новом приложении маршрутизация — это файл sing-box; перенесите нужные правила на странице «Правила»";
    }
}
