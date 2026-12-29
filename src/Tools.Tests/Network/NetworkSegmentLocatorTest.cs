using System.Collections.Generic;
using JetBrains.Annotations;
using Tools.Network;
using Xunit;

namespace Tools.Tests.Network;

[TestSubject(typeof(NetworkSegmentLocator))]
public class NetworkSegmentLocatorTest
{
    private static NetworkSegmentLocator Locator(params (int Id, string Cidr)[] segments) =>
        new(System.Linq.Enumerable.Select(segments, s => new SegmentRef(s.Id, s.Cidr)));

    [Fact]
    public void The_most_specific_segment_wins()
    {
        var locator = Locator((1, "10.0.0.0/8"), (2, "10.1.0.0/16"), (3, "10.1.2.0/24"));

        Assert.Equal(3, locator.Locate("10.1.2.40"));
        Assert.Equal(2, locator.Locate("10.1.9.1"));
        Assert.Equal(1, locator.Locate("10.200.0.1"));
    }

    [Fact]
    public void The_order_the_segments_are_given_in_does_not_matter() =>
        Assert.Equal(3, Locator((3, "10.1.2.0/24"), (1, "10.0.0.0/8"), (2, "10.1.0.0/16")).Locate("10.1.2.40"));

    [Theory]
    [InlineData("10.1.2.0", 3)]      // first address of a /24
    [InlineData("10.1.2.255", 3)]    // last address of a /24
    [InlineData("10.1.3.0", 2)]      // one past it
    public void A_host_on_a_boundary_belongs_to_the_segment_that_holds_it(string ip, int expected) =>
        Assert.Equal(expected, Locator((2, "10.1.0.0/16"), (3, "10.1.2.0/24")).Locate(ip));

    [Fact]
    public void A_host_in_no_segment_is_unplaced() => Assert.Null(Locator((1, "10.0.0.0/8")).Locate("192.0.2.1"));

    [Fact]
    public void Addresses_of_the_other_family_are_never_contained()
    {
        var locator = Locator((1, "10.0.0.0/8"), (2, "2001:db8::/32"));

        Assert.Equal(2, locator.Locate("2001:db8::10"));
        Assert.Null(locator.Locate("2001:db9::1"));
        Assert.Equal(1, locator.Locate("10.0.0.1"));
    }

    [Fact]
    public void An_ipv4_address_written_mapped_is_the_ipv4_address() =>
        Assert.Equal(1, Locator((1, "10.0.0.0/8")).Locate("::ffff:10.2.3.4"));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("host.example.com")]
    [InlineData("10.0.0.1/24")]
    [InlineData("10.0.1")]
    [InlineData("10.0.0.256")]
    [InlineData("fe80::1%eth0")]
    public void Text_that_is_no_address_is_unplaced(string? ip) => Assert.Null(Locator((1, "0.0.0.0/1"), (2, "10.0.0.0/8")).Locate(ip));

    [Fact]
    public void A_segment_with_an_unreadable_cidr_holds_nothing_and_does_not_fail_the_rest()
    {
        var locator = Locator((1, "not-a-network"), (2, "10.0.0.0/8"));

        Assert.Equal(2, locator.Locate("10.0.0.1"));
    }

    [Theory]
    [InlineData("192.0.2.77", "192.0.2.0/24")]
    [InlineData("10.20.30.40", "10.20.30.0/24")]
    [InlineData("2001:db8:1:2:3:4:5:6", "2001:db8:1:2::/64")]
    [InlineData("::ffff:192.0.2.5", "192.0.2.0/24")]
    public void An_unplaced_host_falls_into_its_automatic_group(string ip, string group) =>
        Assert.Equal(group, NetworkSegmentLocator.AutomaticGroup(ip));

    [Fact]
    public void No_address_has_no_automatic_group() => Assert.Null(NetworkSegmentLocator.AutomaticGroup("name"));

    [Theory]
    [InlineData("192.0.2.0/24", "192.0.2.0/24")]
    [InlineData(" 192.0.2.0/24 ", "192.0.2.0/24")]
    [InlineData("192.0.2.9", "192.0.2.9/32")]
    [InlineData("2001:db8::/32", "2001:db8::/32")]
    public void A_cidr_is_stored_in_canonical_form(string typed, string stored)
    {
        Assert.True(NetworkSegmentLocator.TryNormalize(typed, out var canonical, out var problem), problem);
        Assert.Equal(stored, canonical);
    }

    [Theory]
    [InlineData("192.0.2.5/24")]    // host bits set
    [InlineData("0.0.0.0/0")]       // every address
    [InlineData("192.0.2.0/33")]
    [InlineData("192.0.2.0/024")]
    [InlineData("example.com")]
    [InlineData("")]
    [InlineData(null)]
    public void A_cidr_that_is_not_a_network_address_is_refused_with_a_reason(string? typed)
    {
        Assert.False(NetworkSegmentLocator.TryNormalize(typed, out _, out var problem));
        Assert.False(string.IsNullOrWhiteSpace(problem));
    }

    [Theory]
    [InlineData("10.0.0.0/8", "10.1.0.0/16", true)]
    [InlineData("10.0.0.0/8", "10.0.0.0/8", true)]
    [InlineData("10.1.0.0/16", "10.0.0.0/8", false)]
    [InlineData("10.0.0.0/8", "11.0.0.0/24", false)]
    [InlineData("10.0.0.0/8", "2001:db8::/32", false)]
    public void Contains_means_the_whole_inner_network_is_inside(string outer, string inner, bool expected) =>
        Assert.Equal(expected, NetworkSegmentLocator.Contains(outer, inner));

    [Fact]
    public void A_parent_that_holds_the_child_is_allowed() =>
        Assert.Null(NetworkSegmentLocator.ParentProblem(2, "10.1.0.0/16", 1, "10.0.0.0/8", _ => null));

    [Fact]
    public void A_segment_is_not_its_own_parent() =>
        Assert.NotNull(NetworkSegmentLocator.ParentProblem(1, "10.0.0.0/8", 1, "10.0.0.0/8", _ => null));

    [Fact]
    public void A_parent_that_does_not_hold_the_child_is_refused() =>
        Assert.Contains("does not contain",
            NetworkSegmentLocator.ParentProblem(2, "10.1.0.0/16", 1, "192.0.2.0/24", _ => null));

    /// <summary>Segment 1 (a /8) already sits under 2 (a /16 would have to hold it, which it cannot), but the walk guards against bad data anyway.</summary>
    [Fact]
    public void A_parent_chain_that_returns_to_the_child_is_a_cycle()
    {
        var parents = new Dictionary<int, int?> { [1] = 2, [2] = 3, [3] = 2 };

        // 10.0.0.0/8 as the parent of 5; the walk from it never reaches 5 but loops 1->2->3->2: it must stop, not hang.
        Assert.Null(NetworkSegmentLocator.ParentProblem(5, "10.1.0.0/16", 1, "10.0.0.0/8", id => parents.GetValueOrDefault(id)));
        // Proposing 2 as the parent of 1: the walk from 2 reaches 3 then 2 again — and never 1 — so only containment decides.
        Assert.NotNull(NetworkSegmentLocator.ParentProblem(3, "10.1.0.0/16", 1, "10.0.0.0/8", id => parents.GetValueOrDefault(id)));
    }
}
