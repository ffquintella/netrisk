using System;
using System.Collections.Generic;
using System.Linq;
using Model.Plugins;

namespace GUIClient.Tools.Plugins;

/// <summary>
/// What the plugin approval dialog will send (S79 D2.3, D2.4, T608), kept free of Avalonia so it is tested directly.
/// Every capability starts granted exactly as requested; the administrator can only narrow it or deny it. The server
/// re-checks all of this — the draft exists so the dialog never offers what the server would refuse.
/// </summary>
public sealed class PluginApprovalDraft
{
    /// <summary>The list parameters a grant narrows by unticking values.</summary>
    public enum ListKind { Items, Windows, LinkHosts, Hosts }

    /// <summary>Why Approve is not available yet; the dialog shows one sentence per blocker.</summary>
    public enum Blocker { CannotBeApproved, RequiredDenied, EmptySelection, UnsignedNotAcknowledged, HighRiskNotAcknowledged }

    public const string Summary = "summary";
    public const string Detail = "detail";

    private readonly PluginApprovalRequestView _request;

    public PluginApprovalDraft(PluginApprovalRequestView request)
    {
        _request = request;
        Items = request.Capabilities.Select(c => new Item(c)).ToList();
    }

    public IReadOnlyList<Item> Items { get; }

    public bool AcknowledgeUnsigned { get; set; }

    public bool AcknowledgeHighRisk { get; set; }

    public bool NeedsUnsignedAcknowledgement => _request.RequiresUnsignedAcknowledgement;

    /// <summary>Any data read together with outbound calls, counting what this decision grants and what it carries over.</summary>
    public bool NeedsHighRiskAcknowledgement
    {
        get
        {
            var granted = Items.Where(i => i.EffectivelyGranted).Select(i => i.Capability).ToList();
            return granted.Any(PluginCapabilityIds.IsDataRead) && granted.Contains(PluginCapabilityIds.NetOutbound);
        }
    }

    public IReadOnlyList<Blocker> Blockers
    {
        get
        {
            var blockers = new List<Blocker>();
            if (!_request.CanBeApproved) blockers.Add(Blocker.CannotBeApproved);
            if (Items.Any(i => i.CanBeDecided && i.Required && !i.Granted)) blockers.Add(Blocker.RequiredDenied);
            if (Items.Any(i => i.CanBeDecided && i.Granted && i.HasEmptySelection)) blockers.Add(Blocker.EmptySelection);
            if (NeedsUnsignedAcknowledgement && !AcknowledgeUnsigned) blockers.Add(Blocker.UnsignedNotAcknowledged);
            if (NeedsHighRiskAcknowledgement && !AcknowledgeHighRisk) blockers.Add(Blocker.HighRiskNotAcknowledged);
            return blockers;
        }
    }

    public bool CanApprove => Blockers.Count == 0;

    /// <summary>
    /// One decision per capability the administrator decides. A carried-over capability of an upgrade and one this host
    /// does not support are left out: the server carries the first and denies the second.
    /// </summary>
    public PluginApprovalDecision ToDecision(bool enableNow) => new()
    {
        ManifestSha256 = _request.ManifestSha256,
        AcknowledgeUnsigned = NeedsUnsignedAcknowledgement && AcknowledgeUnsigned,
        AcknowledgeHighRisk = NeedsHighRiskAcknowledgement && AcknowledgeHighRisk,
        EnableNow = enableNow,
        Decisions = Items.Where(i => i.CanBeDecided).Select(i => i.ToInput()).ToList()
    };

    /// <summary>One requested capability and how the administrator is granting it.</summary>
    public sealed class Item
    {
        private readonly PluginCapabilityRequestView _view;
        private readonly PluginCapabilityParameters _requested;
        private readonly Dictionary<ListKind, List<string>> _selected = new();
        private bool _granted;
        private int _maxRows;
        private string? _fieldSet;

        internal Item(PluginCapabilityRequestView view)
        {
            _view = view;
            _requested = view.Requested ?? new PluginCapabilityParameters();
            _granted = CanBeDecided;
            foreach (var kind in Enum.GetValues<ListKind>())
                if (List(_requested, kind) is { } values) _selected[kind] = values.ToList();
            _maxRows = _requested.MaxRows ?? 0;
            _fieldSet = _requested.FieldSet;
        }

