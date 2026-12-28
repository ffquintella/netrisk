using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using DAL.Entities;

namespace ClientServices.Interfaces;

public interface IVulnerabilitiesService
{
    /// <summary>
    /// Get all vulnerabilities
    /// </summary>
    /// <returns></returns>
    public List<Vulnerability> GetAll();
    
    /// <summary>
    /// Get all vulnerabilities with filters
    /// </summary>
    /// <returns></returns>
    public List<Vulnerability> GetFiltered(int pageSize, int pageNumber, string filter, out int totalRecords, out bool validFilter);
    
    /// <summary>
    /// Get all vulnerabilities with filters
    /// </summary>
    /// <param name="pageSize"></param>
    /// <param name="pageNumber"></param>
    /// <param name="filter"></param>
    /// <param name="totalRecords"></param>
    /// <param name="validFilter"></param>
    /// <param name="includeFixRequests"></param>
    /// <returns></returns>
    public Task<Tuple<List<Vulnerability>,int,bool>> GetFilteredAsync(int pageSize, int pageNumber, string filter, bool includeFixRequests = false);
    
    /// <summary>
    /// Get one vulnerability
    /// </summary>
    /// <param name="id"></param>
    /// <returns></returns>
    public Vulnerability GetOne(int id);
    
    /// <summary>
    /// Get one vulnerability
    /// </summary>
    /// <param name="id"></param>
    /// <returns></returns>
    public Task<Vulnerability> GetOneAsync(int id);
    
    
    /// <summary>
    /// Get all risks scores for a vulnerability
    /// </summary>
    /// <param name="vulnerabilityId"></param>
    /// <returns></returns>
    public List<RiskScoring> GetRisksScores(int vulnerabilityId);
    
    /// <summary>
    /// Get all risks scores for a vulnerability
    /// </summary>
    /// <param name="vulnerabilityId"></param>
    /// <returns></returns>
    public Task<List<RiskScoring>> GetRisksScoresAsync(int vulnerabilityId);
    
    /// <summary>
    /// Creates a new vulnerability
    /// </summary>
    /// <param name="vulnerability"></param>
    /// <returns></returns>
    public Task<Vulnerability> CreateAsync(Vulnerability vulnerability);

    /// <summary>
    /// Find a vulnerability by hash
    /// </summary>
    /// <param name="hash"></param>
    /// <returns></returns>
    public Task<Tuple<bool,Vulnerability?>> FindAsync(string hash);
   
    /// <summary>
    /// Updates a vulnerability
    /// </summary>
    /// <param name="vulnerability"></param>
    public Task UpdateAsync(Vulnerability vulnerability);
    
    /// <summary>
    /// Associate risks to a vulnerability
    /// </summary>
    /// <param name="vulnerabilityId"></param>
    /// <param name="riskIds"></param>
    public Task AssociateRisksAsync(int vulnerabilityId, List<int> riskIds);

    /// <summary>
    /// T578 (S76 D4): <c>POST /Vulnerabilities/{id}/Risks/{riskId}</c> — links one risk, leaving the other links as they
    /// are; true when the link was made, false when it already existed. Sent once, never retried. Refusals:
    /// <see cref="Model.Exceptions.InvalidParameterException"/> naming <c>riskId</c> (400, a risk the caller cannot see),
    /// <see cref="Model.Exceptions.DataNotFoundException"/> (404), <see cref="Model.Exceptions.InvalidHttpRequestException"/>
    /// with the status (403), <see cref="Model.Exceptions.RestComunicationException"/> (unreachable or 5xx).
    /// </summary>
    public Task<bool> LinkRiskAsync(int vulnerabilityId, int riskId);

    /// <summary>
    /// T578 (S76 D4): <c>DELETE /Vulnerabilities/{id}/Risks/{riskId}</c> — removes one risk's link; a 404 is also a
    /// visible risk that is not linked. Refusals as <see cref="LinkRiskAsync"/>.
    /// </summary>
    public Task UnlinkRiskAsync(int vulnerabilityId, int riskId);

    /// <summary>
    /// Delete a vulnerability
    /// </summary>
    /// <param name="vulnerability"></param>
    public void Delete(Vulnerability vulnerability);

