using GUIClient.Agents;
using GUIClient.Agents.EditTools;
using JetBrains.Annotations;
using SharedServices.DataPolicy;
using Xunit;

namespace GUIClient.Tests.Agents;

/// <summary>
/// T588 (S77 D5): the agent tools and the systemic API screen entity properties with one policy, the one in
/// <c>SharedServices/DataPolicy</c>. The desktop's names are views of it, not copies, so the two cannot drift; the
/// desktop's own policy tests (<c>AgentToolResultShapeTest</c>) keep its behaviour pinned. [R]: seen failing before the move.
/// </summary>
[TestSubject(typeof(AgentDataPolicy))]
public class EntityPropertyPolicyParityTest
{
    /// <summary>[R] The allowlists, the protected definitions and the writable set are the shared objects themselves.</summary>
    [Fact]
    public void TestTheDesktopListsAreTheSharedOnes()
    {
        Assert.Same(EntityPropertyPolicy.SafeEntityProperties, AgentDataPolicy.SafeEntityProperties);
        Assert.Same(EntityPropertyPolicy.EntityReferenceProperties, AgentDataPolicy.EntityReferenceProperties);
        Assert.Same(EntityPropertyPolicy.EditableEntityProperties, AgentEditToolCatalog.EditableEntityProperties);
        Assert.Same(EntityPropertyPolicy.ProtectedDefinitions, AgentEditToolCatalog.ProtectedDefinitions);
        Assert.Equal(EntityPropertyPolicy.WithholdPersonalContactData, AgentDataPolicy.WithholdPersonalContactData);
    }

    /// <summary>[R] The agent edit limits are the shared ones.</summary>
    [Fact]
    public void TestTheEditLimitsAreTheSharedOnes()
    {
        Assert.Equal(EntityEditLimits.TitleLength, AgentEditLimits.TitleLength);
        Assert.Equal(EntityEditLimits.TextLength, AgentEditLimits.TextLength);
        Assert.Equal(EntityEditLimits.NoteLength, AgentEditLimits.NoteLength);
    }

    /// <summary>[R] The desktop's screen answers what the shared one answers, kind for kind.</summary>
    [Theory]
    [InlineData("name", "Payroll", null)]
    [InlineData("apiKey", "x", AgentWithheldKind.Secret)]
    [InlineData("description", "vault:v1:3:c2VjcmV0", AgentWithheldKind.Secret)]
    [InlineData("email", "someone@example.invalid", AgentWithheldKind.Personal)]
    [InlineData("customerField", "x", AgentWithheldKind.Undeclared)]
    public void TestTheScreensAgree(string key, string value, AgentWithheldKind? expected)
    {
        Assert.Equal(expected, AgentDataPolicy.Screen(key, value));
        Assert.Equal(expected?.ToString(), EntityPropertyPolicy.Screen(key, value)?.ToString());
        Assert.Equal(CredentialNames.IsCredentialLike(key), AgentSecretNames.IsCredentialLike(key));
    }
}
