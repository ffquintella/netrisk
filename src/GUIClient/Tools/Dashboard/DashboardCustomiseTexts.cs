using System;
using System.Collections.Generic;
using System.Linq;
using GUIClient.Tools.RiskIndex;

namespace GUIClient.Tools.Dashboard;

/// <summary>
/// T455 (S61 §6.2, §8.3, §9.2): the words of the customise mode — the header and edit toolbar, the panel edit bar, the
/// [Add panel] catalogue, the confirmations and every refusal — each a key in the three <c>Localization*.resx</c>. A key
/// with no resource reads as itself, as the localizer does, so a missing string is visible rather than blank.
/// </summary>
public static class DashboardCustomiseTexts
{
    // Header and edit toolbar.
    public const string Customise = "DashboardCustomise";
    public const string CustomiseHint = "DashboardCustomiseHint";
    public const string AddPanel = "DashboardAddPanel";
    public const string Undo = "DashboardUndo";
    public const string Save = "Save";
    public const string Cancel = "Cancel";
    public const string RestoreDefault = "DashboardRestoreDefault";
    public const string Overwrite = "DashboardOverwrite";
    public const string Reload = "Reload";
    public const string Retry = DashboardHostTexts.Retry;
    public const string KeyboardHint = "DashboardEditKeyboardHintMSG";
    public const string NothingToSave = "DashboardNothingToSaveMSG";
    public const string AlreadyDefault = "DashboardAlreadyDefaultMSG";

    // Why customising is off, and what the header says about the layout it shows (§6.5, §8.3).
    public const string ServerUnsupported = "DashboardCustomiseServerUnsupportedMSG";
    public const string LoadFailed = "DashboardLayoutLoadFailedMSG";
    public const string SavedLayoutUnreadable = "DashboardSavedLayoutUnreadableMSG";

    // Confirmations (IX-4: Yes/No, the consequence spelled out).
    public const string ConfirmTitle = "Warning";
    public const string RestoreDefaultConfirm = "DashboardRestoreDefaultConfirmMSG";
    public const string DiscardChangesConfirm = "DashboardDiscardChangesConfirmMSG";

    // Saving (§6.2, §8.1): stale, the role that cannot save (T452 note), and failures.
    public const string Stale = "DashboardLayoutStaleMSG";
    public const string RoleCannotSave = "DashboardRoleCannotSaveMSG";
    public const string SaveFailed = "DashboardSaveFailedMSG";
    public const string RestoreFailed = "DashboardRestoreFailedMSG";

    // T460 (§6.2, §6.5, P-4): the organisation default, offered to holders of `configuration` in the mode.
    public const string SetOrganisationDefault = "DashboardSetOrganisationDefault";
    public const string SetOrganisationDefaultHint = "DashboardSetOrganisationDefaultHintMSG";
    public const string RemoveOrganisationDefault = "DashboardRemoveOrganisationDefault";
    public const string NoOrganisationDefault = "DashboardNoOrganisationDefaultMSG";
    public const string SetOrganisationDefaultConfirm = "DashboardSetOrganisationDefaultConfirmMSG";
    public const string SetOrganisationDefaultConfirmReach = "DashboardSetOrganisationDefaultConfirmFMT";
    public const string RemoveOrganisationDefaultConfirm = "DashboardRemoveOrganisationDefaultConfirmMSG";
    public const string RemoveOrganisationDefaultConfirmReach = "DashboardRemoveOrganisationDefaultConfirmFMT";
    public const string RestoreOrganisationDefaultConfirm = "DashboardRestoreOrganisationDefaultConfirmMSG";
    public const string OrganisationDefaultSaved = "DashboardOrganisationDefaultSavedMSG";
    public const string OrganisationDefaultRemoved = "DashboardOrganisationDefaultRemovedMSG";
    public const string OrganisationDefaultStale = "DashboardOrganisationDefaultStaleMSG";
    public const string OrganisationDefaultForbidden = "DashboardOrganisationDefaultForbiddenMSG";
    public const string OrganisationDefaultSaveFailed = "DashboardOrganisationDefaultSaveFailedMSG";
    public const string OrganisationDefaultRemoveFailed = "DashboardOrganisationDefaultRemoveFailedMSG";

    /// <summary>Prefix of a save refusal's text, by the server's code (§7.3): <c>DashboardLayoutRefused_‹code›</c>.</summary>
    public const string RefusedPrefix = "DashboardLayoutRefused_";

