using System;
using System.Threading;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using GUIClient.Tools;
using Model.Registration;
using Model.Rest;
using NSubstitute;
using Xunit;

namespace GUIClient.Tests.Tools;

public class LoginRegistrationCheckTest
{
    [Fact]
    public async Task A_slow_server_does_not_block_the_calling_thread()
    {
        using var release = new ManualResetEventSlim(false);
        var service = Substitute.For<IRegistrationService>();
        service.IsRegistered.Returns(false);
        service.Register("dev", Arg.Any<bool>()).Returns(_ =>
        {
            release.Wait(TimeSpan.FromSeconds(30));
            return new RegistrationSolicitationResult { Result = RequestResult.Failure, RequestID = "" };
        });

        // Before the fix the work ran inline, so this call itself would not return until `release` was set.
        var pending = LoginRegistrationCheck.RunAsync(service, "dev");

        Assert.False(pending.IsCompleted);
        release.Set();
        var outcome = await pending;
        Assert.False(outcome.NewlyRegistered);
    }

    [Fact]
    public async Task A_new_registration_reports_its_request_id()
    {
        var service = Substitute.For<IRegistrationService>();
        service.IsRegistered.Returns(false);
        service.IsAccepted.Returns(false);
        service.Register("dev", Arg.Any<bool>())
            .Returns(new RegistrationSolicitationResult { Result = RequestResult.Success, RequestID = "ABC" });
        service.CheckAcceptance("dev", Arg.Any<bool>()).Returns(false);

        var outcome = await LoginRegistrationCheck.RunAsync(service, "dev");

        Assert.True(outcome.NewlyRegistered);
        Assert.Equal("ABC", outcome.RequestId);
        Assert.False(outcome.IsAccepted);
    }

    [Fact]
    public async Task A_registered_and_accepted_device_makes_no_server_call()
    {
        var service = Substitute.For<IRegistrationService>();
        service.IsRegistered.Returns(true);
        service.IsAccepted.Returns(true);

        var outcome = await LoginRegistrationCheck.RunAsync(service, "dev");

        Assert.False(outcome.NewlyRegistered);
        Assert.True(outcome.IsAccepted);
        service.DidNotReceiveWithAnyArgs().Register(default!, default);
        service.DidNotReceiveWithAnyArgs().CheckAcceptance(default!, default);
    }

    [Fact]
    public async Task A_registered_device_is_accepted_once_the_server_says_so()
    {
        var service = Substitute.For<IRegistrationService>();
        service.IsRegistered.Returns(true);
        service.IsAccepted.Returns(false);
        service.CheckAcceptance("dev", Arg.Any<bool>()).Returns(true);

        var outcome = await LoginRegistrationCheck.RunAsync(service, "dev");

        Assert.True(outcome.IsAccepted);
    }
}
