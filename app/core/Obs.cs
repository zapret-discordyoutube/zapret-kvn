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
        f = v; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n)); return true;
    }
    protected void Raise([CallerMemberName] string? n = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
    protected void Raise(params string[] names) { foreach (var n in names) Raise(n); }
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
    Task<bool> Edit(string title, object vm, string ok);
    /// The big read-only window of a server or a subscription (fills most of the app window; the primary button copies `CopyText`).
    Task Details(DetailsVM vm);
}
