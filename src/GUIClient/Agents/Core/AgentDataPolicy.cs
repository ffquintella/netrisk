using System;
using System.Collections.Generic;
using System.Linq;
using SharedServices.DataPolicy;

namespace GUIClient.Agents;

/// <summary>Why a value was left out of a result. Counted per call and reported in the envelope.</summary>
public enum AgentWithheldKind
{
    /// <summary>Personal contact data (e-mail, phone…) while <see cref="AgentDataPolicy.WithholdPersonalContactData"/> holds.</summary>
    Personal,

    /// <summary>A name or a value that reads like a credential.</summary>
    Secret,

    /// <summary>An entity property the reviewed schema does not declare safe.</summary>
    Undeclared,

    /// <summary>
    /// A whole item — or a reference to one — whose data class the organisation withholds from agents (T362,
    /// <see cref="AgentExclusionPolicy"/>), or whose class could not be established.
    /// </summary>
    Classified
}

/// <summary>What a tool left out of its answer. The dispatcher reports the counts in the envelope; never the values.</summary>
public sealed class AgentWithholding
{
    private int _personal;
    private int _secret;
    private int _undeclared;
    private int _classified;

    public int Personal => _personal;
    public int Secret => _secret;
    public int Undeclared => _undeclared;
    public int Classified => _classified;

    public void Add(AgentWithheldKind kind)
    {
        switch (kind)
        {
            case AgentWithheldKind.Personal: System.Threading.Interlocked.Increment(ref _personal); break;
            case AgentWithheldKind.Secret: System.Threading.Interlocked.Increment(ref _secret); break;
            case AgentWithheldKind.Classified: System.Threading.Interlocked.Increment(ref _classified); break;
            default: System.Threading.Interlocked.Increment(ref _undeclared); break;
        }
    }
}

/// <summary>
/// What item data may reach an agent beyond what the result types allow (T352 and the M62 security review). The entity
/// property policy itself lives in <c>SharedServices/DataPolicy</c> (T588, S77 D5), so the agent tools and the systemic
/// API screen with one list; these are views of it, pinned by <c>EntityPropertyPolicyParityTest</c>.
/// </summary>
public static class AgentDataPolicy
{
    /// <summary>THE SWITCH (pending the DPO decision, S55 risk table): <see cref="EntityPropertyPolicy.WithholdPersonalContactData"/>.</summary>
    public static bool WithholdPersonalContactData => EntityPropertyPolicy.WithholdPersonalContactData;

    /// <summary>Entity property keys reviewed as safe to return: <see cref="EntityPropertyPolicy.SafeEntityProperties"/>.</summary>
    public static readonly IReadOnlySet<string> SafeEntityProperties = EntityPropertyPolicy.SafeEntityProperties;

    /// <summary>The properties holding another entity's id: <see cref="EntityPropertyPolicy.EntityReferenceProperties"/>.</summary>
    public static readonly IReadOnlySet<string> EntityReferenceProperties = EntityPropertyPolicy.EntityReferenceProperties;

    public static bool LooksLikeSecretValue(string? value) => EntityPropertyPolicy.LooksLikeSecretValue(value);

    public static bool IsPersonalContactName(string? name) => EntityPropertyPolicy.IsPersonalContactName(name);

    /// <summary>Whether an entity property is returned; null when it is, otherwise why it is withheld.</summary>
    public static AgentWithheldKind? Screen(string? key, string? value) => EntityPropertyPolicy.Screen(key, value) switch
    {
        null => null,
        EntityPropertyWithheld.Secret => AgentWithheldKind.Secret,
        EntityPropertyWithheld.Personal => AgentWithheldKind.Personal,
        _ => AgentWithheldKind.Undeclared
    };
}
