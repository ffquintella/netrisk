using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Reflection;
using GUIClient.Tools.Connectors;
using JetBrains.Annotations;
using Model.Integrations;
using Xunit;
using static GUIClient.Tests.Tools.Connectors.ConnectorFixtures;

namespace GUIClient.Tests.Tools.Connectors;

/// <summary>
/// A connector's secret field is write-only (S2 §2.4, D10; T30): the screen knows set / not set and a vault reference,
/// never a value. These tests hold the three-way change (replace, vault reference, clear) and the claim that a typed
/// value appears in no displayed property, error, <c>ToString</c> or status.
/// </summary>
[TestSubject(typeof(ConnectorSecretField))]
public class ConnectorSecretFieldTest
{
    private const string Typed = "sk-LIVE-9f8e7d6c5b4a";

    private static ConnectorSecretField Secret(ConnectorSecretState? stored = null, bool required = true,
        string format = "Any", int maxLength = 64) =>
        new("access_key", Field("access_key", "secret", required: required, format: format, maxLength: maxLength),
            stored, English, Keys);

    [Fact]
    public void AnUntouchedFieldKeepsWhatIsStored()
    {
        var field = Secret(new ConnectorSecretState("access_key", true, null));

        Assert.Equal(ConnectorSecretAction.Keep, field.Action);
        Assert.Null(field.ToInput());
        Assert.True(field.IsSet);
        Assert.StartsWith(ConnectorTexts.SecretSet + "|", field.StatusText);
    }

    [Fact]
    public void ANotSetFieldSaysSo()
    {
        Assert.StartsWith(ConnectorTexts.SecretNotSet, Secret().StatusText);
    }

    [Fact]
    public void AVaultBackedFieldShowsItsReferenceButNoValue()
    {
        var field = Secret(new ConnectorSecretState("access_key", true, Reference(5, "tenable", "access")));

        Assert.Equal(Reference(5, "tenable", "access"), field.StoredReference);
        Assert.Contains("#5: tenable / access", field.StatusText);
        Assert.StartsWith(ConnectorTexts.SecretSetFromVault, field.StatusText);
    }

    [Fact]
    public void AStoredValueThatIsNotAReferenceIsNeverTreatedAsOne()
    {
        // A view could only carry a reference here; anything else is ignored rather than displayed.
        var field = Secret(new ConnectorSecretState("access_key", true, "enc:v2:ciphertext"));

        Assert.Null(field.StoredReference);
        Assert.DoesNotContain("ciphertext", field.StatusText);
    }

    [Fact]
    public void TypingAValueReplacesTheStoredOne()
    {
        var field = Secret(new ConnectorSecretState("access_key", true, null));

        field.EnteredValue = Typed;

        Assert.Equal(ConnectorSecretAction.Replace, field.Action);
        var input = Assert.IsType<ConnectorSecretInput>(field.ToInput());
        Assert.Equal(Typed, input.Value);
        Assert.Null(input.VaultReference);
        Assert.False(input.Clear);
        Assert.StartsWith(ConnectorTexts.SecretWillReplace, field.StatusText);
    }

    [Fact]
    public void ErasingWhatWasTypedGoesBackToKeep()
    {
        var field = Secret(new ConnectorSecretState("access_key", true, null));
        field.EnteredValue = Typed;

        field.EnteredValue = "";

        Assert.Equal(ConnectorSecretAction.Keep, field.Action);
        Assert.Null(field.ToInput());
    }

    [Fact]
    public void PickingAVaultSecretReplacesWhatWasTypedAndLocksTheInput()
    {
        var field = Secret();
        field.EnteredValue = Typed;

        field.Bind(Reference(), "Prod vault: tenable / secret");

        Assert.Equal(ConnectorSecretAction.Reference, field.Action);
        Assert.Equal("", field.EnteredValue);
        Assert.False(field.AcceptsTypedValue);
        var input = Assert.IsType<ConnectorSecretInput>(field.ToInput());
        Assert.Equal(Reference(), input.VaultReference);
        Assert.Null(input.Value);
        Assert.Contains("Prod vault: tenable / secret", field.StatusText);

        field.EnteredValue = "ignored while bound";
        Assert.Equal("", field.EnteredValue);
    }

    [Fact]
    public void BindingRefusesSomethingThatIsNotAReference()
    {
        Assert.Throws<System.ArgumentException>(() => Secret().Bind("not-a-reference", null));
    }

    [Fact]
    public void ClearingIsExplicitAndOnlyOfferedWhenAValueIsSet()
    {
        var unset = Secret();
        Assert.False(unset.CanClear);
        unset.MarkClear();
        Assert.Equal(ConnectorSecretAction.Keep, unset.Action);

        var set = Secret(new ConnectorSecretState("access_key", true, null));
        set.EnteredValue = Typed;
        set.MarkClear();

        Assert.Equal(ConnectorSecretAction.Clear, set.Action);
        Assert.Equal("", set.EnteredValue);
        Assert.True(Assert.IsType<ConnectorSecretInput>(set.ToInput()).Clear);
        Assert.False(set.CanClear);
        Assert.False(set.ShowPicker);
        Assert.StartsWith(ConnectorTexts.SecretWillClear, set.StatusText);
    }

    [Fact]
    public void RevertForgetsAPendingChange()
    {
        var field = Secret(new ConnectorSecretState("access_key", true, null));
        field.Bind(Reference(), null);

        field.Revert();

        Assert.Equal(ConnectorSecretAction.Keep, field.Action);
        Assert.Null(field.ToInput());
        Assert.False(field.CanRevert);
    }

