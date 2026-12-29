namespace GUIClient.Tools.ApiTokens;

/// <summary>
/// Every resource key the API token screens use (T592, S77 "Localisation"). The logic here receives a localizer function
/// rather than calling <c>Localizer["…"]</c>, which <c>LocalizationCoverageTest</c> scans for; so
/// <c>ApiTokenStatePresentationTest</c> reads these constants by reflection and requires each in all three resource
/// files. A key used by the token screens belongs here, not as a literal in a view-model.
/// </summary>
public static class ApiTokenText
{
    // --- the list --------------------------------------------------------------------------------------------------------
    public const string ApiTokens = "ApiTokens";
    public const string Name = "Name";
    public const string Owner = "Owner";
    public const string KeyId = "ApiTokenKeyId";
    public const string Scopes = "Scopes";
    public const string Entity = "Entity";
    public const string ExpiresAt = "ExpiresAt";
    public const string Created = "ApiTokenCreated";
    public const string LastUsed = "LastUsed";
    public const string State = "ApiTokenState";
    public const string Permissions = "Permissions";
    public const string IssueToken = "IssueToken";
    public const string Rotate = "ApiTokenRotate";
    public const string Revoke = "Revoke";
    public const string Reload = "Reload";
    public const string Retry = "Retry";
    public const string ShowRevoked = "ApiTokenShowRevoked";
    public const string AllOwners = "ApiTokenAllOwners";
    public const string AllStates = "ApiTokenAllStates";
    public const string Summary = "ApiTokenSummaryMSG";
    public const string AdminHint = "AdminApiTokensHintMSG";

    // --- states ----------------------------------------------------------------------------------------------------------
    public const string StateActive = "ApiTokenStateActive";
    public const string StateExpiringSoon = "ApiTokenStateExpiringSoon";
    public const string StateExpired = "ApiTokenStateExpired";
    public const string StateRevoked = "ApiTokenStateRevoked";
    public const string StateOwnerDisabled = "ApiTokenStateOwnerDisabled";
    public const string StateEntityDeleted = "ApiTokenStateEntityDeleted";
    public const string StateLegacy = "ApiTokenStateLegacy";
    public const string StateSystem = "ApiTokenStateSystem";

    // --- empty states and blocked actions (IX-4) -------------------------------------------------------------------------
    public const string NoPermission = "ApiTokenNoPermissionMSG";
    public const string NoTokens = "NoApiTokensMSG";
    public const string NoMatch = "ApiTokenNoMatchMSG";
    public const string SelectATokenToRotate = "ApiTokenSelectATokenToRotateMSG";
    public const string SelectATokenToRevoke = "SelectATokenToRevokeMSG";
    public const string SystemToken = "ApiTokenSystemTokenMSG";
    public const string RevokedCannotRotate = "ApiTokenRevokedCannotRotateMSG";
    public const string BindingLostCannotRotate = "ApiTokenBindingLostCannotRotateMSG";
    public const string AlreadyRotated = "ApiTokenAlreadyRotatedMSG";
    public const string AlreadyRevoked = "ApiTokenAlreadyRevokedMSG";

    // --- confirmations and outcomes --------------------------------------------------------------------------------------
    public const string RevokeConfirm = "ApiTokenRevokeConfirmMSG";
    public const string RotateConfirm = "ApiTokenRotateConfirmMSG";
    public const string Issued = "TokenShownOnceMSG";
    public const string Revoked = "ApiTokenRevokedMSG";

    // --- the detail ------------------------------------------------------------------------------------------------------
    public const string ActsAs = "ApiTokenActsAs";
    public const string IssuedBy = "ApiTokenIssuedBy";
    public const string Replaces = "ApiTokenReplaces";
    public const string RateLimit = "ApiTokenRateLimit";
    public const string LastUsedFrom = "ApiTokenLastUsedFrom";
    public const string AllowedNetworks = "ApiTokenAllowedNetworks";
    public const string NeverUsed = "ApiTokenNeverUsed";
    public const string Dormant = "ApiTokenDormantMSG";
    public const string Legacy = "ApiTokenLegacyMSG";
    public const string SystemRevoked = "ApiTokenSystemRevokedMSG";
    public const string NoExpiry = "ApiTokenNoExpiry";

    // --- the issue dialog ------------------------------------------------------------------------------------------------
    public const string IssueTitle = "ApiTokenIssueTitle";
    public const string SectionToken = "ApiTokenSectionToken";
    public const string SectionAccess = "ApiTokenSectionAccess";
    public const string Binding = "ApiTokenBinding";
    public const string NoBinding = "ApiTokenNoBinding";
    public const string GlobalScope = "ApiTokenGlobalScope";
    public const string NeededByScope = "ApiTokenNeededByScopeMSG";
    public const string ScopeUnavailable = "ApiTokenScopeUnavailableMSG";
    public const string ScopeNeedsScope = "ApiTokenScopeNeedsScopeMSG";
    public const string PreviewTitle = "ApiTokenPreviewTitle";
    public const string PreviewNothingElse = "ApiTokenPreviewNothingElseMSG";
    public const string PreviewBound = "ApiTokenPreviewBoundMSG";
    public const string PreviewGlobal = "ApiTokenPreviewGlobalMSG";
    public const string PreviewOwnerScope = "ApiTokenPreviewOwnerScopeMSG";
    public const string NeedsName = "TokenNeedsANameMSG";
    public const string NameTooLong = "ApiTokenNameTooLongMSG";
    public const string NeedsScope = "TokenNeedsAScopeMSG";
    public const string OwnerRequired = "ApiTokenOwnerRequiredMSG";
    public const string ExpiryRequired = "ApiTokenExpiryRequiredMSG";
    public const string ExpiryInPast = "ApiTokenExpiryInPastMSG";
    public const string ExpiryTooFar = "ApiTokenExpiryTooFarMSG";
    public const string BindingRequired = "ApiTokenBindingRequiredMSG";
    public const string Cancel = "Cancel";

    // --- the secret dialog -----------------------------------------------------------------------------------------------
    public const string SecretTitle = "ApiTokenSecretTitle";
    public const string SecretLabel = "ApiTokenSecretLabel";
    public const string SecretWarning = "ApiTokenSecretWarningMSG";
    public const string Copy = "ApiTokenCopy";
    public const string Copied = "ApiTokenCopiedMSG";
    public const string CopyFailed = "ApiTokenCopyFailedMSG";
    public const string StoredAck = "ApiTokenStoredAck";
    public const string Done = "ApiTokenDone";
    public const string CloseWithoutAck = "ApiTokenCloseWithoutAckMSG";
    public const string Warning = "Warning";
}
