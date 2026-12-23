using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using JetBrains.Annotations;
using Model.Findings;
using Xunit;

namespace ServerServices.Tests.Track3;

/// <summary>
/// T596 (S77 D7, S82 N8): a token's allowed client networks are parsed strictly — an IPv4 or IPv6 address or a canonical
/// CIDR range, nothing else — normalised to one canonical CIDR form, duplicates collapsed, at most 20 entries. An empty
/// list is no restriction. Every address and range here is from the documentation ranges (RFC 5737, RFC 3849).
/// </summary>
[TestSubject(typeof(ApiTokenNetworks))]
public class ApiTokenNetworksTest
{
    private static IReadOnlyList<string> Normalized(params string?[] entries)
    {
        Assert.True(ApiTokenNetworks.TryNormalize(entries, out var networks, out var problem), problem);
        return networks.Select(n => n.ToString()).ToList();
    }

    private static string Refusal(params string?[] entries)
    {
        Assert.False(ApiTokenNetworks.TryNormalize(entries, out _, out var problem));
        Assert.False(string.IsNullOrWhiteSpace(problem));
        return problem!;
    }

    [Theory]
    [InlineData("192.0.2.10", "192.0.2.10/32")]
    [InlineData("198.51.100.0/24", "198.51.100.0/24")]
    [InlineData("192.0.2.7/32", "192.0.2.7/32")]
    [InlineData("2001:DB8::/32", "2001:db8::/32")]
    [InlineData("2001:db8:0:0::1", "2001:db8::1/128")]
    [InlineData("2001:db8::1/128", "2001:db8::1/128")]
    [InlineData("::ffff:192.0.2.10", "192.0.2.10/32")]
    [InlineData("::ffff:192.0.2.0/120", "192.0.2.0/24")]
    [InlineData("10.0.0.0/8", "10.0.0.0/8")]
    public void TestAnEntryIsNormalisedToItsCanonicalCidr(string entry, string expected)
    {
        Assert.Equal([expected], Normalized(entry));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData(null)]
    [InlineData("app.example.com")]
    [InlineData("localhost")]
    [InlineData("192.0.2.*")]
    [InlineData("*")]
    [InlineData("192.0.2.0/33")]
    [InlineData("2001:db8::/129")]
    [InlineData("192.0.2.5/24")]
    [InlineData("2001:db8::1/32")]
    [InlineData("192.0.2")]
    [InlineData("1")]
    [InlineData("3221225985")]
    [InlineData("0xc0.0.2.1")]
    [InlineData("192.0.2.010")]
    [InlineData("fe80::1%4")]
    [InlineData("[2001:db8::1]")]
    [InlineData(" 192.0.2.1")]
    [InlineData("192.0.2.1 ")]
    [InlineData("192.0.2.0/")]
    [InlineData("/24")]
    [InlineData("192.0.2.0/24/8")]
    [InlineData("192.0.2.0/024")]
    [InlineData("192.0.2.0/-1")]
    [InlineData("192.0.2.0/+24")]
    [InlineData("192.0.2.0,198.51.100.0")]
    [InlineData("ffff:ffff:ffff:ffff:ffff:ffff:ffff:ffff:ffff/128")]
    public void TestAnEntryThatIsNotAnAddressOrACanonicalRangeIsRefused(string? entry)
    {
        Refusal(entry);
    }

    /// <summary>/0 is every address: a list that holds it restricts nothing while looking like a restriction.</summary>
    [Theory]
    [InlineData("0.0.0.0/0")]
    [InlineData("::/0")]
    [InlineData("::ffff:0.0.0.0/96")]
    public void TestAZeroPrefixIsRefused(string entry)
    {
        Assert.Contains("/0", Refusal(entry));
    }

    [Fact]
    public void TestTheRefusalNamesTheEntry()
    {
        Assert.Contains("app.example.com", Refusal("192.0.2.0/24", "app.example.com"));
    }

    [Fact]
    public void TestAnEntryTooLongIsRefusedBeforeItIsParsed()
    {
        var problem = Refusal(new string('1', ApiTokenNetworks.MaxEntryLength + 1));
        Assert.DoesNotContain(new string('1', ApiTokenNetworks.MaxEntryLength + 1), problem);
    }

    [Fact]
    public void TestAtMostTwentyEntriesCountedAsSent()
    {
        var twenty = Enumerable.Range(1, 20).Select(i => $"192.0.2.{i}").ToArray();
        Assert.Equal(20, Normalized(twenty).Count);

        // Counted before duplicates collapse: 21 entries are refused even when one repeats another.
        Assert.Contains("20", Refusal([.. twenty, "192.0.2.1"]));
    }

    [Fact]
    public void TestDuplicatesCollapseAfterNormalisationInTheOrderFirstSent()
    {
        Assert.Equal(["198.51.100.0/24", "192.0.2.10/32"],
            Normalized("198.51.100.0/24", "192.0.2.10", "192.0.2.10/32", "::ffff:192.0.2.10"));
    }

    [Fact]
    public void TestNoListAndAnEmptyListAreNoRestriction()
    {
        Assert.True(ApiTokenNetworks.TryNormalize(null, out var none, out _));
        Assert.Empty(none);
        Assert.True(ApiTokenNetworks.TryNormalize([], out var empty, out _));
        Assert.Empty(empty);
        Assert.Null(ApiTokenNetworks.ToStored(empty));
        Assert.Empty(ApiTokenNetworks.ToDisplay(null));
    }

