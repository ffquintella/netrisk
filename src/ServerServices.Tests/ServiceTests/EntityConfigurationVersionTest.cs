using System.Threading.Tasks;
using JetBrains.Annotations;
using Model.Entities;
using Model.Exceptions;
using ServerServices.Interfaces;
using ServerServices.Services;
using Xunit;

namespace ServerServices.Tests.ServiceTests;

/// <summary>
/// T569: a write whose body declares an entity-configuration version that is not the server's is refused (409), because
/// the PUT's reconcile reads every property that version does not know as cleared. Over the shipped configuration.
/// </summary>
[TestSubject(typeof(EntitiesService))]
public class EntityConfigurationVersionTest : InMemoryServiceTestBase
{
    private readonly IEntitiesService _service;

    public EntityConfigurationVersionTest() => _service = GetService<IEntitiesService>();

    private async Task<string> CurrentAsync() => (await _service.GetEntitiesConfigurationAsync()).Version;

    [Fact]
    public async Task TestTheServersOwnVersionIsAccepted()
    {
        var current = await CurrentAsync();

        _service.EnsureConfigurationCurrent(current);
        _service.EnsureConfigurationCurrent($" {current} ");
    }

    /// <summary>An older client declares nothing: it is not checked, as before T569.</summary>
    [Fact]
    public void TestABodyThatDeclaresNoVersionIsNotChecked()
    {
        _service.EnsureConfigurationCurrent(null);
    }

    [Theory]
    [InlineData("2.9")]
    [InlineData("2.10")]  // the version before T683's 2.11
    [InlineData("2.11")]  // the version before T684's 2.12
    [InlineData("2.12")]  // the version before T702's 2.13
    [InlineData("2.1")]   // what a YAML reader makes of an unquoted 2.10
    [InlineData("99.0")]  // newer is refused too: the body may carry keys this configuration does not declare
    [InlineData("")]
    public async Task TestAnyOtherVersionIsRefusedWithTheConflictCodeAndTheServersVersion(string declared)
    {
        var current = await CurrentAsync();

        var refused = Assert.Throws<EntityWriteRefusedException>(() => _service.EnsureConfigurationCurrent(declared));

        Assert.Equal((EntityWriteErrors.ConfigurationChanged, 409), (refused.Error, refused.StatusCode));
        Assert.Contains(current, refused.Message);
    }
}
