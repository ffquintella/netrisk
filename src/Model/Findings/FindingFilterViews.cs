using System;

namespace Model.Findings;

/// <summary>
/// A saved view of the findings list (M81, T528, S69) as the API answers it: the filter text and the search text, never
/// chips (the client rebuilds them). A caller sees their own views and the shared ones.
/// </summary>
public class FindingFilterViewDto
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;

    /// <summary>The filter, in the syntax the list endpoint's <c>filters</c> parameter takes.</summary>
    public string Filter { get; set; } = string.Empty;

    public string? SearchText { get; set; }

    public bool IsShared { get; set; }

    /// <summary>Whether this is the caller's default view. Always false on another user's shared view.</summary>
    public bool IsDefault { get; set; }

    /// <summary>Whether the caller owns the view — and so may edit and delete it.</summary>
    public bool IsOwner { get; set; }

    public int OwnerId { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime? UpdatedAt { get; set; }
}

/// <summary>The body of <c>POST</c> and <c>PUT /Vulnerabilities/FilterViews</c>.</summary>
public class FindingFilterViewRequest
{
    public string Name { get; set; } = string.Empty;

    public string? Filter { get; set; }

    public string? SearchText { get; set; }

    /// <summary>Visible to every user who reads findings. Writing a shared view needs <see cref="FindingFilterViewRules.SharePermission"/>.</summary>
    public bool IsShared { get; set; }

    /// <summary>Make this the owner's default view; the previous default stops being one in the same save.</summary>
    public bool IsDefault { get; set; }
}

/// <summary>The rules of saved findings views (S69 §Decisions taken) that both tiers read.</summary>
public static class FindingFilterViewRules
{
    /// <summary>
    /// The permission a write whose result is a shared view needs (creating one, editing one that stays shared, sharing a
    /// personal one). The <c>Admin</c> role claim passes it, as it passes every permission. Seeded by <c>Data/132.sql</c>
    /// and granted there to the <c>Administrator</c> role only.
    /// </summary>
    public const string SharePermission = "vulnerabilities_share_views";

    public const int MaxNameLength = 100;

    /// <summary>Also the longest <c>filters</c> the facets endpoint accepts, so a saved filter always fits a facets call.</summary>
    public const int MaxFilterLength = 4000;

    public const int MaxSearchTextLength = 500;

    /// <summary>The most views one user may own.</summary>
    public const int MaxViewsPerOwner = 100;
}
