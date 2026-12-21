using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using GUIClient.Models.Dashboard;
using GUIClient.Tests.Tools.RiskIndex;
using GUIClient.Tools.Dashboard;
using Model.Authentication;
using Model.Layouts;
using NSubstitute;
using C = GUIClient.Tools.Dashboard.DashboardPanelCatalog;
using LayoutCodes = Model.Layouts.DashboardLayoutRules;

namespace GUIClient.Tests.Tools.Dashboard;

/// <summary>
/// A customise mode over a real <see cref="DashboardHost"/>, the real English resource text, a substitute
/// <see cref="IDashboardLayoutsService"/> and a confirmation the test answers. Only the four module panels have a view
/// here; the fixture treats every other type as one this version cannot draw, to exercise that card.
/// </summary>
internal sealed class CustomisationFixture : IDisposable
{
    public static readonly IReadOnlySet<string> Renderable =
        new HashSet<string>([C.RisksOverTime, C.VulnerabilitiesStats, C.RisksPanel, C.VulnerabilitiesSla], StringComparer.Ordinal);

    public static readonly DateTime SavedAt = new(2026, 12, 1, 9, 0, 0, DateTimeKind.Utc);

    public CustomisationFixture()
    {
        Host = new DashboardHost(new DashboardHostOptions
        {
            Text = RiskIndexTestText.English,
            Culture = CultureInfo.InvariantCulture,
            Clock = Clock,
            CreateContent = Create
        });
        Customisation = new DashboardCustomisation(Host, new DashboardCustomisationOptions
        {
            Layouts = Layouts,
            Text = RiskIndexTestText.English,
            Culture = CultureInfo.InvariantCulture,
            CanRender = Renderable.Contains,
            Confirm = (title, message) =>
            {
                Questions.Add((title, message));
                return Task.FromResult(Answer);
            },
            ReportFailure = (what, ex) => Failures.Add((what, ex))
        });
        Customisation.FocusRequested += (_, request) => Focus.Add(request);
        NoLayout();
        SavesAs(revision: 1);
        NoOrganisationDefault();
        Reach(0);
        SavesDefaultAs(revision: 1);
    }

    public DashboardClock Clock { get; } = new();

    public DashboardHost Host { get; }

    public DashboardCustomisation Customisation { get; }

    public IDashboardLayoutsService Layouts { get; } = Substitute.For<IDashboardLayoutsService>();

    /// <summary>What the confirmation answers.</summary>
    public bool Answer { get; set; } = true;

    public List<(string Title, string Message)> Questions { get; } = [];

    public List<(string What, Exception Failure)> Failures { get; } = [];

    public List<DashboardFocusRequest> Focus { get; } = [];

    /// <summary>Every save request the service received, in order.</summary>
    public List<DashboardLayoutSaveRequest> Saves { get; } = [];

    /// <summary>The latest content created for each panel id.</summary>
    public Dictionary<string, FakePanelContent> Contents { get; } = new(StringComparer.Ordinal);

    public static string E(string key) => RiskIndexTestText.English(key) ?? throw new InvalidOperationException($"No English text for {key}.");

    public static DashboardLayoutDto Dto(int revision, params DashboardPanel[] panels) =>
        new(LayoutCodes.MainKey, DashboardLayout.CurrentSchema, revision, SavedAt,
            panels.Select(DashboardLayoutConversion.ToDto).ToList());

    public void NoLayout() => Layouts.GetAsync(Arg.Any<string>()).Returns(Task.FromResult(DashboardLayoutLookup.None));

    public void Saved(int revision, params DashboardPanel[] panels) => Saved(Dto(revision, panels));

    public void Saved(DashboardLayoutDto dto) =>
        Layouts.GetAsync(Arg.Any<string>()).Returns(Task.FromResult(DashboardLayoutLookup.Found(dto)));

    /// <summary>Every save succeeds and comes back as stored with <paramref name="revision"/>.</summary>
    public void SavesAs(int revision) =>
        Layouts.SaveAsync(Arg.Any<DashboardLayoutSaveRequest>(), Arg.Any<string>()).Returns(call =>
        {
            var request = call.Arg<DashboardLayoutSaveRequest>();
            Saves.Add(request);
            return Task.FromResult(new DashboardLayoutDto(LayoutCodes.MainKey, request.Schema, revision, SavedAt, request.Panels));
        });

    public void SavesFail(Exception failure) =>
        Layouts.SaveAsync(Arg.Any<DashboardLayoutSaveRequest>(), Arg.Any<string>()).Returns(call =>
        {
            Saves.Add(call.Arg<DashboardLayoutSaveRequest>());
            return Task.FromException<DashboardLayoutDto>(failure);
        });

    // --- T460: the organisation default ---------------------------------------------------------------------------

    /// <summary>Every organisation default the service was asked to store, in order.</summary>
    public List<DashboardLayoutSaveRequest> DefaultSaves { get; } = [];

    public void NoOrganisationDefault() =>
        Layouts.GetDefaultAsync(Arg.Any<string>()).Returns(Task.FromResult(DashboardLayoutLookup.None));

    public void OrganisationDefault(int revision, params DashboardPanel[] panels) =>
        Layouts.GetDefaultAsync(Arg.Any<string>()).Returns(Task.FromResult(DashboardLayoutLookup.Found(Dto(revision, panels))));

    public void Reach(int users) =>
        Layouts.GetDefaultReachAsync(Arg.Any<string>()).Returns(Task.FromResult(new DashboardDefaultLayoutReach(users)));

    public void SavesDefaultAs(int revision) =>
        Layouts.SaveDefaultAsync(Arg.Any<DashboardLayoutSaveRequest>(), Arg.Any<string>()).Returns(call =>
        {
            var request = call.Arg<DashboardLayoutSaveRequest>();
            DefaultSaves.Add(request);
            return Task.FromResult(new DashboardLayoutDto(LayoutCodes.MainKey, request.Schema, revision, SavedAt, request.Panels));
        });

    public void DefaultSavesFail(Exception failure) =>
        Layouts.SaveDefaultAsync(Arg.Any<DashboardLayoutSaveRequest>(), Arg.Any<string>()).Returns(call =>
        {
            DefaultSaves.Add(call.Arg<DashboardLayoutSaveRequest>());
            return Task.FromException<DashboardLayoutDto>(failure);
        });

    public async Task StartEditingAsync(AuthenticatedUserInfo user)
    {
        await Customisation.StartAsync(user);
        await Customisation.BeginEditAsync();
    }

    public IReadOnlyList<string> Ids() => Host.Slots.Select(s => s.Id).ToList();

    public DashboardPanelSlot Slot(string id) => Host.Slots.Single(s => s.Id == id);

    public void Dispose()
    {
        Customisation.Dispose();
        Host.Dispose();
    }

    private IDashboardPanelContent? Create(DashboardPanel panel, DashboardPanelDescriptor descriptor)
    {
        if (!Renderable.Contains(panel.Type)) return null;
        var content = new FakePanelContent();
        Contents[panel.Id] = content;
        return content;
    }
}
