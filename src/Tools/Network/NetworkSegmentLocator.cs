using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using Model.Findings;

namespace Tools.Network;

/// <summary>One declared subnet as the locator reads it: its id and its CIDR as stored.</summary>
public readonly record struct SegmentRef(int Id, string Cidr);

/// <summary>
/// Where a host sits on the network topology map (S83, M112, T711). A host belongs to a segment by <b>containment</b>: the
/// most specific declared segment whose CIDR contains its address. That is computed on every read and never stored, so editing a
/// CIDR re-places hosts without a data migration. A host in no declared segment falls into an automatic group derived from
/// its address, a /24 for IPv4 and a /64 for IPv6, so the map works with nothing declared.
/// </summary>
/// <remarks>
/// CIDR blocks are either nested or disjoint, never partially overlapping, so "overlap" has one meaning here: two segments
/// of the same entity cannot declare the same network, and a segment's parent must contain it. Parsing is
/// <see cref="ApiTokenNetworks.TryParseEntry"/>: strict, no host names, wildcards or zones, host bits zero, never /0.
/// </remarks>
public sealed class NetworkSegmentLocator
{
    /// <summary>The prefix of the automatic group an unplaced IPv4 host falls into.</summary>
    public const int AutomaticIPv4Prefix = 24;

    /// <summary>The prefix of the automatic group an unplaced IPv6 host falls into.</summary>
    public const int AutomaticIPv6Prefix = 64;

    private readonly List<(int Id, IPNetwork Network)> _bySpecificity;

    /// <summary>A segment whose stored CIDR does not parse is left out rather than failing the map; it has no place to hold a host.</summary>
    public NetworkSegmentLocator(IEnumerable<SegmentRef> segments)
    {
        ArgumentNullException.ThrowIfNull(segments);

        _bySpecificity = segments
            .Select(s => ApiTokenNetworks.TryParseEntry(s.Cidr, out var net, out _) ? ((int, IPNetwork)?)(s.Id, net) : null)
            .Where(s => s is not null)
            .Select(s => s!.Value)
            .OrderByDescending(s => s.Item2.PrefixLength)
            .ThenBy(s => s.Item1)
            .ToList();
    }

    /// <summary>The id of the most specific segment containing <paramref name="ip"/>, or null when none does or the text is no address.</summary>
    public int? Locate(string? ip)
    {
        if (!TryReadAddress(ip, out var address)) return null;

        foreach (var (id, network) in _bySpecificity)
            if (network.Family() == address.AddressFamily && network.Contains(address))
                return id;

        return null;
    }

    /// <summary>
    /// The canonical network of the automatic group <paramref name="ip"/> falls into (<c>192.0.2.0/24</c>), or null when
    /// the text is no address.
    /// </summary>
    public static string? AutomaticGroup(string? ip)
    {
        if (!TryReadAddress(ip, out var address)) return null;

        var prefix = address.AddressFamily == AddressFamily.InterNetwork ? AutomaticIPv4Prefix : AutomaticIPv6Prefix;
        return new IPNetwork(Mask(address, prefix), prefix).ToString();
    }

    /// <summary>
    /// A CIDR as the user typed it, in the form it is stored in. False, with the reason, when it is not a network address.
    /// A single address is the one-host network <c>/32</c> (<c>/128</c>).
    /// </summary>
    public static bool TryNormalize(string? cidr, out string canonical, out string? problem)
    {
        canonical = string.Empty;
        if (!ApiTokenNetworks.TryParseEntry(cidr?.Trim(), out var network, out problem)) return false;

        canonical = network.ToString();
        return true;
    }

    /// <summary>True when the network <paramref name="outer"/> contains the whole of <paramref name="inner"/> (equal counts).</summary>
    public static bool Contains(string outer, string inner)
    {
        if (!ApiTokenNetworks.TryParseEntry(outer, out var o, out _) ||
            !ApiTokenNetworks.TryParseEntry(inner, out var i, out _)) return false;

        return o.Family() == i.Family() && o.PrefixLength <= i.PrefixLength && o.Contains(i.BaseAddress);
    }

    /// <summary>
    /// Why a parent is not allowed for a segment, or null when it is: the parent must be another segment, hold the whole
    /// of the child, and not lie below it (a cycle).
    /// </summary>
    public static string? ParentProblem(int childId, string childCidr, int parentId, string parentCidr,
        Func<int, int?> parentOf)
    {
        if (parentId == childId) return "A segment cannot be its own parent.";
        if (!Contains(parentCidr, childCidr)) return $"The parent network {parentCidr} does not contain {childCidr}.";

        // Walk up from the proposed parent: reaching the child again means the parent lies below it.
        var seen = new HashSet<int>();
        for (int? at = parentId; at is not null && seen.Add(at.Value); at = parentOf(at.Value))
            if (at == childId) return "That parent lies inside this segment.";

        return null;
    }

    private static bool TryReadAddress(string? text, out IPAddress address)
    {
        address = IPAddress.None;
        if (string.IsNullOrWhiteSpace(text)) return false;

        // Only what an address is made of: refuses names, "10.0.0.1/24", zones and the legacy IPv4 forms IPAddress would accept.
        var t = text.Trim();
        if (!t.All(c => char.IsAsciiHexDigit(c) || c is '.' or ':')) return false;
        if (!IPAddress.TryParse(t, out var parsed)) return false;
        if (parsed.AddressFamily == AddressFamily.InterNetwork && t.Count(c => c == '.') != 3) return false;

        address = parsed.IsIPv4MappedToIPv6 ? parsed.MapToIPv4() : parsed;
        return true;
    }

    private static IPAddress Mask(IPAddress address, int prefix)
    {
        var bytes = address.GetAddressBytes();
        for (var i = 0; i < bytes.Length; i++)
        {
            var bits = System.Math.Clamp(prefix - i * 8, 0, 8);
            bytes[i] &= (byte)(0xFF << (8 - bits));
        }
        return new IPAddress(bytes);
    }
}

internal static class IPNetworkExtensions
{
    public static AddressFamily Family(this IPNetwork network) => network.BaseAddress.AddressFamily;
}
