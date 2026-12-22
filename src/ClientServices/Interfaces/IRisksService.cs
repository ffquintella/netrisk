using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using DAL.Entities;
using Model.DTO;

namespace ClientServices.Interfaces;

public interface IRisksService
{

    
    /// <summary>
    /// Gets the list of risks 
    /// </summary>
    /// <param name="includeClosed"></param>
    /// <returns></returns>
    public Task<List<Risk>> GetAllRisksAsync(bool includeClosed = false);
    
    /// <summary>
    /// Gets the list of risks for the current user
    /// </summary>
    /// <returns></returns>
    public Task<List<Risk>> GetUserRisksAsync();
    
    /// <summary>
    /// Gets the categories of risks
    /// </summary>
    /// <param name="id"></param>
    /// <returns></returns>
    public Task<string> GetRiskCategoryAsync(int id);
    
    /// <summary>
    /// Get the scoring of a risk
    /// </summary>
    /// <param name="riskId"></param>
    /// <returns></returns>
    public Task<RiskScoring> GetRiskScoringAsync(int riskId);
    
    /// <summary>
    /// Gets the list of possible risks categories
    /// </summary>
    /// <returns></returns>
    public Task<List<Category>> GetRiskCategoriesAsync();
    
    /// <summary>
    /// Gets the list of possible risks sources
    /// </summary>
    /// <param name="id"></param>
    /// <returns></returns>
    public Task<string> GetRiskSourceAsync(int id);
    
    
    public Closure? GetRiskClosure(int riskId);

    public List<CloseReason> GetRiskCloseReasons();
    
    public List<Source>? GetRiskSources();
    
    /// <summary>
    /// Gets the list of risks sources
    /// </summary>
    /// <returns></returns>
    public Task<List<Source>?>? GetRiskSourcesAsync();
    
    /// <summary>
    /// Gets the list of probabilities
    /// </summary>
    /// <returns></returns>
    public Task<List<Likelihood>?> GetProbabilitiesAsync();
    
    public List<Impact>? GetImpacts();
    
    public Task<List<Impact>?> GetImpactsAsync();
    
    public float GetRiskScore(int probabilityId, int impactId);
    
    public List<RiskCatalog> GetRiskTypes(string ids,  bool all = false);
    
    public List<RiskCatalog> GetRiskTypes();
    
    public Task<List<RiskCatalog>> GetRiskTypesAsync(string ids,  bool all = false);
    public Task<List<RiskCatalog>> GetRiskTypesAsync();
    
    public bool RiskSubjectExists(string status);

    public Risk? CreateRisk(Risk risk);
    
    public void SaveRisk(Risk risk);
    
    public void DeleteRisk(Risk risk);

    /// <summary>
    /// T627 (S80): deletes a risk, awaited and sent once (<see cref="DeleteRisk"/> retries and hides why it failed): 404 is
    /// <see cref="Model.Exceptions.DataNotFoundException"/>, Gate A's 422 <see cref="Model.Exceptions.RuleBrokenException"/>,
    /// any other refusal keeps its status. Then its score row (no foreign key removes it); a score left behind after the
    /// risk is gone is logged, not thrown. The Risks screen deletes the score first, which a refusal left scoreless.
    /// </summary>
    public Task DeleteRiskAsync(int riskId);

    public RiskScoring? CreateRiskScoring(RiskScoring scoring);
    
    public void SaveRiskScoring(RiskScoring scoring);
    
    public void DeleteRiskScoring(int scoringId);
    /// <summary>
    /// Closes the risk with the specified closure
    /// </summary>
    /// <param name="closure"></param>
    public void CloseRisk(Closure closure);

    /// <summary>
    /// Reopens a closed risk: deletes its closure and returns it to the
    /// "Mitigation Planned" stage. The risk must currently be closed.
    /// </summary>
    /// <param name="riskId">Id of the closed risk to reopen.</param>
    public Task ReopenRiskAsync(int riskId);
    
   
    /// <summary>
    /// Returns a list of files associated to a specific risk
    /// </summary>
    /// <param name="riskId"></param>
    /// <returns></returns>
    public Task<List<FileListing>> GetRiskFilesAsync(int riskId);
    
    /// <summary>
    /// Adds an entity to a risk
    /// </summary>
    /// <param name="riskId"></param>
    /// <param name="entityId"></param>
    public void AssociateEntityToRisk(int riskId, int entityId);

