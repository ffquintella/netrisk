using System;
using System.Collections.Generic;
using DAL.Enums;

namespace Model.Plugins;

/// <summary>
/// One row of a plugin's access log as an administrator sees it (S79 D3.7, T612): who read what kind of record through the
/// plugin, how many and how it ended — never which records, a filter or a value.
/// </summary>
public sealed class PluginDataAccessEventView
{
    public long Id { get; set; }

    public int InstallationId { get; set; }

    public string? PluginVersion { get; set; }

    /// <summary>The user the plugin read for; null once that user was deleted.</summary>
    public int? UserId { get; set; }

    public string? UserName { get; set; }

    public string Capability { get; set; } = string.Empty;

    public PluginDataAccessOperation Operation { get; set; }

    /// <summary>The source of the manifest that was running.</summary>
    public string? SourceId { get; set; }

    public int RowCount { get; set; }

    public PluginDataAccessOutcome Outcome { get; set; }

    /// <summary>The host an outbound request named; never a path.</summary>
    public string? TargetHost { get; set; }

    /// <summary>The same for every call of one query.</summary>
    public string? CorrelationId { get; set; }

    public DateTime CreatedAt { get; set; }
}

/// <summary>A page of a plugin's access log, newest first.</summary>
public sealed class PluginDataAccessPage
{
    public List<PluginDataAccessEventView> Items { get; set; } = new();

    public int Page { get; set; }

    public int PageSize { get; set; }

    public int Total { get; set; }
}
