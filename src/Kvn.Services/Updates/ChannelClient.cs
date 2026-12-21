using System.Security.Cryptography;
using System.Text.Json.Nodes;
namespace Kvn.Services.Updates;

/// The result of one look at a channel: what the newest signed pointer says about this install and, when there is something to install, the verified signed list.
public sealed record ChannelCheck(PointerVerdict Verdict, ChannelPointer? Pointer, SignedRelease? Signed, string Notes, IReadOnlyList<string> Problems)
{
    public bool HasUpdate => Verdict is PointerVerdict.Offer or PointerVerdict.MoveOffWithdrawn && Signed is not null;
}

/// Finding the newest release of a channel by its POINTER (docs/design/update-system-v2.md): the pointer files are asked from every source at once, the newest valid one by `issued` wins (a stale mirror cannot win), and only then the signed list is
/// fetched from the hosts the pointer names. Nothing here lists releases, so there is no 60-requests-an-hour limit and no ordering by commit date. The signature over the bytes decides trust, never the address that served them.
public sealed class ChannelClient(HttpClient http, string product, string channel, IReadOnlyDictionary<string, byte[]> trustedKeys, Func<string, bool>? isTrustedUrl = null)
{
    public const int MaxNotesBytes = 64 * 1024;
    readonly Func<string, bool> _trusted = isTrustedUrl ?? (_ => true);

    async Task<byte[]> GetAsync(string url, int limit, CancellationToken ct)
    {
        if (!_trusted(url)) throw new UpdateException("адрес файла выпуска не из списка доверенных", "url");
        using var reply = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct); reply.EnsureSuccessStatusCode();
        if (reply.Content.Headers.ContentLength is { } n && n > limit) throw new UpdateException("файл больше допустимого", "size");
        await using var stream = await StallGuard.BodyAsync(reply, StallGuard.Limit, ct); using var buffer = new MemoryStream(); var chunk = new byte[16 * 1024]; int read;
        while ((read = await stream.ReadAsync(chunk, ct)) > 0) { buffer.Write(chunk, 0, read); if (buffer.Length > limit) throw new UpdateException("файл больше допустимого", "size"); }
        return buffer.ToArray();
    }

    /// `sourceBases` end with `/` and hold `<channel>.json` and `<channel>.json.sig`. A transport failure of EVERY source is rethrown as `HttpRequestException` so that the caller's route ladder tries the next route (VPN, bypass of a block).
    public async Task<ChannelCheck> CheckAsync(IReadOnlyList<string> sourceBases, string installed, long lastSeenIssued, string installId, CancellationToken ct = default)
    {
        var problems = new List<string>(); int missing = 0;
        async Task<ChannelPointer?> One(string baseUrl)
        {
            try
            {
                var raw = await GetAsync(baseUrl + channel + ".json", ChannelPointer.MaxBytes, ct); var sig = System.Text.Encoding.ASCII.GetString(await GetAsync(baseUrl + channel + ".json.sig", UpdateClient.MaxSignatureBytes, ct));
                return ChannelPointer.LoadSigned(raw, sig, trustedKeys, product, channel);
            }
            catch (Exception e) when (e is HttpRequestException or UpdateException or ManifestException or TaskCanceledException && !ct.IsCancellationRequested) { lock (problems) { problems.Add($"{new Uri(baseUrl).Host}: {e.Message}"); if (e is HttpRequestException { StatusCode: System.Net.HttpStatusCode.NotFound }) missing++; } return null; }
        }
        var answers = await Task.WhenAll(sourceBases.Select(One));
        var pointer = answers.Where(p => p is not null).OrderByDescending(p => p!.Issued).FirstOrDefault();
        if (pointer is null && missing == sourceBases.Count) throw new UpdateException("указатель канала ещё не опубликован ни в одном источнике", "nopointer");   // every source answered «not found»: not a network failure, the other routes would say the same
        if (pointer is null) throw new HttpRequestException("ни один источник указателя канала не ответил: " + string.Join("; ", problems));
        var verdict = pointer.Decide(installed, lastSeenIssued, installId);
        if (verdict is not (PointerVerdict.Offer or PointerVerdict.MoveOffWithdrawn)) return new ChannelCheck(verdict, pointer, null, "", problems);

        // The signed list and its signature come from the first mirror of the pointer that answers; the list's own version must be the pointer's (a pointer cannot hand out another release's list).
        SignedRelease? signed = null;
        foreach (var mirror in pointer.Mirrors.Where(_trusted))
        {
            try
            {
                var raw = await GetAsync(mirror + Uri.EscapeDataString(pointer.ManifestName), ReleaseManifest.MaxManifestBytes, ct); var sig = System.Text.Encoding.ASCII.GetString(await GetAsync(mirror + Uri.EscapeDataString(ReleaseManifest.SignatureName), UpdateClient.MaxSignatureBytes, ct));
                var manifest = ReleaseManifest.LoadSigned(raw, sig, trustedKeys, product, channel);
                if (manifest.Version != pointer.Version) throw new UpdateException($"указатель называет версию {pointer.Version}, а в списке выпуска {manifest.Version}", "mismatch");
                string UrlOf(string name) => mirror + Uri.EscapeDataString(name);
                var release = new JsonObject { ["tag_name"] = "v" + pointer.Version, ["draft"] = false, ["body"] = "" };
                signed = new SignedRelease(release, new JsonArray(), raw, sig, manifest, UrlOf);
                break;
            }
            catch (Exception e) when (e is HttpRequestException or UpdateException or ManifestException or TaskCanceledException && !ct.IsCancellationRequested) { problems.Add($"{new Uri(mirror).Host}: {e.Message}"); }
        }
        if (signed is null) throw new HttpRequestException("ни одно хранилище указателя не отдало подписанный список выпуска: " + string.Join("; ", problems));

        var notes = "";
        if (pointer.NotesName.Length > 0)
        {
            try
            {
                var bytes = await GetAsync(signed.UrlOf(pointer.NotesName), MaxNotesBytes, ct);
                if (Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant() == pointer.NotesSha256) notes = new System.Text.UTF8Encoding(false, false).GetString(bytes); else problems.Add("заметки о выпуске не сошлись с контрольной суммой указателя и не показаны");
            }
            catch (Exception e) when (e is HttpRequestException or UpdateException or TaskCanceledException && !ct.IsCancellationRequested) { problems.Add("заметки о выпуске не получены: " + e.Message); }
        }
        signed.Release["body"] = notes;
        return new ChannelCheck(verdict, pointer, signed, notes, problems);
    }

    /// The offer the Updates page shows for a check that found something: the installer's address comes from the signed list through the mirror the list came from.
    public static UpdateOffer? OfferOf(ChannelCheck check, Func<string, bool> isTrustedUrl)
    {
        if (!check.HasUpdate) return null; var signed = check.Signed!; var manifest = signed.Manifest;
        // A LIGHT release (the file pack and the signed list, no installer: a Dev build that only updates what is installed) has no installer address: the update goes by files, and the installer fallback is simply never chosen
        // (`UpdatePlan.Make` takes it only when the list has one). A list with neither a pack nor an installer holds nothing to install.
        if (manifest.Installer is null && manifest.Pack is null) throw new ManifestException("в подписанном списке выпуска нет ни архива файлов, ни установщика", "format");
        var url = ""; if (manifest.Installer is { } installer) { url = signed.UrlOf(installer.Name); if (!isTrustedUrl(url)) throw new UpdateException("адрес установщика не из списка доверенных", "url"); }
        return new UpdateOffer(manifest.Version, check.Notes, manifest, url, signed);
    }
}
