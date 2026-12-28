using System;
using System.Collections.Generic;
using System.Linq;
using System.Reactive.Linq;
using GUIClient.Agents;
using GUIClient.ViewModels.Dialogs;
using GUIClient.ViewModels.Dialogs.Parameters;
using GUIClient.ViewModels.Dialogs.Results;
using ReactiveUI;
using ReactiveUI.Binding;
using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace GUIClient.ViewModels.Agents;

/// <summary>One field of the change, old value and new value, as plain text.</summary>
public class AgentWriteChangeRow
{
    public string Field { get; init; } = "";
    public string Before { get; init; } = "";
    public string After { get; init; } = "";

    /// <summary>T359 review #5: the changed span only, so a one-sentence change inside a long text cannot pass unseen.</summary>
    public string Change { get; init; } = "";

    /// <summary>Lines and characters before and after, so text below the fold is announced.</summary>
    public string Size { get; init; } = "";
}

/// <summary>M72 D4: one fact the user must tick before Approve arms; each tick is counted by the dialog.</summary>
public class AgentWriteAcknowledgementRow : ReactiveObject
{
    private readonly Action _changed;

    public AgentWriteAcknowledgementRow(string text, Action changed)
    {
        Text = text;
        _changed = changed;
    }

    public string Text { get; }

    private bool _isTicked;
    public bool IsTicked
    {
        get => _isTicked;
        set
        {
            this.RaiseAndSetIfChanged(ref _isTicked, value);
            _changed();
        }
    }
}

/// <summary>
/// "An AI agent wants to change an item" (T357): the agent, the tool, the item and every field's old and new value.
/// Deny has the focus and Approve arms late (M61 safety rules); closing it any other way, or access ending while it is
/// open, writes nothing.
/// </summary>
public class AgentWriteDialogViewModel : ParameterizedDialogViewModelBase<DialogResultBase, AgentWriteDialogParameter>
{
    public string StrTitle { get; } = Localizer["AgentWriteTitle"];
    public string StrAgentName { get; } = Localizer["AgentName"];
    public string StrTool { get; } = Localizer["AgentWriteTool"];
    public string StrItem { get; } = Localizer["AgentWriteItem"];
    public string StrChanges { get; } = Localizer["AgentWriteChanges"];
    public string StrBefore { get; } = Localizer["AgentWriteBefore"];
    public string StrAfter { get; } = Localizer["AgentWriteAfter"];
    public string StrChange { get; } = Localizer["AgentWriteChange"];
    public string StrNotice { get; } = Localizer["AgentWriteNoticeMSG"];
    public string StrApprove { get; } = Localizer["AgentWriteApprove"];
    public string StrDeny { get; } = Localizer["AgentDeny"];
    public string StrAcknowledgementsRequired { get; } = Localizer["AgentAckRequiredMSG"];

    private string _agentName = "";
    public string AgentName
    {
        get => _agentName;
        set => this.RaiseAndSetIfChanged(ref _agentName, value);
    }

    private string _fingerprint = "";
    public string Fingerprint
    {
        get => _fingerprint;
        set => this.RaiseAndSetIfChanged(ref _fingerprint, value);
    }

    private string _toolName = "";
    public string ToolName
    {
        get => _toolName;
        set => this.RaiseAndSetIfChanged(ref _toolName, value);
    }

    private string _itemText = "";
    public string ItemText
    {
        get => _itemText;
        set => this.RaiseAndSetIfChanged(ref _itemText, value);
    }

    private string _sideEffectsText = "";
    /// <summary>T354 review: what NetRisk itself does when this change lands (a new incident's response plans, notices).</summary>
    public string SideEffectsText
    {
        get => _sideEffectsText;
        set => this.RaiseAndSetIfChanged(ref _sideEffectsText, value);
    }

    private bool _hasSideEffects;
    public bool HasSideEffects
    {
        get => _hasSideEffects;
        set => this.RaiseAndSetIfChanged(ref _hasSideEffects, value);
    }