        public string Capability => _view.Capability;

        public bool Required => _view.Required;

        public bool Known => _view.Known;

        public PluginCapabilityDelta Delta => _view.Delta;

        public string? PublisherWhy => _view.PublisherWhy;

        /// <summary>False for a capability this host does not support, and for one an upgrade carries over unchanged.</summary>
        public bool CanBeDecided => _view.Known && _view.NeedsDecision;

        /// <summary>Granted by this decision; an undecidable capability stays as it is.</summary>
        public bool Granted
        {
            get => _granted;
            set => _granted = CanBeDecided && value;
        }

        /// <summary>Whether the plugin will hold it after the decision: decided here, or carried over from the active grant.</summary>
        internal bool EffectivelyGranted => CanBeDecided ? _granted : _view.Known && _view.Granted is not null;

        public IReadOnlyList<string> Choices(ListKind kind) => List(_requested, kind) ?? [];

        public IReadOnlyList<string> Selected(ListKind kind) =>
            _selected.TryGetValue(kind, out var values) ? values : [];

        /// <summary>Ticks or unticks a value of one list; a value that list did not request is ignored.</summary>
        public void SetSelected(ListKind kind, string value, bool selected)
        {
            var requested = Choices(kind);
            if (!_selected.TryGetValue(kind, out var values) || !requested.Contains(value, StringComparer.Ordinal)) return;
            values.Remove(value);
            if (selected) values.Add(value);
            values.Sort((a, b) => IndexOf(requested, a).CompareTo(IndexOf(requested, b)));
        }

        internal bool HasEmptySelection => _selected.Values.Any(v => v.Count == 0);

        public bool HasMaxRows => _requested.MaxRows is not null;

        /// <summary>What the manifest asked for: the most the administrator can grant.</summary>
        public int? MaxRowsLimit => _requested.MaxRows;

        /// <summary>Between 1 and what was requested.</summary>
        public int MaxRows
        {
            get => _maxRows;
            set => _maxRows = _requested.MaxRows is { } cap ? Math.Clamp(value, 1, cap) : _maxRows;
        }

        /// <summary><c>summary</c>, or <c>detail</c> when that is what was requested.</summary>
        public IReadOnlyList<string> FieldSetChoices => _requested.FieldSet switch
        {
            Detail => [Summary, Detail],
            Summary => [Summary],
            _ => []
        };

        public string? FieldSet
        {
            get => _fieldSet;
            set
            {
                if (value is not null && FieldSetChoices.Contains(value, StringComparer.Ordinal)) _fieldSet = value;
            }
        }

        internal PluginCapabilityDecisionInput ToInput()
        {
            if (!_granted) return new PluginCapabilityDecisionInput { Capability = Capability, Grant = false };

            var parameters = new PluginCapabilityParameters
            {
                Items = Copy(ListKind.Items), Windows = Copy(ListKind.Windows), LinkHosts = Copy(ListKind.LinkHosts),
                Hosts = Copy(ListKind.Hosts), FieldSet = _fieldSet, MaxRows = _requested.MaxRows is null ? null : _maxRows,
                EntityIds = _requested.EntityIds?.ToList(), Subject = _requested.Subject
            };
            return new PluginCapabilityDecisionInput { Capability = Capability, Grant = true, Parameters = parameters };
        }

        private List<string>? Copy(ListKind kind) => _selected.TryGetValue(kind, out var values) ? values.ToList() : null;

        private static int IndexOf(IReadOnlyList<string> values, string value)
        {
            for (var i = 0; i < values.Count; i++)
                if (string.Equals(values[i], value, StringComparison.Ordinal)) return i;
            return int.MaxValue;
        }

        private static List<string>? List(PluginCapabilityParameters parameters, ListKind kind) => kind switch
        {
            ListKind.Items => parameters.Items,
            ListKind.Windows => parameters.Windows,
            ListKind.LinkHosts => parameters.LinkHosts,
            ListKind.Hosts => parameters.Hosts,
            _ => null
        };
    }
}
