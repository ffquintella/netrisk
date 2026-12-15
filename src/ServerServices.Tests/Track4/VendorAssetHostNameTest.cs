using DAL.Entities;
using ServerServices.Integrations;
using Xunit;

namespace ServerServices.Tests.Track4;

/// <summary>A host imported from a vendor is named by its FQDN, never by the vendor's own asset id.</summary>
public class VendorAssetHostNameTest
{
    private const string Uuid = "006588d0-13b7-4d53-b0c3-0d229737fa6c";

    private static VendorAssetIdentity Asset(string? display, params string[] fqdns) =>
        new(Uuid, display, display is null ? [] : [display], fqdns, [], [], null, []);

    [Fact]
    public void NewHost_UsesFqdn_WhenTheDisplayNameIsTheVendorId()
    {
        var host = VendorAssetHosts.NewHost(Asset(Uuid, "catbo1fpr0001.fgv.br"), "Tenable", null);

        Assert.Equal("catbo1fpr0001.fgv.br", host.HostName);
        Assert.Equal(Uuid, host.ExternalId);
    }

    [Fact]
    public void NewHost_PrefersFqdn_OverAShortHostname()
    {
        var host = VendorAssetHosts.NewHost(Asset("catbo1fpr0001", "catbo1fpr0001.fgv.br"), "Tenable", null);
        Assert.Equal("catbo1fpr0001.fgv.br", host.HostName);
    }

    [Fact]
    public void NewHost_FallsBackToTheVendorId_WhenNothingElseIsKnown()
    {
        var host = VendorAssetHosts.NewHost(Asset(null), "Tenable", null);
        Assert.Equal(Uuid, host.HostName);
    }

    [Fact]
    public void Refresh_RenamesAHostStillNamedAfterTheVendorId()
    {
        var host = new Host { HostName = Uuid, ExternalId = Uuid, ExternalProvider = "Tenable" };

        VendorAssetHosts.Refresh(host, Asset(Uuid, "catbo1fpr0001.fgv.br"), "Tenable");

        Assert.Equal("catbo1fpr0001.fgv.br", host.HostName);
    }

    [Fact]
    public void Refresh_KeepsANameAPersonTyped()
    {
        var host = new Host { HostName = "servidor-arquivos", ExternalId = Uuid, ExternalProvider = "Tenable" };

        VendorAssetHosts.Refresh(host, Asset(Uuid, "catbo1fpr0001.fgv.br"), "Tenable");

        Assert.Equal("servidor-arquivos", host.HostName);
    }
}
