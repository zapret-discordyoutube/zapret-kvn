using Kvn.Services;
namespace Kvn.Core;

/// A tapped link (`QuickLink`): `zapretkvn://…`, an add link of another client or a server link. Nothing is added and the VPN is not stopped without the person's word in a window.
public sealed partial class MainVM
{
    static readonly Dictionary<string, string> LinkPages = new()
    {
        ["home"] = "dashboard", ["subscriptions"] = "servers/subs", ["servers"] = "servers/list", ["services"] = "servers/services", ["routing"] = "routing/rules", ["devices"] = "devices",
        ["masking"] = "masking", ["diagnostics"] = "diag", ["updates"] = "updates", ["settings"] = "settings/general",
    };

    /// The installed copy answers to the links (an update by files runs no installer, so the program looks at every start); a portable or a development copy registers nothing.
    void RegisterLinks(string appDirectory)
    {
        try
        {
            if (Kvn.Swap.AppSwap.RootOf(appDirectory) is not { } root || !Kvn.Swap.LinkSchemes.IsInstalled(root)) return;
            var written = Kvn.Swap.LinkSchemes.Register(root); if (written.Count > 0) _post(() => Log("INFO", "app", "Ссылки, которые открывает программа: " + string.Join(", ", written)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { _post(() => Log("WARN", "app", "Быстрые ссылки не записаны в систему: " + e.Message)); }
    }

    public async Task OpenLinkAsync(string? text)
    {
        var link = QuickLink.Parse(text); Log("INFO", "app", $"Открыта быстрая ссылка: {link.GetType().Name}");   // the link itself carries a personal key: never in the journal
        switch (link)
        {
            case QuickLink.Import i: Navigate?.Invoke("servers/subs"); await OfferSubscription(i.Url, i.Name ?? "", "Добавить подписку по ссылке"); break;
            case QuickLink.Raw r: if (!await PasteAsync(r.Text)) ShowToast("В этой ссылке нет ни подписки, ни сервера"); break;
            case QuickLink.Connect: ConnectByLink(); break;
            case QuickLink.Disconnect: await DisconnectByLink(); break;
            case QuickLink.Toggle: if (_state == ConnState.Off) ConnectByLink(); else await DisconnectByLink(); break;
            case QuickLink.Update: Navigate?.Invoke("servers/subs"); if (Subs.Count == 0) ShowToast("Подписок для обновления нет"); else if (!SubBusy) UpdateAllCmd.Execute(null); break;
            case QuickLink.Open o: Navigate?.Invoke(LinkPages[o.Page]); break;
            default: ShowToast("Эту ссылку программа не понимает"); break;
        }
    }

    void ConnectByLink() { if (_state == ConnState.Off) ConnectCmd.Execute(null); else ShowToast("VPN уже включён"); }
    async Task DisconnectByLink()
    {
        if (_state == ConnState.Off) { ShowToast("VPN уже отключён"); return; }
        if (await Dialogs!.Confirm("Отключить VPN?", "Об этом просит ссылка из другой программы или с сайта.", "Отключить") && _state != ConnState.Off) ConnectCmd.Execute(null);
    }

    /// The add window for a subscription address; one that is stored already is not offered again (the name after «#» makes no other link of it).
    async Task OfferSubscription(string url, string name, string title)
    {
        if (_lib.State.Subscriptions.FirstOrDefault(x => LinkDevices.SameLink(x.Url, url)) is { } stored) { ShowToast($"Эта подписка уже добавлена: «{stored.Name}»"); return; }
        await AddSubscriptionFlow(new SubVM { Url = url, Name = name }, title);
    }
}
