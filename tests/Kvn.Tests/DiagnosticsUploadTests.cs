using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using Kvn.Services.Reports;
using Xunit;
namespace Kvn.Tests;

/// The diagnostics upload (docs/design/diagnostics-upload.md, agreed with the report intake): the short code, the address rules the intake applies to automatic parts (the same strings both
/// sides checked on 2026-12-07), the 4 MB budget that keeps the newest lines, the part as the contract writes it, and the client's own limits. The transport is the real ClientReporter route
/// in the whole-cycle test against the live intake; here the bytes that would be posted are inspected.
public class DiagnosticsUploadTests
{
    [Fact]
    public void The_short_code_is_the_first_twelve_hex_of_the_install_id_in_groups_of_four()
    {
        Assert.Equal("KVN-3F9A-C21B-7E04", DiagnosticsUpload.ShortCode("3f9ac21b7e04d5a6b7c8d9e0f1a2b3c4"));
    }

    [Theory]
    [InlineData("2001:db8::1", true)] [InlineData("fe80::1", true)] [InlineData("2001:db8:0:0:0:0:0:1", true)] [InlineData("2001:0:0:0:0:0:0:1", true)] [InlineData("::1", true)]
    [InlineData("fe80::1%12", true)] [InlineData("[2a00:1450:4010:c05::64]:443", true)] [InlineData("10.20.30.40", true)] [InlineData("https://example.com/x", true)]
    [InlineData("nl-147-45-50-181", true)] [InlineData("mtg_5_178_109_10", true)] [InlineData("0.9.30.0", true)]
    [InlineData("14:13:09", false)] [InlineData("2026-12-07T14:13:09Z", false)] [InlineData("17:38:52.514", false)] [InlineData("10:52", false)] [InlineData("12:34:56 cafe", false)]
    [InlineData("abc:def", false)] [InlineData("KVN-3F9A-C21B-7E04", false)] [InlineData("Kvn.Services.X.Method", false)] [InlineData("ntdll+0x2b8a4 ← DWrite", false)] [InlineData("win32u ← USER32 ← Microsoft.UI.Windowing.Core", false)]
    public void Automatic_parts_never_carry_an_address_and_clock_times_are_not_addresses(string text, bool address)
    {
        Assert.Equal(address, DiagnosticsUpload.CarriesRaw(text));
        Assert.False(DiagnosticsUpload.CarriesRaw(DiagnosticsUpload.Clean(text)), $"cleaned text still carries an address: {DiagnosticsUpload.Clean(text)}");
        if (!address) Assert.Equal(text, DiagnosticsUpload.Clean(text));   // what is not an address is left as it is
    }

    [Fact]
    public void A_summary_is_cleaned_in_every_string_and_numbers_stay()
    {
        var summary = new JsonObject { ["stalls"] = new JsonArray(new JsonObject { ["t"] = "2026-12-07T14:13:09Z", ["ms"] = 674, ["where"] = "d3d11 ← dcomp" }), ["failures"] = new JsonArray(new JsonObject { ["code"] = "dial 147.45.50.181:443 refused" }) };
        var node = DiagnosticsUpload.CleanNode(summary)!; var cleaned = node.ToJsonString();
        Assert.False(DiagnosticsUpload.CarriesRaw(cleaned)); Assert.Contains("2026-12-07T14:13:09Z", cleaned); Assert.Equal(674, (int)node["stalls"]![0]!["ms"]!);
        Assert.Equal("dial <ip>:443 refused", (string)node["failures"]![0]!["code"]!);   // the value, not the JSON text (which writes «<» as \u003C)
    }

