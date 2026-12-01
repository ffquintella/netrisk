using System;
using System.Collections.Generic;
using System.Linq;
using System.Xml.Linq;
using GUIClient.Tests.Resources;
using GUIClient.Tools;
using JetBrains.Annotations;
using Model.Secrets;
using Xunit;

namespace GUIClient.Tests.Tools;

/// <summary>
/// T418: the FerroGate registration helper on the vault connection editor. It shows only for a saved
/// connection whose machine-identity toggle is on, lists the server's values verbatim in the order an
/// administrator uses them, and every key it computes exists in the three resource files.
/// </summary>
[TestSubject(typeof(FerroGateRegistrationPanel))]
public class FerroGateRegistrationPanelTest
{
    private static readonly Func<string, string> Text = key => $"[{key}]";

    private static PluginFieldState Toggle(string key, string value) =>
        Assert.Single(PluginFieldState.Build(
            [new VaultFieldSpecView { Key = key, Label = "Toggle", Kind = VaultFieldKind.Toggle }],
            new Dictionary<string, string> { [key] = value }));

    private static FerroGateRegistrationGuide Guide(bool container = true) => new()
    {
        Supported = true,
        RunsInContainer = container,
        ExecutablePath = "/netrisk/API",
        Sha384 = new string('a', 96),
        Uid = 7070,
        HostCopyPath = container ? "/var/lib/ferrogate-registration/API-aaaaaaaaaaaa" : null,
        MachineId = "spiffe://ferrogate.prod/host/x",
        MachineIdSource = FerroGateMachineIdSource.AgentToken,
        HostScriptCommand = "sudo scripts/ops/mia-register-container.sh <container> --exe /netrisk/API --user 7070",
        ManualCommands = ["step one", "step two"],
        ApprovalScope = "any path",
        ResyncCommand = "sudo mia resync-allowlist --reload",
        DiagnoseCommand = "sudo mia allowlist-diagnose --exe x --uid 7070"
    };

    [Theory]
    [InlineData(5, "true", true)]
    [InlineData(5, "false", false)]
    [InlineData(0, "true", false)] // an unsaved draft: the server has no connection to answer for
    public void ShowsOnlyForASavedConnectionWithTheToggleOn(int id, string value, bool shown)
    {
        Assert.Equal(shown, FerroGateRegistrationPanel.IsRequested(id, [Toggle("machine_identity", value)]));
    }

    [Fact]
    public void AnotherPluginsToggleDoesNotShowIt()
    {
        Assert.False(FerroGateRegistrationPanel.IsRequested(5, [Toggle("something_else", "true")]));
        Assert.False(FerroGateRegistrationPanel.IsRequested(5, []));
    }

    [Fact]
    public void ListsTheServersValuesVerbatimInTheOrderTheyAreUsed()
    {
        var rows = FerroGateRegistrationPanel.Rows(Guide(), Text);

        Assert.Equal(
        [
            "spiffe://ferrogate.prod/host/x", "/netrisk/API", new string('a', 96), "7070",
            "/var/lib/ferrogate-registration/API-aaaaaaaaaaaa",
            "sudo scripts/ops/mia-register-container.sh <container> --exe /netrisk/API --user 7070",
            "step one", "step two", "any path", "sudo mia resync-allowlist --reload",
            "sudo mia allowlist-diagnose --exe x --uid 7070"
        ], rows.Select(r => r.Text));

        Assert.Equal("[FerroGateSha384Label]", rows[2].Label);
        Assert.Equal("[FerroGateManualStepLabel]", rows[6].Label);
    }

    [Fact]
    public void OnTheHostThereIsNoHostCopyRowAndUnknownsAreSaidNotInvented()
    {
        var guide = Guide(container: false);
        guide.Sha384 = null;
        guide.Uid = null;
        guide.MachineId = null;

        var rows = FerroGateRegistrationPanel.Rows(guide, Text);

        Assert.DoesNotContain(rows, r => r.Label == "[FerroGateHostCopyLabel]");
        Assert.Equal("[FerroGateValueUnknown]", rows[0].Text);
        Assert.Equal("[FerroGateValueUnknown]", rows[2].Text);
        Assert.Equal("[FerroGateValueUnknown]", rows[3].Text);
    }

    [Theory]
    [InlineData("pending", "FerroGateStatePending")]
    [InlineData("approved_not_applied", "FerroGateStateApprovedNotApplied")]
    [InlineData("denied", "FerroGateStateDenied")]
    [InlineData("not_eligible", "FerroGateStateNotEligible")]
    [InlineData("admitted", "FerroGateStateAdmitted")]
    [InlineData(null, "FerroGateStateUnknown")]
    [InlineData("something_new", "FerroGateStateUnknown")]
    public void EachStateHasItsOwnSentence(string? state, string key)
    {
        Assert.Equal(key, FerroGateRegistrationPanel.StateKey(state));
    }

    [Fact]
    public void TheStateNamesItsRequestAndAnUnsupportedHostSaysSo()
    {
        var guide = Guide();
        guide.RegistrationState = "pending";
        guide.RegistrationRequestId = "2b34fe79";

        Assert.Equal("pending 2b34fe79",
            FerroGateRegistrationPanel.StateText(guide, k => k == "FerroGateStatePending" ? "pending {0}" : k));

        guide.Supported = false;
        Assert.Equal("[FerroGateUnsupported]", FerroGateRegistrationPanel.StateText(guide, Text));
    }

    [Theory]
    [InlineData(FerroGateMachineIdSource.AgentToken, "FerroGateMachineIdFromAgent")]
    [InlineData(FerroGateMachineIdSource.Connection, "FerroGateMachineIdFromConnection")]
    [InlineData(FerroGateMachineIdSource.None, "FerroGateMachineIdUnknown")]
    public void SaysWhereTheMachineIdCameFrom(FerroGateMachineIdSource source, string key)
    {
        Assert.Equal(key, FerroGateRegistrationPanel.SourceKey(source));
    }

    /// <summary>The computed keys are invisible to LocalizationCoverageTest, which sees only literals.</summary>
    [Theory]
    [InlineData("Localization.resx")]
    [InlineData("Localization.en-US.resx")]
    [InlineData("Localization.pt-BR.resx")]
    public void EveryComputedKeyResolvesIn(string file)
    {
        var declared = XDocument.Load(EntityConfigurationSchema.ResourcePath(file)).Root!
            .Elements("data")
            .Select(d => d.Attribute("name")?.Value)
            .ToHashSet(StringComparer.Ordinal);

        var missing = FerroGateRegistrationPanel.ComputedKeys.Where(k => !declared.Contains(k)).ToList();

        Assert.True(missing.Count == 0, $"{file} does not declare: {string.Join(", ", missing)}");
    }
}
