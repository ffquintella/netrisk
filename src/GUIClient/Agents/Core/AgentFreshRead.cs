using System.Collections.Generic;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using DAL.Entities;

namespace GUIClient.Agents;

/// <summary>
/// S55 as amended on 2026-12-22: an agent tool reads the entity map from the client's cache (the screens' list, its
/// lifetime and its invalidation) unless the read is marked with one of these reasons. A mark is the only way a read
/// skips the cache, so <c>AgentFreshRead.</c> finds every one; <c>AgentFreshReadTest</c> pins the list. Add one only where
/// a cached answer would be wrong, never as a precaution.
/// The entity skeleton (S81) is another read: nothing caches it, so it takes no mark and always comes from the server.
/// </summary>
public sealed class AgentFreshRead
{
    private AgentFreshRead(string name, string reason)
    {
        Name = name;
        Reason = reason;
    }

    public string Name { get; }

    /// <summary>Why this read must come from the server: what would go wrong if the cache answered it.</summary>
    public string Reason { get; }

    /// <summary>
    /// An edit call before the user is asked (S55 gate order, "prepare (fresh read, version, validation, exact diff)";
    /// T354, T357). Set by the dispatcher on every edit call's own scope.
    /// </summary>
    public static AgentFreshRead Edit { get; } = new(nameof(Edit),
        "an edit is prepared from the server's copy: the version check and the exact change the user approves");

    /// <summary>
    /// The step after the user's approval (T362, "one scope is one step: a check after the user's approval takes a new
    /// scope and a new read"), and the read-back of what the write made.
    /// </summary>
    public static AgentFreshRead AfterApproval { get; } = new(nameof(AfterApproval),
        "the check after the user's approval, and the read-back of the write, see what changed while the dialog was open");

    /// <summary>The reviewed list: a new reason is a reviewed change.</summary>
    public static IReadOnlyList<AgentFreshRead> All { get; } = new[] { Edit, AfterApproval };

    /// <summary>
    /// The one place an agent tool reads the whole entity map: the cache when <paramref name="fresh"/> is null, otherwise
    /// the server with this session. Both throw when they cannot answer, and a failed fill caches nothing.
    /// </summary>
    public static Task<List<Entity>> EntityMapAsync(IEntitiesService entities, AgentFreshRead? fresh) =>
        fresh is null ? entities.GetAllAsync() : entities.GetAllFromServerAsync();

    public override string ToString() => Name;
}
