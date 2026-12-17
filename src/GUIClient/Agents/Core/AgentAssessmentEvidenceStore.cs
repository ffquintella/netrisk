using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using DAL.Entities;
using Microsoft.Extensions.DependencyInjection;
using Model.Assessments;

namespace GUIClient.Agents;

/// <summary>
/// M88 (T565, S74 D9, D10): what an agent tool may do with a run's comments and evidence — list a run's evidence, read one
/// file's content in memory, upload bytes it already holds, set a comment that is not blank, and ask whether the server
/// takes PDFs. Narrower than <see cref="IAssessmentEvidenceService"/> on purpose: its file-path upload reads the disk, its
/// delete removes evidence and a blank comment clears one; none is reachable from a tool.
/// </summary>
public interface IAgentAssessmentEvidenceStore
{
    Task<List<AssessmentAnswerEvidence>> ListAsync(int runId);

    Task<byte[]> ContentAsync(int runId, string uniqueName);

    Task<AssessmentAnswerEvidence> UploadAsync(int runId, int questionId, string fileName, byte[] content);

    /// <summary>Sets a comment; a blank one is refused here, so this store can never clear a comment.</summary>
    Task<AssessmentRunAnswer> CommentAsync(int runId, int questionId, string comment);

    /// <summary>Whether <c>GET /Files/Types</c> lists a PDF row (the client otherwise falls back to another type).</summary>
    Task<bool> AcceptsPdfAsync();
}

/// <summary>M88 (T565): <see cref="IAgentAssessmentEvidenceStore"/> over the clients the run viewer uses.</summary>
public sealed class AgentAssessmentEvidenceStore(IAssessmentEvidenceService evidence, IFilesService files)
    : IAgentAssessmentEvidenceStore
{
    /// <summary>The <c>file_types.name</c> of a PDF (<c>FilesRestService.ConvertExtensionToType(".pdf")</c>).</summary>
    public const string PdfContentType = "application/pdf";

    /// <summary>The store over the GUI's own clients; null when either is not composed (a test host).</summary>
    public static IAgentAssessmentEvidenceStore? From(IServiceProvider services) =>
        services.GetService<IAssessmentEvidenceService>() is { } e && services.GetService<IFilesService>() is { } f
            ? new AgentAssessmentEvidenceStore(e, f)
            : null;

    public Task<List<AssessmentAnswerEvidence>> ListAsync(int runId) => evidence.GetRunEvidenceAsync(runId);

    public Task<byte[]> ContentAsync(int runId, string uniqueName) => evidence.GetEvidenceContentAsync(runId, uniqueName);

    public Task<AssessmentAnswerEvidence> UploadAsync(int runId, int questionId, string fileName, byte[] content) =>
        evidence.UploadEvidenceAsync(runId, questionId, fileName, content);

    public Task<AssessmentRunAnswer> CommentAsync(int runId, int questionId, string comment)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(comment);
        return evidence.SaveCommentAsync(runId, questionId, comment);
    }

    public async Task<bool> AcceptsPdfAsync() =>
        (await files.GetAllowedTypesAsync() ?? new List<FileType>())
        .Any(t => string.Equals(t.Name, PdfContentType, StringComparison.OrdinalIgnoreCase));
}
