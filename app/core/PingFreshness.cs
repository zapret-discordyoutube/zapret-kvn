namespace Kvn.Core;

/// Rules around a measured ping that must never make a number vanish without a reason (found with the Android session, 2026-12-02: a failed re-check replaced the last good value by «таймаут», a repeat of the mass check measured servers again that had answered a minute ago, and a long run
/// went on probing after dozens of silent servers). Pure, so they are tested alone; the view-model only carries them out.
public static class PingFreshness
{
    /// A server measured this recently, WHETHER IT ANSWERED OR NOT, is not measured again by a repeated «Ping all» (a single, named check always runs): the owner's rule that a server is probed at most once per 10 minutes (the probes must not make the servers
    /// conspicuous), and it makes a stopped round resumable: the next press goes straight to the servers not yet tried instead of probing the same silent ones again. Same number as the Android app.
    public static readonly TimeSpan SkipIfMeasuredWithin = TimeSpan.FromMinutes(10);
    /// This many silent servers IN A ROW stop a mass check: the problem is the network, the VPN or the block, not the servers one by one.
    public const int SilentStreakStops = 8;

    public static string Ago(TimeSpan age)
        => age < TimeSpan.FromMinutes(1) ? "только что" : age < TimeSpan.FromHours(1) ? $"{(int)age.TotalMinutes} мин назад" : age < TimeSpan.FromDays(2) ? $"{(int)age.TotalHours} ч назад" : $"{(int)age.TotalDays} дн назад";

    /// A failure older than this is shown as «не отвечал N мин назад» (it is history, not news). Same number and words as the Android app (agreed 2026-12-02).
    public static readonly TimeSpan OldFailureAfter = TimeSpan.FromMinutes(5);

    /// What a silent server says in its hover text. A fresh failure: «не отвечает · ответил 12 мин назад» (the last good answer and its age, when there was one), an old one: «не отвечал 8 мин назад». A failed re-check never erases
    /// the fact that the server did answer once.
    public static string FailureNote(TimeSpan? lastGoodAge, TimeSpan failureAge)
        => failureAge >= OldFailureAfter ? $"не отвечал {Ago(failureAge)}" : lastGoodAge is { } a ? $"не отвечает · ответил {Ago(a)}" : "не отвечает";

    /// Several servers that answered before are silent together while others still answer or the silent ones outnumber them: the network, the VPN or the provider limiting this address, not the servers one by one. Conditions and words as on Android:
    /// at least 3 such servers AND they outnumber the servers that answer now. Empty when there is nothing to say.
    public static string SilentTogetherHint(int silentThatAnsweredBefore, int answeringNow)
        => silentThatAnsweredBefore >= 3 && silentThatAnsweredBefore > answeringNow
            ? $"Серверы, отвечавшие раньше, молчат сейчас ({silentThatAnsweredBefore}): похоже, сервер или провайдер ограничил запросы с вашего адреса, либо пропала сеть. Подождите несколько минут, повторная проверка продолжит с непроверенных"
            : "";
}

/// Counts silent servers in a row during one mass check.
public sealed class SilentStreak
{
    /// What one result says about the network (not about the server): an answer proves it works, and so does «имя сервера не существует» (a resolver ANSWERED that the name is gone: the server is dead, the network is fine).
    /// 2026-12-21 owner's PC, 1714 servers of 19 subscriptions: 26 servers with dead domains, counted as silent, stopped the pass after about 250 servers while every round of the live connection answered.
    public static bool ProvesNetwork(string state, string reason) => state == Kvn.Cores.ProbeResult.Ok || state == Kvn.Cores.ProbeResult.NoAnswer && reason == Kvn.Cores.LatencyProbe.NameMissing;
    int _run;
    public void Reset() => _run = 0;
    /// `true` when this answer completes a streak long enough to stop the pass.
    public bool Note(bool answered) { if (answered) { _run = 0; return false; } return ++_run >= PingFreshness.SilentStreakStops && (_run = 0) == 0; }
}