    /// <summary>
    /// T635 (S80): <c>DELETE /Vulnerabilities/{id}</c>, awaited and sent once, never retried — <see cref="Delete"/> for a
    /// caller that needs to know why it failed. Refusals: <see cref="Model.Exceptions.DataNotFoundException"/> (404),
    /// <see cref="Model.Exceptions.InvalidHttpRequestException"/> with the status (401, 403),
    /// <see cref="Model.Exceptions.RestComunicationException"/> (unreachable or 5xx: the deletion may have landed).
    /// </summary>
    public Task DeleteAsync(int vulnerabilityId);

    /// <summary>
    /// T636 (S80): <c>POST /Vulnerabilities</c>, sent once, never retried — <see cref="CreateAsync"/> for a caller that needs
    /// to know why it failed. Sends the finding's own columns and nothing linked to it; answers the stored finding. Refusals:
    /// <see cref="Model.Exceptions.InvalidParameterException"/> naming the field (400),
    /// <see cref="Model.Exceptions.InvalidHttpRequestException"/> with the status (401, 403),
    /// <see cref="Model.Exceptions.RestComunicationException"/> (unreachable, 5xx or no readable body: it may have landed).
    /// </summary>
    public Task<Vulnerability> CreateFindingAsync(Vulnerability finding);

    /// <summary>
    /// T636 (S80): <c>PUT /Vulnerabilities/{id}</c>, sent once, never retried — <see cref="UpdateAsync"/> without its second
    /// request, so the finding's risk links are neither sent nor touched. The whole row is written: pass one read just now.
    /// Refusals as <see cref="CreateFindingAsync"/>, and <see cref="Model.Exceptions.DataNotFoundException"/> (404).
    /// </summary>
    public Task UpdateFindingAsync(Vulnerability finding);
    
    /// <summary>
    /// Update the status of a vulnerability
    /// </summary>
    /// <param name="id"></param>
    /// <param name="status"></param>
    public void UpdateStatus(int id, ushort status);
    
    /// <summary>
    /// Update the status of a vulnerability
    /// </summary>
    /// <param name="id"></param>
    /// <param name="status"></param>
    /// <returns></returns>
    public Task UpdateStatusAsync(int id, ushort status);
    
    /// <summary>
    /// Update the comments of a vulnerability
    /// </summary>
    /// <param name="id"></param>
    /// <param name="comments"></param>
    public void UpdateCommentsAsync(int id, string comments);

    /// <summary>
    /// Add an action to a vulnerability
    /// </summary>
    /// <param name="id"></param>
    /// <param name="userId"></param>
    /// <param name="action"></param>
    public Task<NrAction> AddActionAsync(int id, int userId, NrAction action);
    
    /// <summary>
    /// Import Nessus Async
    /// </summary>
    /// <param name="id"></param>
    /// <param name="status"></param>
    public Task ImportNessusAsync(string id);

    // --- Track 3 (ASPM) ---------------------------------------------------------------------

    /// <summary>Everything the server can import with, for the import dialog's picker (3.1.5).</summary>
    Task<List<Model.Findings.ImporterDescriptor>> GetImportersAsync();

    /// <summary>
    /// Starts an import of an already-uploaded file. The importer name <c>auto</c> asks the server
    /// to detect the format from the file's content.
    /// </summary>
    Task<Model.Findings.ImportJobStatus> StartImportAsync(string importerName, string fileId,
        bool ignoreNegligible = true);

    /// <summary>The status and counts of an import, for progress and the final summary.</summary>
    Task<ScanImport> GetImportAsync(int importId);

    Task<List<ScanImport>> GetImportsAsync(int take = 50);

    /// <summary>Moves a finding through the triage lifecycle (3.2.1).</summary>
    Task<Vulnerability> UpdateLifecycleStatusAsync(int findingId, DAL.Enums.FindingStatus status,
        string? justification = null, int? duplicateOfId = null);

