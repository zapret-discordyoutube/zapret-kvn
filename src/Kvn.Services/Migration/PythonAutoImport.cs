namespace Kvn.Services.Migration;

/// What the new app does about an old (Python) app's data when it starts (owner 2026-12-02: "force-update without a bridge while preserving all subscriptions and keys": the person must not have to do anything).
/// A pure decision over what was found, so it is tested alone on the real state files:
///  - the library of the new app is NOT empty: nothing is imported (the person already has servers here; the opt-in banner/page stay for them);
///  - copies are looked at newest first. The first one that is readable without a password and holds subscriptions or servers is imported (an older copy that is empty of both is passed over; if no copy holds any, the settings of the newest are imported);
///  - the first one that is protected by a data password (`XFENC1`), or cannot be read right now (locked, damaged), is NOT passed over for an older copy: the existing opt-in banner is offered (the password is asked for there), nothing is lost silently;
///  - nothing found, or the found states hold no subscription and no server: nothing.
/// The old data is only ever READ: nothing of it is changed or deleted.
public enum AutoImportAction { Nothing, Import, Offer }

public sealed record AutoImportDecision(AutoImportAction Action, PythonReadResult? Read = null, string Path = "", string Why = "");

public static class PythonAutoImport
{
    /// `read` reads one state file (the real reader in the app, with an empty password); candidates are in the order of `PythonDataFinder.Find` (newest first).
    public static AutoImportDecision Decide(bool libraryEmpty, IReadOnlyList<string> candidates, Func<string, PythonReadResult> read)
    {
        if (!libraryEmpty) return new(AutoImportAction.Nothing, Why: "в библиотеке уже есть серверы");
        if (candidates.Count == 0) return new(AutoImportAction.Nothing, Why: "прежнее приложение не найдено");
        AutoImportDecision? settingsOnly = null;
        foreach (var path in candidates)
        {
            var result = read(path);
            // the NEWEST copy decides: a protected or unreadable one is offered to the person (it is the one they use now, and an older copy must never be taken instead of it)
            if (result.Plan is not { } plan) return new(AutoImportAction.Offer, result, path, result.NeedsPassword ? "данные защищены паролем" : result.Error);
            if (plan.Subscriptions.Count + plan.Servers.Count > 0) return new(AutoImportAction.Import, result, path);   // the newest state that holds servers or subscriptions
            settingsOnly ??= new(AutoImportAction.Import, result, path, "в прежнем приложении нет ни подписок, ни серверов: переносятся только настройки");   // an empty copy is passed over for an older one that holds something
        }
        return settingsOnly ?? new(AutoImportAction.Nothing, Why: "в прежнем приложении ничего нет");
    }
}
