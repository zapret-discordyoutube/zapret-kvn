using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;
namespace Kvn.Core;

public abstract class Obs : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    protected bool Set<T>(ref T f, T v, [CallerMemberName] string? n = null)
    {
        if (EqualityComparer<T>.Default.Equals(f, v)) return false;
        f = v; Send(n); return true;
    }
    protected void Raise([CallerMemberName] string? n = null) { if (n is not null && _last.Count > 0) lock (_last) _last.Remove(n); Send(n); }   // a plain raise forgets what RaiseChanged remembered, so the next tick compares with what the window really shows
    void Send(string? n) { Interlocked.Increment(ref _raised); PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n)); }
    protected void Raise(params string[] names) { foreach (var n in names) Raise(n); }
    /// Notifications that leave the process (owner 2026-12-05 «memory leak»): every raise is delivered to each native {Binding} of the kept-alive pages, and each delivery marshals this object to WinRT. A once-a-second tick raised 25 names whether
    /// their text changed or not; this raises only the names whose value differs from what was last raised, so an idle dashboard sends almost nothing.
    protected void RaiseChanged(params string[] names)
    {
        foreach (var n in names)
        {
            var getter = Getters.GetOrAdd((GetType(), n), k => k.Item1.GetProperty(k.Item2) is { CanRead: true } pi ? o => pi.GetValue(o) : null);
            if (getter is null) { Send(n); continue; }
            var value = getter(this); lock (_last) { if (_last.TryGetValue(n, out var old) && Equals(old, value)) continue; _last[n] = value; }
            Send(n);
        }
    }
    static readonly System.Collections.Concurrent.ConcurrentDictionary<(Type, string), Func<object, object?>?> Getters = new();
    readonly Dictionary<string, object?> _last = new();
    /// Raises since the start, all view models together (the perf line of the journal shows the rate).
    /// How many handlers listen (each native {Binding} of a live page is one): the perf line shows it next to the raise rate.
    public int Listeners => PropertyChanged?.GetInvocationList().Length ?? 0;
    public static long RaisedTotal => Interlocked.Read(ref _raised);
    static long _raised;
}

public sealed class Cmd : ICommand
{
    readonly Action<object?> _run; readonly Func<object?, bool>? _can;
    readonly string _what;
    /// `what` is filled by the compiler with the source text of the lambda: it names the command in the journal («команда: () => ConnectSelected()») when it is slow or the window freezes in it.
    public Cmd(Action run, [System.Runtime.CompilerServices.CallerArgumentExpression("run")] string? what = null) { _run = _ => run(); _what = Short(what); }
    public Cmd(Action<object?> run, Func<object?, bool>? can = null, [System.Runtime.CompilerServices.CallerArgumentExpression("run")] string? what = null) { _run = run; _can = can; _what = Short(what); }
    public static Cmd Async(Func<Task> f, Action<Exception>? onError = null, [System.Runtime.CompilerServices.CallerArgumentExpression("f")] string? what = null) =>
        new(_ => { _ = Run(f, onError); }, null, what);
    static string Short(string? s) { s = System.Text.RegularExpressions.Regex.Replace(s ?? "?", @"\s+", " ").Trim(); return s.Length > 70 ? s[..70] + "…" : s; }
    static async Task Run(Func<Task> f, Action<Exception>? onError) { try { await f(); } catch (Exception e) { onError?.Invoke(e); } }
    public event EventHandler? CanExecuteChanged;
    public bool CanExecute(object? p) => _can?.Invoke(p) ?? true;
    public void Execute(object? p) { using var _ = Kvn.Domain.Tracing.Begin("команда", _what); _run(p); }
    public void Raise() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}

/// A page view model that can close its own page (after Connect, Delete): the host fills `RequestClose` when it opens the page.
public interface IClosable { Action? RequestClose { get; set; } }

public interface IDialogs
{
    Task<bool> Confirm(string title, string text, string ok);
    /// The same question with words of its own on the second button.
    Task<bool> Confirm(string title, string text, string ok, string other) => Confirm(title, text, ok);
    Task<bool> Edit(string title, object vm, string ok);
    /// The big read-only window of a server or a subscription (fills most of the app window; the primary button copies `CopyText`).
    Task Details(DetailsVM vm);
}