    // The panel edit bar (§6.2, §9.2: an accessible name on every button).
    public const string MoveBefore = "DashboardEditMoveBefore";
    public const string MoveAfter = "DashboardEditMoveAfter";
    public const string Remove = "DashboardEditRemove";
    public const string Size = "DashboardEditSize";
    public const string SizeFormat = "DashboardPanelSizeFMT";
    public const string ActionFormat = "DashboardEditActionFMT";
    public const string PanelFormat = "DashboardEditPanelFMT";
    public const string RemoveFromDashboard = "DashboardRemoveFromDashboard";
    public const string DragHandle = "DashboardEditDragHandleMSG";

    // The [Add panel] catalogue.
    public const string PickerTitle = "DashboardPickerTitle";
    public const string PickerAdd = "DashboardPickerAdd";
    public const string PickerPresent = "DashboardPickerPresent";
    public const string Close = "Close";

    /// <summary>The refusal codes a save can come back with (§7.3); each has its own sentence.</summary>
    public static IReadOnlyList<string> RefusalCodes { get; } =
    [
        Model.Layouts.DashboardLayoutRules.LayoutInvalid, Model.Layouts.DashboardLayoutRules.LayoutTooLarge,
        Model.Layouts.DashboardLayoutRules.LayoutSchemaUnsupported, Model.Layouts.DashboardLayoutRules.LayoutTooManyPanels,
        Model.Layouts.DashboardLayoutRules.DefaultLayoutNodeNotAllowed
    ];

    /// <summary>Every resource key this class names, the refusal sentences included.</summary>
    public static IReadOnlyList<string> AllKeys { get; } =
        new[]
            {
                Customise, CustomiseHint, AddPanel, Undo, Save, Cancel, RestoreDefault, Overwrite, Reload, Retry, KeyboardHint,
                NothingToSave, AlreadyDefault, ServerUnsupported, LoadFailed, SavedLayoutUnreadable, ConfirmTitle,
                RestoreDefaultConfirm, DiscardChangesConfirm, Stale, RoleCannotSave, SaveFailed, RestoreFailed, MoveBefore,
                MoveAfter, Remove, Size, SizeFormat, ActionFormat, PanelFormat, RemoveFromDashboard, DragHandle, PickerTitle,
                PickerAdd, PickerPresent, Close, SetOrganisationDefault, SetOrganisationDefaultHint,
                RemoveOrganisationDefault, NoOrganisationDefault, SetOrganisationDefaultConfirm,
                SetOrganisationDefaultConfirmReach, RemoveOrganisationDefaultConfirm, RemoveOrganisationDefaultConfirmReach,
                RestoreOrganisationDefaultConfirm, OrganisationDefaultSaved, OrganisationDefaultRemoved,
                OrganisationDefaultStale, OrganisationDefaultForbidden, OrganisationDefaultSaveFailed,
                OrganisationDefaultRemoveFailed
            }
            .Concat(RefusalCodes.Select(code => RefusalKey(code)))
            .ToList();

    /// <summary>The sentence of a save refusal: its own for a known code, <paramref name="fallback"/> otherwise.</summary>
    public static string RefusalKey(string? code, string fallback = SaveFailed) =>
        code is not null && RefusalCodes.Contains(code, StringComparer.Ordinal) ? RefusedPrefix + code : fallback;

    /// <summary>The label of a setting (<c>DashboardSetting_‹key›_Name</c>).</summary>
    public static string SettingNameKey(string settingKey) => $"DashboardSetting_{settingKey}_Name";

    /// <summary>The label of one value of a closed-list setting (<c>DashboardSetting_‹key›_‹value›</c>).</summary>
    public static string SettingChoiceKey(string settingKey, string value) => $"DashboardSetting_{settingKey}_{value}";

    /// <summary>
    /// A connection the edit bar names before the user's connections are read, or that is no longer among them
    /// ("Connection {0}", T459): an id, never a guessed name.
    /// </summary>
    public static string ConnectionIdFormat { get; } = SettingChoiceKey(DashboardPanelSetting.ConnectionKey, "IdFMT");

    /// <summary>
    /// The labels a panel type's settings need: each name, one per closed-list value, the organization and the format
    /// that names a connection by its id.
    /// </summary>
    public static IEnumerable<string> SettingKeys(DashboardPanelDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        foreach (var setting in descriptor.Settings)
        {
            yield return SettingNameKey(setting.Key);
            foreach (var choice in setting.Choices) yield return SettingChoiceKey(setting.Key, choice);
            // The node's values are read, not listed (T457): only the organization is named before they arrive.
            if (setting.Kind == DashboardSettingKind.Node) yield return SettingChoiceKey(setting.Key, NodeKeyRules.Organization);
            // Nor are the connections (T459): one is named by its id until they arrive.
            if (setting.Kind == DashboardSettingKind.Connection) yield return ConnectionIdFormat;
        }
    }
}
