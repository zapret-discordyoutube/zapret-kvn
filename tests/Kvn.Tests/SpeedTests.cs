using System.Text.Json.Nodes;
using Kvn.Cores;
using Xunit;
namespace Kvn.Tests;

/// Parity of `SpeedMeter` with the Python `measure_download_bps` on scripted downloads (tools/golden_speed.py): every exit of the function (settled, broken off during the ramp-up, limit, timeout, hang, empty, no window).
public class SpeedMeterTests
{
    static readonly JsonObject Golden = (JsonObject)JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "corpus", "speed.golden.json")))!;

    [Fact]
    public async Task Every_scripted_download_gives_the_same_number_as_the_Python_function()
    {
        var failures = new List<string>(); int count = 0, positives = 0;
        foreach (var rec in ((JsonArray)Golden["records"]!).Cast<JsonObject>())
        {
            var o = (JsonObject)rec["options"]!; double now = 1000.0; var script = new Queue<JsonNode?>(((JsonArray)rec["script"]!).Select(x => x)); int fractions = 0; double? lastFraction = null;
            var options = new SpeedOptions(o["timeout"]!.GetValue<double>(), o["max_bytes"]?.GetValue<long>(), o["partial_on_error"]!.GetValue<bool>(), o["warmup"]!.GetValue<double>(), o["window"]?.GetValue<double>(), o["settle_max"]?.GetValue<double>());
            long length = rec["length"] is { } l ? l.GetValue<long>() : 0;
            Task<SpeedSource> Open(CancellationToken ct) => rec["open_error"]!.GetValue<bool>() ? throw new IOException("scripted open") : Task.FromResult(new SpeedSource(length, _ =>
            {
                if (script.Count == 0) return Task.FromResult(0);
                var step = script.Dequeue(); if (step is JsonValue) throw new TimeoutException("scripted");
                var pair = (JsonArray)step!; now += pair[0]!.GetValue<double>(); return Task.FromResult(Math.Min(pair[1]!.GetValue<int>(), SpeedMeter.Chunk));
            }));
            var got = await SpeedMeter.MeasureAsync(Open, options, () => now, f => { fractions++; lastFraction = f; }); count++;
            var want = rec["result"]?.GetValue<double>(); string name = rec["name"]!.GetValue<string>();
            if (want is null != got is null || (want is { } w && Math.Abs(w - got!.Value) > Math.Max(1e-6, Math.Abs(w) * 1e-12))) failures.Add($"{name}: C# {got} vs Python {want}");
            else if (want is not null) positives++;
            if (fractions != rec["fractions"]!.GetValue<int>()) failures.Add($"{name}: progress callbacks {fractions} vs {rec["fractions"]}");
            else if (rec["last_fraction"] is { } lf && Math.Abs(lf.GetValue<double>() - lastFraction!.Value) > 1e-9) failures.Add($"{name}: last fraction {lastFraction} vs {lf}");
        }
        Assert.True(positives > 10 && count == 19, $"the scripts must exercise the measure ({positives} numbers of {count})");
        Assert.True(failures.Count == 0, string.Join("\n", failures));
    }

    [Fact]
    public void The_interpolation_and_the_span_rate_equal_Python()
    {
        var h = (JsonObject)Golden["helpers"]!; var samples = ((JsonArray)h["samples"]!).Select(s => (((JsonArray)s!)[0]!.GetValue<double>(), ((JsonArray)s!)[1]!.GetValue<long>())).ToList();
        foreach (var w in ((JsonArray)h["bytes_at"]!).Cast<JsonArray>()) Assert.Equal(w[1]!.GetValue<double>(), SpeedMeter.BytesAt(samples, w[0]!.GetValue<double>()), 9);
        foreach (var w in ((JsonArray)h["span_rate"]!).Cast<JsonArray>())
        {
            var got = SpeedMeter.SpanRate(samples, w[0]!.GetValue<double>(), w[1]!.GetValue<double>()); var want = w[2]?.GetValue<double>();
            Assert.True(want is null ? got is null : got is not null && Math.Abs(want.Value - got.Value) < 1e-6, $"span {w[0]}..{w[1]}: {got} vs {want}");
        }
    }
}
