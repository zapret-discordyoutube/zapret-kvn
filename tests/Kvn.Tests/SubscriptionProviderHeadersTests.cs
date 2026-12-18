using Kvn.Services;
using Xunit;
namespace Kvn.Tests;

/// The provider headers as the standard documents them (https://www.happ.su/main/dev-docs/app-management, examples verbatim) and our bot's live
/// reply of 2026-12-13 (only `profile-title` and `profile-update-interval`).
public class SubscriptionProviderHeadersTests
{
    const string Current = "https://sub.example-provider.net/sub/3J3jrb4jfc";
    static SubscriptionMetadata P(params (string K, string V)[] h) => SubscriptionMetadata.Parse(h.ToDictionary(x => x.K, x => x.V), Current);

    [Fact]
    public void Our_bot_reply_moves_nothing_and_says_nothing()
    {
        var m = P(("profile-update-interval", "6"), ("profile-title", "base64:WmFwcmV0IFZQTiDCtyBIeXN0ZXJpYSAyIMK3INGC0LXRgdGC"));
        Assert.Equal("", m.MovedPermanentlyTo); Assert.Equal("", m.Announce); Assert.Equal("", m.FallbackUrl); Assert.Equal(6, m.ProviderIntervalHours);
    }

    /// A live reply of the vpnbot test person on 2026-12-15 (Hysteria 2 link, headers verbatim): the bot now sends the paid-until date only,
    /// it keeps no per-person traffic counter. The card must show the date and no traffic («—»), not a made-up «0 из 0».
    [Fact]
    public void Our_bot_reply_of_2026_12_15_has_the_date_and_no_traffic()
    {
        var m = P(("profile-update-interval", "6"), ("profile-title", "base64:WmFwcmV0IFZQTiDCtyBIeXN0ZXJpYSAyIMK3INGC0LXRgdGC"), ("subscription-userinfo", "expire=1798281005"));
        Assert.Equal(1798281005, m.Expire); Assert.Equal(0, m.Used); Assert.Equal(0, m.Total);
        var card = Kvn.Core.ServerMapper.From(new StoredSubscription { Id = "s", Name = "Zapret VPN", UsedBytes = m.Used, TotalBytes = m.Total, ExpiresAt = m.ExpiresAt }, 3);
        Assert.False(card.HasTraffic); Assert.Equal("—", card.Traffic);
        Assert.Equal("до " + m.ExpiresAt!.Value.ToString("dd.MM.yyyy"), card.Expires);
    }

    /// The vpnbot test person's live reply of 2026-12-18 (both links verbatim; vpnbot sends them since 2026-12-15, owner 2026-12-18 «Да добавь кнопки»):
    /// the card gets the «Поддержка» and «Личный кабинет» buttons. A subscription without the headers, or with a non-web link, gets none.
    [Fact]
    public void Our_bot_reply_of_2026_12_18_gives_the_support_and_cabinet_buttons()
    {
        var m = P(("profile-update-interval", "6"), ("subscription-userinfo", "expire=1798281005"), ("support-url", "https://telegram.me/zapretvpns_bot?start=subscription_app"), ("profile-web-page-url", "https://lk.zapret.moe"));
        var card = Kvn.Core.ServerMapper.From(new StoredSubscription { Id = "s", Name = "Zapret VPN", SupportUrl = m.SupportUrl, WebPageUrl = m.WebPageUrl, ExpiresAt = m.ExpiresAt }, 3);
        Assert.True(card.HasSupport); Assert.Equal("https://telegram.me/zapretvpns_bot?start=subscription_app", card.SupportUrl);
        Assert.True(card.HasWebPage); Assert.Equal("https://lk.zapret.moe", card.WebPageUrl);
        var none = Kvn.Core.ServerMapper.From(new StoredSubscription { Id = "s", Name = "Zapret VPN" }, 3);
        Assert.False(none.HasSupport); Assert.False(none.HasWebPage);
        var odd = Kvn.Core.ServerMapper.From(new StoredSubscription { Id = "s", Name = "x", SupportUrl = "tg://resolve?domain=x", WebPageUrl = "file:///C:/Windows" }, 1);
        Assert.False(odd.HasSupport); Assert.False(odd.HasWebPage);
    }

    [Fact]
    public void Documented_examples()
    {
        var m = P(("subscription-userinfo", "upload=0; download=2153701362; total=0; expire=1790951622"), ("announce", "base64:SGFwcCB0aGUgYmVzdCE="), ("support-url", "https://t.me/happ_chat"), ("fallback-url", "https://mynew-domain.com/3J3jrb4jfc"));
        Assert.Equal(2153701362, m.Used); Assert.Equal(1790951622, m.Expire); Assert.Equal("Happ the best!", m.Announce); Assert.Equal("https://t.me/happ_chat", m.SupportUrl); Assert.Equal("https://mynew-domain.com/3J3jrb4jfc", m.FallbackUrl);
    }

    [Fact]
    public void Moves_new_url_new_domain_and_the_old_header()
    {
        Assert.Equal("https://mynew-domain.com/3J3jrb4jfc", P(("new-url", "https://mynew-domain.com/3J3jrb4jfc")).MovedPermanentlyTo);
        Assert.Equal("https://mynew-domain.com/sub/3J3jrb4jfc", P(("new-domain", "mynew-domain.com")).MovedPermanentlyTo);
        Assert.Equal("https://other.example/sub/x", P(("moved-permanently-to", "https://other.example/sub/x")).MovedPermanentlyTo);
        Assert.Equal("", P(("new-url", "http://mynew-domain.com/3J3jrb4jfc")).MovedPermanentlyTo);
        Assert.Equal("", P(("new-url", Current)).MovedPermanentlyTo);
        Assert.Equal("", P(("new-domain", "evil.com/steal?x=")).MovedPermanentlyTo);
        var encoded = SubscriptionMetadata.Parse(new Dictionary<string, string> { ["new-domain"] = "n.example" }, "https://old.example/api/ab%2Fcd?format=raw");
        Assert.Equal("https://n.example/api/ab%2Fcd?format=raw", encoded.MovedPermanentlyTo);
    }
}
