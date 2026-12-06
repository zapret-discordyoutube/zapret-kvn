namespace Kvn.Cores;

/// The two numbers of a server checked THROUGH the live tunnel (owner 2026-12-06: «let's make it two numbers, both real, so the one is bigger»). The big one is the check itself
/// (person → active server → this server → test target). Measured on win10 with real servers it came within 5% of the same server's direct ping (300 vs 314 ms, 148 vs 154 ms), while
/// «minus the active line's trip» gave 148 and 1 ms: subtracting also removes the first hop a direct connection needs too (owner chose this, via main, 2026-12-06 16:57Z).
/// The small one is the active line's own trip to the same target (`ProbeResult.LegMs`), measured in the same round. No direct dial is made, so the provider still sees only the tunnel.
public static class TunnelPing
{
    /// The small line under the number (the ping column is narrow: «через туннель · текущий N мс» was cut off in the render); only a row checked through the tunnel has it, and the hover text says so.
    public static string SubText(int? leg) => leg is > 0 and < 9999 ? $"текущий {leg} мс" : "через туннель";

    /// The hover text of the ping cell, naming the method.
    public const string Method = "Крупное число — замер этого сервера изнутри поднятого туннеля: полное рукопожатие с сервером и запрос к www.gstatic.com, провайдер видит только туннель. "
        + "Проверка на реальных серверах: это число почти совпадает с прямым пингом того же сервера. Мелкое «текущий» — пинг текущего сервера до той же цели, снятый в том же проходе: путь, через который шёл замер";
}
