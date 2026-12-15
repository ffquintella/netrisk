using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using Model.Findings;

namespace GUIClient.Tools.Filtering;

/// <summary>
/// What the filter helper asks of the server (M81, T526, T528): counts per value and saved views. An interface so the
/// helper is reusable beyond findings (S69 §Out of scope: built reusable, wired to Findings only) and testable headless.
/// </summary>
public interface IFilterHelperBackend
{
    Task<List<FindingFacet>?> GetFacetsAsync(string? filter, IReadOnlyList<string> fields);

    Task<List<FindingFilterViewDto>?> GetViewsAsync();

    Task<FindingFilterViewDto> CreateViewAsync(FindingFilterViewRequest view);

    Task<FindingFilterViewDto> UpdateViewAsync(int id, FindingFilterViewRequest view);

    Task DeleteViewAsync(int id);
}

/// <summary>The findings list's backend: <c>GET /Vulnerabilities/Facets</c> and <c>/Vulnerabilities/FilterViews</c>.</summary>
public sealed class FindingsFilterBackend(IVulnerabilitiesService service) : IFilterHelperBackend
{
    private readonly IVulnerabilitiesService _service = service ?? throw new ArgumentNullException(nameof(service));

    public async Task<List<FindingFacet>?> GetFacetsAsync(string? filter, IReadOnlyList<string> fields) =>
        await _service.GetFacetsAsync(filter, fields);

    public async Task<List<FindingFilterViewDto>?> GetViewsAsync() => await _service.GetFilterViewsAsync();

    public Task<FindingFilterViewDto> CreateViewAsync(FindingFilterViewRequest view) => _service.CreateFilterViewAsync(view);

    public Task<FindingFilterViewDto> UpdateViewAsync(int id, FindingFilterViewRequest view) =>
        _service.UpdateFilterViewAsync(id, view);

    public Task DeleteViewAsync(int id) => _service.DeleteFilterViewAsync(id);
}
