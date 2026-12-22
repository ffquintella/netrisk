namespace ServerServices.Systemic;

/// <summary>Paging and text-parameter bounds of the <c>/Systemic/v1</c> lists (S77 D6).</summary>
public static class SystemicPaging
{
    public const int DefaultPageSize = 50;
    public const int MaxPageSize = 200;
    public const int MaxTextParameterLength = 100;

    /// <summary>A 1-based page and a page size from 1 to <see cref="MaxPageSize"/>, silently clamped as <c>FilterBounds</c> does.</summary>
    public static (int Page, int PageSize) Clamp(int? page, int? pageSize)
    {
        var size = pageSize is null or < 1 ? DefaultPageSize : System.Math.Min(pageSize.Value, MaxPageSize);
        return (page is null or < 1 ? 1 : page.Value, size);
    }

    /// <summary>
    /// A text filter, trimmed; null when blank. Refused over <see cref="MaxTextParameterLength"/> rather than cut, since a
    /// cut filter would answer a different question than the one asked.
    /// </summary>
    public static string? Text(string name, string? value)
    {
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text)) return null;
        if (text.Length > MaxTextParameterLength)
            throw SystemicRequestException.InvalidParameter(name, $"must be at most {MaxTextParameterLength} characters");
        return text;
    }
}
