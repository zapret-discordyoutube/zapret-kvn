using System.Diagnostics;
using System.Text;
namespace Kvn.Cores;

/// One core process: started inside the job object, output captured line by line (redacted) into a ring, exit observable as a Task.
public sealed class ManagedProcess : IAsyncDisposable
{
    readonly Process _process; readonly TaskCompletionSource<int> _exit = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public string Name { get; }
    public LogRing Log { get; } = new();
    public Task<int> Exited => _exit.Task;
    public event Action<string, string>? Line;   // (process name, redacted line)

    ManagedProcess(string name, Process process) { Name = name; _process = process; }

    public static ManagedProcess Start(string name, string exe, IEnumerable<string> args, string workingDirectory, JobObject job, SecretRedactor redactor, bool redirectStdin = false)
    {
        var psi = new ProcessStartInfo(exe)
        {
            WorkingDirectory = workingDirectory, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = redirectStdin,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
        var mp = new ManagedProcess(name, p);
        void OnData(object _, DataReceivedEventArgs e) { if (e.Data is null) return; var line = redactor.Redact(e.Data); mp.Log.Append(line); mp.Line?.Invoke(name, line); }
        p.OutputDataReceived += OnData; p.ErrorDataReceived += OnData;
        p.Exited += (_, _) => { try { mp._exit.TrySetResult(p.ExitCode); } catch { mp._exit.TrySetResult(-1); } };
        p.Start();
        try { job.Assign(p); } catch { try { p.Kill(true); } catch { } throw; }
        p.BeginOutputReadLine(); p.BeginErrorReadLine();
        return mp;
    }

    public async Task WriteLineAsync(string text) { await _process.StandardInput.WriteLineAsync(text); await _process.StandardInput.FlushAsync(); }

    /// Closing stdin is the graceful stop of helpers that read their config from it (Amnezia).
    public void CloseInput() { try { _process.StandardInput.Close(); } catch (Exception e) when (e is InvalidOperationException or IOException) { } }

    /// Kill the whole process tree and wait for the exit (cores have no graceful stop on Windows; the job object is the backstop).
    public async Task StopAsync(TimeSpan? wait = null)
    {
        if (!_exit.Task.IsCompleted) { try { _process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { } }
        await Task.WhenAny(_exit.Task, Task.Delay(wait ?? TimeSpan.FromSeconds(5)));
    }

    public async ValueTask DisposeAsync() { await StopAsync(); _process.Dispose(); }
}
