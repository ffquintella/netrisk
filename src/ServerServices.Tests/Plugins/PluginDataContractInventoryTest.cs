using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Contracts.Data;
using Contracts.Importers;
using JetBrains.Annotations;
using Xunit;

namespace ServerServices.Tests.Plugins;

/// <summary>
/// T609 (S79 D3.2–D3.4): what the SDK's <c>Contracts.Data</c> lets a plugin hold. The contract is checked by reflection
/// over every type of the namespace, so a member added later answers to the same rules without anyone listing it here.
/// </summary>
[TestSubject(typeof(IPluginDataReader))]
public class PluginDataContractInventoryTest
{
    private const BindingFlags Declared = BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

    private static readonly IReadOnlyList<Type> ContractTypes =
        typeof(IPluginDataReader).Assembly.GetExportedTypes().Where(t => t.Namespace == "Contracts.Data").ToList();

    private static readonly IReadOnlyList<Type> RecordTypes =
    [
        typeof(PluginRiskRecord), typeof(PluginRiskDetail), typeof(PluginVulnerabilityRecord), typeof(PluginVulnerabilityDetail),
        typeof(PluginIncidentRecord), typeof(PluginIncidentDetail), typeof(PluginHostRecord), typeof(PluginHostDetail)
    ];

    private static readonly IReadOnlyDictionary<Type, Type> Queries = new Dictionary<Type, Type>
    {
        [typeof(PluginRiskQuery)] = typeof(PluginRiskRecord),
        [typeof(PluginVulnerabilityQuery)] = typeof(PluginVulnerabilityRecord),
        [typeof(PluginIncidentQuery)] = typeof(PluginIncidentRecord),
        [typeof(PluginHostQuery)] = typeof(PluginHostRecord)
    };

    /// <summary>The reader reads: every member is a Get or a List, and no type here has a method that changes anything.</summary>
    [Fact]
    public void NoContractMemberChangesAGrant()
    {
        var reader = typeof(IPluginDataReader).GetMethods();
        Assert.Equal(9, reader.Length);
        Assert.All(reader, m => Assert.Matches("^(Get|List)[A-Z]", m.Name));
        Assert.Empty(typeof(IPluginDataReader).GetProperties());

        // Nothing else in the contract has behaviour: data types expose properties only.
        foreach (var type in ContractTypes.Where(t => t != typeof(IPluginDataReader)))
            Assert.All(type.GetMethods(Declared), m => Assert.True(m.IsSpecialName, $"{type.Name}.{m.Name} is a method"));

        Assert.DoesNotContain(ContractTypes, t => Regex.IsMatch(t.Name, "Grant|Approv|Installation|Audit"));
    }

    /// <summary>The records and queries are immutable: sealed, and every setter is init-only.</summary>
    [Fact]
    public void EveryTypeIsSealedAndImmutable()
    {
        foreach (var type in ContractTypes.Where(t => !t.IsInterface && !t.IsAbstract))
            Assert.True(type.IsSealed, $"{type.Name} is not sealed");

        foreach (var property in ContractTypes.SelectMany(t => t.GetProperties(Declared)))
        {
            if (property.SetMethod is not { } setter) continue;
            Assert.Contains(typeof(IsExternalInit), setter.ReturnParameter.GetRequiredCustomModifiers());
        }

        Assert.All(ContractTypes, t => Assert.Empty(t.GetFields(Declared).Where(f => !f.IsLiteral)));
        // A C# record would print its content into any log it is formatted into.
        Assert.All(ContractTypes, t => Assert.Null(t.GetMethod("<Clone>$")));
    }

