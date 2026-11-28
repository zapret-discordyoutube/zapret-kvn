using System.Text.Json.Nodes;
namespace Kvn.Masking;

/// The packet-trick plan carried on a masked Xray outbound under `Kvn.Runtime.Desync.CarryKey` (port of the plan half of `masking/desync.py`; the route rules are in `Kvn.Runtime.Desync`).
public static class DesyncPlan
{
    public static readonly string[] WindowsMethods = { "fake", "disorder", "split" };
    public static JsonObject PlanJson(DesyncSection d)
    {
        var plan = new JsonObject { ["method"] = d.Method, ["split_at"] = d.SplitAt.Trim().ToLowerInvariant() };
        if (d.Method == "fake") plan["fake_sni"] = d.FakeSni.Trim().ToLowerInvariant();
        return plan;
    }
}