    /// <summary>
    /// T576 (S76 D2): <c>DELETE /Risks/{id}/Entity</c> — removes the risk's association with one entity (the risk screen's
    /// Entity field); the risk's scope entity (<c>risks.entity_id</c>) is not touched. Sent once, never retried. Refusals:
    /// <see cref="Model.Exceptions.DataNotFoundException"/> (404), <see cref="Model.Exceptions.InvalidHttpRequestException"/>
    /// with the status (403), <see cref="Model.Exceptions.RestComunicationException"/> (unreachable or 5xx).
    /// </summary>
    public Task RemoveEntityFromRiskAsync(int riskId, int entityId);

    /// <summary>
    /// Gets the id of the entity associated to the risk
    /// </summary>
    /// <param name="riskId"></param>
    /// <returns></returns>
    public Int32? GetEntityIdFromRisk(int riskId);
    
    /// <summary>
    /// Gets the list of management reviews associated to a risk
    /// </summary>
    /// <param name="riskId"></param>
    /// <returns></returns>
    public List<MgmtReview> GetRiskMgmtReviews(int riskId);
    
    /// <summary>
    ///  Gets the review level associated to a risk
    /// </summary>
    /// <param name="riskId"></param>
    /// <returns></returns>
    public ReviewLevel GetRiskReviewLevel(int riskId);

    /// <summary>
    /// Gets the last management review associated to a risk
    /// </summary>
    /// <param name="riskId"></param>
    /// <returns></returns>
    public MgmtReview? GetRiskLastMgmtReview(int riskId);
    
    /// <summary>
    /// Gets the list of risk reviews associated to a risk
    /// </summary>
    /// <param name="riskId"></param>
    /// <returns></returns>
    public Task<MgmtReview?> GetRiskLastMgmtReviewAsync(int riskId);
    
    /// <summary>
    /// Gets the list of risk reviews associated to a risk
    /// </summary>
    /// <param name="daysSinceLastReview"></param>
    /// <param name="status"></param>
    /// <param name="includeNew"></param>
    /// <returns></returns>
    public List<Risk> GetToReview(  int daysSinceLastReview, string? status = null,  bool includeNew = false);

    /// <summary>
    /// Gets the list of risk vulnerabilities associated to a risk
    /// </summary>
    /// <param name="riskId"></param>
    /// <returns></returns>
    public Task<List<Vulnerability>> GetVulnerabilitiesAsync(int riskId);
    
    /// <summary>
    /// Gets the list of risk open vulnerabilities associated to a risk
    /// </summary>
    /// <param name="riskId"></param>
    /// <returns></returns>
    public Task<List<Vulnerability>> GetOpenVulnerabilitiesAsync(int riskId);
    
    /// <summary>
    /// Gets the list of risk open vulnerabilities associated to a risk
    /// </summary>
    /// <param name="riskId"></param>
    /// <param name="page"></param>
    /// <param name="pageSize"></param>
    /// <returns></returns>
    public Task<Tuple<int, List<Vulnerability>>> GetOpenVulnerabilitiesPageAsync(int riskId, int page, int pageSize);
    
    /// <summary>
    /// Gets the risk incident response Plan
    /// </summary>
    /// <param name="riskId"></param>
    /// <returns></returns>
    public Task<IncidentResponsePlan?> GetIncidentResponsePlanAsync(int riskId);
    
    /// <summary>
    /// Associates a risk to an incident response plan
    /// </summary>
    /// <param name="riskId">The id of the risk </param>
    /// <param name="planId">The id of the plan</param>
    /// <returns></returns>
    public Task AssociateRiskToIncidentResponsePlanAsync(int riskId, int planId);

    /// <summary>
    /// Removes the risk's link to its incident response plan (<c>DELETE /Risks/{riskId}/IncidentResponsePlan</c>); the
    /// plan is kept. Throws <see cref="DataNotFoundException"/> for a missing risk, <see cref="InvalidHttpRequestException"/>
    /// (status kept) for a refusal such as a 403, and <see cref="RestComunicationException"/> for a failure.
    /// </summary>
    public Task UnlinkIncidentResponsePlanAsync(int riskId);

    Task<List<Risk>> GetFilteredAsync(string? filter = null);

    /// <summary>
    /// M86 (T547, S72 D7, D10): the assessment runs citing the risk (<c>GET /Risks/{riskId}/assessment-runs</c>) that
    /// the caller may see, newest first, with how many others cite it. Null when the server refuses or cannot be reached.
    /// </summary>
    Task<Model.Assessments.AssessmentRunCitationList?> GetAssessmentRunsCitingRiskAsync(int riskId);
}