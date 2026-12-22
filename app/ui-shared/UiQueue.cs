#if !WPF
using Microsoft.UI.Dispatching;
namespace Kvn.Ui;

/// The only door to the queue of the window thread. An exception that leaves a raw callback of the queue (an item of TryEnqueue, a tick of a queue timer, the rest of an `async void` handler) does NOT reach
/// Application.UnhandledException: the process ends inside CoreMessagingXP.dll with code 0xC000027B, with no crash.txt and no report (proved on win10 on 2026-12-22, and the picture of a user's 1.0.3 that closed on «Главная»).
/// Everything here catches it and hands it to `Fault`, the same place where the errors of the XAML handlers go. A test keeps raw calls out of the rest of the program.
public static class UiQueue
{
    /// Set by App: writes the error down and goes on, or ends the program when errors come in a flood.
    public static Action<Exception>? Fault;

    static void Run(Action action) { try { action(); } catch (Exception e) { Fault?.Invoke(e); } }

    public static bool Post(this DispatcherQueue queue, Action action) => queue.TryEnqueue(() => Run(action));
    public static bool Post(this DispatcherQueue queue, DispatcherQueuePriority priority, Action action) => queue.TryEnqueue(priority, () => Run(action));

    /// A timer of the window thread, not started yet.
    public static DispatcherQueueTimer Timer(this DispatcherQueue queue, TimeSpan interval, bool repeat, Action<DispatcherQueueTimer> tick)
    {
        var timer = queue.CreateTimer(); timer.Interval = interval; timer.IsRepeating = repeat; timer.Tick += (t, _) => Run(() => tick(t)); return timer;
    }

    /// Where `await` on the window thread continues and where the compiler sends the exception of an `async void` method: the framework's own context puts both into the queue raw.
    public static void InstallContext(DispatcherQueue queue) => SynchronizationContext.SetSynchronizationContext(new Context(queue));

    sealed class Context(DispatcherQueue queue) : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state) => queue.Post(() => d(state));
        public override void Send(SendOrPostCallback d, object? state) { if (queue.HasThreadAccess) d(state); else throw new NotSupportedException("a blocking call into the window thread"); }
        public override SynchronizationContext CreateCopy() => new Context(queue);
    }
}
#endif
