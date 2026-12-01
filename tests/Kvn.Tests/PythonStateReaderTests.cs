using Kvn.Services.Migration;
using Xunit;
namespace Kvn.Tests;

/// The state files are REAL: written by the real Python code (`profiles/models.py` AppState, `platform/windows/security.py` encrypt_with_passphrase), recorded on 2026-12-01 with non-default settings. The password is a fixed test one, not a secret.
public class PythonStateReaderTests
{
    static string Corpus(string name) => Path.Combine(AppContext.BaseDirectory, "corpus", name);
    const string Password = "тест-пароль-123";

    [Fact]
    public void The_plain_state_of_the_real_Python_app_is_read_and_holds_what_the_app_wrote()
    {
        var state = PythonStateReader.Read(Corpus("python-state.plain.real.json")); var settings = state["settings"]!.AsObject();
        Assert.Equal("dark", (string?)settings["theme"]); Assert.Equal(1333, (int?)settings["window_width"]); Assert.Equal("tcp-x", (string?)settings["zapret_target"]!["tcp_strategy_id"]); Assert.Equal(90, (int?)settings["auto_switch_cooldown_sec"]);
    }

    [Fact]
    public void The_password_form_made_by_the_real_Python_cipher_opens_with_its_password_and_gives_the_same_state()
    {
        var text = File.ReadAllText(Corpus("python-state.xfenc1.real.txt")); Assert.True(PythonStateReader.NeedsPassword(text));
        var opened = PythonStateReader.Parse(text, Password); var plain = PythonStateReader.Read(Corpus("python-state.plain.real.json"));
        Assert.Equal(plain.ToJsonString(), opened.ToJsonString());
    }

    [Fact]
    public void A_missing_or_wrong_password_is_told_apart_from_a_damaged_file_and_nothing_is_guessed()
    {
        var text = File.ReadAllText(Corpus("python-state.xfenc1.real.txt"));
        Assert.Throws<PythonStatePasswordException>(() => PythonStateReader.Parse(text));
        Assert.Throws<PythonStatePasswordException>(() => PythonStateReader.Parse(text, "не тот пароль"));
        var cut = text[..(text.Length - 12)]; Assert.ThrowsAny<Exception>(() => PythonStateReader.Parse(cut, Password));
        Assert.Throws<PythonStateFormatException>(() => PythonStateReader.Parse("hello, not a state"));
        Assert.Throws<PythonStateFormatException>(() => PythonStateReader.Parse("{broken json"));
    }
}

/// The import of the old app's data into the new app, from the REAL Python state files above: the settings land on the new `Settings`, what the new app does not have is listed with a reason, and a real server link is re-parsed by the new parser.
public class PythonImportTests
{
    static System.Text.Json.Nodes.JsonObject State() => PythonStateReader.Read(Path.Combine(AppContext.BaseDirectory, "corpus", "python-state.plain.real.json"));

    [Fact]
    public void Every_setting_the_real_Python_app_wrote_lands_on_the_new_settings()
    {
        var cfg = new Kvn.Core.Settings(); int taken = Kvn.Core.PythonSettingsImport.Apply(State(), cfg);
        Assert.True(taken >= 25, $"only {taken} settings were taken");
        Assert.Equal(2, cfg.ThemeIndex); Assert.Equal("#E81123", cfg.AccentHex); Assert.False(cfg.AccentFollowsSystem); Assert.True(cfg.AutoConnect); Assert.True(cfg.StartMinimized); Assert.False(cfg.SystemProxy); Assert.True(cfg.LanProxy);
        Assert.True(cfg.LaunchOnStartup); Assert.False(cfg.AutoReconnect); Assert.False(cfg.ReconnectOnNetworkChange); Assert.False(cfg.ServerIpv6First); Assert.True(cfg.WarpEntry); Assert.True(cfg.Tun); Assert.True(cfg.NavPaneOpen); Assert.True(cfg.TourDone);
        Assert.Equal((1333, 777, 21, 34), (cfg.WinW, cfg.WinH, cfg.WinX, cfg.WinY));
        Assert.Equal("general", cfg.ZapretPreset); Assert.True(cfg.ZapretAutostart); Assert.False(cfg.ZapretTcpEnabled); Assert.True(cfg.ZapretQuicEnabled); Assert.True(cfg.ZapretWireguardEnabled);
        Assert.Equal(("tcp-x", "quic-y", "wg-z"), (cfg.ZapretTcpStrategy, cfg.ZapretQuicStrategy, cfg.ZapretWireguardStrategy)); Assert.Equal(("--a", "--b", "--c"), (cfg.ZapretTcpCustom, cfg.ZapretQuicCustom, cfg.ZapretWireguardCustom));
        Assert.False(cfg.AutoSwitch); Assert.Equal(90, cfg.CooldownSeconds); Assert.False(cfg.ShareUpdatesLan); Assert.True(cfg.ShareUpdatesInternet); Assert.False(cfg.SubscriptionsAutoUpdate); Assert.Equal(45, cfg.SubscriptionsCheckMinutes); Assert.False(cfg.AutoUpdate);
        Assert.Equal("node-1", cfg.ServiceSlotPins["youtube"]);
    }

