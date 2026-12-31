using Kvn.Services;
using Kvn.Services.Servers;
namespace Kvn.Core;

/// «Сервер сейчас переполнен, скорость может быть низкой. Перейти на Hosilang (Финляндия)?» (owner 2026-12-31 23:51: «Да, один раз»; the words and «не чаще раза в день» are the owner's card). The word and the servers with room are the service's (`LineNote.FullTo`, the
/// order is meant for this person), the program asks them one after another and offers the first that answers. Only about a line the person chose; once for a case and once a day at most, counted from the moment it is shown. The same rules as Android `FullHint`.
public sealed partial class MainVM
{
    public static string FullTextOf(string server, string country) => $"Сервер сейчас переполнен, скорость может быть низкой. Перейти на {server}{(country.Length > 0 ? $" ({country})" : "")}?";
    /// `told`: «at line|when it was shown». Pure.
    public static bool MayOfferRoom(string told, string line, long at, long nowMs)
    {
        int bar = told.LastIndexOf('|'); if (bar < 0 || !long.TryParse(told[(bar + 1)..], out var shown)) return true;
        return told[..bar] != $"{at} {line}" && (nowMs - shown >= 86_400_000 || nowMs < shown);
    }

    (string Line, long At, StoredServer To, string Text)? _full; bool _fullAsking; DateTime _fullNext;
    public bool HasFull => _full is not null; public string FullText => _full?.Text ?? "";
    void SetFull((string, long, StoredServer, string)? offer) { if (_full is null && offer is null) return; _full = offer; Raise(nameof(HasFull), nameof(FullText)); }

    /// Looked at together with the hint about drops; the servers are asked once in five minutes at most.
    void ShowFull()
    {
        var line = _conn.State == LinkState.On ? _conn.Current : null; LineNote? note = null; List<StoredServer> room = new();
        if (line is not null) lock (_lib.State)
            {
                note = _lib.State.Servers.FirstOrDefault(s => s.Id == line.Id) is { } s && LineNote.Of(s, _lib.State.Subscriptions) is { FullAt: > 0 } said ? said : null;
                if (note is not null) foreach (var id in note.FullTo.Split(' ')) room.AddRange(_lib.State.Servers.Where(x => x.Id != line.Id && x.SubscriptionId == line.SubscriptionId && LineOf(x.Id)?.ServerId == id && LineNote.Of(x, _lib.State.Subscriptions) is not { FullAt: > 0 } and not { ByHand: true } and not { Drops: true }).OrderBy(x => x.Scheme == line.Scheme ? 0 : 1).Take(2));
            }
        if (_full is { } shown && (note is null || shown.Line != line!.Id || shown.At != note.FullAt)) SetFull(null);
        if (note is null || _full is not null || _fullAsking || room.Count == 0 || !_sup.OnOwnPick || DateTime.UtcNow < _fullNext || !MayOfferRoom(Cfg.FullTold, line!.Id, note.FullAt, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())) return;
        _fullAsking = true; _fullNext = DateTime.UtcNow.AddMinutes(5); var at = note.FullAt; var from = line.Id;
        _ = Task.Run(async () =>
        {
            StoredServer? to = null; try { to = await _sup.FirstThatAnswersAsync(room); } catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException) { }
            _post(() =>
            {
                _fullAsking = false; if (to is null || _full is not null || _conn.State != LinkState.On || _conn.Current?.Id != from) return;
                Cfg.FullTold = $"{at} {from}|{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}"; var row = All.FirstOrDefault(r => r.StoredId == to.Id); SetFull((from, at, to, FullTextOf(row?.Name ?? to.Name, row?.Country is { Length: 2 } c ? CountryNames.Title(c) : "")));
            });
        });
    }

    public Cmd FullStayCmd => new(() => SetFull(null));
    public Cmd FullLeaveCmd => Cmd.Async(async () =>
    {
        if (_full is not { } offer) return; SetFull(null); ShowToast($"Перехожу на «{offer.To.Name}»", key: LineToast);
        if (!await _sup.LeaveDroppingAsync(offer.To, ConnectionSupervisor.FullReason)) ShowToast("Перейти не получилось: остаёмся на этом сервере", key: LineToast);
    }, e => ShowToast("Не удалось перейти: " + e.Message, key: LineToast));

    /// Picture runs only.
    public void PreviewFull(string server, string country) => SetFull(server.Length > 0 ? ("shot", 1, new StoredServer(), FullTextOf(server, country)) : null);
}
