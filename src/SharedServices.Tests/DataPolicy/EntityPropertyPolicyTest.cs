using System.Collections.Generic;
using JetBrains.Annotations;
using SharedServices.DataPolicy;
using Xunit;

namespace SharedServices.Tests.DataPolicy;

/// <summary>
/// T588 (S77 D5): the entity property policy moved out of the desktop, so the systemic API and the agent tools screen
/// with one list. The cases are the desktop's (<c>AgentToolResultShapeTest</c>), asserted here on the shared code. [R]:
/// seen failing on a stub before the move.
/// </summary>
[TestSubject(typeof(EntityPropertyPolicy))]
public class EntityPropertyPolicyTest
{
    /// <summary>[R] A reviewed property with an ordinary value is returned.</summary>
    [Theory]
    [InlineData("name", "Payroll")]
    [InlineData("description", "Runs the monthly payroll")]
    [InlineData("criticality", "4")]
    [InlineData("technology", "Linux")]
    public void TestAReviewedPropertyIsReturned(string key, string value)
    {
        Assert.Contains(key, EntityPropertyPolicy.SafeEntityProperties);
        Assert.Null(EntityPropertyPolicy.Screen(key, value));
    }

    /// <summary>[R] A credential-like name or a secret-looking value is withheld as a secret, whatever the key.</summary>
    [Theory]
    [InlineData("apiKey", "anything")]
    [InlineData("adminPassword", "x")]
    [InlineData("senha", "x")]
    [InlineData("description", "vault:v1:3:c2VjcmV0")]
    [InlineData("description", "password=hunter2")]
    [InlineData("name", "eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxMjM0In0.sig")]
    public void TestSecretsAreWithheld(string key, string value)
    {
        Assert.Equal(EntityPropertyWithheld.Secret, EntityPropertyPolicy.Screen(key, value));
    }

    /// <summary>[R] Personal contact data is withheld while the switch holds; an undeclared key is withheld as such.</summary>
    [Fact]
    public void TestContactDataAndUndeclaredKeysAreWithheld()
    {
        Assert.True(EntityPropertyPolicy.WithholdPersonalContactData);
        Assert.Equal(EntityPropertyWithheld.Personal, EntityPropertyPolicy.Screen("email", "someone@example.invalid"));
        Assert.Equal(EntityPropertyWithheld.Personal, EntityPropertyPolicy.Screen("phoneNumber", "555-0100"));
        Assert.Equal(EntityPropertyWithheld.Undeclared, EntityPropertyPolicy.Screen("customerField", "x"));
        Assert.Equal(EntityPropertyWithheld.Undeclared, EntityPropertyPolicy.Screen(null, "x"));
    }

    /// <summary>[R] The helpers the screen is built from, on the desktop's own cases.</summary>
    [Theory]
    [InlineData("connectionString", true)]
    [InlineData("SSHKEY", true)]
    [InlineData("db_pass", true)]
    [InlineData("monkeyCount", false)]
    [InlineData("technicalOwner", false)]
    public void TestCredentialLikeNames(string name, bool expected)
    {
        Assert.Equal(expected, CredentialNames.IsCredentialLike(name));
    }

    [Fact]
    public void TestSecretLookingValuesAndContactNames()
    {
        Assert.True(EntityPropertyPolicy.LooksLikeSecretValue("9f86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a08"));
        Assert.False(EntityPropertyPolicy.LooksLikeSecretValue("https://intranet.example.test/payroll"));
        Assert.True(EntityPropertyPolicy.IsPersonalContactName("telefone"));
        Assert.False(EntityPropertyPolicy.IsPersonalContactName("responsible"));
        Assert.Equal(["connection", "string", "id"], CredentialNames.SplitWords("connectionString_ID"));
    }

    /// <summary>[R] Every reference property is a reviewed one; a person's record is protected.</summary>
    [Fact]
    public void TestReferencePropertiesAreReviewedAndPersonIsProtected()
    {
        Assert.NotEmpty(EntityPropertyPolicy.EntityReferenceProperties);
        Assert.Subset(new HashSet<string>(EntityPropertyPolicy.SafeEntityProperties),
            new HashSet<string>(EntityPropertyPolicy.EntityReferenceProperties));
        Assert.Contains("person", EntityPropertyPolicy.ProtectedDefinitions);
    }

    /// <summary>[R] The writable properties are the descriptive four, within the edit limits, and each a reviewed one.</summary>
    [Fact]
    public void TestTheWritablePropertiesAndTheirLimits()
    {
        Assert.Equal(
            new Dictionary<string, int>
            {
                ["name"] = EntityEditLimits.TitleLength, ["description"] = EntityEditLimits.TextLength,
                ["objective"] = EntityEditLimits.TextLength, ["technology"] = EntityEditLimits.TitleLength
            },
            EntityPropertyPolicy.EditableEntityProperties);
        Assert.Equal((300, 4000, 2000),
            (EntityEditLimits.TitleLength, EntityEditLimits.TextLength, EntityEditLimits.NoteLength));
        Assert.All(EntityPropertyPolicy.EditableEntityProperties.Keys,
            k => Assert.Contains(k, EntityPropertyPolicy.SafeEntityProperties));
    }
}
