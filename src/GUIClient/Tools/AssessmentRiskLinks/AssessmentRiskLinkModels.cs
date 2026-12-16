using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using Model.Assessments;
using Model.Exceptions;

namespace GUIClient.Tools.AssessmentRiskLinks;

/// <summary>What a risk-link panel lists the links of (S72 D5): the run itself, or one answer of it.</summary>
public enum AssessmentRiskLinkTarget
{
    Run = 1,
    Answer = 2
}

/// <summary>A risk the "Link risk" search offers: "#12 · Exposed RDP".</summary>
public sealed class AssessmentRiskCandidate(int id, string? subject)
{
    public int Id { get; } = id;

    public string Subject { get; } = subject ?? string.Empty;

    public string Label { get; } = RiskPickerFilter.Label(id, subject);

    public override string ToString() => Label;
}

/// <summary>A category or source of the "Create risk" form.</summary>
public sealed class AssessmentRiskChoice(int id, string? name)
{
    public int Id { get; } = id;

    public string Name { get; } = name ?? string.Empty;

    public override string ToString() => Name;
}

/// <summary>The category and source lists the "Create risk" form offers (what the risk screen's editor offers).</summary>
public sealed record AssessmentRiskLookups(IReadOnlyList<AssessmentRiskChoice> Categories,
    IReadOnlyList<AssessmentRiskChoice> Sources);

/// <summary>One linked risk as a panel lists it.</summary>
public sealed class AssessmentRiskLinkRow(AssessmentLinkedRisk risk)
{
    public AssessmentLinkedRisk Risk { get; } = risk;

    public int RiskId => Risk.RiskId;

    public string Label { get; } = RiskPickerFilter.Label(risk.RiskId, risk.Subject);

    public string Status { get; } = risk.Status ?? string.Empty;

    public bool HasStatus => Status.Length > 0;
}

/// <summary>
/// The localized text a risk-link panel shows. Built by the run viewer from literal localizer lookups (one string key
/// each), so the localization coverage test sees every key; a test builds it from plain text.
/// </summary>
public sealed class AssessmentRiskLinkStrings
{
    public string RunRisks { get; init; } = string.Empty;
    public string Risks { get; init; } = string.Empty;
    public string LinkRisk { get; init; } = string.Empty;
    public string CreateRisk { get; init; } = string.Empty;
    public string ConfirmLink { get; init; } = string.Empty;
    public string Unlink { get; init; } = string.Empty;
    public string SearchWatermark { get; init; } = string.Empty;
    public string None { get; init; } = string.Empty;
    public string HiddenOne { get; init; } = string.Empty;
    public string HiddenManyFormat { get; init; } = "{0}";
    public string NeedsAnswer { get; init; } = string.Empty;
    public string Subject { get; init; } = string.Empty;
    public string Category { get; init; } = string.Empty;
    public string Source { get; init; } = string.Empty;
    public string Create { get; init; } = string.Empty;
    public string Cancel { get; init; } = string.Empty;

    public string LoadFailed { get; init; } = string.Empty;
    public string NotLinkable { get; init; } = string.Empty;
    public string OutsideScope { get; init; } = string.Empty;
    public string NotFound { get; init; } = string.Empty;
    public string Forbidden { get; init; } = string.Empty;
    public string InvalidCreate { get; init; } = string.Empty;
    public string Failed { get; init; } = string.Empty;

    /// <summary>"Risk #{0} was created but not linked…" (S72 D11); <c>{0}</c> is the new risk's id.</summary>
    public string CreatedNotLinkedFormat { get; init; } = "{0}";

    /// <summary>"N more risks you cannot see" (S72 D6) — a count, never an id or a subject; empty for none.</summary>
    public string Hidden(int count) => count switch
    {
        <= 0 => string.Empty,
        1 => HiddenOne,
        _ => string.Format(CultureInfo.CurrentCulture, HiddenManyFormat, count)
    };

    /// <summary>
    /// The sentence a refused risk-link call reads as, chosen by what the client raised (the server's English text is
    /// only logged): an unknown or out-of-scope risk (400 <c>riskId</c>, S72 D2), a write over a hidden risk (409
    /// <c>risk_outside_scope</c>, D6), a gone run, answer or link (404), a refusal (403), a refused category, source or
    /// subject, or a failure. A risk created and not linked (409 <c>risk_created_not_linked</c>, D11) names the new risk,
    /// so nobody creates it a second time.
    /// </summary>
    public string Refusal(Exception error) => error switch
    {
        AssessmentRiskCreatedNotLinkedException created =>
            string.Format(CultureInfo.CurrentCulture, CreatedNotLinkedFormat, created.RiskId),
        InvalidParameterException { ParameterName: "riskId" } => NotLinkable,
        InvalidParameterException => InvalidCreate,
        RuleBrokenException { RuleName: AssessmentRiskLinkRules.RiskOutsideScopeRule } => OutsideScope,
        DataNotFoundException => NotFound,
        InvalidHttpRequestException { StatusCode: HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized } => Forbidden,
        _ => Failed
    };
}

/// <summary>
/// What every risk-link panel of one run viewer shares: the service, the run, what the signed-in user may do (S72 D9,
/// <see cref="AssessmentRiskLinkAccess"/>), the text, and the hooks into the screen — the risk list the search reads,
/// the category and source lists, the unlink confirmation and the run's "Create risk" (the risk editor).
/// </summary>
public sealed class AssessmentRiskLinkContext
{
    public required IAssessmentsService Service { get; init; }

    public required int RunId { get; init; }

    public required AssessmentRiskLinkStrings Strings { get; init; }

    public bool CanLink { get; init; }

    public bool CanCreateFromAnswer { get; init; }

    public bool CanCreateForRun { get; init; }

    /// <summary>The risks the search filters: those the server lets the caller read (scoped by the server).</summary>
    public Func<CancellationToken, Task<IReadOnlyList<AssessmentRiskCandidate>>> RiskCatalogue { get; init; } =
        _ => Task.FromResult<IReadOnlyList<AssessmentRiskCandidate>>([]);

    public Func<Task<AssessmentRiskLookups>> Lookups { get; init; } =
        () => Task.FromResult(new AssessmentRiskLookups([], []));

    public Func<AssessmentRiskLinkRow, Task<bool>> ConfirmUnlink { get; init; } = _ => Task.FromResult(true);

    /// <summary>The run's "Create risk": opens the risk editor and answers the new risk's id, or null when cancelled.</summary>
    public Func<Task<int?>>? CreateForRun { get; init; }

    /// <summary>
    /// A risk now exists that the search has not read — created from an answer, linked or not (S72 D11) — so the viewer
    /// forgets its cached risk list and the next search reads it again.
    /// </summary>
    public Action? RiskCreated { get; init; }
}
