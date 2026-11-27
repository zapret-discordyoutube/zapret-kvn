namespace Kvn.Core;

// Sample data for the UI demo only (invented names/addresses, not the owner's real servers).
public static class Sample
{
    static readonly (string cc, string city)[] Places = { ("DE", "Frankfurt"), ("NL", "Amsterdam"), ("FI", "Helsinki"), ("SE", "Stockholm"), ("US", "New York"), ("FR", "Paris"), ("PL", "Warsaw"), ("TR", "Istanbul"), ("KZ", "Almaty"), ("AE", "Dubai"), ("GB", "London"), ("JP", "Tokyo"), ("LV", "Riga"), ("CH", "Zurich"), ("AT", "Vienna") };
    static readonly string[] Protos = { "VLESS Reality", "VLESS XHTTP", "Hysteria2", "VMess", "Trojan", "WireGuard", "Shadowsocks", "TUIC", "Naive" };
    static readonly string[] Weights = { "VLESS Reality", "VLESS Reality", "VLESS Reality", "VLESS XHTTP", "VLESS XHTTP", "Hysteria2", "Hysteria2", "VMess", "Trojan", "WireGuard", "Shadowsocks", "TUIC", "Naive" };

    public static List<ServerItem> Servers(int n = 2000)
    {
        var r = new Random(7); var list = new List<ServerItem>(n);
        for (int i = 0; i < n; i++)
        {
            var (cc, city) = Places[r.Next(Places.Length)];
            string g = i < 1458 ? "vpnbot-xray" : i < 1865 ? "Aeza" : i < 1930 ? "Hetzner" : i < 1970 ? "Timeweb Cloud" : "own-WARP";
            var p = Weights[r.Next(Weights.Length)];
            list.Add(new ServerItem
            {
                Id = i, Name = $"{cc} {city} {i % 97 + 1:00}", Country = cc, City = city, Group = g, Proto = p,
                Address = $"{r.Next(11, 223)}.{r.Next(0, 255)}.{r.Next(0, 255)}.{r.Next(1, 254)}", Port = p == "Hysteria2" ? 8443 : 443,
                Sni = new[] { "www.microsoft.com", "dl.google.com", "cdn.cloudflare.com", "www.apple.com" }[r.Next(4)],
                Transport = p.EndsWith("XHTTP") ? "xhttp" : p == "Hysteria2" ? "udp" : "tcp", Uuid = Guid.NewGuid().ToString(),
                Ping = 0, Favorite = i % 41 == 0,
            });
        }
        return list;
    }

    public static List<SubscriptionItem> Subs() => new()
    {
        new SubscriptionItem { Name = "vpnbot · основная", Url = "https://sub.example.net/…a1f9", Nodes = 1458, Traffic = "184 / 500 ГБ", Expires = "до 12.12.2026", Updated = "сегодня 14:02" },
        new SubscriptionItem { Name = "Aeza pool", Url = "https://aeza.example.net/…77c0", Nodes = 407, Traffic = "безлимит", Expires = "до 01.03.2027", Updated = "сегодня 09:40" },
        new SubscriptionItem { Name = "Резервная", Url = "https://backup.example.org/…03de", Nodes = 62, Traffic = "12 / 50 ГБ", Expires = "до 30.11.2026", Updated = "вчера", Status = "Скоро истекает", Auto = false },
    };

    public static List<RuleItem> Rules() => new()
    {
        new RuleItem { Kind = "Набор правил", Match = "geoip-ru", Action = "Напрямую" },
        new RuleItem { Kind = "Суффикс домена", Match = "googlevideo.com", Action = "Прокси" },
        new RuleItem { Kind = "Суффикс домена", Match = "youtube.com", Action = "Прокси" },
        new RuleItem { Kind = "Процесс", Match = "telegram.exe", Action = "Прокси" },
        new RuleItem { Kind = "Процесс", Match = "steam.exe", Action = "Напрямую" },
        new RuleItem { Kind = "IP / CIDR", Match = "10.0.0.0/8", Action = "Напрямую" },
        new RuleItem { Kind = "Порт", Match = "25", Action = "Блок", Enabled = false },
    };

