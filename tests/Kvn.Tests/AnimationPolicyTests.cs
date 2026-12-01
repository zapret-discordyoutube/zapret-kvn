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
        Assert.Equal(1.0 / 20, AnimationPolicy.Interval(AnimationPolicy.Drive.Calm, gpu: true));
        Assert.Equal(1.0 / 6, AnimationPolicy.Interval(AnimationPolicy.Drive.Calm, gpu: false));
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
}
