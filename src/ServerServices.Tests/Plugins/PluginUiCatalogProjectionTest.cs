using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using DAL.Entities;
using DAL.Enums;
using JetBrains.Annotations;
using Model.Findings;
using Model.Plugins;
using NSubstitute;
using ServerServices.Plugins.Approval;
using ServerServices.Plugins.Extensions;
using ServerServices.Plugins.Manifest;
using Xunit;

namespace ServerServices.Tests.Plugins;

/// <summary>
/// T615 (S79 D4.4, D4.5): what one user sees of the installed plugins, through the real approvals and the real service. A
/// user holds every module unless a test says otherwise, so each hidden item has one reason.
/// </summary>
[TestSubject(typeof(PluginUiCatalogProjection))]
public class PluginUiCatalogProjectionTest
{
    private readonly PluginExtensionTestKit _kit = new();

    private static readonly string[] AllWindows = ["board", "host-detail", "incidents"];

    private async Task<PluginUiCatalogView> SeenByAnalystAsync(PluginExtensionTestKit? kit = null, string culture = "en-US")
    {
        (kit ?? _kit).Kit.ActAsGlobalUser(PluginDataTestKit.AllDataPermissions);
        return await (kit ?? _kit).CatalogAsync(culture);
    }

    private static string[] WindowIds(PluginUiCatalogView catalog) => catalog.Windows.Select(w => w.WindowId).ToArray();

    [Fact]
    public async Task AUserWithEveryModuleSeesWhatWasGranted()
    {
        await _kit.GrantAllButAsync();

        var catalog = await SeenByAnalystAsync();

        Assert.Equal(AllWindows, WindowIds(catalog));
        Assert.Equal(["board", "incidents", "guarded"], catalog.Items.Select(i => i.ItemId));
        Assert.All(catalog.Items, i => Assert.Equal((PluginDataTestKit.PluginKey, PluginDataTestKit.PluginName), (i.PluginKey, i.PluginName)));
        var board = catalog.Windows[0];
        Assert.Equal((PluginUiWindowSize.Large, PluginUiPresentation.Auxiliary), (board.Size, board.Presentation));
        Assert.Equal(["intro", "filters", "table", "kpis", "open", "docs"], board.Components.Select(c => c.Id));
        Assert.Equal(("host-detail", "hostId"), (board.Components[2].RowAction!.WindowId, board.Components[2].RowAction!.Parameter));
        Assert.Equal(["a", "b"], board.Components[1].Fields[1].Options.Select(o => o.Value));
        Assert.Equal(PluginUiPresentation.Modal, catalog.Windows[1].Presentation);
        Assert.Equal(PluginUiChartKind.Line, catalog.Windows[2].Components[0].Chart);
    }

    /// <summary>The desktop asks for a face before a window that reads incidents, and before no other.</summary>
    [Fact]
    public async Task OnlyAWindowThatReadsIncidentsSaysSo()
    {
        await _kit.GrantAllButAsync();

        Assert.Equal(["incidents"], (await SeenByAnalystAsync()).Windows.Where(w => w.ReadsIncidents).Select(w => w.WindowId));
    }

    [Fact]
    public async Task HiddenWhenTheWindowIsNotGranted()
    {
        await _kit.Kit.GrantAsync(
            (PluginCapabilityIds.UiWindows, new PluginCapabilityParameters { Windows = ["board"] }),
            (PluginCapabilityIds.UiNavigation, null), (PluginCapabilityIds.HostsRead, null),
            (PluginCapabilityIds.RisksRead, null), (PluginCapabilityIds.IncidentsRead, null));

        var catalog = await SeenByAnalystAsync();

        Assert.Equal(["board"], WindowIds(catalog));
        Assert.DoesNotContain(catalog.Items, i => i.WindowId == "incidents");
        // The row would open a window the user is not offered, so it opens nothing.
        Assert.Null(catalog.Windows[0].Components.Single(c => c.Id == "table").RowAction);
    }

    [Fact]
    public async Task AnItemThatIsNotGrantedIsHiddenAndItsWindowIsNot()
    {
        await _kit.Kit.GrantAsync(
            (PluginCapabilityIds.UiNavigation, new PluginCapabilityParameters { Items = ["incidents"] }),
            (PluginCapabilityIds.HostsRead, null), (PluginCapabilityIds.RisksRead, null), (PluginCapabilityIds.IncidentsRead, null));

        var catalog = await SeenByAnalystAsync();

        Assert.Equal(["incidents"], catalog.Items.Select(i => i.ItemId));
        Assert.Contains("board", WindowIds(catalog));
    }

    [Fact]
    public async Task WithoutTheNavigationGrantThereIsNoItem()
    {
        await _kit.GrantAllButAsync(PluginCapabilityIds.UiNavigation);

        Assert.Empty((await SeenByAnalystAsync()).Items);
    }

