using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Kvn.Import;
namespace Kvn.Services;

public sealed class StoredServer
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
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
    public JsonObject Outbound => (JsonObject)JsonNode.Parse(OutboundJson)!;
    public ImportedNode ToImported() => new(Name, Scheme, Server, Port, Link, Outbound, Group);
}

public sealed class StoredSubscription
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Url { get; set; } = "";
    public DateTime? UpdatedAt { get; set; }
    public string LastError { get; set; } = "";
    public long UsedBytes { get; set; }
    public long TotalBytes { get; set; }
    public DateTime? ExpiresAt { get; set; }
    public int UpdateHours { get; set; }
}

public sealed class LibraryState
{
    public List<StoredSubscription> Subscriptions { get; set; } = new();
    public List<StoredServer> Servers { get; set; } = new();
    public string SelectedServerId { get; set; } = "";
}

/// The user's subscriptions and servers: one in-memory model, saved encrypted after every change. Server ids come from the content
/// (scheme, host, port, link), so an update keeps favorites and the selection of servers that are still there.
public sealed class Library
{
    readonly StateStore _store; readonly SubscriptionService _fetch; readonly object _gate = new();
    public LibraryState State { get; private set; }
    public event Action? Changed;

    public Library(StateStore store, SubscriptionService fetch) { _store = store; _fetch = fetch; State = store.Load<LibraryState>(); }

    public static string IdOf(ImportedNode n) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{n.Scheme}|{n.Server}|{n.Port}|{n.Link}"))).ToLowerInvariant()[..12];
    static string NewId(string seed) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(seed + Guid.NewGuid()))).ToLowerInvariant()[..10];

    public async Task<StoredSubscription> AddSubscriptionAsync(string name, string url, CancellationToken ct = default)
    {
        var result = await _fetch.FetchAsync(url, ct);   // fails first: a link that does not work is never stored
        StoredSubscription sub;
        lock (_gate)
        {
            sub = new StoredSubscription { Id = NewId(url), Name = string.IsNullOrWhiteSpace(name) ? (result.Title.Length > 0 ? result.Title : new Uri(url).Host) : name.Trim(), Url = url.Trim() };
            State.Subscriptions.Add(sub); Apply(sub, result);
        }
        Save(); return sub;
    }

    public async Task<FetchResult> UpdateSubscriptionAsync(string id, CancellationToken ct = default)
    {
        StoredSubscription sub; lock (_gate) sub = State.Subscriptions.First(s => s.Id == id);
        try { var result = await _fetch.FetchAsync(sub.Url, ct); lock (_gate) Apply(sub, result); Save(); return result; }
        catch (Exception e) when (e is not OperationCanceledException) { lock (_gate) sub.LastError = e.Message; Save(); throw; }
    }

    void Apply(StoredSubscription sub, FetchResult r)
    {
        var old = State.Servers.Where(s => s.SubscriptionId == sub.Id).ToDictionary(s => s.Id);
        State.Servers.RemoveAll(s => s.SubscriptionId == sub.Id);
        foreach (var n in r.Nodes)
        {
            var id = IdOf(n);
            State.Servers.Add(new StoredServer { Id = id, Name = n.Name, Scheme = n.Scheme, Server = n.Server, Port = n.Port, Link = n.Link, OutboundJson = n.Outbound.ToJsonString(), Group = n.Group, SubscriptionId = sub.Id, Favorite = old.TryGetValue(id, out var o) && o.Favorite });
        }
        if (State.SelectedServerId.Length > 0 && State.Servers.All(s => s.Id != State.SelectedServerId)) State.SelectedServerId = "";
        sub.UpdatedAt = DateTime.Now; sub.LastError = ""; sub.UsedBytes = r.UsedBytes; sub.TotalBytes = r.TotalBytes; sub.ExpiresAt = r.ExpiresAt; sub.UpdateHours = r.UpdateHours;
        if (r.Title.Length > 0 && string.IsNullOrWhiteSpace(sub.Name)) sub.Name = r.Title;
    }

    /// One pasted link or a WireGuard/AWG config text.
    public StoredServer AddLink(string text)
    {
        var n = LinkParser.ParseSingle(text.Trim()); StoredServer s;
        lock (_gate)
        {
            var id = IdOf(n); State.Servers.RemoveAll(x => x.Id == id && x.SubscriptionId.Length == 0);
            s = new StoredServer { Id = id, Name = n.Name, Scheme = n.Scheme, Server = n.Server, Port = n.Port, Link = n.Link, OutboundJson = n.Outbound.ToJsonString(), Group = n.Group };
            State.Servers.Add(s);
        }
        Save(); return s;
    }

    public void RemoveSubscription(string id) { lock (_gate) { State.Subscriptions.RemoveAll(s => s.Id == id); State.Servers.RemoveAll(s => s.SubscriptionId == id); if (State.Servers.All(s => s.Id != State.SelectedServerId)) State.SelectedServerId = ""; } Save(); }
    public void RemoveServer(string id) { lock (_gate) { State.Servers.RemoveAll(s => s.Id == id); if (State.SelectedServerId == id) State.SelectedServerId = ""; } Save(); }
    public void SetFavorite(string id, bool on) { lock (_gate) { var s = State.Servers.FirstOrDefault(x => x.Id == id); if (s is null) return; s.Favorite = on; } Save(); }
    public void Select(string id) { lock (_gate) State.SelectedServerId = id; Save(); }
    public StoredServer? Selected { get { lock (_gate) return State.Servers.FirstOrDefault(s => s.Id == State.SelectedServerId); } }
    void Save() { lock (_gate) _store.Save(State); Changed?.Invoke(); }
}
