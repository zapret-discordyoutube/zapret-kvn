using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Xunit;

namespace Kvn.Tests;

public class ShippedTemplateDirectRulesTests
{
    static JsonObject Template() => JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "shipped", "default.json")))!.AsObject();

    static IEnumerable<Regex> DirectPathRules() =>
        Template()["route"]!["rules"]!.AsArray().OfType<JsonObject>().Where(r => r["outbound"]?.ToString() == "direct" && r["process_path_regex"] is JsonArray)
            .SelectMany(r => r["process_path_regex"]!.AsArray().Select(x => new Regex(x!.ToString(), RegexOptions.CultureInvariant)));

    // The paths below are the REAL files of Yandex Browser 26.11.2.1267 and Max, read on win10 after a real install on 2026-12-02 (memory note yandex-max-real-exe-names-2026-12-02).
    [Theory]
    [InlineData(@"C:\Program Files\Yandex\YandexBrowser\Application\browser.exe")]
    [InlineData(@"C:\Program Files\Yandex\YandexBrowser\Application\browser_proxy.exe")]
    [InlineData(@"C:\Program Files\Yandex\YandexBrowser\Application\26.11.2.1267\service_update.exe")]
    [InlineData(@"C:\Program Files (x86)\Yandex\YandexBrowser\26.11.2.1267\service_update.exe")]
    [InlineData(@"C:\Users\privacy\AppData\Local\Yandex\YaPin\Yandex.exe")]
    [InlineData(@"C:\Users\privacy\AppData\Roaming\MAX\max.exe")]
    [InlineData(@"C:\Users\privacy\AppData\Roaming\MAX\max-service\max-service.exe")]
    public void The_real_files_of_Yandex_Browser_and_Max_go_direct(string path) => Assert.Contains(DirectPathRules(), r => r.IsMatch(path));

    // Generic names of other products must NOT be caught: a name-only rule on browser.exe or setup.exe would have taken them.
    [Theory]
    [InlineData(@"C:\Program Files\Mozilla Firefox\firefox.exe")]
    [InlineData(@"C:\Tools\browser.exe")]
    [InlineData(@"C:\Users\privacy\AppData\Roaming\MAX\max-service\crashpad_handler.exe")]
    [InlineData(@"C:\Users\privacy\Downloads\setup.exe")]
    public void Other_programs_with_generic_names_stay_on_the_normal_route(string path) => Assert.DoesNotContain(DirectPathRules(), r => r.IsMatch(path));
}
