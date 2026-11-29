using System.Text.Json;
namespace Kvn.Services.Updates;

/// What the update check remembers between runs (`<data>\update-state.json`): the newest channel pointer it has accepted (`issued`, so a stale mirror can never roll the check back) and the outcome of the last check for the page.
public sealed record UpdateState(long LastIssued = 0, string LastVersionSeen = "", string LastOutcome = "")
{
    public static UpdateState Load(string path)
    {
        try { using var doc = JsonDocument.Parse(File.ReadAllText(path)); var o = doc.RootElement; string S(string n) => o.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
            return new UpdateState(o.TryGetProperty("last_issued", out var i) && i.ValueKind == JsonValueKind.Number && i.TryGetInt64(out var n) && n > 0 ? n : 0, S("last_version_seen"), S("last_outcome")); }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return new UpdateState(); }
    }

    /// Written whole beside the file and moved over it. A failure to save is not an error of the update: the check simply asks again.
    public void Save(string path)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!); var tmp = path + ".tmp";
            using (var s = File.Create(tmp)) using (var w = new Utf8JsonWriter(s, new JsonWriterOptions { Indented = true })) { w.WriteStartObject(); w.WriteNumber("last_issued", LastIssued); w.WriteString("last_version_seen", LastVersionSeen); w.WriteString("last_outcome", LastOutcome); w.WriteEndObject(); }
            File.Move(tmp, path, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
