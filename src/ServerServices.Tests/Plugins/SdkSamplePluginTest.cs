using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Contracts;
using Contracts.Data;
using Contracts.Extensions;
using JetBrains.Annotations;
using McMaster.NETCore.Plugins;
using Model.Plugins;
using NSubstitute;
using ServerServices.Plugins.Extensions;
using ServerServices.Plugins.Manifest;
using ServerServices.Services;
using Xunit;

namespace ServerServices.Tests.Plugins;

/// <summary>
/// T622 (S79): the sample the SDK's authoring guide tells an author to copy. It is built from the SDK, loaded in its own
/// context and asked for each of its sources, and its answers go through the host's own projection, so the guide cannot
/// show a manifest this host refuses or a value it would not draw.
/// </summary>
[TestSubject(typeof(PluginManifestReader))]
public class SdkSamplePluginTest
{
    private static readonly string Staged =
        Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "PluginFixtures.Sample", "ExampleBoardPlugin.dll");

    private static PluginManifest Manifest()
    {
        Assert.True(File.Exists(Staged),
            "The SDK sample was not staged. See the StageVaultPluginFixture target in ServerServices.Tests.csproj.");
        var read = PluginManifestReader.ReadFromAssembly(Staged);
        Assert.Null(read.Error);
        Assert.Empty(read.Warnings);
        Assert.Equal(PluginManifestStatus.Valid, read.Status);
        return read.Manifest!;
    }

    [Fact]
    public void TheSampleIsAPluginThisHostAccepts()
    {
        var manifest = Manifest();
        Assert.False(File.Exists(Path.Combine(Path.GetDirectoryName(Staged)!, "Contracts.dll")));

        using var loader = PluginLoader.CreateFromAssemblyFile(Staged, sharedTypes: PluginsService.SharedPluginTypes);
        var type = Assert.Single(loader.LoadDefaultAssembly().GetTypes(), t => typeof(INetriskPlugin).IsAssignableFrom(t));
        var plugin = (INetriskPlugin)Activator.CreateInstance(type)!;

        Assert.Null(PluginIdentityCheck.Refusal(manifest, [plugin]));
        Assert.Contains(manifest.Navigation.Single().Icon, PluginUiIcons.Allowed);
    }

    /// <summary>Every source the manifest declares answers, and the host draws every declared column and tile of it.</summary>
    [Fact]
    public async Task EveryDeclaredSourceAnswersWithWhatTheHostDraws()
    {
        var data = Data(Risk(1, 8.5), Risk(2, null));

        var board = await AskAsync("board", "totals", data);
        Assert.Equal([("Risks", 2d), ("Scored 7 or more", 1d)], board.Metrics!.Select(m => (m.Label, m.Value!.Value)));

        var rows = (await AskAsync("board", "risks", data)).Rows!;
        var columns = Component("board", "risks").Columns.Select(c => c.Key).ToArray();
        Assert.Equal(columns.Order(), rows[0].Values.Keys.Order());
        Assert.Equal(["1", "2"], rows.Select(r => r.ActionValue));

        var risk = await AskAsync("risk", "facts", data, new() { ["riskId"] = "1" });
        Assert.Equal(["Risk", "Status", "Score", "Updated"], risk.Row!.Select(f => f.Label));
        Assert.All(risk.Row!, f => Assert.NotNull(f.Value));
    }

    [Fact]
    public async Task ARiskTheReaderDoesNotAnswerReadsAsNothingFound()
    {
        Assert.Empty((await AskAsync("risk", "facts", Data(), new() { ["riskId"] = "9" })).Row!);
        Assert.Empty((await AskAsync("risk", "facts", Data())).Row!);
    }

    [Fact]
    public async Task TheFilterReachesTheReader()
    {
        var data = Data(Risk(1, 5));

        await AskAsync("board", "risks", data, filters: new() { ["status"] = "New" });

        await data.Received(1).ListRisksAsync(Arg.Is<PluginRiskQuery>(q => q.Status == "New"), Arg.Any<CancellationToken>());
    }

    /// <summary>It pages by the cursor, stops inside the query's budget, and says that it did.</summary>
    [Fact]
    public async Task ALongRegisterIsCountedUpToAPointAndTheBoardSaysSo()
    {
        var data = Substitute.For<IPluginDataReader>();
        data.ListRisksAsync(Arg.Any<PluginRiskQuery>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            var id = (call.Arg<PluginRiskQuery>().AfterId ?? 0) + 1;
            return new PluginPage<PluginRiskRecord> { Items = [Risk(id, 5)], NextAfterId = id };
        });

        var answer = await AskAsync("board", "totals", data);

        Assert.Equal(5, answer.Metrics![0].Value);
        Assert.Equal("Counted the first 5 risks only.", answer.Message);
    }

    /// <summary>A refusal is the host's to explain, so the sample lets it through.</summary>
    [Fact]
    public async Task TheReadersRefusalIsLetThrough()
    {
        var data = Substitute.For<IPluginDataReader>();
        data.ListRisksAsync(Arg.Any<PluginRiskQuery>(), Arg.Any<CancellationToken>())
            .Returns<PluginPage<PluginRiskRecord>>(_ => throw new PluginPermissionDeniedException("data.risks.read"));

        await Assert.ThrowsAsync<PluginPermissionDeniedException>(() => AskAsync("board", "totals", data));
    }

    /// <summary>The guide's manifest-embedding line is the one the sample builds with.</summary>
    [Fact]
    public void TheGuideShowsTheEmbeddingTheSampleUses()
    {
        const string embedding = """<EmbeddedResource Include="netrisk-plugin.json" LogicalName="netrisk-plugin.json" />""";
        var sdk = Path.Combine(Path.GetDirectoryName(ThisFile())!, "..", "..", "..", "libs", "netrisk-plugin-sdk");
        Assert.SkipUnless(Directory.Exists(sdk), "The sources are not beside this build.");

        Assert.Contains(embedding, File.ReadAllText(Path.Combine(sdk, "README.md")));
        Assert.Contains(embedding, File.ReadAllText(Path.Combine(sdk, "samples", "ExampleBoardPlugin", "ExampleBoardPlugin.csproj")));
    }

    private static string ThisFile([CallerFilePath] string path = "") => path;

    private static PluginManifestComponent Component(string window, string source) =>
        Manifest().Windows.Single(w => w.Id == window).Components.Single(c => c.Source == source);

    private static async Task<PluginQueryResultView> AskAsync(string window, string source, IPluginDataReader data,
        Dictionary<string, string>? parameters = null, Dictionary<string, string>? filters = null)
    {
        var component = Component(window, source);
        using var loader = PluginLoader.CreateFromAssemblyFile(Staged, sharedTypes: PluginsService.SharedPluginTypes);
        var type = loader.LoadDefaultAssembly().GetTypes().Single(t => typeof(INetriskUiExtensionPlugin).IsAssignableFrom(t));
        var plugin = (INetriskUiExtensionPlugin)Activator.CreateInstance(type)!;
        plugin.Initialize(null);

        var answer = await plugin.QueryAsync(
            new PluginQueryRequest { WindowId = window, SourceId = source, Parameters = parameters ?? [], Filters = filters ?? [] },
            new PluginQueryContext
            {
                Data = data, Caller = new PluginCaller { Culture = "en-US", Pseudonym = new string('0', 32) },
                Logger = Substitute.For<IPluginQueryLogger>()
            }, CancellationToken.None);

        return PluginQueryResultProjection.Project(answer, [component], CultureInfo.GetCultureInfo("en-US"));
    }

    private static PluginRiskRecord Risk(int id, double? score) => new()
    {
        Id = id, Subject = $"Example risk {id}", Status = "New", CurrentScore = score,
        UpdatedAt = new DateTime(2026, 3, 1, 12, 0, 0, DateTimeKind.Utc)
    };

    private static IPluginDataReader Data(params PluginRiskRecord[] risks)
    {
        var data = Substitute.For<IPluginDataReader>();
        data.ListRisksAsync(Arg.Any<PluginRiskQuery>(), Arg.Any<CancellationToken>())
            .Returns(new PluginPage<PluginRiskRecord> { Items = risks });
        data.GetRiskAsync(Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(call => risks.FirstOrDefault(r => r.Id == call.Arg<int>()));
        return data;
    }
}
