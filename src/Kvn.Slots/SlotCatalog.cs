namespace Kvn.Slots;

/// How a service of the page «Сервисы» goes (owner 2026-12-18: «готовые шаблоны приложений», «разные сервера для разных ИИ»): not touched, through the main server, through a server of its own
/// (the service slot of 2026-11-16) or straight past the tunnel.
public enum ServiceMode { Off, Main, Own, Direct }

/// What a built-in service matches on Windows: names (a browser tab is caught by them, the main Windows case), Windows process names (TUN mode, and in proxy mode the programs that use a proxy) and ranges.
/// `Covers`: the one line under the title. `Group`: the heading the page puts it under. `DefaultMode`: what the switch turns on. `Note`: what the
/// person should know before turning it on.
public sealed record SlotSpec(string Id, string Title, IReadOnlyList<string> DomainSuffixes, IReadOnlyList<string> ProcessNames, IReadOnlyList<string> IpCidrs,
    string Covers = "", string Group = "", ServiceMode DefaultMode = ServiceMode.Own, string Note = "");

public static class SlotCatalog
{
    public const string Youtube = "youtube", Telegram = "telegram", OpenAi = "openai", Anthropic = "anthropic", Gemini = "gemini", OtherAi = "otherai";
    /// The single AI service of 0.9.0-0.9.49, split by company on 2026-12-18: a config that still has it is moved to the four (`SlotConfig.MigrateLegacy`).
    public const string LegacyAi = "ai";
    public const string GroupAi = "ИИ", GroupMedia = "Видео и общение", GroupGames = "Игры";
    static readonly string[] None = Array.Empty<string>();

    /// Same list as the template's always-proxy YouTube rule and Android's ForcedProxyDomains.
    public static readonly string[] YoutubeDomains = { "googlevideo.com", "youtube.com", "youtu.be", "ytimg.com", "ggpht.com", "youtube-nocookie.com", "youtubei.googleapis.com" };
    /// The AI list of 0.9.0-0.9.49 (one service); kept for the frozen parity corpus and the migration.
    public static readonly string[] AiDomains = { "openai.com", "chatgpt.com", "oaistatic.com", "oaiusercontent.com", "anthropic.com", "claude.ai", "gemini.google.com", "generativelanguage.googleapis.com", "perplexity.ai", "deepseek.com", "x.ai", "grok.com", "copilot.microsoft.com" };
    public static readonly string[] AiProcesses = { "ChatGPT.exe", "Claude.exe", "claude.exe", "Perplexity.exe" };
    public static readonly string[] TelegramDomains = { "telegram.org", "t.me", "telegram.me", "telesco.pe", "tdesktop.com", "telegra.ph" };
    /// Telegram Desktop and its forks (ZaStoGram Desktop also ships as Telegram.exe).
    public static readonly string[] TelegramProcesses = { "Telegram.exe", "AyuGram.exe", "64Gram.exe", "Kotatogram.exe", "Unigram.exe" };
    /// Datacentre ranges: a client nobody listed is still caught by where it connects. IPv4 only, like the templates.
    public static readonly string[] TelegramCidrs = { "91.108.4.0/22", "91.108.8.0/22", "91.108.12.0/22", "91.108.16.0/22", "91.108.20.0/22", "91.108.56.0/22", "149.154.160.0/20", "185.76.151.0/24" };

    /// ChatGPT and Codex share the names: one service. `codex.exe` is the agent the ChatGPT and Codex apps start (it reads the proxy variables, not the Windows proxy).
    /// The names of the three services that refuse a Russian address (these, Claude's and Gemini's) are `shared/region-locked-domains.json`, one file for both apps (`RegionLocked`).
    public static readonly string[] OpenAiDomains = RegionLocked.Names(OpenAi);
    public static readonly string[] OpenAiProcesses = { "ChatGPT.exe", "Codex.exe", "codex.exe" };
    public static readonly string[] AnthropicDomains = RegionLocked.Names(Anthropic);
    public static readonly string[] AnthropicProcesses = { "Claude.exe", "claude.exe" };
    /// Gemini CLI runs as node.exe and the Gemini program shares its names with the browser, so they are caught by names, not by a process. Antigravity asks through a helper of its own (`language_server…exe`).
    public static readonly string[] GeminiDomains = RegionLocked.Names(Gemini);
    public static readonly string[] GeminiProcesses = { "Antigravity.exe", "language_server_windows_x64.exe" };
    public static readonly string[] OtherAiDomains = { "perplexity.ai", "deepseek.com", "x.ai", "grok.com", "copilot.microsoft.com", "githubcopilot.com", "mistral.ai", "cursor.com", "cursor.sh" };
    public static readonly string[] OtherAiProcesses = { "Perplexity.exe", "Cursor.exe" };

