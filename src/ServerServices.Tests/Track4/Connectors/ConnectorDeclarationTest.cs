using System;
using System.Collections.Generic;
using System.Linq;
using Contracts.Connectors;
using Contracts.Ui;
using JetBrains.Annotations;
using Model.Integrations;
using NSubstitute;
using ServerServices.Integrations.Connectors;
using Xunit;

namespace ServerServices.Tests.Track4.Connectors;

/// <summary>
/// T34 (connector spec S2 §2.4, S6 §3, S5 Host validation): the invalid-declaration rules, and the host's first check of
/// every create and update — an undeclared key is rejected, <c>ReadOnly</c>, range, <c>Format</c>, <c>MaxLength</c> and
/// <c>Required</c> are enforced by the host whatever the plugin asked for, and a secret's input follows S2's secret rules.
/// </summary>
[TestSubject(typeof(ConnectorDeclaration))]
public class ConnectorDeclarationTest
{
    private static PluginFieldSpec Text(string key, bool required = false, string? @default = null, bool readOnly = false,
        PluginFieldFormat format = PluginFieldFormat.Any, int maxLength = 128, bool bindsSecrets = false) =>
        new()
        {
            Key = key, Label = key, Kind = PluginFieldKind.Text, Required = required, DefaultValue = @default, ReadOnly = readOnly,
            Format = format, MaxLength = maxLength, BindsSecrets = bindsSecrets
        };

    private static PluginFieldSpec Number(string key, int? min, int? max, string? @default = null) =>
        new() { Key = key, Label = key, Kind = PluginFieldKind.Number, Minimum = min, Maximum = max, DefaultValue = @default };

    private static PluginFieldSpec Toggle(string key, string? @default = null) =>
        new() { Key = key, Label = key, Kind = PluginFieldKind.Toggle, DefaultValue = @default };

    private static PluginFieldSpec Secret(string key, bool required = true, int maxLength = 128) =>
        new() { Key = key, Label = key, Kind = PluginFieldKind.Secret, Required = required, MaxLength = maxLength };

    /// <summary>The Tenable declaration of S3 §1.</summary>
    private static readonly ConnectorEditor Tenable = new(
    [
        Secret("access_key"), Secret("secret_key"),
        Text("base_url", @default: "https://cloud.tenable.com", readOnly: true),
        Text("product", @default: "VulnerabilityManagement", readOnly: true),
        Toggle("sync_assets", "true"), Toggle("sync_findings", "true"),
        Number("min_severity", 0, 4, "1"), Number("initial_window_days", 30, 365, "90"),
        Text("region", format: PluginFieldFormat.Identifier, maxLength: 16)
    ], null);

    private static ConnectorConnectionException Refused(Action action) => Assert.Throws<ConnectorConnectionException>(action);

    private static SortedDictionary<string, string> Normalize(ConnectorEditor editor, params (string Key, string? Value)[] input) =>
        ConnectorDeclaration.NormalizeSettings(editor, input.ToDictionary(i => i.Key, i => i.Value));

    // --- host validation of settings ---------------------------------------------------------------------------------------

    [Fact]
    public void TestAnUndeclaredKeyIsRejected()
    {
        var ex = Refused(() => Normalize(Tenable, ("unknown", "x")));

        Assert.Equal((400, ConnectorErrors.FieldNotDeclared, "unknown"), (ex.Status, ex.Code, ex.Field));
    }

    [Fact]
    public void TestASecretFieldSentAsASettingIsRejected() =>
        Assert.Equal(ConnectorErrors.InvalidParameter, Refused(() => Normalize(Tenable, ("access_key", "AK"))).Code);

    [Fact]
    public void TestAReadOnlyFieldAcceptsOnlyItsDefaultAndTakesItWhenOmitted()
    {
        var ex = Refused(() => Normalize(Tenable, ("base_url", "https://attacker.example")));
        var omitted = Normalize(Tenable);
        var same = Normalize(Tenable, ("base_url", "https://cloud.tenable.com"));

        Assert.Equal((ConnectorErrors.FieldReadOnly, "base_url"), (ex.Code, ex.Field));
        Assert.Equal("https://cloud.tenable.com", omitted["base_url"]);
        Assert.Equal("https://cloud.tenable.com", same["base_url"]);
    }

    [Theory]
    [InlineData("-1")]
    [InlineData("5")]
    [InlineData("2.5")]
    [InlineData("two")]
    public void TestANumberOutsideItsRangeOrNotWholeIsRejected(string value)
    {
        var ex = Refused(() => Normalize(Tenable, ("min_severity", value)));

        Assert.Equal((ConnectorErrors.InvalidParameter, "min_severity"), (ex.Code, ex.Field));
    }

    [Fact]
    public void TestValuesAreNormalisedAndDefaultsFillWhatIsOmitted()
    {
        var settings = Normalize(Tenable, ("min_severity", "+4"), ("sync_assets", "False"));

        Assert.Equal("4", settings["min_severity"]);
        Assert.Equal("false", settings["sync_assets"]);
        Assert.Equal("90", settings["initial_window_days"]);
        Assert.Equal(settings.Keys.OrderBy(k => k, StringComparer.Ordinal), settings.Keys);
    }

