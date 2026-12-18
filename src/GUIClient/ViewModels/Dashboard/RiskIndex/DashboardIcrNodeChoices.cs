using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using DAL.Enums;
using GUIClient.Tools.Dashboard;
using GUIClient.Tools.RiskIndex;
using Model.Exceptions;
using Model.RiskIndex;

namespace GUIClient.ViewModels.Dashboard.RiskIndex;

/// <summary>
/// The nodes an index panel's <c>node</c> setting offers (S61 §6.4; T457): the organization and its top-level units for
/// global scope, the claimed entities otherwise — what the module's own scope picker starts from. Read once per
/// dashboard and kept; a failed read is not kept, so the next customise session asks again.
/// </summary>
public sealed class DashboardIcrNodeChoices
{
    private readonly Func<IRiskIndexService> _service;
    private readonly NodeLabels _labels;
    private Task<IReadOnlyList<DashboardSettingOption>>? _choices;

    public DashboardIcrNodeChoices(Func<IRiskIndexService> service, NodeLabels labels)
    {
        _service = service ?? throw new ArgumentNullException(nameof(service));
        _labels = labels ?? throw new ArgumentNullException(nameof(labels));
    }

    /// <summary>
    /// The provider the dashboard's host offers its edit bars, resolving the index service from
    /// <paramref name="services"/> — so the dashboard view-model never names the index's contracts.
    /// </summary>
    public static DashboardSettingChoices For(IServiceProvider services, TextLookup text)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(text);
        var labels = new NodeLabels(RiskText.Get(text, "RiskOverviewOrganization"), RiskText.Get(text, "RiskOverviewMyScope"),
            RiskText.Get(text, "RiskExploreUnassigned"));
        var choices = new DashboardIcrNodeChoices(
            () => services.GetService(typeof(IRiskIndexService)) as IRiskIndexService
                  ?? throw new InvalidOperationException("The risk index service is not registered."), labels);
        return choices.ForAsync;
    }

    /// <summary>The choices of <paramref name="setting"/>: the nodes for a node setting, nothing for any other.</summary>
    public async Task<IReadOnlyList<DashboardSettingOption>> ForAsync(DashboardPanelSetting setting,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(setting);
        if (setting.Kind != DashboardSettingKind.Node) return [];

        // Read without the caller's token: one closed edit bar must not cancel the read another is waiting for.
        var choices = _choices ??= ReadAsync(_service(), _labels, CancellationToken.None);
        try
        {
            return await choices.WaitAsync(cancellationToken);
        }
        finally
        {
            if (choices.IsFaulted || choices.IsCanceled) _choices = null;
        }
    }

    /// <summary>
    /// The organization and the units under it; a scoped user, refused the organization (403
    /// <c>org_requires_global_scope</c>), gets the entities of their scope instead.
    /// </summary>
    public static async Task<IReadOnlyList<DashboardSettingOption>> ReadAsync(IRiskIndexService service, NodeLabels labels,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(service);
        try
        {
            var units = await service.GetNodesAsync(null, RiskIndexDimension.Unit, null, null, cancellationToken);
            return new[] { new DashboardSettingOption(NodeKeyRules.Organization, labels.Organization) }
                .Concat(Rows(units, labels))
                .ToList();
        }
        catch (InvalidHttpRequestException refusal) when (refusal is
                   { ErrorCode: RiskApiCodes.OrgRequiresGlobalScope, StatusCode: HttpStatusCode.Forbidden })
        {
            var scope = await service.GetNodesAsync(RiskIndexNodeKey.Scope, RiskIndexDimension.Unit, null, null,
                cancellationToken);
            return Rows(scope, labels).ToList();
        }
    }

    private static IEnumerable<DashboardSettingOption> Rows(RiskIndexNodeChildrenDto children, NodeLabels labels) =>
        children.Rows
            .Where(r => NodeKeyRules.IsCanonicalText(r.Node.Key))
            .Select(r => new DashboardSettingOption(r.Node.Key, NodeKeyDisplay.EntityLabel(r.Node, labels)));
}
