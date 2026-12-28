using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Contracts;
using Contracts.Data;
using Contracts.Extensions;
using Contracts.Importers;
using Contracts.Secrets;
using JetBrains.Annotations;
using ServerServices.Plugins.Manifest;
using Xunit;

namespace ServerServices.Tests.Plugins;

/// <summary>
/// T614 (S79 D3.2, D4.2): what <c>Contracts.Extensions</c> lends a plugin and what it can answer with, by reflection over
/// every type of the namespace, and the vocabulary against the manifest reader that enforces it.
/// </summary>
[TestSubject(typeof(INetriskUiExtensionPlugin))]
public class PluginExtensionContractInventoryTest
{
    private const BindingFlags Declared = BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

    private static readonly IReadOnlyList<Type> ContractTypes =
        typeof(INetriskUiExtensionPlugin).Assembly.GetExportedTypes().Where(t => t.Namespace == "Contracts.Extensions").ToList();

    /// <summary>One question and nothing else: a plugin is never told of a grant, a user or another plugin, and pushes nothing.</summary>
    [Fact]
    public void AnExtensionOnlyAnswersQueries()
    {
        Assert.Equal([nameof(INetriskUiExtensionPlugin.QueryAsync)],
            typeof(INetriskUiExtensionPlugin).GetMethods(Declared).Select(m => m.Name));
        Assert.Equal([typeof(INetriskPlugin)], typeof(INetriskUiExtensionPlugin).GetInterfaces());
        Assert.DoesNotContain(ContractTypes, t => Regex.IsMatch(t.Name, "Grant|Approv|Installation|Audit"));
    }

    /// <summary>The context is exactly the four things S79 D4.6 lists.</summary>
    [Fact]
    public void TheContextExposesNoServiceProvider()
    {
        Assert.Equal(
            new[]
            {
                ("Caller", typeof(PluginCaller)), ("Data", typeof(IPluginDataReader)), ("Http", typeof(IPluginHttpClient)),
                ("Logger", typeof(IPluginQueryLogger))
            },
            typeof(PluginQueryContext).GetProperties(Declared).Select(p => (p.Name, p.PropertyType)).OrderBy(p => p.Name));

        Type[] plain =
        [
            typeof(string), typeof(int), typeof(bool), typeof(double), typeof(DateTime), typeof(NormalizedSeverity),
            typeof(CancellationToken), typeof(void), typeof(Exception), typeof(PluginCaller), typeof(IPluginDataReader),
            typeof(IPluginHttpClient)
        ];
        Type[] wrappers = [typeof(Task<>), typeof(Nullable<>), typeof(IReadOnlyList<>), typeof(IReadOnlyDictionary<,>)];

        foreach (var type in ContractTypes.Where(t => !t.IsEnum))
        {
            foreach (var property in type.GetProperties(Declared)) Check($"{type.Name}.{property.Name}", property.PropertyType);
            foreach (var method in type.GetMethods(Declared).Where(m => !m.IsSpecialName))
            foreach (var used in method.GetParameters().Select(p => p.ParameterType).Append(method.ReturnType))
                Check($"{type.Name}.{method.Name}", used);
        }

        void Check(string member, Type type)
        {
            if (type.IsGenericType)
            {
                Assert.True(wrappers.Contains(type.GetGenericTypeDefinition()), $"{member} exposes {type}");
                foreach (var argument in type.GetGenericArguments()) Check(member, argument);
                return;
            }

            Assert.True(plain.Contains(type) || ContractTypes.Contains(type), $"{member} exposes {type}");
        }
    }

    /// <summary>Sealed, init-only and not records: a record would print its content into any log it is formatted into.</summary>
    [Fact]
    public void EveryDataTypeIsSealedAndImmutable()
    {
        foreach (var type in ContractTypes.Where(t => t is { IsClass: true }))
        {
            Assert.True(type.IsSealed, $"{type.Name} is not sealed");
            Assert.Null(type.GetMethod("<Clone>$"));
            Assert.All(type.GetMethods(Declared), m => Assert.True(m.IsSpecialName, $"{type.Name}.{m.Name} is a method"));
            foreach (var setter in type.GetProperties(Declared).Select(p => p.SetMethod).OfType<MethodInfo>())
                Assert.Contains(typeof(IsExternalInit), setter.ReturnParameter.GetRequiredCustomModifiers());
        }
    }

