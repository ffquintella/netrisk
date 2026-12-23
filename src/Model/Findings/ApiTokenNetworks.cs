using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Sockets;

namespace Model.Findings;

/// <summary>
/// T596 (S77 D7, S82 N8): the client networks an API token is accepted from. Each entry is an IPv4 or IPv6 address or a
/// canonical CIDR range, parsed strictly (no host name, wildcard, zone or legacy IPv4 form), normalised to one CIDR form
/// (<c>192.0.2.10</c> is <c>192.0.2.10/32</c>; an IPv4-mapped entry its IPv4 form). An empty list is no restriction.
/// Shared by the API and the desktop; pinned by <c>ServerServices.Tests/Track3/ApiTokenNetworksTest</c>.
/// </summary>
public static class ApiTokenNetworks
{
    /// <summary>Entries a token may list, counted as sent, before duplicates collapse.</summary>
    public const int MaxEntries = 20;

    /// <summary>The longest entry: an uncompressed IPv6 address and <c>/128</c>.</summary>
    public const int MaxEntryLength = 43;

    /// <summary>The width of <c>api_tokens.allowed_networks</c>; twenty of the longest canonical entries fit.</summary>
    public const int StoredMaxLength = 1024;

    private const char Separator = ',';

    /// <summary>
    /// Parses and normalises <paramref name="entries"/>: null or empty is no restriction. False, with a sentence naming
    /// the first entry refused, when there are more than <see cref="MaxEntries"/> or any entry does not parse.
    /// </summary>
    public static bool TryNormalize(IReadOnlyCollection<string?>? entries, out IReadOnlyList<IPNetwork> networks,
        out string? problem)
    {
        networks = [];
        problem = null;
        if (entries is null || entries.Count == 0) return true;

        if (entries.Count > MaxEntries)
        {
            problem = $"An API token lists at most {MaxEntries} allowed networks; {entries.Count} were sent.";
            return false;
        }

        var parsed = new List<IPNetwork>(entries.Count);
        foreach (var entry in entries)
        {
            if (!TryParseEntry(entry, out var network, out problem)) return false;
            if (!parsed.Contains(network)) parsed.Add(network);
        }

        networks = parsed;
        return true;
    }

    /// <summary>
    /// One entry: an address (a host route) or a canonical CIDR range. False with the reason otherwise. The reason names
    /// the entry unless it is longer than any valid one, which is refused before it is read.
    /// </summary>
    public static bool TryParseEntry(string? entry, out IPNetwork network, out string? problem)
    {
        network = default;
        problem = null;

        if (string.IsNullOrEmpty(entry))
        {
            problem = "An allowed network cannot be empty.";
            return false;
        }

        if (entry.Length > MaxEntryLength)
        {
            problem = $"An allowed network is at most {MaxEntryLength} characters.";
            return false;
        }

        var notAnAddress = $"\"{entry}\" is not an IP address or a CIDR range; host names, wildcards and zones are not accepted.";

        // Only what an address and a prefix are made of: this alone refuses names, wildcards, zones, brackets and spaces.
        if (!entry.All(c => char.IsAsciiHexDigit(c) || c is '.' or ':' or '/'))
        {
            problem = notAnAddress;
            return false;
        }

        var parts = entry.Split('/');
        if (parts.Length > 2 || !TryParseAddress(parts[0], out var address))
        {
            problem = notAnAddress;
            return false;
        }

        var bits = address.AddressFamily == AddressFamily.InterNetwork ? 32 : 128;
        var prefix = bits;
        if (parts.Length == 2)
        {
            // Digits only and written without a leading zero, so "/024", "/+24" and "/-1" are refused rather than read.
            var text = parts[1];
            if (text.Length is 0 or > 3 || !text.All(char.IsAsciiDigit) ||
                !int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out prefix) ||
                prefix.ToString(CultureInfo.InvariantCulture) != text || prefix > bits)
            {
                problem = $"\"{entry}\" has a prefix that is not a number from 1 to {bits}.";
                return false;
            }
        }

        var masked = Mask(address, prefix);
        if (!masked.Equals(address))
        {
            problem = $"\"{entry}\" is not a network address: write {masked}/{prefix} for the network, or the address alone.";
            return false;
        }

