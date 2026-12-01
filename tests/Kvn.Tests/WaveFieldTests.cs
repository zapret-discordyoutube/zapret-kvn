using System.Text.Json;
using System.Text.Json.Nodes;
using Kvn.Core;
using Kvn.Services;
using Xunit;
namespace Kvn.Tests;

/// The dashboard wave. The speeds that drive it are the REAL ones of the recorded clash answers (through the real tracker); the shape rules are checked on a sampled line the way the control draws it.
public class WaveFieldTests
{
    const double X0 = 135, X1 = 965, BX = 550;
    static readonly WaveField.Ripple[] None = Array.Empty<WaveField.Ripple>();
    static double[] Sample(double level, double phase, double now, IReadOnlyList<WaveField.Ripple>? ripples = null) => Enumerable.Range(0, 400).Select(i => WaveField.Y(X0 + (X1 - X0) * i / 399, X0, X1, BX, level, phase, now, ripples ?? None)).ToArray();
    static double Rough(double[] y, int from, int to) { double s = 0; for (int i = from + 1; i < to - 1; i++) s += Math.Abs(y[i + 1] - 2 * y[i] + y[i - 1]); return s / (to - from - 2); }

    [Fact]
    public void The_line_is_still_at_both_nodes_and_never_taller_than_the_speed_allows()
    {
        foreach (double level in new[] { 0, 0.3, 1 })
            foreach (double phase in new[] { 0, 1.7, 40.3 })
            {
                var y = Sample(level, phase, 0); Assert.Equal(0, y[0], 6); Assert.Equal(0, y[^1], 6);
                double cap = (2.5 + 28 * level) * (1.35 + 0.8 + 0.3) + 1e-6; Assert.True(y.Max(Math.Abs) <= cap, $"level {level}: {y.Max(Math.Abs)} above {cap}");
            }
    }

    [Fact]
    public void Before_the_button_the_wave_is_ragged_and_after_it_clean_and_a_faster_flow_is_taller()
    {
        var y = Sample(0.7, 3.3, 0); int mid = 200;   // the button is at about the middle of the samples
        Assert.True(Rough(y, 10, 150) > 1.8 * Rough(y, 260, 390), "the raw side must be rougher than the locked side");
        Assert.True(Sample(0.9, 3.3, 0).Max(Math.Abs) > 1.5 * Sample(0.05, 3.3, 0).Max(Math.Abs));
        Assert.True(mid > 0);
    }

    [Fact]
    public void A_ripple_spreads_outward_fades_and_is_gone_after_its_life()
    {
        var r = new[] { new WaveField.Ripple(300, 10, 20) }; int Peak(double now) { var y = Sample(0, 0, now, r); var calm = Sample(0, 0, now, None); int best = 0; double bv = 0; for (int i = 0; i < y.Length; i++) { double d = Math.Abs(y[i] - calm[i]); if (d > bv) { bv = d; best = i; } } return best; }
        double At(int i) => X0 + (X1 - X0) * i / 399; double d1 = Math.Abs(At(Peak(10.3)) - 300), d2 = Math.Abs(At(Peak(10.9)) - 300);
        Assert.True(d2 > d1 + 60, $"the front moves out: {d1} then {d2}");
        double Size(double now) { var y = Sample(0, 0, now, r); var calm = Sample(0, 0, now, None); return y.Zip(calm, (a, b) => Math.Abs(a - b)).Max(); }
        Assert.True(Size(10.4) > Size(11.6)); Assert.Equal(0, Size(10 + WaveField.RippleLife + 0.01), 9);
    }

    [Fact]
    public void The_hover_bump_lives_near_the_pointer_only()
    {
        double Bump(double x) => WaveField.Y(x, X0, X1, BX, 0, 0, 0, None, hoverX: 400, hoverAmp: 12) - WaveField.Y(x, X0, X1, BX, 0, 0, 0, None);   // what the hover adds to the line
        double near = Enumerable.Range(0, 80).Select(i => Math.Abs(Bump(360 + i))).Max(), far = Enumerable.Range(0, 80).Select(i => Math.Abs(Bump(780 + i))).Max();
        Assert.True(near > 6 && far < 0.5, $"near {near}, far {far}");
    }

    [Fact]
    public void Bead_speed_and_size_follow_the_real_speeds_of_the_recorded_flows_and_only_rise_with_them()
    {
        var rec = (JsonArray)JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "corpus", "clash.recorded.json")))!; var t = new LiveFlowTracker(); var speeds = new List<double>();
        for (int i = 0; i < rec.Count; i++) { using var doc = JsonDocument.Parse(rec[i]!["payload"]!.ToJsonString()); speeds.AddRange(t.Observe(doc.RootElement, rec[i]!["at"]!.GetValue<double>(), 100).Select(f => f.BytesPerSecond)); }
        Assert.Contains(speeds, s => s > 0); var sorted = speeds.OrderBy(x => x).ToList();
        for (int i = 1; i < sorted.Count; i++) { Assert.True(WaveField.BeadSpeed(sorted[i]) >= WaveField.BeadSpeed(sorted[i - 1])); Assert.True(WaveField.BeadRadius(sorted[i]) >= WaveField.BeadRadius(sorted[i - 1])); }
        Assert.InRange(WaveField.BeadSpeed(0), 0.04, 0.04001); Assert.InRange(WaveField.BeadSpeed(1e9), 0.259, 0.2601); Assert.InRange(WaveField.BeadRadius(0), 4.5, 4.5001); Assert.InRange(WaveField.BeadRadius(1e12), 7.99, 8.0001);
        // new connections of one page do not pile up at the PC: the real flow ids of the recording start at spread, stable positions
        var starts = rec.SelectMany(r => { using var d = JsonDocument.Parse(r!["payload"]!.ToJsonString()); return t.Observe(d.RootElement, r["at"]!.GetValue<double>(), 100).Select(f => f.Id).ToList(); }).Distinct().Select(WaveField.BeadStart).ToList();
        Assert.All(starts, v => Assert.InRange(v, 0, 0.8)); Assert.True(starts.Count > 3 && starts.Max() - starts.Min() > 0.3, "the beads of the recorded connections must not start on one spot"); Assert.Equal(WaveField.BeadStart("a1"), WaveField.BeadStart("a1"));
    }

    [Fact]
    public void The_pointer_finds_the_nearest_bead_within_reach_and_the_tooltip_names_it()
    {
        var beads = new[] { (200.0, 100.0), (210.0, 104.0), (600.0, 100.0) };
        Assert.Equal(1, WaveField.Nearest(beads, 211, 105, 10)); Assert.Equal(-1, WaveField.Nearest(beads, 400, 100, 10)); Assert.Equal(2, WaveField.Nearest(beads, 595, 98, 10));
        Assert.Equal("chrome.exe → example.org\n1.5 МБ/с · через туннель", WaveField.Describe("chrome.exe", "example.org", 1_500_000, true));
        Assert.Equal("curl.exe\nтихо · мимо туннеля", WaveField.Describe("curl.exe", "", 0, false));
    }
}
