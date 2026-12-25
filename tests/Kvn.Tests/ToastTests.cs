using System.Text.Json.Nodes;
using Kvn.Core;
using Xunit;
namespace Kvn.Tests;

/// Parity with Python (tools/golden_notify.py): the level words and the display time of a notification; and the rules of the queue that the module documents (no stacking of the same one, four at most, the count stops under the
/// mouse and in a window that is not active, a grace after the mouse leaves, a fading one comes back when caught).
public class ToastTests
{
    static readonly JsonObject Golden = (JsonObject)JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "corpus", "notify.golden.json")))!;

    [Fact]
    public void Levels_durations_and_constants_equal_Python()
    {
        foreach (var p in ((JsonArray)Golden["parse"]!).Cast<JsonObject>()) { var (name, isLong) = ToastPolicy.Parse(p["raw"] is JsonValue v ? v.ToString() : null); Assert.Equal(p["name"]!.ToString(), name); Assert.Equal(p["long"]!.GetValue<bool>(), isLong); }
        foreach (var d in ((JsonArray)Golden["durations"]!).Cast<JsonObject>()) Assert.Equal(d["ms"]!.GetValue<int>(), ToastPolicy.DisplayDurationMs(d["level"]!.ToString(), d["title"]!.ToString(), d["message"]!.ToString(), d["min_ms"]!.GetValue<int>()));
        var c = (JsonObject)Golden["constants"]!; Assert.Equal(c["LONG_MIN_MS"]!.GetValue<int>(), ToastPolicy.LongMinMs); Assert.Equal(c["MAX_MS"]!.GetValue<int>(), ToastPolicy.MaxMs); Assert.Equal(c["LEAVE_GRACE_MS"]!.GetValue<int>(), ToastPolicy.LeaveGraceMs);
        Assert.Equal(c["MAX_VISIBLE"]!.GetValue<int>(), ToastPolicy.MaxVisible); Assert.Equal(c["_TICK_MS"]!.GetValue<int>(), ToastPolicy.TickMs);
        foreach (var kv in (JsonObject)c["titles"]!) Assert.Equal(kv.Value!.ToString(), ToastPolicy.Titles[kv.Key]);
    }

    [Fact]
    public void The_same_notification_is_prolonged_not_stacked_and_four_is_the_limit_oldest_first()
    {
        var q = new ToastQueue(); var a = q.Show("info", "один"); var again = q.Show("info", "один"); Assert.Same(a, again); Assert.Single(q.Items);
        q.Show("info", "два"); q.Show("info", "три"); q.Show("info", "четыре"); q.Show("info", "пять");
        Assert.True(a.Closing, "the oldest is pushed out when the fifth comes"); Assert.Equal(4, q.Items.Count(t => !t.Closing));
        var sticky = q.Show("info", "прогресс", sticky: true); for (int i = 0; i < 6; i++) q.Show("info", "ещё " + i); Assert.False(sticky.Closing, "a sticky notification is not pushed out");
    }

    /// The four words of one failure as the owner saw them on 2026-12-25: one notification that changes, and other notifications keep their places.
    [Fact]
    public void One_story_is_one_notification_whose_words_change()
    {
        var q = new ToastQueue(); q.Show("info", "Ссылка скопирована"); q.Show("error", "VPN не работает: сервер не отвечает", key: "line"); q.Show("info", "другое");
        q.Show("warning", "сервер не ответил (этап: подключение)", key: "line"); q.Show("success", "Сервер снова отвечает, VPN работает", key: "line");
        Assert.Equal(new[] { "Ссылка скопирована", "Сервер снова отвечает, VPN работает", "другое" }, q.Items.Select(t => t.Message)); Assert.Equal("success", q.Items[1].Level);
        q.Items[1].CloseCmd.Execute(null); q.Show("error", "снова", key: "line"); Assert.Equal(3, q.Items.Count); Assert.False(q.Items[1].Closing);   // a closed one that still fades is replaced too
    }

    [Fact]
    public void The_count_stops_under_the_mouse_and_in_an_inactive_window_with_a_grace_after_leaving()
    {
        var q = new ToastQueue(); var t = q.Show("info", "x"); int start = t.RemainingMs!.Value;
        q.Tick(1000, windowActive: false); Assert.Equal(start, t.RemainingMs);                 // the window is not active: nothing runs
        t.PointerEntered(); q.Tick(1000, true); Assert.Equal(start, t.RemainingMs);            // the mouse is over it
        t.PointerLeft(); Assert.True(t.RemainingMs >= ToastPolicy.LeaveGraceMs);               // a few seconds after the mouse left
        q.Tick(1000, true); Assert.True(t.RemainingMs < start);
        for (int i = 0; i < 100 && !t.Closing; i++) q.Tick(200, true); Assert.True(t.Closing); q.Tick(ToastPolicy.FadeMs, true); Assert.Empty(q.Items);
    }

    [Fact]
    public void The_cross_closes_a_notification_without_doing_its_action_and_a_progress_one_too()
    {
        var q = new ToastQueue(); bool done = false; var t = q.Show("info", "есть обновление", actionText: "Обновить", action: () => done = true);
        t.CloseCmd.Execute(null); Assert.True(t.Closing); Assert.False(done); q.Tick(ToastPolicy.FadeMs, true); Assert.Empty(q.Items);
        var sticky = q.Show("info", "прогресс", sticky: true); sticky.CloseCmd.Execute(null); Assert.True(sticky.Closing);
    }

    [Fact]
    public void A_fading_notification_caught_by_the_mouse_comes_back()
    {
        var q = new ToastQueue(); var t = q.Show("error", "boom"); t.ExpireIn(100); q.Tick(200, true); Assert.True(t.Closing);
        t.PointerEntered(); Assert.False(t.Closing); Assert.True(t.RemainingMs >= ToastPolicy.LeaveGraceMs);
        var longer = q.Show("warning-long", "x"); Assert.True(longer.RemainingMs >= ToastPolicy.LongMinMs);
    }
}