    [Fact]
    public void The_budget_keeps_the_newest_lines_and_every_part_stays_under_256_KB_gzip()
    {
        // a real core log of a test run (corpus), repeated until it is longer than the 4 MB budget, with a numbered last line to see which end was kept
        var real = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "corpus", "xray-socks-inbound-wrong-password.log")).Where(l => l.Length > 0).ToList(); Assert.NotEmpty(real);
        var lines = new List<string>(); long bytes = 0; int n = 0; while (bytes < 5L * 1024 * 1024) { var l = $"{real[n % real.Count]} #{n++}"; lines.Add(l); bytes += Encoding.UTF8.GetByteCount(l) + 1; }
        Assert.True(bytes > DiagnosticsUpload.MaxUploadBytes);
        var chunks = DiagnosticsUpload.Chunks(lines);
        long kept = chunks.Sum(c => (long)Encoding.UTF8.GetByteCount(c));
        Assert.True(kept <= DiagnosticsUpload.MaxUploadBytes, $"{kept} bytes kept");
        if (bytes > DiagnosticsUpload.MaxUploadBytes) Assert.EndsWith(lines[^1] + "\n", chunks[^1]);   // the end of the journal (the moment of the problem) is always in
        var upload = new DiagnosticsUpload((_, _) => Task.FromResult<(int?, string, int?)>((202, "{}", null)), () => "3f9ac21b7e04d5a6b7c8d9e0f1a2b3c4", "windows", "0.9.30", "stable", Path.GetTempFileName(), _ => { });
        foreach (var c in chunks) Assert.True(DiagnosticsUpload.Gzip(upload.Part("9b1e0c6f2a7d48e3b5c4d1f0e9a8b7c6", 1, chunks.Count, false, "button", null, c)).Length <= DiagnosticsUpload.MaxPartGzipBytes);
    }

    [Fact]
    public async Task A_button_upload_sends_the_parts_in_order_as_the_contract_writes_them_and_reads_the_code()
    {
        var sent = new List<JsonObject>(); var old = DiagnosticsUpload.Enabled; DiagnosticsUpload.Enabled = true;
        try
        {
            var upload = new DiagnosticsUpload((body, _) => { using var gz = new GZipStream(new MemoryStream(body), CompressionMode.Decompress); using var r = new StreamReader(gz); sent.Add((JsonObject)JsonNode.Parse(r.ReadToEnd())!); return Task.FromResult<(int?, string, int?)>((202, "{\"code\":\"KVN-3F9A-C21B-7E04\"}", null)); },
                () => "3f9ac21b7e04d5a6b7c8d9e0f1a2b3c4", "windows", "0.9.30", "stable", Path.Combine(Path.GetTempPath(), "kvn-diag-" + Guid.NewGuid().ToString("N")[..8] + ".json"), _ => { });
            var result = await upload.SendButtonAsync(new JsonObject { ["state"] = new JsonObject { ["connection"] = "on" } }, new[] { "2026-12-07 17:38:52.514 INFO  perf     работа" });
            Assert.True(result.Sent); Assert.Equal("KVN-3F9A-C21B-7E04", result.Code); Assert.Single(sent);
            var p = sent[0];
            Assert.Equal(1, (int)p["schema"]!); Assert.Equal("3f9ac21b7e04d5a6b7c8d9e0f1a2b3c4", (string)p["install_id"]!); Assert.Matches("^[0-9a-f]{32}$", (string)p["upload_id"]!);
            Assert.Equal(1, (int)p["part"]!); Assert.Equal(1, (int)p["parts"]!); Assert.True((bool)p["final"]!); Assert.Equal("button", (string)p["trigger"]!);
            Assert.Equal("windows", (string)p["app"]!["platform"]!); Assert.NotNull(p["summary"]); Assert.Contains("perf", (string)p["log"]!);
        }
        finally { DiagnosticsUpload.Enabled = old; }
    }

    [Theory]
    [InlineData("th-TH")] [InlineData("fa-IR")] [InlineData("ar-SA")] [InlineData("ru-RU")]
    public void The_created_time_is_rfc3339_in_the_gregorian_calendar_whatever_the_culture_of_the_person(string culture)
    {   /* the Go intake (2026-12-08) refuses a `created` that is not RFC 3339; a culture with its own calendar would otherwise write the Buddhist or Persian year */
        var before = System.Globalization.CultureInfo.CurrentCulture; var at = new DateTimeOffset(2026, 12, 8, 10, 15, 4, TimeSpan.Zero);
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo(culture);
            var upload = new DiagnosticsUpload((_, _) => Task.FromResult<(int?, string, int?)>((202, "{}", null)), () => "3f9ac21b7e04d5a6b7c8d9e0f1a2b3c4", "windows", "0.9.33", "stable", Path.GetTempFileName(), _ => { }, () => at);
            Assert.Equal("2026-12-08T10:15:04Z", (string)upload.Part("9b1e0c6f2a7d48e3b5c4d1f0e9a8b7c6", 1, 1, true, "button", null, "")["created"]!);
        }
        finally { System.Globalization.CultureInfo.CurrentCulture = before; }
    }

    [Fact]
    public async Task An_automatic_trigger_sends_no_log_and_only_once_a_day()
    {
        var sent = new List<JsonObject>(); var old = DiagnosticsUpload.Enabled; DiagnosticsUpload.Enabled = true; var now = DateTimeOffset.UtcNow; var state = Path.Combine(Path.GetTempPath(), "kvn-diag-" + Guid.NewGuid().ToString("N")[..8] + ".json");
        try
        {
            var upload = new DiagnosticsUpload((body, _) => { using var gz = new GZipStream(new MemoryStream(body), CompressionMode.Decompress); using var r = new StreamReader(gz); sent.Add((JsonObject)JsonNode.Parse(r.ReadToEnd())!); return Task.FromResult<(int?, string, int?)>((202, "{}", null)); },
                () => "3f9ac21b7e04d5a6b7c8d9e0f1a2b3c4", "windows", "0.9.30", "stable", state, _ => { }, () => now);
            var summary = new JsonObject { ["failures"] = new JsonArray(new JsonObject { ["code"] = "dial 147.45.50.181:443" }) };
            Assert.True((await upload.SendAutomaticAsync("memory", summary)).Sent);
            Assert.Equal("", (string)sent[0]["log"]!); Assert.False(DiagnosticsUpload.CarriesRaw(sent[0]["summary"]!.ToJsonString()));
            Assert.False((await upload.SendAutomaticAsync("memory", summary)).Sent);   // the same trigger within 24 h
            Assert.True((await upload.SendAutomaticAsync("frozen", summary)).Sent);    // another trigger is its own
            now += TimeSpan.FromHours(25); Assert.True((await upload.SendAutomaticAsync("memory", summary)).Sent);
        }
        finally { DiagnosticsUpload.Enabled = old; }
    }

    [Fact]
    public async Task While_the_switch_is_off_nothing_is_sent()
    {
        var old = DiagnosticsUpload.Enabled; DiagnosticsUpload.Enabled = false; int calls = 0;
        try
        {
            var upload = new DiagnosticsUpload((_, _) => { calls++; return Task.FromResult<(int?, string, int?)>((202, "{}", null)); }, () => "3f9ac21b7e04d5a6b7c8d9e0f1a2b3c4", "windows", "0.9.30", "stable", Path.GetTempFileName(), _ => { });
            Assert.False((await upload.SendButtonAsync(new JsonObject(), new[] { "x" })).Sent); Assert.False((await upload.SendAutomaticAsync("memory", new JsonObject())).Sent); Assert.Equal(0, calls);
        }
        finally { DiagnosticsUpload.Enabled = old; }
    }
}