    [Fact]
    public void TestAToggleIsTrueOrFalse() =>
        Assert.Equal("sync_findings", Refused(() => Normalize(Tenable, ("sync_findings", "yes"))).Field);

    [Theory]
    [InlineData("eu west")]
    [InlineData("eu/west")]
    public void TestTheFormatIsEnforced(string value) =>
        Assert.Equal("region", Refused(() => Normalize(Tenable, ("region", value))).Field);

    [Fact]
    public void TestMaxLengthIsEnforcedAndClampedByTheHost()
    {
        var huge = new ConnectorEditor([Text("note", maxLength: 1_000_000)], null);

        Assert.Equal("region", Refused(() => Normalize(Tenable, ("region", new string('a', 17)))).Field);
        Assert.Single(Normalize(huge, ("note", new string('a', ConnectorDeclaration.MaxSettingLength))));
        Assert.Equal("note", Refused(() => Normalize(huge, ("note", new string('a', ConnectorDeclaration.MaxSettingLength + 1)))).Field);
    }

    [Fact]
    public void TestARequiredFieldWithoutAValueIsRejected()
    {
        var editor = new ConnectorEditor([Text("tenant", required: true)], null);

        Assert.Equal("tenant", Refused(() => Normalize(editor)).Field);
        Assert.Equal("tenant", Refused(() => Normalize(editor, ("tenant", ""))).Field);
    }

    [Fact]
    public void TestAControlCharacterInATextValueIsRejected() =>
        Assert.Equal("region", Refused(() => Normalize(Tenable, ("region", "eu\nwest"))).Field);

    [Fact]
    public void TestTheSettingsAreBoundedInUtf8BytesNotCharacters()
    {
        var fields = Enumerable.Range(0, 20).Select(i => Text($"f{i}", maxLength: 1024)).ToList();
        var editor = new ConnectorEditor(fields, null);
        // 20 × 400 'é': 8 000 characters, but each is escaped to six bytes in the stored JSON.
        var input = fields.Select(f => (f.Key, (string?)new string('é', 400))).ToArray();

        Assert.True(20 * 400 < ConnectorDeclaration.MaxSettingsBytes);
        Assert.Contains("bytes", Refused(() => Normalize(editor, input)).Message);
    }

    [Fact]
    public void TestTheStoredTextIsSortedSoEqualSettingsAreEqualText() =>
        Assert.Equal("""{"a":"1","b":"2"}""",
            ConnectorDeclaration.Serialize(new Dictionary<string, string> { ["b"] = "2", ["a"] = "1" }));

    [Fact]
    public void TestUnreadableSettingsParseToNullRatherThanThrow()
    {
        Assert.Null(ConnectorDeclaration.ParseSettings("not json"));
        Assert.Null(ConnectorDeclaration.ParseSettings("[1,2]"));
        Assert.Equal("eu", ConnectorDeclaration.ParseSettings("""{"region":"eu","gone":null}""")!["region"]);
    }

    // --- the invalid-declaration rules -------------------------------------------------------------------------------------

    public static TheoryData<string, PluginFieldSpec[]> InvalidDeclarations => new()
    {
        { "null field", [null!] },
        { "bad key", [Text("Base URL")] },
        { "long key", [Text(new string('a', 33))] },
        { "duplicate", [Text("a"), Toggle("a")] },
        { "choice", [new PluginFieldSpec { Key = "env", Label = "env", Kind = PluginFieldKind.Choice }] },
        { "unknown kind", [new PluginFieldSpec { Key = "x", Label = "x", Kind = (PluginFieldKind)99 }] },
        { "unknown format", [new PluginFieldSpec { Key = "x", Label = "x", Format = (PluginFieldFormat)99 }] },
        { "blank label", [new PluginFieldSpec { Key = "x", Label = " " }] },
        { "zero length", [Text("x", maxLength: 0)] },
        { "range on text", [new PluginFieldSpec { Key = "x", Label = "x", Minimum = 1 }] },
        { "inverted range", [Number("x", 5, 1)] },
        { "read-only secret", [new PluginFieldSpec { Key = "k", Label = "k", Kind = PluginFieldKind.Secret, ReadOnly = true }] },
        { "binding secret", [new PluginFieldSpec { Key = "k", Label = "k", Kind = PluginFieldKind.Secret, BindsSecrets = true }] },
        { "secret default", [new PluginFieldSpec { Key = "k", Label = "k", Kind = PluginFieldKind.Secret, DefaultValue = "AK" }] },
        { "read-only without default", [Text("base_url", readOnly: true)] },
        { "default out of range", [Number("n", 0, 4, "9")] },
        { "default breaks format", [Text("id", @default: "a b", format: PluginFieldFormat.NoWhitespace)] }
    };

    [Theory]
    [MemberData(nameof(InvalidDeclarations))]
    public void TestAnInvalidDeclarationIsRejectedWhole(string why, PluginFieldSpec[] fields)
    {
        Assert.False(string.IsNullOrEmpty(why));
        Assert.NotNull(ConnectorDeclaration.Problem(fields));
    }

