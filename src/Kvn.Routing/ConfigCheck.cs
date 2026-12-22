using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
namespace Kvn.Routing;

public sealed record ConfigRepair(string RepairedText, string Description, string? BackupPath = null)
{
    public string Notice(string sourceName) => $"{sourceName}: конфиг sing-box восстановлен автоматически — {Description}." + (BackupPath is not null ? $" Исходный текст сохранён в {Path.GetFileName(BackupPath)}." : "");
}

/// A config the core will not take, said in words (port of `engines/singbox/config_check.py`, `application/singbox_editor_check.py` and `singbox_config_recovery.py`). Without the check, the only sign of a bad
/// config was the core's own output ("FATAL[0000] decode config at ...") after which the process simply stopped.
public static class ConfigCheck
{
    static readonly Regex Ansi = new(@"\x1b?\[[0-9;]*m", RegexOptions.Compiled), UnknownField = new("(?<path>[\\w\\[\\]\\.]*?):?\\s*json: unknown field \\\"(?<field>[^\\\"]+)\\\"", RegexOptions.Compiled), DecodePrefix = new("^.*?decode config at [^:]*:\\s*", RegexOptions.Singleline | RegexOptions.Compiled);
    public const string NotRunPrefix = "Проверка конфигурации не выполнена";

    public static string StripAnsi(string text) => Ansi.Replace(text, "").Replace("\x1b", "");

    public static string Describe(string output)
    {
        var text = StripAnsi(output ?? "").Trim(); if (text.Length == 0) return "Ядро не приняло конфигурацию и не объяснило причину.";
        var first = Kvn.Import.LinkParser.SplitLines(text).First().Trim(); var body = DecodePrefix.Replace(first, "", 1).Trim(); if (body.Length == 0) body = first;
        if (Kvn.Domain.MissingCoreModule.Detect(Kvn.Import.LinkParser.SplitLines(text)) is { } missing) return missing;
        var m = UnknownField.Match(body);
        if (m.Success)
        {
            var field = m.Groups["field"].Value; var path = m.Groups["path"].Value.Trim('.', ' ');
            return $"Ядро не знает поле «{field}» {Location(path, field)}. Оно не входит в схему sing-box: уберите его из конфигурации или исправьте написание.";
        }
        return $"Ядро не приняло конфигурацию: {body}";
    }

    static string Location(string path, string field)
    {
        var trimmed = path; if (trimmed.EndsWith(field, StringComparison.Ordinal)) trimmed = trimmed[..^field.Length].Trim('.', ' ');
        return trimmed.Length == 0 ? "в корне конфигурации" : $"в «{trimmed}»";
    }

    /// Ask the core whether a configuration is fit (`sing-box check`). Returns (ok, explanation); a core that is missing or does not start is "not run", never a failure of the config.
    public static async Task<(bool Ok, string Message)> CheckFileAsync(string exe, string configPath, TimeSpan? timeout = null, CancellationToken ct = default)
    {
        try
        {
            var psi = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8, WorkingDirectory = Path.GetDirectoryName(exe)! };
            foreach (var a in new[] { "check", "-D", Path.GetDirectoryName(exe)!, "-c", configPath }) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi) ?? throw new IOException("не запустился"); var o = p.StandardOutput.ReadToEndAsync(ct); var e = p.StandardError.ReadToEndAsync(ct);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct); cts.CancelAfter(timeout ?? TimeSpan.FromSeconds(15));
            try { await p.WaitForExitAsync(cts.Token); } catch (OperationCanceledException) when (!ct.IsCancellationRequested) { try { p.Kill(true); } catch (InvalidOperationException) { } return (true, $"{NotRunPrefix}: ядро не ответило за 15 с"); }
            return p.ExitCode == 0 ? (true, "") : (false, Describe(await o + "\n" + await e));
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception) { return (true, $"{NotRunPrefix}: {ex.GetType().Name}: {ex.Message}"); }
    }

    /// "Check" on the routing pages asks the core itself about the SOURCE document the person is editing. App-owned launch mutations (the selected server in `proxy`, proxy inbounds, the Clash API port)
    /// are applied only at launch, so this validates the user's native JSON, not the runtime copy. Returns (level: success | error | warning, message).
    public static async Task<(string Level, string Message)> CheckTextAsync(string exe, string text, string runtimeDirectory, CancellationToken ct = default)
    {
        if (!File.Exists(exe)) return ("warning", $"{NotRunPrefix}: не найден sing-box.exe.");
        Directory.CreateDirectory(runtimeDirectory); var path = Path.Combine(runtimeDirectory, "singbox_editor_check_" + Guid.NewGuid().ToString("N")[..8] + ".json");
        await File.WriteAllTextAsync(path, text, new UTF8Encoding(false), ct);
        try
        {
            var (ok, message) = await CheckFileAsync(exe, path, ct: ct);
            if (ok && message.StartsWith(NotRunPrefix)) return ("warning", message);
            return ok ? ("success", "Ядро sing-box приняло конфиг (sing-box check).") : ("error", message);
        }
        finally { try { File.Delete(path); } catch (IOException) { } }
    }

    /// A config saved as a JSON string or a one-element array (a paste accident) is repaired; anything else is not.
    public static ConfigRepair? TryRepairText(string text)
    {
        JsonNode? payload; try { payload = JsonNode.Parse(text); } catch (JsonException) { return null; }
        var changes = new List<string>();
        if (payload is JsonValue v && v.TryGetValue<string>(out var inner)) { try { payload = JsonNode.Parse(inner); } catch (JsonException) { return null; } changes.Add("убраны внешние кавычки и экранирование"); }
        if (payload is JsonArray a) { if (a.Count != 1 || a[0] is not JsonObject) return null; payload = a[0]!.DeepClone(); changes.Add("убраны внешние квадратные скобки"); }
        if (payload is not JsonObject o || changes.Count == 0) return null;
        return new ConfigRepair(RouteDocument.Dump(o), string.Join("; ", changes));
    }

    /// Repairs the file in place, keeping the original text in `<name>.invalid.bak` (never overwriting an existing backup).
    public static ConfigRepair? RepairFile(string path, string text)
    {
        var repair = TryRepairText(text); if (repair is null) return null; string? backup = null;
        for (int i = 0; i < 1000 && backup is null; i++)
        {
            var candidate = path + (i == 0 ? ".invalid.bak" : $".invalid.{i}.bak");
            try { using var fs = new FileStream(candidate, FileMode.CreateNew); using var w = new StreamWriter(fs, new UTF8Encoding(false)); w.Write(text); backup = candidate; } catch (IOException) when (File.Exists(candidate)) { }
        }
        if (backup is null) throw new IOException($"Не удалось подобрать имя резервной копии для {Path.GetFileName(path)}");
        var tmp = Path.Combine(Path.GetDirectoryName(path)!, $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
        try { File.WriteAllText(tmp, repair.RepairedText, new UTF8Encoding(false)); File.Move(tmp, path, true); } finally { try { File.Delete(tmp); } catch (IOException) { } }
        return repair with { BackupPath = backup };
    }
}
