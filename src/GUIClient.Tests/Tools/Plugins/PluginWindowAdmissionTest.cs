using System;
using System.Threading.Tasks;
using GUIClient.Tools.Plugins;
using JetBrains.Annotations;
using Model.Plugins;
using Xunit;

namespace GUIClient.Tests.Tools.Plugins;

/// <summary>T617 (S79 D4.3, D3.6): when a plugin window may open.</summary>
[TestSubject(typeof(PluginWindowAdmission))]
public class PluginWindowAdmissionTest
{
    private int _asked;

    private Func<Task<bool>> Face(bool verified) => () =>
    {
        _asked++;
        return Task.FromResult(verified);
    };

    [Fact]
    public async Task AWindowTheCatalogueDoesNotOfferDoesNotOpen()
    {
        Assert.Equal(PluginWindowAdmissionResult.NotOffered, await PluginWindowAdmission.DecideAsync(null, Face(true)));
        Assert.Equal(0, _asked);
    }

    [Fact]
    public async Task AWindowThatReadsNoIncidentsOpensWithoutAFace()
    {
        Assert.Equal(PluginWindowAdmissionResult.Open, await PluginWindowAdmission.DecideAsync(new PluginUiWindowView(), Face(false)));
        Assert.Equal(0, _asked);
    }

    [Theory]
    [InlineData(true, PluginWindowAdmissionResult.Open)]
    [InlineData(false, PluginWindowAdmissionResult.FaceNotVerified)]
    public async Task AWindowThatReadsIncidentsOpensOnlyAfterTheFaceIsVerified(bool verified, PluginWindowAdmissionResult result)
    {
        Assert.Equal(result,
            await PluginWindowAdmission.DecideAsync(new PluginUiWindowView { ReadsIncidents = true }, Face(verified)));
        Assert.Equal(1, _asked);
    }
}
