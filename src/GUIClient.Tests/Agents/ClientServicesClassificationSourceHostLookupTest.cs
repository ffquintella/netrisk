using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using DAL.Entities;
using GUIClient.Agents;
using JetBrains.Annotations;
using NSubstitute;
using Xunit;

namespace GUIClient.Tests.Agents;

/// <summary>
/// The agents' classification reads the hosts of a whole result in one go (T362). The server now refuses a filter that
/// expands to more than a hundred conditions (M81 review: a longer chain can overflow its stack), and every id of
/// <c>id==1|2|…</c> is one, so the lookup asks at most a hundred ids at a time. Before, one call named them all: above a
/// hundred it was refused, every host read as unknown, and the items linked to one were withheld.
/// </summary>
[TestSubject(typeof(ClientServicesClassificationSource))]
public class ClientServicesClassificationSourceHostLookupTest
{
    private readonly IHostsService _hosts = Substitute.For<IHostsService>();
    private readonly List<string> _filters = [];

    private ClientServicesClassificationSource Source()
    {
        _hosts.GetFilteredAsync(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<string?>(), Arg.Any<string?>())
            .Returns(c =>
            {
                var filter = c.ArgAt<string?>(2)!;
                _filters.Add(filter);
                var hosts = filter["id==".Length..].Split('|')
                    .Select(id => new Host { Id = int.Parse(id, CultureInfo.InvariantCulture), HostName = "h" + id })
                    .ToList();
                return Task.FromResult((hosts, hosts.Count));
            });

        return new ClientServicesClassificationSource(Substitute.For<IEntitiesService>(),
            Substitute.For<IDataCatalogueService>(), Substitute.For<IRiskFlagsService>(), _hosts,
            Substitute.For<IAssessmentsService>(), Substitute.For<IRiskChainService>());
    }

    [Fact]
    public async Task TestMoreThanAHundredHostsAreReadInBatchesTheServerAccepts()
    {
        var ids = Enumerable.Range(1, 250).ToList();

        var hosts = await Source().HostsAsync(ids, CancellationToken.None);

        Assert.Equal(ids, hosts.Select(h => h.Id).OrderBy(id => id));
        Assert.Equal(3, _filters.Count);
        Assert.All(_filters, f => Assert.True(f["id==".Length..].Split('|').Length <= ClientServicesClassificationSource.HostLookupBatch));
        await _hosts.Received(2).GetFilteredAsync(100, 1, Arg.Any<string?>(), Arg.Is<string?>(s => s == null));
        await _hosts.Received(1).GetFilteredAsync(50, 1, Arg.Any<string?>(), Arg.Is<string?>(s => s == null));
    }

    [Fact]
    public async Task TestAHundredHostsOrFewerAreOneCallAndNoneIsNoCall()
    {
        var source = Source();

        Assert.Equal(100, (await source.HostsAsync(Enumerable.Range(1, 100).ToList(), CancellationToken.None)).Count);
        Assert.Single(_filters);
        Assert.Empty(await source.HostsAsync([], CancellationToken.None));
        Assert.Single(_filters);
    }
}
