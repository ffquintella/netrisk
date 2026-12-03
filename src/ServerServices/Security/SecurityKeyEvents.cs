using DAL.Context;
using DAL.Entities;
using DAL.Enums;
using ServerServices.Services;

namespace ServerServices.Security;

/// <summary>Who acted on a security key or an account's sign-in state: a user, the console, or the system.</summary>
public readonly record struct SecurityKeyActor(int? UserId, string Name)
{
    public const string ConsoleName = "console";
    public const string SystemName = "system";

    public static SecurityKeyActor Console => new(null, ConsoleName);
    public static SecurityKeyActor System => new(null, SystemName);

    public static SecurityKeyActor ForUser(User user) => new(user.Value, user.Login);
}

/// <summary>
/// Writes <c>security_key_events</c> rows (S60, "Schema"): insert-only, every lifecycle step of a key or of an account's
/// sign-in state. <see cref="Stage"/> joins the caller's save, so an event commits with the change it records.
/// </summary>
public interface ISecurityKeyEventWriter
{
    /// <summary>Adds the event to <paramref name="db"/> without saving it: the caller's save writes both or neither.</summary>
    SecurityKeyEvent Stage(NRDbContext db, SecurityKeyEventType type, int? userId, SecurityKeyActor actor,
        int? credentialId = null, string? clientAddress = null, string? detail = null);

    /// <summary>Writes one event on its own context: for events with no other change, such as a refused sign-in.</summary>
    Task<SecurityKeyEvent> WriteAsync(SecurityKeyEventType type, int? userId, SecurityKeyActor actor,
        int? credentialId = null, string? clientAddress = null, string? detail = null,
        CancellationToken cancellationToken = default);
}

/// <inheritdoc />
public sealed class SecurityKeyEventWriter(IDalService dal) : ISecurityKeyEventWriter
{
    public const int ActorMaxLength = 64;
    public const int ClientAddressMaxLength = 64;
    public const int DetailMaxLength = 500;

    public SecurityKeyEvent Stage(NRDbContext db, SecurityKeyEventType type, int? userId, SecurityKeyActor actor,
        int? credentialId = null, string? clientAddress = null, string? detail = null)
    {
        ArgumentNullException.ThrowIfNull(db);

        var row = Build(type, userId, actor, credentialId, clientAddress, detail);
        db.SecurityKeyEvents.Add(row);
        return row;
    }

    public async Task<SecurityKeyEvent> WriteAsync(SecurityKeyEventType type, int? userId, SecurityKeyActor actor,
        int? credentialId = null, string? clientAddress = null, string? detail = null,
        CancellationToken cancellationToken = default)
    {
        await using var db = dal.GetContext(bypassEntityScope: true);
        var row = Stage(db, type, userId, actor, credentialId, clientAddress, detail);
        await db.SaveChangesAsync(cancellationToken);
        return row;
    }

    internal static SecurityKeyEvent Build(SecurityKeyEventType type, int? userId, SecurityKeyActor actor,
        int? credentialId, string? clientAddress, string? detail) => new()
    {
        CreatedAt = DateTime.UtcNow,
        EventType = type,
        UserId = userId,
        ActorUserId = actor.UserId,
        Actor = Truncate(string.IsNullOrWhiteSpace(actor.Name) ? SecurityKeyActor.SystemName : actor.Name, ActorMaxLength)!,
        CredentialId = credentialId,
        ClientAddress = Truncate(clientAddress, ClientAddressMaxLength),
        Detail = Truncate(detail, DetailMaxLength)
    };

    private static string? Truncate(string? value, int max) =>
        value is null ? null : value.Length <= max ? value : value[..max];
}
