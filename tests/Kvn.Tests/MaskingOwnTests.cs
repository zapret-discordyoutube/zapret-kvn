using System.Text.Json.Nodes;
using Kvn.Masking;
using Xunit;
namespace Kvn.Tests;

/// The real AmneziaWG config of the test person carries junk packets and signatures of its own: the common set leaves them alone, a set chosen for this server wins. The same rule as Android.
public class MaskingOwnTests
{
    [RealDataFact]
    public void A_config_with_its_own_junk_keeps_it_under_the_common_set_and_takes_a_set_chosen_for_it()
    {
        var real = Kvn.Import.LinkParser.ParseSingle(RealData.Text("awg.conf")).Outbound; var set = Presets.WireGuardDns().Masking; static string Jc(JsonObject o) => o["amnezia"]!["jc"]!.ToString();
        var (common, notes) = Apply.ApplyServer(real, new MaskingSettings(true, set, new Dictionary<string, MaskingOverride>()), "awg"); Assert.Equal(Jc(real), Jc(common)); Assert.Contains(Apply.OwnMasking, notes);
        var (chosen, _) = Apply.ApplyServer(real, new MaskingSettings(true, new MaskSet(), new Dictionary<string, MaskingOverride> { ["awg"] = new(OverrideKind.Custom, set) }), "awg"); Assert.Equal(set.WireGuard!.Jc.ToString(), Jc(chosen));
    }
}
