using System.Collections.Generic;
using System.Linq;
using GUIClient.Tools.Connectors;
using JetBrains.Annotations;
using Model.Integrations;
using Xunit;
using static GUIClient.Tests.Tools.Connectors.ConnectorFixtures;

namespace GUIClient.Tests.Tools.Connectors;

/// <summary>
/// The connector editor built from a kind's declared fields (S2 §2.4; T30): what renders, what blocks a save, what is
/// sent, and when Test and Sync are allowed. It is the decision half of <c>ConnectorsViewModel</c>.
/// </summary>
[TestSubject(typeof(ConnectorEditor))]
public class ConnectorEditorTest
{
    private const string Typed = "sk-LIVE-9f8e7d6c5b4a";

    private static ConnectorEditor Existing(ConnectorKindView? kind = null, ConnectorConnectionView? connection = null) =>
        ConnectorEditor.ForExisting(kind ?? Kind(), connection ?? Connection(), English, Keys);

    [Fact]
    public void TheDeclaredFieldsSplitIntoSettingsAndSecretsInTheirDeclaredOrder()
    {
        var editor = ConnectorEditor.ForNew(Kind(), English, Keys);

        Assert.Equal(["base_url", "min_severity", "include_info", "tenant_url"], editor.Settings.Select(f => f.Key));
        Assert.Equal(["access_key", "secret_key"], editor.Secrets.Select(f => f.Key));
        Assert.True(editor.IsNew);
        Assert.True(editor.CanEditSettings);
    }

    [Fact]
    public void ANewConnectionStartsFromTheDeclaredDefaultsAndTheSuggestedInterval()
    {
        var editor = ConnectorEditor.ForNew(Kind(), English, Keys);

        Assert.Equal("1", editor.Settings.Single(f => f.Key == "min_severity").Value);
        Assert.Equal("https://cloud.tenable.com", editor.Settings.Single(f => f.Key == "base_url").Value);
        Assert.Equal(6, editor.SyncIntervalHours);
        Assert.True(editor.Enabled);
    }

    [Fact]
    public void AStoredConnectionLoadsItsSettingsAndOnlyWhetherEachSecretIsSet()
    {
        var editor = Existing();

        Assert.Equal("2", editor.Settings.Single(f => f.Key == "min_severity").Value);
        Assert.All(editor.Secrets, s => Assert.True(s.IsSet));
        Assert.All(editor.Secrets, s => Assert.Equal("", s.EnteredValue));
        Assert.False(editor.IsDirty);
    }

    [Fact]
    public void ANewConnectionCannotBeSavedWithoutItsRequiredSecrets()
    {
        var editor = ConnectorEditor.ForNew(Kind(), English, Keys);
        editor.Name = "Production";

        Assert.False(editor.Validate());
        Assert.Contains(ConnectorTexts.SecretRequired, editor.Errors);

        editor.Secret("access_key")!.EnteredValue = Typed;
        editor.Secret("secret_key")!.Bind(Reference(), null);

        Assert.True(editor.Validate(), editor.Errors);
    }

    [Fact]
    public void TheNameAndTheIntervalAreChecked()
    {
        var editor = Existing();
        editor.Name = "  ";
        editor.SyncIntervalHours = 169;

        Assert.False(editor.Validate());
        Assert.Contains(ConnectorTexts.NameInvalid, editor.Errors);
        Assert.Contains(ConnectorTexts.IntervalInvalid, editor.Errors);
    }

    [Fact]
    public void AnUntouchedSaveSendsTheSettingsWithoutTheReadOnlyFieldAndNoSecrets()
    {
        var editor = Existing();
        editor.Name = "Production EU";

        var upsert = editor.BuildUpsert();

        Assert.Equal("tenable-vm", upsert.Kind);
        Assert.Equal("Production EU", upsert.Name);
        Assert.Equal(3, upsert.EntityId);
        Assert.Equal(12, upsert.SyncIntervalHours);
        Assert.NotNull(upsert.Settings);
        Assert.False(upsert.Settings!.ContainsKey("base_url"));
        Assert.Equal("2", upsert.Settings["min_severity"]);
        Assert.Null(upsert.Secrets);
    }

