using System.Linq;
using System.Threading.Tasks;
using DAL.Entities;
using GUIClient.Agents;
using Model.Entities;
using Model.Exceptions;
using NSubstitute;
using Xunit;

namespace GUIClient.Tests.Agents;

/// <summary>
/// T569: the link tools build their PUT from the configuration they read (a type the definition does not declare is left
/// out), so the PUT declares that configuration's version, and a server now on another refuses it whole (409) instead of
/// clearing what the older configuration did not know. The refusal is answered as stale, with nothing written.
/// </summary>
public partial class AgentEditToolTest
{
    [Theory]
    [InlineData(Link, 2)]
    [InlineData(Unlink, 1)]
    public async Task TestTheLinkToolsDeclareTheConfigurationVersionTheirPutFollows(string tool, int application)
    {
        var (rig, f, _) = EntityRig();
        f.Configuration.Version = "2.10";
        var saves = SaveLikeTheServer(f);

        var answer = await rig.CallAsync(tool, LinkArguments(f, 5, application));

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal("2.10", Assert.Single(saves).Sent.ConfigurationVersion);
    }

    [Fact]
    public async Task TestALinkTheServerRefusesForAnotherConfigurationIsStaleAndWritesNothing()
    {
        var (rig, f, prompter) = EntityRig();
        var before = f.Process.EntitiesProperties.Select(p => (p.Type, p.Value)).ToList();
        f.Entities.SaveEntityAsync(Arg.Any<EntityDto>()).Returns(_ =>
            Task.FromException<Entity?>(new EntitiesConfigurationChangedException("changed")));

        var answer = await rig.CallAsync(Link, LinkArguments(f, 5, 2));

        Assert.Single(prompter.WritePrompts);              // the user approved; the server refused the stale body
        Assert.Equal(AgentToolErrors.Stale, answer.Status);
        var message = (string?)answer.Structured["message"];
        Assert.Contains("entity configuration changed", message);
        Assert.Contains("Nothing was written", message);
        Assert.Contains("get_entity", message);
        Assert.Equal(before, f.Process.EntitiesProperties.Select(p => (p.Type, p.Value)));
        Assert.DoesNotContain(rig.Rig.Audit.Events, e => e.Kind == AgentAuditKind.ToolEdited);
    }
}