    private string _queueText = "";
    public string QueueText
    {
        get => _queueText;
        set => this.RaiseAndSetIfChanged(ref _queueText, value);
    }

    private bool _hasQueue;
    public bool HasQueue
    {
        get => _hasQueue;
        set => this.RaiseAndSetIfChanged(ref _hasQueue, value);
    }

    private List<AgentWriteChangeRow> _changes = new();
    public List<AgentWriteChangeRow> Changes
    {
        get => _changes;
        set => this.RaiseAndSetIfChanged(ref _changes, value);
    }

    private List<AgentWriteAcknowledgementRow> _acknowledgements = new();
    /// <summary>M72 D4: the boxes the user must tick, none ticked when the dialog opens.</summary>
    public List<AgentWriteAcknowledgementRow> Acknowledgements
    {
        get => _acknowledgements;
        set => this.RaiseAndSetIfChanged(ref _acknowledgements, value);
    }

    private bool _hasAcknowledgements;
    public bool HasAcknowledgements
    {
        get => _hasAcknowledgements;
        set => this.RaiseAndSetIfChanged(ref _hasAcknowledgements, value);
    }

    private int _requiredAcknowledgements;
    public int RequiredAcknowledgements
    {
        get => _requiredAcknowledgements;
        set => this.RaiseAndSetIfChanged(ref _requiredAcknowledgements, value);
    }

    private int _tickedAcknowledgements;
    public int TickedAcknowledgements
    {
        get => _tickedAcknowledgements;
        set => this.RaiseAndSetIfChanged(ref _tickedAcknowledgements, value);
    }

    private bool _isDecisionArmed;
    /// <summary>False until the dialog has been on screen for the arm delay; Approve is disabled until then.</summary>
    public bool IsDecisionArmed
    {
        get => _isDecisionArmed;
        set => this.RaiseAndSetIfChanged(ref _isDecisionArmed, value);
    }

    public ReactiveCommand<RxVoid, RxVoid> BtApproveClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtDenyClicked { get; }

    public AgentWriteDialogViewModel()
    {
        // M72 D4: armed after the delay and only with every acknowledgement ticked (AgentWriteApproval.CanApprove).
        BtApproveClicked = ReactiveCommand.Create(() => Close(new DialogResultBase { Action = ResultActions.Ok }),
            this.WhenAnyValue(x => x.IsDecisionArmed).CombineLatest(
                this.WhenAnyValue(x => x.TickedAcknowledgements, x => x.RequiredAcknowledgements,
                    (ticked, required) => (Ticked: ticked, Required: required)),
                (armed, boxes) => AgentWriteApproval.CanApprove(armed, boxes.Ticked, boxes.Required)));
        BtDenyClicked = ReactiveCommand.Create(Dismiss);
    }

    /// <summary>Called by the view when it opens: Approve becomes clickable after <paramref name="delay"/>.</summary>
    public void StartArming(System.TimeSpan delay) =>
        Avalonia.Threading.DispatcherTimer.RunOnce(() => IsDecisionArmed = true, delay);

    /// <summary>Closes as a refusal — the deny button, and the prompter when the write stops waiting.</summary>
    public void Dismiss() => Close(new DialogResultBase { Action = ResultActions.Cancel });