    [Fact]
    public async Task HiddenWhenTheUserLacksTheModule()
    {
        await _kit.GrantAllButAsync();
        _kit.Kit.ActAsGlobalUser("hosts", "incident_management");

        var catalog = await _kit.CatalogAsync();

        // The board also reads risks; the host window does not.
        Assert.Equal(["host-detail", "incidents"], WindowIds(catalog));
        Assert.Equal(["incidents"], catalog.Items.Select(i => i.ItemId));
    }

    [Fact]
    public async Task AnAdministratorHoldsEveryModule()
    {
        await _kit.GrantAllButAsync();
        _kit.Kit.Accessor.ActAs(new Claim(ClaimTypes.Role, "Admin"));

        Assert.Equal(AllWindows, WindowIds(await _kit.CatalogAsync()));
    }

    [Fact]
    public async Task HiddenWhenThePluginIsDisabled()
    {
        await _kit.GrantAllButAsync();
        _kit.Kit.Plugins.PluginIsEnabledAsync(PluginDataTestKit.PluginName).Returns(false);

        Assert.Empty((await SeenByAnalystAsync()).Windows);
    }

    [Fact]
    public async Task HiddenWhenTheBindingIsBroken()
    {
        await _kit.GrantAllButAsync();
        await _kit.Kit.Approvals.MarkBindingBrokenAsync(_kit.Kit.InstallationId, "a test changed the files");

        var catalog = await SeenByAnalystAsync();

        Assert.Empty(catalog.Windows);
        Assert.Empty(catalog.Items);
    }

    [Fact]
    public async Task HiddenWhenThePluginIsRevoked()
    {
        await _kit.GrantAllButAsync();
        await _kit.Kit.Approvals.RevokeAsync(_kit.Kit.InstallationId, PluginRevokeRequest.All, PluginApprovalActor.System);

        Assert.Empty((await SeenByAnalystAsync()).Windows);
    }

    [Fact]
    public async Task AComponentWithAnUngrantedSourceIsOmitted()
    {
        await _kit.GrantAllButAsync(PluginCapabilityIds.RisksRead);
        // Nobody needs the risks module for a window that no longer reads risks.
        _kit.Kit.ActAsGlobalUser("hosts");

        var board = (await _kit.CatalogAsync()).Windows.Single(w => w.WindowId == "board");

        Assert.DoesNotContain(board.Components, c => c.Id == "kpis");
        Assert.Contains(board.Components, c => c.Id == "table");
    }

    [Fact]
    public async Task AWindowLeftWithNoDataIsHidden()
    {
        await _kit.GrantAllButAsync(PluginCapabilityIds.IncidentsRead);

        // "words" never had any; "incidents" lost its only source.
        Assert.Equal(["board", "host-detail"], WindowIds(await SeenByAnalystAsync()));
    }

    /// <summary>One value would answer two questions; the reader accepts it, so an approved manifest may carry it.</summary>
    [Fact]
    public async Task AWindowWithAnAmbiguousFilterIsHidden()
    {
        await _kit.GrantAllButAsync();

        Assert.DoesNotContain("twins", WindowIds(await SeenByAnalystAsync()));
    }

    [Fact]
    public async Task ALinkToAHostThatIsNotGrantedIsOmitted()
    {
        await _kit.Kit.GrantAsync(
            (PluginCapabilityIds.UiWindows, new PluginCapabilityParameters { LinkHosts = ["docs.example.com"] }),
            (PluginCapabilityIds.HostsRead, null), (PluginCapabilityIds.RisksRead, null));

        var board = (await SeenByAnalystAsync()).Windows.Single(w => w.WindowId == "board");

        Assert.Equal(["docs"], board.Components.Where(c => c.Kind == PluginUiComponentKind.Link).Select(c => c.Id));
        Assert.Equal(["docs.example.com"], board.LinkHosts);
    }

    /// <summary>D2.9: a plugin with no manifest has no installation, whatever it calls itself or implements.</summary>
    [Fact]
    public async Task ALegacyPluginContributesNothing()
    {
        var catalog = await SeenByAnalystAsync();

        Assert.Empty(catalog.Items);
        Assert.Empty(catalog.Windows);
        await _kit.Kit.Plugins.DidNotReceive().CreateUiExtensionAsync(Arg.Any<string>(), Arg.Any<string>());
    }

    [Fact]
    public async Task ALabelOverTheCapIsTruncated()
    {
        var kit = new PluginExtensionTestKit(label: new string('x', 200));
        await kit.GrantAllButAsync();

        var label = (await SeenByAnalystAsync(kit)).Items[0].Label;

        Assert.Equal(PluginManifestReader.LabelCap, label.Length);
        Assert.EndsWith("…", label);
    }

    [Fact]
    public async Task ABidiOverrideInALabelIsRemoved()
    {
        var kit = new PluginExtensionTestKit(label: "Bo\\u202Eard");
        await kit.GrantAllButAsync();

        Assert.Equal("Board", (await SeenByAnalystAsync(kit)).Items[0].Label);
    }

