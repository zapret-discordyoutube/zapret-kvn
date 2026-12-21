#if !WPF
using Kvn.Core;
using Microsoft.UI.Xaml;
namespace Kvn.Ui.Controls;

/// The one place where pages are made (owner 2026-12-21: «открывается так будто питон», «удалим всю работу из интерфейса», «вынесем в общий модуль»). The shell and the tab hosts of the sections ask it for a page;
/// it builds each page once, measures the build, keeps the page in its host afterwards (so a return is one layout pass, not a new realisation of every row) and, while the window is idle after the start,
/// builds and lays out the pages nobody opened yet, one at a time, so a first open is as fast as a return.
/// Pages that do work on Loaded/Unloaded (a scene that animates, a timer, a reload on every show) are not kept: leaving the tree is what stops their work.
public static class PageCache
{
    /// Leaves that start or stop work on Loaded/Unloaded: they leave the tree when hidden.
    public static readonly HashSet<string> Transient = new() { "dashboard", "sharing", "structure", "config" };
    static readonly Dictionary<string, FrameworkElement> Built = new();
    public static readonly List<(string Key, double BuildMs, bool Warm)> Builds = new();

    public static bool Has(string key) => Built.ContainsKey(key);

    /// The page of a leaf key, built on first use (with the view-model attached) and kept unless it is transient.
    public static FrameworkElement Get(string key, MainVM vm, bool warm = false)
    {
        if (Built.TryGetValue(key, out var page)) return page;
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        page = Nav.CreateLeaf(key); page.DataContext = vm; if (page is IPage ip) ip.Attach(vm);
        if (!Transient.Contains(key)) SlideHost.Keep(page);
        Built[key] = page; var ms = System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMilliseconds; Builds.Add((key, ms, warm));
        Kvn.Domain.Tracing.Write("INFO", "окно", $"страница «{key}» построена за {ms:0} мс{(warm ? " заранее, пока окно свободно" : "")}");
        return page;
    }

    /// Builds the leaves nobody opened yet, one per idle moment of the window (a low-priority item of its queue), and lets each one lay out once inside its host without being seen.
    /// `host` gives the host a key belongs to (the shell's own for a leaf, the tab host of a section for a tab) or null when the section itself was not made yet.
    public static void WarmUp(Microsoft.UI.Dispatching.DispatcherQueue queue, MainVM vm, IEnumerable<string> keys, Func<string, SlideHost?> host)
    {
        var todo = new Queue<string>(keys.Where(k => !Transient.Contains(k)));
        void Next()
        {
            while (todo.Count > 0 && Built.ContainsKey(todo.Peek())) todo.Dequeue();
            if (todo.Count == 0) return; var key = todo.Dequeue();
            try { var page = Get(key, vm, warm: true); host(key)?.Prepare(page); } catch (Exception e) { Kvn.Domain.Tracing.Write("WARN", "окно", $"страница «{key}» заранее не построилась: {e.GetType().Name}"); }
            queue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, Next);
        }
        queue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, Next);
    }
}
#endif
