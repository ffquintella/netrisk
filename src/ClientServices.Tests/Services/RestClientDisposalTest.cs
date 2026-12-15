using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace ClientServices.Tests.Services;

/// <summary>
/// Every <c>RestService.GetClient()</c> builds a new <c>RestClient</c>, which owns its own <c>HttpClient</c>, handler and
/// connection pool. A client that is not disposed keeps all of that alive until the finalizer runs; the 10-second
/// notification poll alone left ~3,800 of them behind in a five-hour session. This guard fails when a service takes a
/// client into a plain <c>var</c> instead of <c>using var</c>.
/// </summary>
public class RestClientDisposalTest
{
    private static readonly Regex Undisposed =
        new(@"^\s*(var|RestClient|IRestClient)\s+\w+\s*=\s*.*\bGet(Reliable)?Client\(", RegexOptions.Compiled);

    [Fact]
    public void NoServiceHoldsARestClientWithoutDisposingIt()
    {
        var offenders = Directory
            .EnumerateFiles(Path.Combine(SourceRoot(), "ClientServices"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                        && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .SelectMany(f => File.ReadLines(f).Select((line, i) => (f, line, n: i + 1)))
            .Where(x => Undisposed.IsMatch(x.line))
            .Select(x => $"{Path.GetFileName(x.f)}:{x.n}")
            .ToList();

        Assert.True(offenders.Count == 0,
            "RestClient taken without 'using var' (it leaks an HttpClient and its connection pool): " +
            string.Join(", ", offenders));
    }

    private static string SourceRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "src", "netrisk.sln")))
            directory = directory.Parent;

        Assert.NotNull(directory);
        return Path.Combine(directory!.FullName, "src");
    }
}
