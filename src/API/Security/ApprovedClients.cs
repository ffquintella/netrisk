using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using ServerServices.Services;

namespace API.Security;

/// <summary>
/// The approved-client check every credential exchange runs (Basic sign-in, the key token, the enrolment code): the
/// <c>ClientId</c> header must name a client registration an administrator approved. One query, shared, so the paths
/// cannot drift (S60 T432).
/// </summary>
public static class ApprovedClients
{
    public const string HeaderName = "ClientId";

    public static async Task<DAL.Entities.ClientRegistration?> FindAsync(IDalService dal, string? clientId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(clientId)) return null;

        await using var dbContext = dal.GetContext();
        return await dbContext.ClientRegistrations!
            .FirstOrDefaultAsync(cl => cl.ExternalId == clientId && cl.Status == "approved", cancellationToken);
    }
}