    [Fact]
    public void OnlySecretsWithAPendingChangeAreSentEachInItsOwnShape()
    {
        var editor = Existing();
        editor.Secret("access_key")!.EnteredValue = Typed;
        editor.Secret("secret_key")!.MarkClear();

        var secrets = editor.BuildUpsert().Secrets!;

        Assert.Equal(Typed, secrets["access_key"].Value);
        Assert.True(secrets["secret_key"].Clear);
        Assert.Equal(2, secrets.Count);
    }

    [Fact]
    public void ChangingAFieldThatBindsSecretsRequiresEveryStoredSecretToBeEnteredAgain()
    {
        var editor = Existing();
        Assert.False(editor.RequiresSecretReentry);

        editor.Settings.Single(f => f.Key == "tenant_url").Value = "https://attacker.example";

        Assert.True(editor.RequiresSecretReentry);
        Assert.False(editor.Validate());
        Assert.Contains(ConnectorTexts.SecretReenter, editor.Errors);

        editor.Secret("access_key")!.EnteredValue = Typed;
        Assert.False(editor.Validate());

        editor.Secret("secret_key")!.Bind(Reference(), null);
        Assert.True(editor.Validate(), editor.Errors);
    }

    [Fact]
    public void ChangingAnOrdinaryFieldKeepsTheStoredSecrets()
    {
        var editor = Existing();
        editor.Settings.Single(f => f.Key == "min_severity").NumberValue = 3;

        Assert.False(editor.RequiresSecretReentry);
        Assert.True(editor.Validate(), editor.Errors);
        Assert.Null(editor.BuildUpsert().Secrets);
    }

    [Fact]
    public void ANewConnectionNeverAsksForReentry()
    {
        var editor = ConnectorEditor.ForNew(Kind(), English, Keys);
        editor.Settings.Single(f => f.Key == "tenant_url").Value = "https://tenant.example";

        Assert.False(editor.RequiresSecretReentry);
    }

    [Fact]
    public void TestAndSyncRunOnlyAgainstTheSavedConnection()
    {
        var editor = Existing();
        Assert.True(editor.CanTest);
        Assert.True(editor.CanSync);
        Assert.False(editor.CanSave);

        editor.Secret("access_key")!.EnteredValue = Typed;

        Assert.True(editor.IsDirty);
        Assert.False(editor.CanTest);
        Assert.False(editor.CanSync);
        Assert.True(editor.CanSave);

        Assert.False(ConnectorEditor.ForNew(Kind(), English, Keys).CanTest);
    }

    [Fact]
    public void ADisabledConnectionCanBeTestedButNotSynced()
    {
        var editor = Existing(connection: Connection(enabled: false));

        Assert.True(editor.CanTest);
        Assert.False(editor.CanSync);
    }

    [Fact]
    public void AnInvalidDeclarationLeavesOnlyTheStoredSecretsEditableAndSendsNoSettings()
    {
        var editor = Existing(Kind(declarationProblem: "field 'x' is a Choice", fields: []));

        Assert.False(editor.CanEditSettings);
        Assert.Empty(editor.Settings);
        Assert.Equal(["access_key", "secret_key"], editor.Secrets.Select(s => s.Key).Order());
        Assert.Contains(ConnectorTexts.DeclarationInvalid, editor.Problem);

        editor.Secret("access_key")!.MarkClear();
        var upsert = editor.BuildUpsert();

        Assert.Null(upsert.Settings);
        Assert.True(upsert.Secrets!["access_key"].Clear);
    }

    [Fact]
    public void AConnectionWhosePluginIsGoneCanStillBeRotatedOrCleared()
    {
        var editor = ConnectorEditor.ForExisting(null, Connection(), English, Keys);

        Assert.False(editor.CanEditSettings);
        Assert.True(editor.IsEngineActive);
        Assert.Contains(ConnectorTexts.KindMissing, editor.Problem);
        Assert.Equal(2, editor.Secrets.Count);
        Assert.Equal("tenable-vm", editor.KindCaption);
    }

    [Theory]
    [InlineData("builtin", ConnectorTexts.EngineBuiltin)]
    [InlineData("paused", ConnectorTexts.EnginePaused)]
    public void AKindTheGenericEngineDoesNotOwnCannotBeChanged(string engine, string message)
    {
        var editor = Existing(Kind(engine: engine));
        editor.Name = "Renamed";

        Assert.False(editor.IsEngineActive);
        Assert.False(editor.CanSave);
        Assert.False(editor.CanTest);
        Assert.Contains(message, editor.Problem);
        Assert.False(ConnectorEditor.IsCreatable(Kind(engine: engine)));
    }