    /// <summary>
    /// The types reachable from the contract are the contract's own, a severity and plain values: no service provider, no
    /// queryable, no entity, no context, no stream and no <c>object</c> to smuggle one through.
    /// </summary>
    [Fact]
    public void TheContextExposesNoServiceProvider()
    {
        Type[] plain =
        [
            typeof(string), typeof(int), typeof(bool), typeof(double), typeof(DateTime), typeof(TimeSpan),
            typeof(NormalizedSeverity), typeof(CancellationToken), typeof(void)
        ];
        Type[] wrappers = [typeof(Task<>), typeof(Nullable<>), typeof(IReadOnlyList<>), typeof(PluginPage<>)];

        var members = ContractTypes.Where(t => !typeof(Exception).IsAssignableFrom(t) && !typeof(Attribute).IsAssignableFrom(t))
            .SelectMany(t => t.GetProperties(Declared).Select(p => (Member: $"{t.Name}.{p.Name}", Type: p.PropertyType))
                .Concat(t.GetMethods(Declared).Where(m => !m.IsSpecialName)
                    .SelectMany(m => m.GetParameters().Select(p => p.ParameterType).Append(m.ReturnType)
                        .Select(type => (Member: $"{t.Name}.{m.Name}", Type: type)))));

        foreach (var (member, type) in members) Check(member, type);

        void Check(string member, Type type)
        {
            if (type.IsGenericParameter) return;
            if (type.IsGenericType)
            {
                Assert.True(wrappers.Contains(type.GetGenericTypeDefinition()), $"{member} exposes {type}");
                foreach (var argument in type.GetGenericArguments()) Check(member, argument);
                return;
            }

            Assert.True(plain.Contains(type) || ContractTypes.Contains(type), $"{member} exposes {type}");
        }
    }

    /// <summary>
    /// A filter compares a field every grant exposes. One over a <c>detail</c> field, or over a field no record has, would
    /// answer a yes-or-no question about something the plugin was not given.
    /// </summary>
    [Fact]
    public void EveryFilterIsAFieldOfTheRecord()
    {
        Assert.Equal(ContractTypes.Where(t => t.IsSubclassOf(typeof(PluginRecordQuery))).OrderBy(t => t.Name),
            Queries.Keys.OrderBy(t => t.Name));
        Assert.Equal(["AfterId", "Limit"], typeof(PluginRecordQuery).GetProperties(Declared).Select(p => p.Name).Order());

        foreach (var (query, record) in Queries)
        foreach (var filter in query.GetProperties(Declared))
        {
            var field = filter.GetCustomAttribute<PluginFilterFieldAttribute>()?.Field;
            Assert.True(field is not null, $"{query.Name}.{filter.Name} names no record field");

            var target = record.GetProperty(field, Declared);
            Assert.True(target is not null, $"{query.Name}.{filter.Name} filters by {field}, which {record.Name} does not have");
            Assert.NotEqual("Detail", target.Name);
            Assert.Equal(Underlying(target.PropertyType), Underlying(filter.PropertyType));
            // Unset must mean "no filter", so a filter can never be applied by accident.
            Assert.Null(filter.GetValue(Activator.CreateInstance(query)));
        }
    }

    /// <summary>The "Never" column of S79 D3.4, as name patterns over every record and the caller types.</summary>
    [Fact]
    public void NoRecordCarriesAForbiddenField()
    {
        Assert.Equal(ContractTypes.Where(t => Regex.IsMatch(t.Name, "(Record|Detail)$")).OrderBy(t => t.Name),
            RecordTypes.OrderBy(t => t.Name));

        var forbidden = new Regex(
            "Notes$|Comment|^Details$|^Mac|By$|User|Password|Secret|Token|Login|Email|Owner|Manager|Submitter|Reporter|Assignee"
            + "|Analyst|Team|Hash|ImportSource|^Properties$|Attachment|ReportText|Phone",
            RegexOptions.IgnoreCase);

        foreach (var type in RecordTypes.Append(typeof(PluginCaller)).Append(typeof(PluginCallerPermissions)))
        foreach (var property in type.GetProperties(Declared))
            Assert.False(forbidden.IsMatch(property.Name), $"{type.Name}.{property.Name} is a forbidden field");
    }

