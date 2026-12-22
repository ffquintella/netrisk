using System;
using System.Collections.Generic;
using System.Linq;
using ServerServices.Integrations.Connectors;
using ServerServices.Integrations.IssueTrackers.Jira;
using ServerServices.Integrations.SecurityScorecard;
using ServerServices.Integrations.Tenable;
using ServerServices.Integrations.TrendMicro;

namespace ServerServices.Integrations;

/// <summary>
/// T681 (S82 D1.2): the external providers NetRisk's own importers write — to <c>hosts.external_provider</c> and
/// <c>host_external_ids.provider</c> — read from each importer's own constant, so a renamed provider stays reserved. A
/// systemic caller naming one is refused (400 <c>provider_reserved</c>), so it can never claim an object an importer owns.
/// Matched without regard to case, as the hosts' columns compare.
/// </summary>
public static class ReservedExternalProviders
{
    public static IReadOnlySet<string> Names { get; } = new HashSet<string>(
        new[]
        {
            JiraIntegrationService.ExternalProvider, // the Jira Assets import (Track 4.6)
            TrendMicroService.ProviderName, // the Vision One inventory sync
            SecurityScorecardService.ProviderName, // the SecurityScorecard domains
            TenableService.ProviderName // the built-in Tenable sync
        }.Concat(ConnectorKindProfiles.All.Select(p => p.IdentityProvider)), // every connector kind the host knows
        StringComparer.OrdinalIgnoreCase);

    public static bool IsReserved(string? provider) => !string.IsNullOrEmpty(provider) && Names.Contains(provider);
}