    [Fact]
    public void TestTooManyFieldsOrNoListIsInvalid()
    {
        Assert.NotNull(ConnectorDeclaration.Problem(null));
        Assert.NotNull(ConnectorDeclaration.Problem(Enumerable.Range(0, 65).Select(i => Text($"f{i}")).ToList()));
    }

    [Fact]
    public void TestTheTenableDeclarationIsValid() => Assert.Null(ConnectorDeclaration.Problem(Tenable.Fields));

    [Fact]
    public void TestADescribeThatThrowsIsAnInvalidDeclarationNotACrash()
    {
        var plugin = Substitute.For<INetriskIntegrationConnectorPlugin>();
        plugin.DescribeConnection().Returns(_ => throw new InvalidOperationException("boom"));

        var editor = ConnectorDeclaration.Describe(plugin);

        Assert.False(editor.IsValid);
        Assert.Contains(nameof(InvalidOperationException), editor.Problem);
    }

    // --- secret input --------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("AK", "vault:v1:3:abc", false)]
    [InlineData("AK", null, true)]
    [InlineData(null, "vault:v1:3:abc", true)]
    public void TestATypedValueAReferenceAndAClearAreMutuallyExclusive(string? value, string? reference, bool clear) =>
        Assert.Equal(ConnectorErrors.InvalidParameter, Refused(() => ConnectorDeclaration.CheckSecretInput("access_key",
            Secret("access_key"), new ConnectorSecretInput { Value = value, VaultReference = reference, Clear = clear })).Code);

    [Theory]
    [InlineData(" AK")]
    [InlineData("AK ")]
    [InlineData("AK\n")]
    public void TestWhitespaceAroundASecretIsRefusedNotTrimmed(string value) =>
        Assert.Equal("access_key", Refused(() => ConnectorDeclaration.CheckSecretInput("access_key", Secret("access_key"),
            new ConnectorSecretInput { Value = value })).Field);

    [Theory]
    [InlineData("vault:v1:3:abc")]
    [InlineData("enc:v2:AAAA")]
    public void TestATypedValueThatLooksStoredIsRefused(string value) =>
        Assert.Equal(ConnectorErrors.InvalidParameter, Refused(() => ConnectorDeclaration.CheckSecretInput("access_key",
            Secret("access_key"), new ConnectorSecretInput { Value = value })).Code);

    [Fact]
    public void TestAReferenceIsParsedBeforeItIsStored()
    {
        Assert.Equal(ConnectorErrors.VaultReferenceInvalid, Refused(() => ConnectorDeclaration.CheckSecretInput("access_key",
            Secret("access_key"), new ConnectorSecretInput { VaultReference = "vault:nonsense" })).Code);
        ConnectorDeclaration.CheckSecretInput("access_key", Secret("access_key"),
            new ConnectorSecretInput { VaultReference = "vault:v1:3:abc" });
    }

    [Fact]
    public void TestASecretIsBoundedByItsFieldAndByTheHost()
    {
        Refused(() => ConnectorDeclaration.CheckSecretInput("k", Secret("k", maxLength: 8),
            new ConnectorSecretInput { Value = new string('a', 9) }));
        Refused(() => ConnectorDeclaration.CheckSecretInput("k", Secret("k", maxLength: int.MaxValue),
            new ConnectorSecretInput { Value = new string('a', ConnectorDeclaration.MaxSecretLength + 1) }));
        ConnectorDeclaration.CheckSecretInput("k", null, new ConnectorSecretInput { Value = new string('a', 4096) });
    }

    [Fact]
    public void TestASecretInputNeverPrintsItsValue() =>
        Assert.DoesNotContain("AK-123", new ConnectorSecretInput { Value = "AK-123" }.ToString());

    // --- the plugin's own answer -------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("credentials_required", "credentials_required")]
    [InlineData("Product Not Supported", ConnectorErrors.ValidationFailed)]
    [InlineData(null, ConnectorErrors.ValidationFailed)]
    public void TestAPluginErrorCodeIsReturnedOnlyWhenItIsAStableCode(string? code, string expected) =>
        Assert.Equal(expected, ConnectorDeclaration.ErrorCode(code));

    [Fact]
    public void TestAPluginMessageResolvesInEnUsWithItsValuesAndFallsBackToTheKey()
    {
        var plugin = Substitute.For<INetriskIntegrationConnectorPlugin>();
        plugin.Strings.Returns(new ConnectorStringTable
        {
            ByCulture = new Dictionary<string, IReadOnlyDictionary<string, string>>
            {
                ["en-US"] = new Dictionary<string, string> { ["Fx_Refused"] = "Refused {0}\u0007" }
            }
        });

        Assert.Equal("Refused eu", ConnectorDeclaration.Text(plugin, new ConnectorMessage { Key = "Fx_Refused", Values = ["eu"] }));
        Assert.Equal("Fx_Missing", ConnectorDeclaration.Text(plugin, new ConnectorMessage { Key = "Fx_Missing" }));
    }
}