    public static List<PresetItem> Presets() => new()
    {
        new PresetItem { Name = "Универсальный", Desc = "Фейк + разделение пакетов, подходит большинству провайдеров", Engine = "winws2" },
        new PresetItem { Name = "YouTube + Discord", Desc = "QUIC-обход и подмена SNI для видео и голоса", Engine = "winws2" },
        new PresetItem { Name = "Только Telegram", Desc = "Мягкий режим без перехвата остального трафика", Engine = "winws2" },
        new PresetItem { Name = "Агрессивный (ТСПУ)", Desc = "Повторы, автоTTL и disorder; может ломать часть сайтов", Engine = "winws2" },
    };

    public static List<ServiceItem> Services() => new()
    {
        new ServiceItem { Title = "YouTube", Domains = "youtube.com · googlevideo.com", Glyph = "\uE768" },
        new ServiceItem { Title = "Telegram", Domains = "telegram.org · t.me", Glyph = "\uE724" },
        new ServiceItem { Title = "Discord", Domains = "discord.com · discord.gg", Glyph = "\uE8F2" },
        new ServiceItem { Title = "ChatGPT / OpenAI", Domains = "openai.com · chatgpt.com", Glyph = "\uE8BD" },
        new ServiceItem { Title = "Instagram", Domains = "instagram.com · cdninstagram.com", Glyph = "\uE722" },
        new ServiceItem { Title = "Spotify", Domains = "spotify.com · scdn.co", Glyph = "\uE8D6" },
    };

    public static List<HistoryItem> History()
    {
        var r = new Random(3); var l = new List<HistoryItem>(); var now = DateTime.Now;
        for (int i = 0; i < 40; i++)
        {
            var t = now.AddHours(-i * 7.3 - r.Next(3));
            l.Add(new HistoryItem { When = t, Date = t.ToString("dd.MM HH:mm"), Server = $"{Places[r.Next(Places.Length)].cc} {Places[r.Next(Places.Length)].city} {r.Next(1, 90):00}", Mode = r.Next(4) == 0 ? "Прокси" : "TUN", Duration = $"{r.Next(0, 6)} ч {r.Next(0, 59):00} мин", Down = $"{r.Next(4, 480) / 10.0:0.0} ГБ", Up = $"{r.Next(1, 90) / 10.0:0.0} ГБ" });
        }
        return l;
    }

    public static List<ProcStat> Procs() => new()
    {
        new ProcStat { Name = "chrome.exe", Route = "Прокси", Traffic = "41.2 ГБ", Share = 0.92 },
        new ProcStat { Name = "telegram.exe", Route = "Прокси", Traffic = "12.8 ГБ", Share = 0.55 },
        new ProcStat { Name = "steam.exe", Route = "Прямой", Traffic = "9.6 ГБ", Share = 0.42 },
        new ProcStat { Name = "discord.exe", Route = "Прокси", Traffic = "4.1 ГБ", Share = 0.22 },
        new ProcStat { Name = "Code.exe", Route = "Прямой", Traffic = "1.9 ГБ", Share = 0.12 },
        new ProcStat { Name = "spotify.exe", Route = "Прокси", Traffic = "1.2 ГБ", Share = 0.08 },
    };

    public static List<ClientItem> Clients() => new()
    {
        new ClientItem { Time = "14:21:07", Address = "10.10.10.40", Who = "win10-workstation", Size = "104 МБ", Result = "Выдано" },
        new ClientItem { Time = "13:58:44", Address = "192.168.1.52", Who = "ноутбук", Size = "104 МБ", Result = "Выдано" },
        new ClientItem { Time = "11:02:19", Address = "192.168.1.71", Who = "неизвестно", Size = "—", Result = "Отказ: нет ключа" },
        new ClientItem { Time = "09:15:30", Address = "192.168.1.52", Who = "ноутбук", Size = "2 КБ", Result = "Проверка версии" },
    };

    public static List<CoreInfo> Cores() => new()
    {
        new CoreInfo { Name = "Xray-core", Version = "26.3.1", Role = "VLESS · VMess · Trojan" },
        new CoreInfo { Name = "sing-box", Version = "1.13.2", Role = "TUN · маршруты · DNS · остальные протоколы" },
        new CoreInfo { Name = "Hysteria", Version = "2.6.4", Role = "Hysteria2" },
        new CoreInfo { Name = "Amnezia", Version = "1.0.9", Role = "WireGuard · AmneziaWG" },
        new CoreInfo { Name = "NaiveProxy", Version = "147.0", Role = "Naive" },
    };
}
