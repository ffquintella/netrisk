using System;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using ServerServices.Integrations;

namespace ServerServices.Systemic;

/// <summary>
/// T681 (S82 D1.1, D1.2, D1.7): the rules of an external identity — <c>externalProvider</c> and <c>externalId</c> — wherever
/// a <c>/Systemic/v1</c> request names one: a body field (400 <c>invalid_field</c>), a query or path parameter (400
/// <c>invalid_parameter</c>, before any lookup). Both are given together or not at all, and are taken exactly as sent:
/// never trimmed, never case-folded, since they are compared byte for byte (<c>utf8mb4_bin</c>).
/// </summary>
public static class SystemicExternalIdentity
{
    public const string ProviderField = "externalProvider";
    public const string IdField = "externalId";
    public const int ProviderMaxLength = 32;
    public const int IdMaxLength = 128;

    // \z, not $: $ also matches before a final line break, which would let "provider\n" through.
    private static readonly Regex ProviderPattern = new(@"^[A-Za-z0-9._-]{1,32}\z", RegexOptions.CultureInvariant);

    /// <summary>What a body asked for: nothing (<see cref="Given"/> false), an explicit null pair, or a valid pair.</summary>
    public readonly record struct Requested(bool Given, string? Provider, string? Id)
    {
        public bool Matches(string? provider, string? id) =>
            string.Equals(Provider, provider, StringComparison.Ordinal) && string.Equals(Id, id, StringComparison.Ordinal);
    }

    /// <summary>Why <paramref name="value"/> is not a provider, or null when it is one.</summary>
    public static string? ProviderProblem(string value) =>
        ProviderPattern.IsMatch(value)
            ? null
            : $"must be 1 to {ProviderMaxLength} letters, digits, '.', '_' or '-'";

    /// <summary>Why <paramref name="value"/> is not an external id, or null when it is one: 1 to 128 printable characters.</summary>
    public static string? IdProblem(string value)
    {
        if (value.Length == 0) return "must not be empty";
        if (value.Length > IdMaxLength) return $"must be at most {IdMaxLength} characters";
        if (char.IsWhiteSpace(value[0]) || char.IsWhiteSpace(value[^1])) return "must not begin or end with white space";

        for (var index = 0; index < value.Length;)
        {
            // A lone surrogate is not a character at all, and utf8mb4 cannot store it.
            if (!Rune.TryGetRuneAt(value, index, out var rune)) return "is not valid text";
            if (Rune.IsControl(rune) || Rune.GetUnicodeCategory(rune) is UnicodeCategory.Format
                    or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator or UnicodeCategory.PrivateUse
                    or UnicodeCategory.OtherNotAssigned)
                return "contains control or formatting characters";
            index += rune.Utf16SequenceLength;
        }

        return null;
    }

    /// <summary>
    /// The pair a body names. Absent both: not given. Present, both JSON null: an explicit empty pair. One without the
    /// other, a non-string or a malformed value: 400 <c>invalid_field</c>.
    /// </summary>
    public static Requested FromBody(SystemicBody fields)
    {
        if (!fields.Has(ProviderField) && !fields.Has(IdField)) return default;

        var provider = fields.Exact(ProviderField);
        var id = fields.Exact(IdField);
        if (provider is null && id is null) return new Requested(true, null, null);
        if (provider is null)
            throw SystemicRequestException.InvalidField(ProviderField, $"is required together with '{IdField}'");
        if (id is null) throw SystemicRequestException.InvalidField(IdField, $"is required together with '{ProviderField}'");
        if (ProviderProblem(provider) is { } providerProblem)
            throw SystemicRequestException.InvalidField(ProviderField, providerProblem);
        if (IdProblem(id) is { } idProblem) throw SystemicRequestException.InvalidField(IdField, idProblem);
        return new Requested(true, provider, id);
    }

    /// <summary>
    /// The pair a list filter names, or null when it names none (both absent or empty). One without the other or a
    /// malformed value: 400 <c>invalid_parameter</c>.
    /// </summary>
    public static (string Provider, string Id)? FromQuery(string? provider, string? id)
    {
        if (string.IsNullOrEmpty(provider) && string.IsNullOrEmpty(id)) return null;
        if (string.IsNullOrEmpty(provider))
            throw SystemicRequestException.InvalidParameter(ProviderField, $"is required together with '{IdField}'");
        if (string.IsNullOrEmpty(id))
            throw SystemicRequestException.InvalidParameter(IdField, $"is required together with '{ProviderField}'");
        return Parameters(provider, id, ProviderField, IdField);
    }

    /// <summary>The pair a path names: both required and valid, or 400 <c>invalid_parameter</c> before any lookup (D1.7).</summary>
    public static (string Provider, string Id) FromPath(string? provider, string? id) =>
        Parameters(provider, id, "provider", "externalId");

    private static (string Provider, string Id) Parameters(string? provider, string? id, string providerName, string idName)
    {
        if (ProviderProblem(provider ?? "") is { } providerProblem)
            throw SystemicRequestException.InvalidParameter(providerName, providerProblem);
        if (IdProblem(id ?? "") is { } idProblem) throw SystemicRequestException.InvalidParameter(idName, idProblem);
        return (provider!, id!);
    }

    /// <summary>400 <c>provider_reserved</c> for a provider an importer writes (<see cref="ReservedExternalProviders"/>).</summary>
    public static void RefuseReserved(string? provider)
    {
        if (ReservedExternalProviders.IsReserved(provider))
            throw new SystemicRequestException(400, "provider_reserved",
                $"The provider '{provider}' is written by NetRisk's own importers and is not given through this API. " +
                "Nothing was written.");
    }
}