    [Fact]
    public async Task AnIconOutsideTheAllowlistFallsBack()
    {
        await _kit.GrantAllButAsync();

        var items = (await SeenByAnalystAsync()).Items;

        Assert.Equal("ViewDashboard", items.Single(i => i.ItemId == "board").Icon);
        Assert.Equal("Puzzle", items.Single(i => i.ItemId == "guarded").Icon);
    }

    /// <summary>The incidents item asks for the shield the host's own module uses.</summary>
    [Fact]
    public async Task AHostIconIsRefused()
    {
        await _kit.GrantAllButAsync();

        Assert.Equal("Puzzle", (await SeenByAnalystAsync()).Items.Single(i => i.ItemId == "incidents").Icon);
    }

    /// <summary>A narrowing only: a key the user lacks drops the item, and so does one this host does not know, for everybody.</summary>
    [Theory]
    [InlineData("incident_management", false)]
    [InlineData("no_such_permission", true)]
    public async Task AnItemWhoseRequiredPermissionIsMissingIsDropped(string permission, bool administrator)
    {
        var kit = new PluginExtensionTestKit(permission: permission);
        await kit.GrantAllButAsync();
        if (administrator) kit.Kit.Accessor.ActAs(new Claim(ClaimTypes.Role, "Admin"));
        else kit.Kit.ActAsGlobalUser("hosts", "riskmanagement");

        var catalog = await kit.CatalogAsync();

        Assert.Contains("board", WindowIds(catalog));
        Assert.DoesNotContain(catalog.Items, i => i.ItemId == "guarded");
    }

    [Theory]
    [InlineData("pt-BR", "Painel", "Quadro")]
    [InlineData("es-MX", "Tablero", "Board")]
    [InlineData("fr-FR", "Board of hosts", "Board")]
    public async Task TheTextsAreInTheCallersCulture(string culture, string label, string title)
    {
        await _kit.GrantAllButAsync();

        var catalog = await SeenByAnalystAsync(culture: culture);

        Assert.Equal((label, title), (catalog.Items[0].Label, catalog.Windows[0].Title));
    }

    /// <summary>Behind the endpoint's own refusal: neither a token nor no caller at all has a catalogue.</summary>
    [Fact]
    public async Task OnlyAPersonHasACatalogue()
    {
        await _kit.GrantAllButAsync();
        _kit.Kit.Accessor.HttpContext = new Microsoft.AspNetCore.Http.DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim(ClaimTypes.Sid, "1"), new Claim(ClaimTypes.Role, "Admin")], ApiTokenClaims.SchemeName))
        };
        Assert.Empty((await _kit.CatalogAsync()).Windows);

        _kit.Kit.Accessor.ActAsNobody();
        Assert.Empty((await _kit.CatalogAsync()).Windows);
    }

    /// <summary>One row that does not read is one plugin missing, not an empty bar for everybody.</summary>
    [Fact]
    public async Task AnInstallationWhoseManifestDoesNotReadDoesNotHideTheOthers()
    {
        await _kit.GrantAllButAsync();
        _kit.Kit.Change(db => db.PluginGrantEvents.Add(new PluginGrantEvent
        {
            PluginKey = "example.other", Event = PluginGrantEventKind.Registered, Actor = "a test", CreatedAt = DateTime.UtcNow,
            PluginInstallation = new PluginInstallation
            {
                PluginKey = "example.other", PluginName = "AnotherExamplePlugin", PluginVersion = "1.0.0", ManifestJson = "{ not json",
                ManifestSha256 = new string('B', 64), PackageSha256 = new string('B', 64), State = PluginInstallationState.Approved,
                InstallDirectory = "other", CallerSalt = new string('b', 64), CreatedAt = DateTime.UtcNow
            }
        }));

        Assert.Equal(AllWindows, WindowIds(await SeenByAnalystAsync()));
        Assert.Contains(_kit.Kit.LogEvents, e => e.RenderMessage().Contains("stored manifest does not read", StringComparison.Ordinal));
    }

    /// <summary>The desktop's enumerations are the SDK's, value for value: they travel as numbers.</summary>
    [Fact]
    public void TheDesktopsVocabularyIsTheSdks()
    {
        Same<PluginUiComponentKind, Contracts.Extensions.PluginComponentKind>();
        Same<PluginUiFormat, Contracts.Extensions.PluginValueFormat>();
        Same<PluginUiTone, Contracts.Extensions.PluginTone>();
        Same<PluginUiChartKind, Contracts.Extensions.PluginChartKind>();
        Same<PluginUiFilterKind, Contracts.Extensions.PluginFilterKind>();

        static void Same<TModel, TSdk>() where TModel : struct, Enum where TSdk : struct, Enum =>
            Assert.Equal(Enum.GetValues<TSdk>().Select(v => (v.ToString(), Convert.ToInt32(v))),
                Enum.GetValues<TModel>().Select(v => (v.ToString(), Convert.ToInt32(v))));
    }
}
