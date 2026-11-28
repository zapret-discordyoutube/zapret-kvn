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
    public Cmd(Action run) { _run = _ => run(); }
    public Cmd(Action<object?> run, Func<object?, bool>? can = null) { _run = run; _can = can; }
    public static Cmd Async(Func<Task> f, Action<Exception>? onError = null) =>
        new(_ => { _ = Run(f, onError); });
    static async Task Run(Func<Task> f, Action<Exception>? onError) { try { await f(); } catch (Exception e) { onError?.Invoke(e); } }
    public event EventHandler? CanExecuteChanged;
    public bool CanExecute(object? p) => _can?.Invoke(p) ?? true;
    public void Execute(object? p) => _run(p);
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