    [Fact]
    public void ThePickerShowsOnlyWhenAVaultIsUsable()
    {
        var field = Secret();
        Assert.False(field.ShowPicker);

        field.VaultAvailable = true;

        Assert.True(field.ShowPicker);
    }

    [Fact]
    public void ARequiredFieldOfANewConnectionNeedsAValueOrAReference()
    {
        var field = Secret(required: true);

        Assert.False(field.Validate(isNew: true, mustReenter: false));
        Assert.StartsWith(ConnectorTexts.SecretRequired, field.Error);

        field.Bind(Reference(), null);
        Assert.True(field.Validate(isNew: true, mustReenter: false));
    }

    [Fact]
    public void AStoredValueMustBeEnteredAgainWhenABindingFieldChanged()
    {
        var field = Secret(new ConnectorSecretState("access_key", true, Reference()));

        Assert.True(field.Validate(isNew: false, mustReenter: false));
        Assert.False(field.Validate(isNew: false, mustReenter: true));
        Assert.StartsWith(ConnectorTexts.SecretReenter, field.Error);

        // A reference counts as entered again (S2 §2.4), and so does an explicit clear.
        field.Bind(Reference(), null);
        Assert.True(field.Validate(isNew: false, mustReenter: true));
        field.MarkClear();
        Assert.True(field.Validate(isNew: false, mustReenter: true));
    }

    [Theory]
    [InlineData(" " + Typed, ConnectorTexts.SecretWhitespace)]
    [InlineData(Typed + " ", ConnectorTexts.SecretWhitespace)]
    [InlineData("vault:v1:3:abc", ConnectorTexts.SecretLooksStored)]
    [InlineData("enc:v2:abc", ConnectorTexts.SecretLooksStored)]
    [InlineData("line\nbreak", ConnectorTexts.FieldControlChars)]
    public void ATypedValueIsRefusedNotTrimmed(string value, string expected)
    {
        var field = Secret(new ConnectorSecretState("access_key", true, null));
        field.EnteredValue = value;

        Assert.False(field.Validate(isNew: false, mustReenter: false));
        Assert.StartsWith(expected, field.Error);
        Assert.Equal(value, Assert.IsType<ConnectorSecretInput>(field.ToInput()).Value);
    }

    [Fact]
    public void ATypedValueLongerThanTheDeclaredMaximumIsRefused()
    {
        var field = Secret(maxLength: 8);
        field.EnteredValue = Typed;

        Assert.False(field.Validate(isNew: true, mustReenter: false));
        Assert.StartsWith(ConnectorTexts.FieldTooLong, field.Error);
    }

    [Fact]
    public void ANoWhitespaceFormatAppliesToASecret()
    {
        var field = Secret(format: "NoWhitespace");
        field.EnteredValue = "two words";

        Assert.False(field.Validate(isNew: true, mustReenter: false));
        Assert.StartsWith(ConnectorTexts.FieldNoSpaces, field.Error);
    }

    [Fact]
    public void AStoredSecretWithNoDeclarationIsLabelledByItsKey()
    {
        var field = new ConnectorSecretField("api_token", null, new ConnectorSecretState("api_token", true, null), English,
            Keys);

        Assert.Equal("api_token", field.Label);
        Assert.False(field.IsRequired);
        Assert.True(field.CanClear);
    }

    /// <summary>
    /// The claim of D10 for the desktop: a typed secret is held only by <see cref="ConnectorSecretField.EnteredValue"/>,
    /// the masked input's binding target. Every other readable property, the error of each failed check and
    /// <c>ToString</c> are free of it, in every state the field can be in.
    /// </summary>
    [Fact]
    public void ATypedSecretAppearsInNoDisplayedPropertyErrorOrToString()
    {
        var states = new List<ConnectorSecretField>();

        var replaced = Secret(new ConnectorSecretState("access_key", true, null), maxLength: 8);
        replaced.EnteredValue = " " + Typed;
        replaced.Validate(isNew: false, mustReenter: true);
        states.Add(replaced);

        var reentered = Secret(new ConnectorSecretState("access_key", true, Reference()));
        reentered.EnteredValue = Typed;
        reentered.Validate(isNew: false, mustReenter: true);
        states.Add(reentered);

        foreach (var field in states)
        {
            foreach (var text in DisplayedStrings(field))
                Assert.DoesNotContain(Typed, text);

            Assert.DoesNotContain(Typed, field.ToString());
            Assert.DoesNotContain(Typed, field.ToInput()!.ToString());
        }
    }

    [Fact]
    public void EveryDerivedPropertyIsAnnouncedWhenTheValueChanges()
    {
        var field = Secret(new ConnectorSecretState("access_key", true, null));
        var raised = new HashSet<string>();
        ((INotifyPropertyChanged)field).PropertyChanged += (_, e) => raised.Add(e.PropertyName!);

        field.EnteredValue = Typed;

        Assert.Contains(nameof(ConnectorSecretField.StatusText), raised);
        Assert.Contains(nameof(ConnectorSecretField.CanRevert), raised);
        Assert.Contains(nameof(ConnectorSecretField.HasPendingChange), raised);
    }

    /// <summary>Every public string property except the input itself, the way a view could bind them.</summary>
    internal static IEnumerable<string> DisplayedStrings(object target, string except = nameof(ConnectorSecretField.EnteredValue)) =>
        target.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.PropertyType == typeof(string) && p.Name != except && p.GetIndexParameters().Length == 0)
            .Select(p => p.GetValue(target) as string)
            .Where(v => v is not null)
            .Select(v => v!);
}