    [Fact]
    public void OnlyAnInstalledEnabledValidPluginKindIsCreatable()
    {
        Assert.True(ConnectorEditor.IsCreatable(Kind()));
        Assert.False(ConnectorEditor.IsCreatable(Kind(enabled: false)));
        Assert.False(ConnectorEditor.IsCreatable(Kind(refusal: "built for contract 2.0")));
        Assert.False(ConnectorEditor.IsCreatable(Kind(declarationProblem: "no label")));
        Assert.Single(ConnectorKindChoice.Creatable([Kind(), Kind(enabled: false)]));
    }

    [Fact]
    public void AKindServedByTheBuiltinEngineIsNotCreatableButIsReportedSo()
    {
        var builtin = Kind(engine: "builtin");

        Assert.False(ConnectorEditor.IsCreatable(builtin));
        Assert.Empty(ConnectorKindChoice.Creatable([builtin]));
        Assert.True(ConnectorKindChoice.HasKindsServedByBuiltinEngine([builtin]));
        Assert.False(ConnectorKindChoice.HasKindsServedByBuiltinEngine([Kind()]));
        Assert.False(ConnectorKindChoice.HasKindsServedByBuiltinEngine([Kind(engine: "builtin", enabled: false)]));
        Assert.False(ConnectorKindChoice.HasKindsServedByBuiltinEngine([]));
    }

    [Fact]
    public void AChoiceFieldIsNotRenderedAndMakesTheDeclarationUnusable()
    {
        var kind = Kind(fields: [Field("region", "choice"), Field("access_key", "secret", required: true)]);

        var editor = Existing(kind, Connection(secrets: [new ConnectorSecretState("access_key", true, null)]));

        Assert.False(ConnectorEditor.IsCreatable(kind));
        Assert.False(editor.CanEditSettings);
        Assert.Empty(editor.Settings);
        Assert.Contains("'region'", editor.Problem);
        Assert.Null(editor.BuildUpsert().Settings);
    }

    [Fact]
    public void TheVaultPickerFollowsTheInstallation()
    {
        var editor = Existing();

        editor.SetVaultAvailable(true);

        Assert.All(editor.Secrets, s => Assert.True(s.ShowPicker));
    }

    [Fact]
    public void TheEditorAnnouncesWhenTestStopsBeingAllowed()
    {
        var editor = Existing();
        var raised = new List<string>();
        editor.PropertyChanged += (_, e) => raised.Add(e.PropertyName!);

        editor.Settings.Single(f => f.Key == "tenant_url").Value = "https://other.example";

        Assert.Contains(nameof(ConnectorEditor.CanTest), raised);
        Assert.Contains(nameof(ConnectorEditor.RequiresSecretReentry), raised);
    }

    /// <summary>
    /// D10 at the editor level: after a typed secret and a failed save attempt, no readable string of the editor or of
    /// any of its fields carries the value, only the secret field's masked input does.
    /// </summary>
    [Fact]
    public void ATypedSecretAppearsInNoDisplayedStringOfTheEditor()
    {
        var editor = Existing();
        editor.Settings.Single(f => f.Key == "tenant_url").Value = "https://other.example";
        editor.Secret("access_key")!.EnteredValue = " " + Typed;
        editor.Validate();

        var texts = ConnectorSecretFieldTest.DisplayedStrings(editor)
            .Concat(editor.Settings.SelectMany(f => ConnectorSecretFieldTest.DisplayedStrings(f)))
            .Concat(editor.Secrets.SelectMany(f => ConnectorSecretFieldTest.DisplayedStrings(f)))
            .ToList();

        Assert.NotEmpty(texts);
        Assert.All(texts, t => Assert.DoesNotContain(Typed, t));
    }

    [Fact]
    public void ConnectionRowsNameTheirKindAndReadTheStatus()
    {
        var connection = Connection() with { LastSyncStatus = 3 };

        var row = Assert.Single(ConnectorConnectionRow.Build([connection], [Kind()]));

        Assert.Equal("Tenable VM", row.KindCaption);
        Assert.Equal("PartiallySucceeded", row.LastSyncStatus);
        Assert.Equal("tenable-vm", Assert.Single(ConnectorConnectionRow.Build([connection], [])).KindCaption);
    }
}