    /// <summary>The field table of S79 D3.4, exactly: adding a field is a decision made here and in the specification.</summary>
    [Fact]
    public void TheFieldsAreTheOnesTheSpecificationLists()
    {
        var expected = new Dictionary<Type, string[]>
        {
            [typeof(PluginRiskRecord)] =
            [
                "BusinessRank", "CategoryId", "CurrentScore", "Detail", "EntityId", "Id", "ReviewRequested", "SourceId", "Status",
                "Subject", "SubmittedAt", "UpdatedAt"
            ],
            [typeof(PluginRiskDetail)] =
            [
                "Assessment", "ControlNumber", "EvidenceConfidence", "HasMitigation", "MitigationPercent", "ReferenceId",
                "ScenarioCause", "ScenarioCentralEvent", "ScenarioConsequences", "ScenarioVulnerability"
            ],
            [typeof(PluginVulnerabilityRecord)] =
            [
                "CvssBaseScore", "Cves", "Detail", "DetectionCount", "EntityId", "ExploitAvailable", "FirstDetectedAt", "HostId",
                "Id", "LastDetectedAt", "Score", "Severity", "Status", "Title"
            ],
            [typeof(PluginVulnerabilityDetail)] =
            [
                "CvssVector", "Description", "PatchPublishedAt", "Solution", "Technology", "ThreatIntensity", "ThreatRecency",
                "ThreatSources", "VulnerabilityPublishedAt"
            ],
            [typeof(PluginIncidentRecord)] =
            [
                "Category", "CreatedAt", "Detail", "Duration", "EntityId", "Id", "ImpactedEntityId", "Kind", "Name", "ReportedAt",
                "ResolvedAt", "Sequence", "Severity", "StartedAt", "Status", "Year"
            ],
            [typeof(PluginIncidentDetail)] = ["Cause", "Description", "Impact", "Recommendations", "Solution"],
            [typeof(PluginHostRecord)] =
            [
                "Detail", "EntityId", "HostName", "Id", "LastVerifiedAt", "OperatingSystem", "RegisteredAt", "Source", "Status"
            ],
            [typeof(PluginHostDetail)] = ["Fqdn", "IpAddress"]
        };

        Assert.Equal(RecordTypes.OrderBy(t => t.Name), expected.Keys.OrderBy(t => t.Name));
        foreach (var (type, fields) in expected)
            Assert.Equal(fields.Order(StringComparer.Ordinal),
                type.GetProperties(Declared).Select(p => p.Name).Order(StringComparer.Ordinal));

        // What `detail` adds hangs off one nullable member, so withholding it is one null and not a list of them.
        Assert.All(expected.Keys.Where(t => t.Name.EndsWith("Record", StringComparison.Ordinal)), record =>
            Assert.Equal(record.Name.Replace("Record", "Detail"), record.GetProperty("Detail")!.PropertyType.Name));
    }

    /// <summary>The contract crosses a process boundary unchanged, which is what lets extension plugins move out of the API later.</summary>
    [Fact]
    public void ARecordSurvivesSerialisation()
    {
        var record = new PluginIncidentRecord
        {
            Id = 7, Name = "2026-7", Status = "Open", Kind = "NearMiss", Severity = NormalizedSeverity.High,
            Duration = TimeSpan.FromMinutes(90), Detail = new PluginIncidentDetail { Cause = "an example cause" }
        };

        var copy = JsonSerializer.Deserialize<PluginPage<PluginIncidentRecord>>(
            JsonSerializer.Serialize(new PluginPage<PluginIncidentRecord> { Items = [record], NextAfterId = 7 }))!;

        Assert.Equal(7, copy.NextAfterId);
        var read = Assert.Single(copy.Items);
        Assert.Equal((record.Id, record.Severity, record.Duration, "an example cause"), (read.Id, read.Severity, read.Duration, read.Detail!.Cause));
    }

    /// <summary>The exceptions say what kind of refusal it was and nothing a plugin could show that it should not.</summary>
    [Fact]
    public void EveryRefusalIsOneBaseTypeWithAFixedMessage()
    {
        PluginDataException[] refusals =
        [
            new PluginCapabilityDeniedException("data.risks.read"), new PluginPermissionDeniedException("data.risks.read"),
            new PluginBudgetExceededException("data.risks.read"), new PluginDataUnavailableException("data.risks.read")
        ];

        Assert.Equal(refusals.Select(r => r.GetType()).OrderBy(t => t.Name),
            ContractTypes.Where(t => t.IsSubclassOf(typeof(PluginDataException))).OrderBy(t => t.Name));
        Assert.All(refusals, r =>
        {
            Assert.Equal("data.risks.read", r.Capability);
            Assert.DoesNotContain("data.risks.read", r.Message);
        });
    }

    private static Type Underlying(Type type) => Nullable.GetUnderlyingType(type) ?? type;
}
