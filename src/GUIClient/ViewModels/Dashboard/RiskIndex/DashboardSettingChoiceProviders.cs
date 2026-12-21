using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using GUIClient.Tools.Dashboard;
using GUIClient.Tools.RiskIndex;

namespace GUIClient.ViewModels.Dashboard.RiskIndex;

/// <summary>
/// The Vision One connections a <c>vendor.v1cri</c>'s <c>connection</c> setting offers (S61 §6.4; T459): those the server
/// lists a CRI for at the user's default node, by name. Read once per dashboard and kept, like the nodes; a failed read
/// is not kept, so the next customise session asks again.
/// </summary>
public sealed class DashboardVendorConnectionChoices
{
    private readonly Func<IRiskIndexService> _service;
    private readonly Func<string, string> _unnamed;
    private Task<IReadOnlyList<DashboardSettingOption>>? _choices;

    public DashboardVendorConnectionChoices(Func<IRiskIndexService> service, Func<string, string> unnamed)
    {
        _service = service ?? throw new ArgumentNullException(nameof(service));
        _unnamed = unnamed ?? throw new ArgumentNullException(nameof(unnamed));
    }

    /// <summary>The choices of <paramref name="setting"/>: the connections for a connection setting, nothing for any other.</summary>
    public async Task<IReadOnlyList<DashboardSettingOption>> ForAsync(DashboardPanelSetting setting,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(setting);
        if (setting.Kind != DashboardSettingKind.Connection) return [];

        // Read without the caller's token: one closed edit bar must not cancel the read another is waiting for.
        var choices = _choices ??= DashboardVendorReads.ConnectionChoicesAsync(_service(), _unnamed, CancellationToken.None);
        try
        {
            return await choices.WaitAsync(cancellationToken);
        }
        finally
        {
            if (choices.IsFaulted || choices.IsCanceled) _choices = null;
        }
    }
}

/// <summary>
/// The one provider the dashboard's host gives its edit bars (T457, T459): the index nodes for a <c>node</c> setting, the
/// Vision One connections for a <c>connection</c> setting, nothing for a closed list. It resolves the index service from
/// the container, so the dashboard view-model never names the index's contracts.
/// </summary>
public static class DashboardSettingChoiceProviders
{
    public static DashboardSettingChoices For(IServiceProvider services, TextLookup text)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(text);
        return Compose(DashboardIcrNodeChoices.For(services, text),
            new DashboardVendorConnectionChoices(() => DashboardVendorReads.Service(services),
                id => string.Format(CultureInfo.CurrentCulture, RiskText.Get(text, DashboardCustomiseTexts.ConnectionIdFormat), id)).ForAsync);
    }

    /// <summary>Each setting goes to the provider of its kind; a closed list asks neither.</summary>
    public static DashboardSettingChoices Compose(DashboardSettingChoices nodes, DashboardSettingChoices connections)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        ArgumentNullException.ThrowIfNull(connections);
        return (setting, cancellationToken) => setting.Kind switch
        {
            DashboardSettingKind.Node => nodes(setting, cancellationToken),
            DashboardSettingKind.Connection => connections(setting, cancellationToken),
            _ => Task.FromResult<IReadOnlyList<DashboardSettingOption>>([])
        };
    }
}