    /// The routing order (first match wins), as on Android: AI, YouTube, Telegram, then the app templates.
    public static readonly IReadOnlyList<SlotSpec> BuiltIn = new[]
    {
        new SlotSpec(OpenAi, "ChatGPT и Codex", OpenAiDomains, OpenAiProcesses, None, "ChatGPT и Codex в браузере, их приложения и агент codex.exe", GroupAi),
        new SlotSpec(Anthropic, "Claude и Claude Code", AnthropicDomains, AnthropicProcesses, None, "Claude в браузере, приложение Claude и Claude Code", GroupAi),
        new SlotSpec(Gemini, "Gemini", GeminiDomains, GeminiProcesses, None, "Gemini в браузере и программе, AI Studio, NotebookLM, Antigravity и Gemini CLI", GroupAi),
        new SlotSpec(OtherAi, "Другие ИИ", OtherAiDomains, OtherAiProcesses, None, "Perplexity, DeepSeek, Grok, Copilot, Mistral, Cursor", GroupAi),
        new SlotSpec(Youtube, "YouTube", YoutubeDomains, None, None, "YouTube в браузере и приложениях", GroupMedia),
        new SlotSpec(Telegram, "Telegram", TelegramDomains, TelegramProcesses, TelegramCidrs, "Telegram Desktop и его сборки", GroupMedia),
        new SlotSpec("discord", "Discord", new[] { "discord.com", "discord.gg", "discordapp.com", "discordapp.net", "discord.media", "discordcdn.com" }, new[] { "Discord.exe", "DiscordPTB.exe", "DiscordCanary.exe" }, None,
            "Discord в браузере и приложение Discord", GroupMedia, ServiceMode.Main),
        new SlotSpec("whatsapp", "WhatsApp", new[] { "whatsapp.com", "whatsapp.net", "wa.me" }, new[] { "WhatsApp.exe", "WhatsApp.Root.exe" }, None, "WhatsApp Web и приложение WhatsApp", GroupMedia, ServiceMode.Main),
        new SlotSpec("meta", "Instagram и Facebook", new[] { "instagram.com", "cdninstagram.com", "facebook.com", "fbcdn.net", "facebook.net", "fb.com", "threads.net", "threads.com" }, None, None,
            "Instagram, Facebook и Threads в браузере", GroupMedia, ServiceMode.Main),
        new SlotSpec("twitter", "X (Twitter)", new[] { "x.com", "twitter.com", "twimg.com", "t.co" }, None, None, "X (Twitter) в браузере", GroupMedia, ServiceMode.Main),
        new SlotSpec("spotify", "Spotify", new[] { "spotify.com", "scdn.co", "spotifycdn.com", "spotifycdn.net" }, new[] { "Spotify.exe" }, None, "Spotify в браузере и приложение Spotify", GroupMedia, ServiceMode.Main),
        new SlotSpec("battlenet", "Battle.net и игры Blizzard", new[] { "blizzard.com", "battle.net", "battlenet.com", "blz-contentstack.com", "blzstatic.cn" },
            new[] { "Battle.net.exe", "Battle.net Launcher.exe", "Agent.exe", "Overwatch.exe", "Diablo IV.exe", "Wow.exe", "Hearthstone.exe" }, None,
            "Battle.net, магазин и вход в Overwatch, Diablo, WoW, Hearthstone", GroupGames, ServiceMode.Main,
            "Игру лучше пускать напрямую или через основной сервер: отдельный сервер добавляет пинг"),
        new SlotSpec("steam", "Steam", new[] { "steampowered.com", "steamcommunity.com", "steamstatic.com", "steamcontent.com", "steamserver.net", "steam-chat.com" }, new[] { "steam.exe", "steamwebhelper.exe" }, None,
            "Магазин, сообщество и загрузки Steam", GroupGames, ServiceMode.Direct),
    };
    public static SlotSpec? ById(string id) => BuiltIn.FirstOrDefault(s => s.Id == id);

    /// The catalog of 0.9.0-0.9.49 (the frozen Python parity corpus is written against it, and a config written by those versions is recognised by it).
    public static readonly IReadOnlyList<SlotSpec> Legacy = new[]
    {
        new SlotSpec(LegacyAi, "ИИ-приложения", AiDomains, AiProcesses, None),
        new SlotSpec(Youtube, "YouTube", YoutubeDomains, None, None),
        new SlotSpec(Telegram, "Telegram", TelegramDomains, TelegramProcesses, TelegramCidrs),
    };

    /// The four AI services that take over the single AI service of older versions.
    public static readonly string[] AiSplit = { OpenAi, Anthropic, Gemini, OtherAi };
}
