using System.Text.Json.Nodes;
using Kvn.Domain;
using Kvn.Routing;
using Kvn.Services.Editor;
using Xunit;
namespace Kvn.Tests;

/// The shipped sing-box is built without the modules the app never uses (1.0.5, docs/design/package-size.md). A person who wrote one of them into the config by hand must read what is wrong, and the editor must not offer them.
public class MissingCoreModuleTests
{
    /// The lines are what the core built this way really printed (sing-box check, 2026-12-22).
    [Theory]
    [InlineData("FATAL[0000] initialize endpoint[0]: Tailscale is not included in this build, rebuild with -tags with_tailscale", "нет модуля Tailscale (endpoint[0])")]
    [InlineData("FATAL[0000] initialize DNS server[0]: Tailscale is not included in this build, rebuild with -tags with_tailscale", "нет модуля Tailscale (DNS server[0])")]
    [InlineData("FATAL[0000] initialize inbound[0]: Cloudflared is not included in this build, rebuild with -tags with_cloudflared", "нет модуля Cloudflared (inbound[0])")]
    [InlineData("FATAL[0000] initialize service[0]: USB/IP is not included in this build, rebuild with -tags with_usbip (supported on Linux, Windows, and macOS with CGO)", "нет модуля USB/IP (service[0])")]
    [InlineData("FATAL[0000] initialize certificate provider[0]: ACME is not included in this build, rebuild with -tags with_acme", "нет модуля ACME (certificate provider[0])")]
    [InlineData("FATAL[0000] initialize outbound[0]: naive outbound is not included in this build, rebuild with -tags with_naive_outbound", "нет встроенного Naive (outbound[0])")]
    public void The_core_s_own_line_is_said_in_words(string line, string expected) { Assert.Contains(expected, MissingCoreModule.Detect(new[] { "[sing-box] " + line })); Assert.Contains(expected, ConfigCheck.Describe(line)); }

    [Fact]
    public void Any_other_line_is_left_alone() => Assert.Null(MissingCoreModule.Detect(new[] { "", "FATAL[0000] decode config at x.json: outbounds[0].tagg: json: unknown field \"tagg\"", "INFO[0000] sing-box started (0.01s)" }));

    /// The real core of the package with the shipped template plus one hand-written part: also the proof that the package carries the small core.
    [RealCoreFact]
    public async Task The_shipped_core_refuses_a_tailscale_endpoint_and_its_own_naive_with_the_explanation()
    {
        var exe = Path.Combine(RealCoreFactAttribute.CoreDir, "sing-box.exe"); var work = Path.Combine(Path.GetTempPath(), "kvn-module-check-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var config = (JsonObject)JsonNode.Parse(RealData.Text("template.json"))!; var endpoints = config["endpoints"] as JsonArray; if (endpoints is null) config["endpoints"] = endpoints = new JsonArray();
            endpoints.Add(new JsonObject { ["type"] = "tailscale", ["tag"] = "ts" });
            var (level, message) = await ConfigCheck.CheckTextAsync(exe, config.ToJsonString(), work); Assert.Equal("error", level); Assert.Contains("нет модуля Tailscale", message);
            config = (JsonObject)JsonNode.Parse(RealData.Text("template.json"))!;
            ((JsonArray)config["outbounds"]!).Add(new JsonObject { ["type"] = "naive", ["tag"] = "own-naive", ["server"] = "example.com", ["server_port"] = 443, ["username"] = "u", ["password"] = "p", ["tls"] = new JsonObject { ["enabled"] = true, ["server_name"] = "example.com" } });
            (level, message) = await ConfigCheck.CheckTextAsync(exe, config.ToJsonString(), work); Assert.Equal("error", level); Assert.Contains("нет встроенного Naive", message);
        }
        finally { try { Directory.Delete(work, true); } catch (IOException) { } }
    }

    [Fact]
    public void The_editor_does_not_offer_what_the_core_does_not_have()
    {
        List<string> Types(string section) { var text = "{\"" + section + "\":[{\"type\":\"\"}]}"; return JsonSchemaLanguage.SingBox.Complete(TextBuffer.From(text), new TextPos(0, text.IndexOf("\"\"") + 1), true)!.Items.Select(i => i.Label).ToList(); }
        var endpoints = Types("endpoints"); Assert.Contains("wireguard", endpoints); Assert.DoesNotContain("tailscale", endpoints);
        var outbounds = Types("outbounds"); Assert.Contains("vless", outbounds); Assert.DoesNotContain("naive", outbounds);
        var services = Types("services"); Assert.NotEmpty(services); Assert.DoesNotContain("ccm", services); Assert.DoesNotContain("usbip-client", services); Assert.DoesNotContain("cloudflared", Types("inbounds"));
    }
}
