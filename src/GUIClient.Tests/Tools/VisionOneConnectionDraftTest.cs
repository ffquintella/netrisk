using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using DAL.Entities;
using DAL.Enums;
using GUIClient.Tools;
using JetBrains.Annotations;
using Model.Integrations;
using Xunit;

namespace GUIClient.Tests.Tools;

/// <summary>
/// The Vision One editor's draft (T450, S40 §6.9, S61 §5.4). The server copies every editable field from what the
/// desktop sends, so an option this mapping drops is switched off by the next save of the form.
/// </summary>
[TestSubject(typeof(VisionOneConnectionDraft))]
public class VisionOneConnectionDraftTest
{
    /// <summary>The four options T450 puts on the form; the first three feed the risk index.</summary>
    internal static readonly string[] SyncOptionNames =
    [
        nameof(TrendMicroConnectionView.SyncPosture), nameof(TrendMicroConnectionView.SyncAttackSurfaceObjects),
        nameof(TrendMicroConnectionView.SyncWorkbenchAlerts), nameof(TrendMicroConnectionView.SyncCustomTags)
    ];

    public static TheoryData<string> SyncOptions() => new(SyncOptionNames);

    /// <summary>Every boolean the contract exposes that a save may change; <c>HasApiKey</c> is the server's report.</summary>
    internal static IReadOnlyList<PropertyInfo> EditableFlags() =>
        typeof(TrendMicroConnectionView).GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.PropertyType == typeof(bool) && p.CanWrite)
            .Where(p => p.Name != nameof(TrendMicroConnectionView.HasApiKey))
            .ToList();

    private static TrendMicroConnectionView StoredConnection() => new()
    {
        Id = 7,
        Name = "Tenant A",
        Region = "eu",
        BaseUrl = "https://api.example.com",
        HasApiKey = true,
        EntityId = 3,
        SyncIntervalHours = 12
    };

    [Fact]
    public void ANewConnectionLeavesEveryCreditOrPermissionGatedOptionOff()
    {
        var draft = VisionOneConnectionDraft.New();

        Assert.False(draft.SyncPosture);
        Assert.False(draft.SyncAttackSurfaceObjects);
        Assert.False(draft.SyncWorkbenchAlerts);
        Assert.False(draft.SyncCustomTags);
    }

    [Fact]
    public void ANewConnectionStartsWithTheInventoryDefaults()
    {
        var draft = VisionOneConnectionDraft.New();

        Assert.Equal(0, draft.Id);
        Assert.Equal("us", draft.Region);
        Assert.Equal(24, draft.SyncIntervalHours);
        Assert.True(draft.Enabled);
        Assert.True(draft.SyncVulnerabilities);
        Assert.True(draft.SyncRiskScores);
        Assert.Null(draft.EntityId);
        Assert.Equal(RestampPolicy.OnlyUnassigned, draft.EntityRestampPolicy);
    }

    [Fact]
    public void EachNewDraftIsItsOwnObject()
    {
        // The editor mutates the draft through bindings; a shared instance would leak one form's edits into the next.
        Assert.NotSame(VisionOneConnectionDraft.New(), VisionOneConnectionDraft.New());
    }

    [Theory]
    [MemberData(nameof(SyncOptions))]
    public void LoadingAConnectionCarriesEachSyncOptionOnItsOwn(string option)
    {
        var view = StoredConnection();
        typeof(TrendMicroConnectionView).GetProperty(option)!.SetValue(view, true);

        var draft = VisionOneConnectionDraft.FromView(view);

        // Only the option that was on is on: no two options are wired to the same column.
        foreach (var name in SyncOptionNames)
            Assert.Equal(name == option, (bool)typeof(TrendMicroConnection).GetProperty(name)!.GetValue(draft)!);
    }

    [Fact]
    public void LoadingAConnectionCarriesEveryEditableFlagBothWays()
    {
        var flags = EditableFlags();
        Assert.Contains(flags, p => p.Name == nameof(TrendMicroConnectionView.SyncPosture));

        foreach (var value in new[] { true, false })
        {
            var view = StoredConnection();
            foreach (var flag in flags) flag.SetValue(view, value);

            var draft = VisionOneConnectionDraft.FromView(view);

            foreach (var flag in flags)
            {
                var target = typeof(TrendMicroConnection).GetProperty(flag.Name);
                Assert.True(target != null, $"The connection entity has no '{flag.Name}', so a save cannot send it.");
                Assert.True(value == (bool)target!.GetValue(draft)!,
                    $"'{flag.Name}' set to {value} on the stored connection loads as {!value}, so a save would flip it.");
            }
        }
    }

    [Fact]
    public void LoadingAConnectionCarriesItsIdentityAndSchedule()
    {
        var draft = VisionOneConnectionDraft.FromView(StoredConnection());

        Assert.Equal(7, draft.Id);
        Assert.Equal("Tenant A", draft.Name);
        Assert.Equal("eu", draft.Region);
        Assert.Equal("https://api.example.com", draft.BaseUrl);
        Assert.Equal(3, draft.EntityId);
        Assert.Equal(12, draft.SyncIntervalHours);
    }

    [Fact]
    public void LoadingAConnectionKeepsItsRestampPolicy()
    {
        // Regression: the form has no control for it (T282), and the inline mapping did not carry it, so saving a
        // FollowMapping connection from the desktop reset it to OnlyUnassigned on the server.
        var view = StoredConnection();
        view.EntityRestampPolicy = RestampPolicy.FollowMapping;

        Assert.Equal(RestampPolicy.FollowMapping, VisionOneConnectionDraft.FromView(view).EntityRestampPolicy);
    }

    [Fact]
    public void LoadingAConnectionNeverCarriesACredential()
    {
        // The key is write-only: the stored connection only says one exists, and the draft must not invent one.
        var draft = VisionOneConnectionDraft.FromView(StoredConnection());

        Assert.Null(draft.EncryptedApiKey);
    }
}