    public override void Activate(AgentWriteDialogParameter parameter)
    {
        if (parameter.Prompt is not { } prompt) return;

        AgentName = prompt.AgentName;
        Fingerprint = prompt.AgentFingerprint;
        ToolName = prompt.ToolName;
        // T354: a new item has no id yet; the dialog says so, and every row below is a value the new item gets.
        // T667: a batch over several existing items has no single id (0); its label is the number of items, each a row below.
        ItemText = prompt.NewItem
            ? string.Format(Localizer["AgentWriteNewItemMSG"], KindLabel(prompt.Item.Kind), prompt.ItemLabel)
            : prompt.Item.Id == 0
                ? string.Format(Localizer["AgentWriteBatchItemsMSG"], KindLabel(prompt.Item.Kind), prompt.ItemLabel)
                : string.Format(Localizer["AgentWriteItemValueMSG"], KindLabel(prompt.Item.Kind), prompt.Item.Id,
                    prompt.ItemLabel);
        HasSideEffects = prompt.SideEffectsKey is not null;
        SideEffectsText = prompt.SideEffectsKey is { } sideEffects ? Localizer[sideEffects].Value : "";
        // M72 D4: one unticked box per fact the tool asks the user to acknowledge.
        Acknowledgements = (prompt.Acknowledgements ?? Array.Empty<string>())
            .Select(key => new AgentWriteAcknowledgementRow(AgentWriteApproval.BoxText(Localizer[key].Value,
                prompt.AcknowledgementCounts?.TryGetValue(key, out var count) == true ? count : null), CountTicked)).ToList();
        RequiredAcknowledgements = Acknowledgements.Count;
        HasAcknowledgements = Acknowledgements.Count > 0;
        CountTicked();
        HasQueue = prompt.WaitingCount > 0;
        QueueText = string.Format(Localizer["AgentWriteQueueMSG"], prompt.WaitingCount);
        var empty = Localizer["AgentWriteEmptyValue"];
        // The prompt's label and values are already cleaned in Core (AgentWriteDisplay, review #5).
        Changes = prompt.Changes.Select(c =>
        {
            var (beforeLines, beforeChars) = AgentWriteDisplay.Size(c.Before);
            var (afterLines, afterChars) = AgentWriteDisplay.Size(c.After);
            return new AgentWriteChangeRow
            {
                Field = c.Field,
                Before = string.IsNullOrEmpty(c.Before) ? empty : c.Before,
                After = string.IsNullOrEmpty(c.After) ? empty : c.After,
                Change = AgentWriteDisplay.ChangedSpan(c.Before, c.After),
                Size = string.Format(Localizer["AgentWriteSizeMSG"], beforeLines, beforeChars, afterLines, afterChars)
            };
        }).ToList();
    }

    private void CountTicked() => TickedAcknowledgements = Acknowledgements.Count(a => a.IsTicked);

    /// <summary>The localized name of an item kind (risk, finding…), shared by the status bar and the activity panel.</summary>
    public static string KindLabel(string kind) => kind switch
    {
        AgentItemKinds.Risk => Localizer["AgentItemKindRisk"],
        AgentItemKinds.Finding => Localizer["AgentItemKindFinding"],
        AgentItemKinds.Incident => Localizer["AgentItemKindIncident"],
        AgentItemKinds.ResponsePlan => Localizer["AgentItemKindResponsePlan"],
        AgentItemKinds.Assessment => Localizer["AgentItemKindAssessment"],
        AgentItemKinds.AssessmentRun => Localizer["AgentItemKindAssessmentRun"],
        AgentItemKinds.Entity => Localizer["AgentItemKindEntity"],
        AgentItemKinds.Host => Localizer["AgentItemKindHost"],
        AgentItemKinds.EntityDocument => Localizer["AgentItemKindEntityDocument"],
        AgentItemKinds.RiskCorrelation => Localizer["AgentItemKindRiskCorrelation"],
        AgentItemKinds.Kri => Localizer["AgentItemKindKri"],
        AgentItemKinds.ReassessmentEvent => Localizer["AgentItemKindReassessmentEvent"],
        AgentItemKinds.RiskCommittee => Localizer["AgentItemKindRiskCommittee"],
        AgentItemKinds.ThirdParty => Localizer["AgentItemKindThirdParty"],
        AgentItemKinds.DataCatalogueRecord => Localizer["AgentItemKindDataCatalogueRecord"],
        AgentItemKinds.LegalRequirement => Localizer["AgentItemKindLegalRequirement"],
        AgentItemKinds.Dpia => Localizer["AgentItemKindDpia"],
        AgentItemKinds.AiModel => Localizer["AgentItemKindAiModel"],
        _ => kind
    };
}
