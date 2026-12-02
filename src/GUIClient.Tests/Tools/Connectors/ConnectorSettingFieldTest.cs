using System;
using System.Collections.Generic;
using GUIClient.Tools.Connectors;
using JetBrains.Annotations;
using Xunit;
using static GUIClient.Tests.Tools.Connectors.ConnectorFixtures;

namespace GUIClient.Tests.Tools.Connectors;

/// <summary>A declared non-secret field (text, number, toggle) and the host's rules mirrored on the form (S2 §2.4; T30).</summary>
[TestSubject(typeof(ConnectorSettingField))]
public class ConnectorSettingFieldTest
{
    private static readonly Func<string, string> Templates = key => new Dictionary<string, string>
    {
        [ConnectorTexts.FieldBelowMinimum] = "{0} >= {1}",
        [ConnectorTexts.FieldAboveMaximum] = "{0} <= {1}",
        [ConnectorTexts.FieldRequired] = "{0} required"
    }.GetValueOrDefault(key, key + "|{0}");

    [Fact]
    public void ARangedNumberIsValidatedAgainstItsMinimumAndMaximum()
    {
        var field = new ConnectorSettingField(Field("min_severity", "number", minimum: 0, maximum: 4), "2", English);

        Assert.True(field.Validate(Templates));

        field.NumberValue = 5;
        Assert.False(field.Validate(Templates));
        Assert.Equal("Label min_severity <= 4", field.Error);

        field.NumberValue = -1;
        Assert.False(field.Validate(Templates));
        Assert.Equal("Label min_severity >= 0", field.Error);

        Assert.Equal(0m, field.NumberMinimum);
        Assert.Equal(4m, field.NumberMaximum);
    }

    [Fact]
    public void ANumberIsStoredAsInvariantText()
    {
        var field = new ConnectorSettingField(Field("window", "number"), null, English);

        field.NumberValue = 90m;

        Assert.Equal("90", field.Value);
        Assert.Equal(90m, field.NumberValue);

        field.NumberValue = null;
        Assert.Equal("", field.Value);
        Assert.Null(field.NumberValue);
    }

    [Fact]
    public void ATextThatIsNotANumberIsRefused()
    {
        var field = new ConnectorSettingField(Field("window", "number"), "ninety", English);

        Assert.False(field.Validate(Keys));
        Assert.StartsWith(ConnectorTexts.FieldNotNumber, field.Error);
    }

    [Fact]
    public void AToggleIsTrueOrFalse()
    {
        var field = new ConnectorSettingField(Field("include_info", "toggle"), "false", English);

        field.BoolValue = true;

        Assert.Equal("true", field.Value);
        Assert.True(field.Validate(Keys));

        field.Value = "maybe";
        Assert.False(field.Validate(Keys));
        Assert.StartsWith(ConnectorTexts.FieldNotBoolean, field.Error);
    }

    [Fact]
    public void AReadOnlyFieldShowsItsFixedValueAndCannotBeChanged()
    {
        var field = new ConnectorSettingField(
            Field("base_url", readOnly: true, defaultValue: "https://cloud.tenable.com"), "https://attacker.example", English);

        Assert.Equal("https://cloud.tenable.com", field.Value);
        Assert.False(field.IsEditable);

        field.Value = "https://attacker.example";

        Assert.Equal("https://cloud.tenable.com", field.Value);
        Assert.False(field.IsChanged);
        Assert.True(field.Validate(Keys));
    }

    [Theory]
    [InlineData("NoWhitespace", "two words", ConnectorTexts.FieldNoSpaces)]
    [InlineData("Identifier", "a/b", ConnectorTexts.FieldIdentifier)]
    [InlineData("Any", "line\nbreak", ConnectorTexts.FieldControlChars)]
    public void ATextFieldAppliesItsFormat(string format, string value, string expected)
    {
        var field = new ConnectorSettingField(Field("name", format: format), value, English);

        Assert.False(field.Validate(Keys));
        Assert.StartsWith(expected, field.Error);
    }

    [Fact]
    public void ATextLongerThanItsMaximumIsRefused()
    {
        var field = new ConnectorSettingField(Field("name", maxLength: 4), "toolong", English);

        Assert.False(field.Validate(Keys));
        Assert.StartsWith(ConnectorTexts.FieldTooLong, field.Error);
    }

    [Fact]
    public void ARequiredFieldLeftBlankIsRefusedAndAnOptionalOneIsNot()
    {
        Assert.False(new ConnectorSettingField(Field("name", required: true), "  ", English).Validate(Templates));
        Assert.True(new ConnectorSettingField(Field("name"), "", English).Validate(Templates));
    }

    [Fact]
    public void ALabelIsShownInTheUiCultureWithItsNeutralParentAndEnglishAsFallbacks()
    {
        var labels = new Dictionary<string, string> { ["pt"] = "Severidade mínima", ["en-US"] = "Minimum severity" };
        var spec = Field("min_severity", "number", labels: labels);

        Assert.Equal("Severidade mínima", new ConnectorSettingField(spec, null, Portuguese).Label);
        Assert.Equal("Minimum severity", new ConnectorSettingField(spec, null, English).Label);
        Assert.Equal("Minimum severity", new ConnectorSettingField(spec, null,
            System.Globalization.CultureInfo.GetCultureInfo("fr-FR")).Label);
    }

    [Fact]
    public void ChangeIsMeasuredAgainstTheLoadedValueIgnoringSurroundingSpaces()
    {
        var field = new ConnectorSettingField(Field("tenant_url", bindsSecrets: true), "https://a.example", English);

        field.Value = " https://a.example ";
        Assert.False(field.IsChanged);

        field.Value = "https://b.example";
        Assert.True(field.IsChanged);
        Assert.Equal("https://b.example", field.Normalized);
    }
}
