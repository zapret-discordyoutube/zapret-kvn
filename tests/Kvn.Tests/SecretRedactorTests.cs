using Kvn.Cores;
using Xunit;
namespace Kvn.Tests;

public class SecretRedactorTests
{
    [Fact]
    public void A_refused_login_nobody_knows_is_hidden_too()
    {
        // the line of sing-box from the owner's PC on 2026-12-25, with another address, name and password
        var redactor = new SecretRedactor(); redactor.Add("Q2w3E4r5T6y7U8i9P2a3");
        const string line = "[3152127773 4ms] inbound/socks[lan-phones-in]: process connection from 192.168.1.34:57964: socks5: authentication failed, username=phone-Ab3dEf, password=";
        Assert.Equal(line + "***", redactor.Redact(line + "Zz9yX8abcdefghijkmnp")); Assert.Equal(line + "***", redactor.Redact(line + "Q2w3E4r5T6y7U8i9P2a3")); Assert.Equal(line + "***", redactor.Redact(line));
        Assert.Equal("dns: lookup password=1 example.org", redactor.Redact("dns: lookup password=1 example.org"));
    }
}
