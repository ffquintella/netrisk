using System;

namespace GUIClient.Tools.Severity;

/// <summary>Where the chosen minimum severity is kept between sessions (the user's configuration file).</summary>
public interface ISeverityFilterStore
{
    string? Read();
    void Write(string value);
}

/// <summary>
/// The shell's severity filter (S83). One minimum severity for the whole window: only the shell writes it, a screen
/// that opted in reads it. It is a view preference, not an authorization rule — it narrows what a screen asks for
/// and never widens what an entity scope returns, because it travels as one more filter term on the screen's own
/// query.
/// </summary>
public sealed class SeverityFilterState
{
    /// <summary>The configuration key the choice is stored under.</summary>
    public const string StorageKey = "severityFilterMinimum";

    private readonly ISeverityFilterStore? _store;
    private int _minimum;

    public SeverityFilterState(ISeverityFilterStore? store = null)
    {
        _store = store;
        _minimum = Parse(store?.Read());
    }

    /// <summary>Raised after <see cref="Minimum"/> changes, with the new value.</summary>
    public event EventHandler<int>? Changed;

    /// <summary>The lowest severity (0..4) that passes; 0 means every severity, i.e. no filter.</summary>
    public int Minimum
    {
        get => _minimum;
        set
        {
            var next = SeverityScale.Clamp(value);
            if (next == _minimum) return;
            _minimum = next;
            _store?.Write(next.ToString(System.Globalization.CultureInfo.InvariantCulture));
            Changed?.Invoke(this, next);
        }
    }

    /// <summary>True when the filter narrows anything.</summary>
    public bool IsActive => _minimum > SeverityScale.Min;

    public bool Matches(int severity) => SeverityScale.Clamp(severity) >= _minimum;

    public bool MatchesCriticality(int? criticality) => Matches(SeverityScale.FromCriticality(criticality));

    /// <summary>
    /// The Sieve term for a severity field stored as its digit (<c>impact&gt;=3</c>), or <c>null</c> when the filter is
    /// off, so a caller joins it to its own filter only when there is something to add.
    /// </summary>
    public string? ToSieveTerm(string field)
    {
        if (string.IsNullOrWhiteSpace(field)) throw new ArgumentException("A field name is required.", nameof(field));
        return IsActive ? $"{field}>={_minimum}" : null;
    }

    /// <summary>Joins the filter onto a Sieve filter string with the comma Sieve reads as AND.</summary>
    public string? Combine(string? existing, string field)
    {
        var term = ToSieveTerm(field);
        if (term is null) return existing;
        return string.IsNullOrWhiteSpace(existing) ? term : existing + "," + term;
    }

    /// <summary>Reads a stored value; anything missing or unreadable is "all severities".</summary>
    public static int Parse(string? stored) =>
        int.TryParse(stored, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var v)
            ? SeverityScale.Clamp(v)
            : SeverityScale.Min;
}