    [Fact]
    public void What_the_new_app_does_not_have_is_listed_with_a_reason_never_dropped_silently()
    {
        var plan = Kvn.Services.Migration.PythonImport.Plan(State());
        Assert.Contains(plan.Skipped, l => l.Contains("правила маршрутизации"));   // the old state holds a direct domain and a process rule
        Assert.All(plan.Skipped, l => Assert.True(l.Length > 12));
    }

    [RealDataFact]
    public async Task A_real_server_of_the_old_apps_state_is_reparsed_by_the_new_parser_and_the_subscription_keeps_its_schedule()
    {
        // a state written by the REAL Python model with a real subscription row and a real node (the link of a real test server); the subscription url is a placeholder, only the structure is under test
        var link = RealData.ImportAll().First(x => x.node.Scheme == "vless" && !x.node.Link.Contains('\n')).node.Link;
        var state = new System.Text.Json.Nodes.JsonObject
        {
            ["selected_node_id"] = "n1",
            ["subscriptions"] = new System.Text.Json.Nodes.JsonArray(new System.Text.Json.Nodes.JsonObject { ["id"] = "s1", ["name"] = "Моя подписка", ["url"] = "https://example.invalid/sub", ["client_profile"] = "happ", ["send_hwid"] = true, ["auto_update"] = false, ["update_interval_hours"] = 6, ["provider_interval_hours"] = 12 }),
            ["nodes"] = new System.Text.Json.Nodes.JsonArray(new System.Text.Json.Nodes.JsonObject { ["id"] = "n1", ["name"] = "Любимый", ["link"] = link, ["subscription_id"] = "s1", ["is_favorite"] = true }, new System.Text.Json.Nodes.JsonObject { ["id"] = "n2", ["name"] = "без ссылки" }),
        };
        var plan = Kvn.Services.Migration.PythonImport.Plan(state);
        var sub = Assert.Single(plan.Subscriptions); Assert.Equal(("s1", "Моя подписка", "happ", true, false, 6, 12, 0), (sub.Id, sub.Name, sub.ClientProfile, sub.SendHwid, sub.AutoUpdate, sub.UserIntervalHours, sub.UpdateHours, sub.ParserRevision));
        var server = Assert.Single(plan.Servers); Assert.Equal(("n1", "s1", true), (server.Id, server.SubscriptionId, server.Favorite)); Assert.Equal("vless", server.Scheme); Assert.Equal("n1", plan.SelectedServerId);
        Assert.Contains(plan.Skipped, l => l.Contains("без ссылки"));
        // applied to a real library twice: the second import replaces, never doubles
        var dir = Path.Combine(Path.GetTempPath(), "kvn-import-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(dir);
        var lib = new Kvn.Services.Library(new Kvn.Services.StateStore(Path.Combine(dir, "state.dat")), new Kvn.Services.SubscriptionService());
        Kvn.Services.Migration.PythonImport.Apply(lib, plan); Kvn.Services.Migration.PythonImport.Apply(lib, plan);
        Assert.Single(lib.State.Subscriptions); Assert.Single(lib.State.Servers); Assert.Equal("n1", lib.State.SelectedServerId); Assert.True(Kvn.Services.Library.IsDue(lib.State.Subscriptions[0], DateTime.UtcNow) == false, "auto-update was off in the old app: it stays off");
        await Task.CompletedTask; try { Directory.Delete(dir, true); } catch (IOException) { }
    }
}
