namespace Kvn.Slots;

/// What a built-in service slot matches on Windows (port of `slots/catalog.py`): the same services as on Android, the names and the Telegram ranges are shared, the apps are Windows process names.
/// A browser tab is caught by its names, which is the main Windows case.
public sealed record SlotSpec(string Id, string Title, IReadOnlyList<string> DomainSuffixes, IReadOnlyList<string> ProcessNames, IReadOnlyList<string> IpCidrs);

public static class SlotCatalog
{
    public const string Youtube = "youtube", Ai = "ai", Telegram = "telegram";
    static readonly string[] None = Array.Empty<string>();

    /// Same list as the template's always-proxy YouTube rule and Android's ForcedProxyDomains.
    public static readonly string[] YoutubeDomains = { "googlevideo.com", "youtube.com", "youtu.be", "ytimg.com", "ggpht.com", "youtube-nocookie.com", "youtubei.googleapis.com" };
    public static readonly string[] AiDomains = { "openai.com", "chatgpt.com", "oaistatic.com", "oaiusercontent.com", "anthropic.com", "claude.ai", "gemini.google.com", "generativelanguage.googleapis.com", "perplexity.ai", "deepseek.com", "x.ai", "grok.com", "copilot.microsoft.com" };
    public static readonly string[] AiProcesses = { "ChatGPT.exe", "Claude.exe", "claude.exe", "Perplexity.exe" };
    public static readonly string[] TelegramDomains = { "telegram.org", "t.me", "telegram.me", "telesco.pe", "tdesktop.com", "telegra.ph" };
    /// Telegram Desktop and its forks (ZaStoGram Desktop also ships as Telegram.exe).
    public static readonly string[] TelegramProcesses = { "Telegram.exe", "AyuGram.exe", "64Gram.exe", "Kotatogram.exe", "Unigram.exe" };
    /// Datacentre ranges: a client nobody listed is still caught by where it connects. IPv4 only, like the templates.
    public static readonly string[] TelegramCidrs = { "91.108.4.0/22", "91.108.8.0/22", "91.108.12.0/22", "91.108.16.0/22", "91.108.20.0/22", "91.108.56.0/22", "149.154.160.0/20", "185.76.151.0/24" };

    /// The routing order (first match wins), as on Android: AI, YouTube, Telegram.
    public static readonly IReadOnlyList<SlotSpec> BuiltIn = new[]
    {
        new SlotSpec(Ai, "ИИ-приложения", AiDomains, AiProcesses, None),
        new SlotSpec(Youtube, "YouTube", YoutubeDomains, None, None),
        new SlotSpec(Telegram, "Telegram", TelegramDomains, TelegramProcesses, TelegramCidrs),
    };
    public static SlotSpec? ById(string id) => BuiltIn.FirstOrDefault(s => s.Id == id);
}