    /// <summary>A result carries data and meaning, never a look: no colour, class, style, markup, size or file to export.</summary>
    [Fact]
    public void AResultCannotAskForALookOrAnExport()
    {
        var forbidden = new Regex("Colou?r|Brush|Style|Class|Font|Markup|Html|Icon|Width|Height|File|Stream|Path|Password|Secret",
            RegexOptions.IgnoreCase);

        foreach (var type in ContractTypes)
        foreach (var name in type.GetProperties(Declared).Select(p => p.Name).Concat(type.IsEnum ? Enum.GetNames(type) : []))
            Assert.False(forbidden.IsMatch(name), $"{type.Name}.{name}");
    }

    /// <summary>
    /// The SDK's enumerations are the words the manifest reader accepts: each one is accepted, and a word that is not one of
    /// them is refused.
    /// </summary>
    [Fact]
    public void TheVocabularyIsTheOneTheManifestReaderAccepts()
    {
        foreach (var kind in Words<PluginComponentKind>()) Accepted(Component(kind));
        foreach (var format in Words<PluginValueFormat>()) Accepted(Table(format));
        foreach (var tone in Words<PluginTone>()) Accepted(Metrics(tone));
        foreach (var chart in Words<PluginChartKind>()) Accepted(Chart(chart));
        foreach (var field in Words<PluginFilterKind>()) Accepted(Filter(field));

        foreach (var refused in new[] { Component("web"), Table("html"), Metrics("red"), Chart("radar"), Filter("secret") })
            Assert.Equal(PluginManifestStatus.Refused, Read(refused).Status);

        static IEnumerable<string> Words<T>() where T : struct, Enum => Enum.GetNames<T>().Select(n => n.ToLowerInvariant());
        static void Accepted(string component) =>
            Assert.True(Read(component) is { Status: PluginManifestStatus.Valid }, component + ": " + Read(component).Error);

        static string Component(string kind) => kind switch
        {
            "text" => """{ "id": "c", "kind": "text", "text": { "text": "A text" } }""",
            "table" => Table("text"),
            "chart" => Chart("bar"),
            "filters" => Filter("text"),
            "link" => """{ "id": "c", "kind": "link", "label": { "text": "Open" }, "url": "https://app.example.com/" }""",
            _ => $$"""{ "id": "c", "kind": "{{kind}}", "source": "s" }"""
        };
        static string Table(string format) =>
            $$"""{ "id": "c", "kind": "table", "source": "s", "columns": [ { "key": "k", "label": { "text": "K" }, "format": "{{format}}" } ] }""";
        static string Metrics(string tone) =>
            $$"""{ "id": "c", "kind": "metrics", "source": "s", "metrics": [ { "key": "k", "label": { "text": "K" }, "tone": "{{tone}}" } ] }""";
        static string Chart(string chart) => $$"""{ "id": "c", "kind": "chart", "source": "s", "chart": "{{chart}}" }""";
        static string Filter(string kind) =>
            $$"""{ "id": "c", "kind": "filters", "fields": [ { "key": "k", "label": { "text": "K" }, "kind": "{{kind}}" {{(kind == "choice" ? """, "options": [ { "value": "a", "label": { "text": "A" } } ]""" : "")}} } ] }""";

        static PluginManifestReadResult Read(string component) => PluginManifestReader.Parse(Encoding.UTF8.GetBytes($$"""
            { "schema": 1, "id": "example.board", "name": "ExampleBoardPlugin", "version": "1.0.0", "provides": ["uiExtension"],
              "capabilities": [ { "id": "ui.windows", "required": true,
                "parameters": { "windows": ["w"], "linkHosts": ["app.example.com"] } } ],
              "ui": { "windows": [ { "id": "w", "title": { "text": "W" }, "sources": [ { "id": "s", "reads": ["risks"] } ],
                "components": [ {{component}} ] } ] } }
            """));
    }

    /// <summary>A plugin writes plain values, and each lands in the one member its format reads.</summary>
    [Fact]
    public void APlainValueConvertsToTheMemberItsFormatReads()
    {
        var day = new DateTime(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc);
        PluginValue[] values = ["text", 4, 4.5, day, true, NormalizedSeverity.High];

        Assert.Equal("text", values[0].Text);
        Assert.Equal((4d, 4.5d), (values[1].Number, values[2].Number));
        Assert.Equal((day, true, NormalizedSeverity.High), (values[3].Date, values[4].Flag, values[5].Severity));
        Assert.All(values, v => Assert.Equal(1, new object?[] { v.Text, v.Number, v.Date, v.Flag, v.Severity }.Count(m => m is not null)));
    }
}