        // A mapped range is the IPv4 range it maps, so a connection that arrives mapped and one that does not match alike.
        // Below /96 a mapped address cannot be canonical (bits 80 to 95 are ones), so it never gets here.
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
            prefix -= 96;
        }

        if (prefix == 0)
        {
            problem = $"\"{entry}\" is /0, every address: leave the list empty for no restriction.";
            return false;
        }

        network = new IPNetwork(address, prefix);
        return true;
    }

    /// <summary>The stored form: canonical entries joined by commas, or null for no restriction.</summary>
    public static string? ToStored(IReadOnlyList<IPNetwork> networks)
    {
        ArgumentNullException.ThrowIfNull(networks);
        if (networks.Count == 0) return null;

        var stored = string.Join(Separator, networks.Select(n => n.ToString()));
        if (stored.Length > StoredMaxLength)
            throw new ArgumentException($"The allowed networks take {stored.Length} characters; the column holds {StoredMaxLength}.",
                nameof(networks));
        return stored;
    }

    /// <summary>The stored entries as a view shows them; empty for no restriction.</summary>
    public static IReadOnlyList<string> ToDisplay(string? stored) =>
        string.IsNullOrEmpty(stored) ? [] : stored.Split(Separator);

    /// <summary>
    /// Reads a stored value. False when any entry does not parse: the caller must refuse the token (fail closed), since
    /// dropping the entry could leave an empty list, and an empty list is no restriction.
    /// </summary>
    public static bool TryReadStored(string? stored, out IReadOnlyList<IPNetwork> networks)
    {
        networks = [];
        if (string.IsNullOrEmpty(stored)) return true;

        if (!TryNormalize(stored.Split(Separator), out var parsed, out _)) return false;

        networks = parsed;
        return true;
    }

    /// <summary>
    /// Whether a request from <paramref name="remote"/> is inside the list: always with no list; never from an unknown
    /// address when there is one. An IPv4-mapped address (a dual-stack listener's view of an IPv4 client) is matched as
    /// the IPv4 address it maps.
    /// </summary>
    public static bool Allows(IReadOnlyList<IPNetwork> networks, IPAddress? remote)
    {
        ArgumentNullException.ThrowIfNull(networks);
        if (networks.Count == 0) return true;
        if (remote is null) return false;

        var address = remote.IsIPv4MappedToIPv6 ? remote.MapToIPv4() : remote;
        return networks.Any(n => n.Contains(address));
    }

    /// <summary>
    /// Whether <paramref name="proposed"/> accepts no address <paramref name="current"/> refuses: every proposed range lies
    /// inside a current one. With no current list anything narrows (or keeps) it; emptying a list never does.
    /// </summary>
    public static bool IsNarrowing(IReadOnlyList<IPNetwork> proposed, IReadOnlyList<IPNetwork> current)
    {
        ArgumentNullException.ThrowIfNull(proposed);
        ArgumentNullException.ThrowIfNull(current);
        if (current.Count == 0) return true;
        if (proposed.Count == 0) return false;

        return proposed.All(p => current.Any(c =>
            c.BaseAddress.AddressFamily == p.BaseAddress.AddressFamily &&
            p.PrefixLength >= c.PrefixLength &&
            c.Contains(p.BaseAddress)));
    }

    /// <summary>
    /// The dotted-quad IPv4 form only (four decimal parts written as the address prints: no leading zero, no octal or
    /// hexadecimal part, no shortened form), or an IPv6 address without a zone.
    /// </summary>
    private static bool TryParseAddress(string text, out IPAddress address)
    {
        address = IPAddress.None;
        if (text.Length == 0 || !IPAddress.TryParse(text, out var parsed)) return false;

        if (text.Contains(':'))
        {
            if (parsed.AddressFamily != AddressFamily.InterNetworkV6 || parsed.ScopeId != 0) return false;
        }
        else if (parsed.AddressFamily != AddressFamily.InterNetwork ||
                 !string.Equals(parsed.ToString(), text, StringComparison.Ordinal))
        {
            return false;
        }

        address = parsed;
        return true;
    }

    /// <summary><paramref name="address"/> with every bit past <paramref name="prefix"/> cleared.</summary>
    private static IPAddress Mask(IPAddress address, int prefix)
    {
        var bytes = address.GetAddressBytes();
        for (var i = 0; i < bytes.Length; i++)
        {
            var keep = Math.Clamp(prefix - i * 8, 0, 8);
            bytes[i] &= (byte)(0xFF << (8 - keep));
        }

        return new IPAddress(bytes);
    }
}
