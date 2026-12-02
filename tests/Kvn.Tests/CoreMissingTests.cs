using Kvn.Cores;
using Xunit;

namespace Kvn.Tests;

public class CoreMissingTests
{
    [Fact]
    public void A_missing_core_file_is_named_with_the_antivirus_hint_and_the_way_back()
    {   // the real situation of the tester's PC: the package folder is there, naive.exe is not
        var dir = Path.Combine(Path.GetTempPath(), "kvn-core-missing-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "sing-box.exe"), "x");
            var bundle = new CoreBundle(dir); Assert.Equal(Path.Combine(dir, "sing-box.exe"), bundle.SingBox);
            var e = Assert.Throws<CoreMissingException>(() => bundle.Naive);
            Assert.Equal("naive.exe", e.File); Assert.Contains("naive.exe", e.Message); Assert.Contains("антивирус", e.Message); Assert.Contains("переустановите", e.Message);
        }
        finally { Directory.Delete(dir, true); }
    }
}
