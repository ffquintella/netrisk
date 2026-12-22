using GUIClient.Tools.ApiTokens;
using JetBrains.Annotations;
using Model.Findings;
using Xunit;

namespace GUIClient.Tests.Tools.ApiTokens;

/// <summary>
/// The one-time secret's life on the desktop (T592, S77 "Secret dialog"): it is moved out of the service's answer into
/// the dialog, Done waits for the acknowledgement, closing without it asks first, and closing drops it.
/// </summary>
[TestSubject(typeof(ApiTokenSecretState))]
public class ApiTokenSecretStateTest
{
    private const string Secret = "nrk_0123456789abcdef_ExampleSecretValueForTestsOnly";

    private static IssuedApiToken Issued() => new() { Id = 5, Name = "cmdb-sync", KeyId = "0123456789abcdef", Secret = Secret };

    [Fact]
    public void TestTheSecretIsMovedOutOfTheServicesAnswer()
    {
        var issued = Issued();

        var state = new ApiTokenSecretState(issued);

        Assert.Equal(Secret, state.Secret);
        Assert.Equal(string.Empty, issued.Secret);
        Assert.Equal("cmdb-sync", state.Name);
    }

    [Fact]
    public void TestDoneWaitsForTheAcknowledgement()
    {
        var state = new ApiTokenSecretState(Issued());

        Assert.False(state.CanFinish);
        Assert.True(state.NeedsCloseConfirmation);

        state.Acknowledged = true;

        Assert.True(state.CanFinish);
        Assert.False(state.NeedsCloseConfirmation);
    }

    [Fact]
    public void TestReleasingDropsTheSecretAndAsksNoMore()
    {
        var state = new ApiTokenSecretState(Issued());

        state.Release();

        Assert.Equal(string.Empty, state.Secret);
        Assert.True(state.IsReleased);
        Assert.False(state.NeedsCloseConfirmation);
        Assert.False(state.CanFinish);
    }
}