    /// <summary>
    /// Closes or rejects a finding from the desktop register (S39 D-04, T239). When
    /// <see cref="Model.Status.LegacyFindingStatus.TransitionForClose"/> says the lifecycle must move,
    /// the finding goes through <c>PUT /Vulnerabilities/{id}/status</c> first — which sets
    /// <c>status_id</c>, writes the history row and requires <c>vulnerabilities_update</c> — and only
    /// then is the register's workflow status written. A refused transition therefore throws before
    /// the workflow column changes, so the two columns never end up saying different things. A workflow
    /// write that fails <em>after</em> the lifecycle committed does not throw: it returns a partial
    /// <see cref="Model.Findings.LifecycleChangeOutcome"/> carrying the lifecycle state re-read from the server.
    /// </summary>
    /// <returns>The finding's lifecycle state afterwards, and whether the workflow status was written.</returns>
    Task<Model.Findings.LifecycleChangeOutcome> CloseThroughLifecycleAsync(int findingId, Model.IntStatus finalStatus,
        DAL.Enums.FindingStatus currentLifecycle, string? justification);

    /// <summary>
    /// Reopens a finding from the desktop register (T239): back to Active in the lifecycle when it
    /// holds the finding closed (<see cref="Model.Status.LegacyFindingStatus.TransitionForReopen"/>),
    /// then the workflow status. Without it a reopened finding would stay closed for the API, the SLA
    /// and the risk index. A workflow write that fails after the lifecycle moved is reported as for a close.
    /// </summary>
    /// <returns>The finding's lifecycle state afterwards, and whether the workflow status was written.</returns>
    Task<Model.Findings.LifecycleChangeOutcome> ReopenThroughLifecycleAsync(int findingId, Model.IntStatus workflowStatus,
        DAL.Enums.FindingStatus currentLifecycle, string? justification);

    /// <summary>The finding's audit timeline (3.2.2), newest first.</summary>
    Task<List<FindingStatusHistory>> GetStatusHistoryAsync(int findingId);

    /// <summary>Which states the finding may move to, so the UI offers only legal actions.</summary>
    Task<List<DAL.Enums.FindingStatus>> GetAllowedTransitionsAsync(int findingId);

    /// <summary>SLA compliance by severity, for the dashboard widget (3.4.2).</summary>
    Task<List<Model.Findings.SlaComplianceView>> GetSlaComplianceAsync();

    /// <summary>
    /// Facet counts for the filter helper (M81, T524): per value of each field, the findings matching
    /// <paramref name="filter"/> minus that field's own terms. A filter or field the server refuses (400/409) is a
    /// <see cref="Model.Exceptions.BadFilterException"/> carrying its reason.
    /// </summary>
    Task<List<Model.Findings.FindingFacet>> GetFacetsAsync(string? filter, IEnumerable<string> fields);

    /// <summary>The caller's own saved findings views and the shared ones (M81, T528).</summary>
    Task<List<Model.Findings.FindingFilterViewDto>> GetFilterViewsAsync();

    /// <summary>
    /// Saves a view owned by the caller. A refusal is an <see cref="Model.Exceptions.InvalidHttpRequestException"/>
    /// keeping its status: 403 for a shared view without the share permission, 400 for an invalid one.
    /// </summary>
    Task<Model.Findings.FindingFilterViewDto> CreateFilterViewAsync(Model.Findings.FindingFilterViewRequest view);

    /// <summary>Edits one of the caller's views; 404 is a <see cref="Model.Exceptions.DataNotFoundException"/>, 403 as for a create.</summary>
    Task<Model.Findings.FindingFilterViewDto> UpdateFilterViewAsync(int id, Model.Findings.FindingFilterViewRequest view);

    /// <summary>Deletes one of the caller's views, refused as an edit is.</summary>
    Task DeleteFilterViewAsync(int id);
    
    /// <summary>
    /// Get the last scan date
    /// </summary>
    /// <returns></returns>
    public Task<DateTime> GetLastScanDateAsync();

    /// <summary>
    /// One page of the hosts the caller can see that show one vulnerability (M82, T530, S70). A 400 is an
    /// <see cref="Model.Exceptions.InvalidHttpRequestException"/> keeping its status.
    /// </summary>
    Task<Model.Findings.AffectedHostsPage> GetAffectedHostsAsync(Model.Findings.AffectedHostsQuery query);
}