    [Fact]
    public void TestTheStoredFormRoundTrips()
    {
        Assert.True(ApiTokenNetworks.TryNormalize(["192.0.2.0/24", "2001:db8::/32"], out var networks, out _));

        var stored = ApiTokenNetworks.ToStored(networks);

        Assert.Equal("192.0.2.0/24,2001:db8::/32", stored);
        Assert.Equal(["192.0.2.0/24", "2001:db8::/32"], ApiTokenNetworks.ToDisplay(stored));
        Assert.True(ApiTokenNetworks.TryReadStored(stored, out var read));
        Assert.Equal(networks, read);
    }

    /// <summary>Twenty of the longest entries fit the column, so a list the parser accepts is always storable.</summary>
    [Fact]
    public void TestTheLongestListFitsTheColumn()
    {
        var longest = Enumerable.Range(1, 20).Select(i => $"2001:db8:ffff:ffff:ffff:ffff:ffff:{i:x4}/128").ToArray();
        Assert.True(ApiTokenNetworks.TryNormalize(longest, out var networks, out var problem), problem);

        Assert.InRange(ApiTokenNetworks.ToStored(networks)!.Length, 1, ApiTokenNetworks.StoredMaxLength);
    }

    /// <summary>A stored value the parser cannot read fails closed: dropping the entry could leave no restriction at all.</summary>
    [Theory]
    [InlineData("192.0.2.0/24,app.example.com")]
    [InlineData("192.0.2.0/24,,198.51.100.0/24")]
    [InlineData("192.0.2.5/24")]
    public void TestAStoredValueThatDoesNotParseIsNotRead(string stored)
    {
        Assert.False(ApiTokenNetworks.TryReadStored(stored, out _));
    }

    private static IReadOnlyList<IPNetwork> List(params string[] entries)
    {
        Assert.True(ApiTokenNetworks.TryNormalize(entries, out var networks, out var problem), problem);
        return networks;
    }

    [Theory]
    [InlineData("192.0.2.0/24", "192.0.2.0", true)]
    [InlineData("192.0.2.0/24", "192.0.2.255", true)]
    [InlineData("192.0.2.0/24", "192.0.3.0", false)]
    [InlineData("192.0.2.0/24", "198.51.100.7", false)]
    [InlineData("192.0.2.10/32", "192.0.2.10", true)]
    [InlineData("192.0.2.10/32", "192.0.2.11", false)]
    [InlineData("2001:db8::/32", "2001:db8:1234::1", true)]
    [InlineData("2001:db8::/32", "2001:db9::1", false)]
    [InlineData("2001:db8::1/128", "2001:db8::1", true)]
    [InlineData("2001:db8::1/128", "2001:db8::2", false)]
    [InlineData("192.0.2.0/24", "::ffff:192.0.2.7", true)]
    [InlineData("192.0.2.0/24", "::ffff:198.51.100.7", false)]
    [InlineData("192.0.2.0/24", "2001:db8::1", false)]
    [InlineData("2001:db8::/32", "192.0.2.1", false)]
    public void TestAnAddressIsAllowedOnlyInsideTheList(string network, string address, bool allowed)
    {
        Assert.Equal(allowed, ApiTokenNetworks.Allows(List(network), IPAddress.Parse(address)));
    }

    [Fact]
    public void TestAnEmptyListAllowsEveryAddressAndAnUnknownOneOnlyWithoutAList()
    {
        Assert.True(ApiTokenNetworks.Allows([], IPAddress.Parse("198.51.100.7")));
        Assert.True(ApiTokenNetworks.Allows([], null));
        Assert.False(ApiTokenNetworks.Allows(List("192.0.2.0/24"), null));
    }

    [Theory]
    [InlineData(new[] { "192.0.2.0/24" }, new[] { "192.0.2.128/25" }, true)]
    [InlineData(new[] { "192.0.2.0/24" }, new[] { "192.0.2.0/24" }, true)]
    [InlineData(new[] { "192.0.2.0/24", "198.51.100.0/24" }, new[] { "198.51.100.9" }, true)]
    [InlineData(new[] { "192.0.2.0/24" }, new[] { "192.0.2.0/23" }, false)]
    [InlineData(new[] { "192.0.2.0/24" }, new[] { "192.0.2.128/25", "198.51.100.0/24" }, false)]
    [InlineData(new[] { "192.0.2.0/24" }, new string[0], false)]
    [InlineData(new[] { "2001:db8::/32" }, new[] { "2001:db8:1::/48" }, true)]
    [InlineData(new[] { "2001:db8::/32" }, new[] { "192.0.2.0/24" }, false)]
    [InlineData(new string[0], new[] { "192.0.2.0/24" }, true)]
    [InlineData(new string[0], new string[0], true)]
    public void TestNarrowingKeepsEveryNewEntryInsideAnOldOne(string[] current, string[] proposed, bool narrowing)
    {
        Assert.Equal(narrowing, ApiTokenNetworks.IsNarrowing(List(proposed), List(current)));
    }
}
