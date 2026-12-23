using GUIClient.Agents;
using GUIClient.Agents.EditTools;
using JetBrains.Annotations;
using SharedServices.DataPolicy;
using Xunit;

namespace GUIClient.Tests.Agents;

/// <summary>
/// T685 (S82 D4): the responsible and application link tools read the rules the systemic API reads
/// (<see cref="EntityLinkRules"/>), not a copy of them. What the tools do with those rules — the dialog, the sentences, the
/// answers — is pinned unchanged by <c>AgentEditToolTest.EntityResponsible</c> and <c>AgentEditToolTest.EntityLinks</c>.
/// </summary>
[TestSubject(typeof(AgentEntityReferenceEdits))]
public class AgentEntityLinkRulesDelegationTest
{
    [Fact]
    public void TestTheResponsibleToolsReadTheSharedResponsibleFamily()
    {
        Assert.Same(EntityLinkRules.Responsible, AgentEntityResponsibleTools.Rule.Family);
        Assert.Equal(("person", 5), (AgentEntityResponsibleTools.TargetDefinition, AgentEntityResponsibleTools.MaxPerCall));
        Assert.Equal(("person", 5), (EntityLinkRules.Responsible.TargetDefinition, EntityLinkRules.Responsible.MaxPerCall));
        Assert.Equal(EntityLinkRules.ResponsibleKey, AgentEntityResponsibleTools.PropertyKey);
        Assert.Null(AgentEntityResponsibleTools.Rule.SelfReferenceSentence);
    }

    [Fact]
    public void TestTheLinkToolsReadTheSharedApplicationFamily()
    {
        Assert.Same(EntityLinkRules.Applications, AgentEntityLinkTools.Rule.Family);
        Assert.Equal(("application", 20), (AgentEntityLinkTools.TargetDefinition, AgentEntityLinkTools.MaxPerCall));
        Assert.Equal(("application", 20), (EntityLinkRules.Applications.TargetDefinition, EntityLinkRules.Applications.MaxPerCall));
        // The family refuses an entity's own id; the tool keeps its own sentence for it.
        Assert.True(EntityLinkRules.Applications.RefusesSelf);
        Assert.NotNull(AgentEntityLinkTools.Rule.SelfReferenceSentence);
    }

    /// <summary>The dialog's homonym key is the shared key of the line the dialog shows.</summary>
    [Theory]
    [InlineData("Person Example")]
    [InlineData("person  EXAMPLE")]
    [InlineData("\u0410na Example")]
    [InlineData("Ána\u200B Éxample")]
    [InlineData(null)]
    public void TestTheHomonymKeyIsTheSharedKeyOfTheShownLine(string? name) =>
        Assert.Equal(EntityLinkRules.HomonymKey(AgentWriteDisplay.Line(name)), AgentEntityResponsibleTools.NameKey(name));
}
