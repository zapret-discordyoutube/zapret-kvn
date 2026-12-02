using System.Text.Json;
using Kvn.Services;
using Xunit;
namespace Kvn.Tests;

/// The C# reading of a server's name equals the Python `parse_server_name` on the REAL names of the owner's state (1964 nodes) and on the odd shapes its docstring lists (golden from tools/golden_server_naming.py).
public class ServerNamingTests
{
    [Fact]
    public void Every_real_server_name_is_read_exactly_like_the_Python_module()
    {
        var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "corpus", "server-naming.golden.json")));
        var cases = doc.RootElement.GetProperty("cases").EnumerateArray().ToList(); Assert.True(cases.Count > 1500);
        var wrong = new List<string>();
        foreach (var c in cases)
        {
            var name = c.GetProperty("name").GetString()!; var r = ServerNaming.Parse(name);
            var want = (c.GetProperty("flag").GetString(), c.GetProperty("server").GetString(), c.GetProperty("variant").GetString(), c.GetProperty("via").GetString(), c.GetProperty("key").GetString());
            if ((r.Flag, r.Server, r.Variant, r.Via, r.Key) != want) wrong.Add($"{name} -> {r} (python {want})");
        }
        Assert.True(wrong.Count == 0, $"{wrong.Count} differ, first: {string.Join(" | ", wrong.Take(5))}");
    }
}
