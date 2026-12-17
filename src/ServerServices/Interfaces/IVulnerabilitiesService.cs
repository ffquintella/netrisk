using DAL.Entities;

using ServerServices.Filtering;
namespace ServerServices.Interfaces;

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
    /// <param name="sieveModel"></param>
    /// <param name="totalCount"></param>
    /// <param name="includeFixRequests"></param>
    /// <returns></returns>
    public List<Vulnerability> GetFiltred(ListQuery query, out int totalCount, bool includeFixRequests = false);
    
    /// <summary>
    /// Get vulnerability by id
    /// </summary>
    /// <param name="vulnerabilityId"></param>
    /// <returns></returns>
    public Vulnerability GetById(int vulnerabilityId, bool includeDetails = false);
    
    /// <summary>
    /// Get vulnerability by id
    /// </summary>
    /// <param name="vulnerabilityId"></param>
    /// <param name="includeDetails"></param>
    /// <returns></returns>
    public Task<Vulnerability> GetByIdAsync(int vulnerabilityId, bool includeDetails = false);
    
    
    /// <summary>
    /// Delete vulnerability by id
    /// </summary>
    /// <param name="vulnerabilityId"></param>
    public void Delete(int vulnerabilityId);
    
    
    /// <summary>
    /// Creates a new vulnerability
    /// </summary>
    /// <param name="vulnerability"></param>
    /// <returns></returns>
    public Vulnerability Create(Vulnerability vulnerability);
    public Task<Vulnerability> CreateAsync(Vulnerability vulnerability);
    
    /// <summary>
    /// Finds a vulnerability by hash
    /// </summary>
    /// <param name="hash"></param>
    /// <returns></returns>
    public Vulnerability Find(string hash);
    public Task<Vulnerability?> FindAsync(string hash);
    
    /// <summary>
    /// Update a vulnerability
    /// </summary>
    /// <param name="vulnerability"></param>
    public void Update(Vulnerability vulnerability);
    public Task UpdateAsync(Vulnerability vulnerability);

    /// <summary>
    /// Associate risks to a vulnerability
    /// </summary>
    /// <param name="id"></param>
    /// <param name="riskIds"></param>
    public void AssociateRisks(int id, List<int> riskIds);
    
    /// <summary>
    /// Associate risks to a vulnerability
    /// </summary>
    /// <param name="id"></param>
    /// <param name="riskIds"></param>
    public Task AssociateRisksAsync(int id, List<int> riskIds);

    /// <summary>
    /// T578 (S76 D4): links one risk to one vulnerability, leaving its other links as they are. Idempotent: true when the
    /// link was made, false when it already existed (nothing written). Both are read through the caller's entity scope:
    /// a vulnerability the caller cannot see is a <see cref="Model.Exceptions.DataNotFoundException"/>; a risk the caller
    /// cannot see — missing or outside the scope, one answer — is an
    /// <see cref="Model.Exceptions.InvalidParameterException"/> naming <c>riskId</c>.
    /// </summary>
    public Task<bool> LinkRiskAsync(int vulnerabilityId, int riskId);

    /// <summary>
    /// T578 (S76 D4): removes one risk's link from one vulnerability; the risk and the vulnerability stay. Refusals as
    /// <see cref="LinkRiskAsync"/>, plus a <see cref="Model.Exceptions.DataNotFoundException"/> when the visible risk is
    /// not linked to it.
    /// </summary>
    public Task UnlinkRiskAsync(int vulnerabilityId, int riskId);

    /// <summary>
    /// Update status of a vulnerability
    /// </summary>
    /// <param name="id"></param>
    /// <param name="status"></param>
    public void UpdateStatus(int id, ushort status);
    
    
    /// <summary>
    /// Update comments of a vulnerability
    /// </summary>
    /// <param name="id"></param>
    /// <param name="comments"></param>
    public void UpdateCommentsAsync(int id, string comments);

    /// <summary>
    /// Add an action to a vulnerability
    /// </summary>
    /// <param name="id"></param>
    /// <param name="userId"></param>
    /// <param name="actions"></param>
    public NrAction AddAction(int id, int userId, NrAction actions);
    
    /// <summary>
    /// Add a new action to a vulnerability
    /// </summary>
    /// <param name="id"></param>
    /// <param name="userId"></param>
    /// <param name="actions"></param>
    /// <returns></returns>
    public Task<NrAction> AddActionAsync(int id, int userId, NrAction actions);
    
    /// <summary>
    /// Get all vulnerabilities by host id
    /// </summary>
    /// <param name="hostId"></param>
    /// <returns></returns>
    public Task<List<Vulnerability>> GetVulnerabilitiesByHostIdAsync(int hostId);
    
    
    /// <summary>
    /// Get the last scan date 
    /// </summary>
    /// <param name="vulnerabilityId"></param>
    /// <returns></returns>
    public Task<DateTime?> GetLastScanDateAsync();
}