using Kvn.Core;
using Xunit;
namespace Kvn.Tests;

/// The owner's rule of 2026-12-01: animation follows what can be SEEN, never the keyboard focus. The decision has no focus parameter at all, so a test of "unfocused but visible" is a test that nothing slows down.
public class AnimationPolicyTests
{
    [Theory]
    [InlineData(true, false, true)]    // shown, not minimized: visible (focused or not is not asked)
    [InlineData(true, true, false)]    // minimized
    [InlineData(false, false, false)]  // hidden in the tray
    [InlineData(false, true, false)]
    public void Window_is_visible_only_when_shown_and_not_minimized(bool shown, bool minimized, bool expected) => Assert.Equal(expected, AnimationPolicy.WindowVisible(shown, minimized));

    [Fact]
    public void Nothing_is_drawn_when_the_window_cannot_be_seen_or_the_page_is_closed()
    {
        foreach (bool lively in new[] { false, true })
        {
            Assert.Equal(AnimationPolicy.Drive.Stopped, AnimationPolicy.Decide(windowVisible: false, pageOpen: true, lively));
            Assert.Equal(AnimationPolicy.Drive.Stopped, AnimationPolicy.Decide(windowVisible: true, pageOpen: false, lively));
            Assert.Equal(AnimationPolicy.Drive.Stopped, AnimationPolicy.Decide(windowVisible: false, pageOpen: false, lively));
        }
    }

    [Fact]
    public void A_visible_picture_keeps_its_normal_rate()
    {
        Assert.Equal(AnimationPolicy.Drive.Lively, AnimationPolicy.Decide(true, true, lively: true));
        Assert.Equal(AnimationPolicy.Drive.Calm, AnimationPolicy.Decide(true, true, lively: false));
        Assert.Equal(1.0 / 30, AnimationPolicy.Interval(AnimationPolicy.Drive.Lively, gpu: false));
        Assert.Equal(1.0 / 12, AnimationPolicy.Interval(AnimationPolicy.Drive.Calm, gpu: true));
        Assert.Equal(1.0 / 8, AnimationPolicy.Interval(AnimationPolicy.Drive.Calm, gpu: false));
    }

    [Fact]
    public void The_calm_loop_runs_only_with_a_visible_window_an_open_page_system_animations_a_card_and_no_connect_in_progress()
    {
        Assert.True(AnimationPolicy.IdleLoops(windowVisible: true, pageOpen: true, systemAnimations: true, busy: false, gpu: true));
        Assert.False(AnimationPolicy.IdleLoops(false, true, true, false, true), "window hidden or minimized");
        Assert.False(AnimationPolicy.IdleLoops(true, false, true, false, true), "another page is open");
        Assert.False(AnimationPolicy.IdleLoops(true, true, false, false, true), "system animations off");
        Assert.False(AnimationPolicy.IdleLoops(true, true, true, true, true), "connecting or disconnecting has its own motion");
        Assert.False(AnimationPolicy.IdleLoops(true, true, true, false, false), "no graphics card: a compositor loop is expensive");
        int running = 0; for (int m = 0; m < 32; m++) if (AnimationPolicy.IdleLoops((m & 1) != 0, (m & 2) != 0, (m & 4) != 0, (m & 8) != 0, (m & 16) != 0)) running++;
        Assert.Equal(1, running);
    }

    [Fact]
    public void The_lean_goes_once_round_a_circle_and_the_rock_twice_per_period()
    {
        foreach (double phase in new[] { 0.0, 0.7, 1.9, 3.1, 4.4, 6.0 })
        {
            var (x, y) = AnimationPolicy.IdleLean(phase, 1);
            Assert.Equal(AnimationPolicy.IdleTiltDegrees, Math.Sqrt(x * x + y * y), 6);   // always the same lean, only its direction turns
            Assert.Equal(AnimationPolicy.IdleRock(phase, 1), AnimationPolicy.IdleRock(phase + Math.PI, 1), 6);   // two rocks per round: half a round later it is the same
        }
        var (x0, y0) = AnimationPolicy.IdleLean(0, 0); Assert.Equal(0, x0, 9); Assert.Equal(0, y0, 9); Assert.Equal(0, AnimationPolicy.IdleRock(1.3, 0), 9);   // the fade at zero is a flat button
        Assert.InRange(AnimationPolicy.IdleTiltDegrees, 5, 25); Assert.InRange(AnimationPolicy.IdleRockDegrees, 1, 5); Assert.True(AnimationPolicy.IdlePeriodSeconds >= 6);
    }

    [Fact]
    public void A_stopped_picture_schedules_no_frame_at_all() => Assert.True(double.IsPositiveInfinity(AnimationPolicy.Interval(AnimationPolicy.Drive.Stopped, gpu: true)));

    [Fact]
    public void The_view_model_reports_a_change_once_and_only_a_change()
    {
        var vm = (Kvn.Core.MainVM)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(Kvn.Core.MainVM)); int n = 0; vm.WindowVisibleChanged += () => n++;
        typeof(Kvn.Core.MainVM).GetProperty(nameof(Kvn.Core.MainVM.WindowVisible))!.SetValue(vm, true);
        vm.SetWindowVisible(true); Assert.Equal(0, n); vm.SetWindowVisible(false); vm.SetWindowVisible(false); Assert.Equal(1, n); vm.SetWindowVisible(true); Assert.Equal(2, n);
    }

    [Fact]
    public void IdleLoopStepsAndFades()
    {
        // twelve steps a second: a step is not a refresh of the monitor (the owner's 170 Hz screen made the endless composition animation cost 18 % of a core)
        Assert.Equal(12, 1 / AnimationPolicy.IdleStepSeconds, 6);
        Assert.Equal(0, AnimationPolicy.IdlePhase(0), 9); Assert.Equal(Math.PI, AnimationPolicy.IdlePhase(AnimationPolicy.IdlePeriodSeconds / 2), 9);
        Assert.Equal(AnimationPolicy.IdlePhase(1.25), AnimationPolicy.IdlePhase(1.25 + 3 * AnimationPolicy.IdlePeriodSeconds), 9);   // a long-running clock keeps the same circle
        // the fade in reaches a full lean in its time and never goes past it; the fade out reaches a flat button in its time
        double a = 0; int steps = 0; while (a < 1) { a = AnimationPolicy.IdleFade(a, 1, AnimationPolicy.IdleStepSeconds); steps++; }
        Assert.Equal(1, a, 9); Assert.InRange(steps * AnimationPolicy.IdleStepSeconds, AnimationPolicy.IdleFadeInSeconds - 1e-9, AnimationPolicy.IdleFadeInSeconds + AnimationPolicy.IdleStepSeconds);
        steps = 0; while (a > 0) { a = AnimationPolicy.IdleFade(a, 0, AnimationPolicy.IdleStepSeconds); steps++; }
        Assert.Equal(0, a, 9); Assert.InRange(steps * AnimationPolicy.IdleStepSeconds, AnimationPolicy.IdleFadeOutSeconds - 1e-9, AnimationPolicy.IdleFadeOutSeconds + AnimationPolicy.IdleStepSeconds);
        Assert.Equal(0.5, AnimationPolicy.IdleFade(0.5, 0.5, 1), 9); Assert.Equal(0.5, AnimationPolicy.IdleFade(0.5, 1, -3), 9);   // at the target, or a clock that went back: no move
    }
}
