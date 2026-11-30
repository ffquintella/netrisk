using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Xunit;

namespace Packaging.Tests;

/// <summary>
/// Just enough EPP to render the module's <c>appsettings.json</c> templates without Puppet: the parameter header,
/// <c>&lt;%= $name %&gt;</c>, <c>if $name {</c> / <c>if $name != ''</c> / <c>}</c>, and the <c>&lt;%-</c> / <c>-%&gt;</c>
/// whitespace trimming. Anything else fails the test, so a template never renders half-understood.
/// </summary>
public static class EppRenderer
{
    public static string PuppetRoot =>
        Path.Combine(RepositoryPaths.RepositoryRoot, "build", "puppet", "modules", "netrisk");

    /// <summary>The declared parameters of a template header, with their Puppet types.</summary>
    public static Dictionary<string, string> Parameters(string template)
    {
        var end = template.IndexOf("-%>", StringComparison.Ordinal);
        Assert.True(template.StartsWith("<%-", StringComparison.Ordinal) && end > 0, "no parameter header");

        return Regex.Matches(template[..end], @"(?<type>String|Boolean|Integer)\s+\$(?<name>\w+)")
            .ToDictionary(m => m.Groups["name"].Value, m => m.Groups["type"].Value, StringComparer.Ordinal);
    }

    /// <summary>A deterministic value for every declared parameter, overridden by <paramref name="overrides"/>.</summary>
    public static Dictionary<string, object> SampleValues(string template, IDictionary<string, object>? overrides = null)
    {
        var values = Parameters(template).ToDictionary(p => p.Key, p => p.Value switch
        {
            "Boolean" => (object)false,
            "Integer" => 4242,
            _ => "sample-" + p.Key
        }, StringComparer.Ordinal);

        foreach (var (key, value) in overrides ?? new Dictionary<string, object>()) values[key] = value;
        return values;
    }

    public static string RenderFile(string relativeTemplate, IDictionary<string, object>? overrides = null)
    {
        var template = File.ReadAllText(Path.Combine(PuppetRoot, relativeTemplate));
        return Render(template, SampleValues(template, overrides));
    }

    public static string Render(string template, IDictionary<string, object> values)
    {
        var headerEnd = template.IndexOf("-%>", StringComparison.Ordinal) + 3;
        var body = template[headerEnd..];
        if (body.StartsWith("\r\n", StringComparison.Ordinal)) body = body[2..];
        else if (body.StartsWith('\n')) body = body[1..];

        var output = new StringBuilder();
        var conditions = new Stack<bool>();
        bool Emitting() => conditions.All(c => c);
        var position = 0;

        while (position < body.Length)
        {
            var open = body.IndexOf("<%", position, StringComparison.Ordinal);
            if (open < 0)
            {
                if (Emitting()) output.Append(body[position..]);
                break;
            }

            if (Emitting()) output.Append(body[position..open]);

            var close = body.IndexOf("%>", open, StringComparison.Ordinal);
            Assert.True(close > open, "an EPP tag is not closed");
            var trimRight = body[close - 1] == '-';
            var inner = body[(open + 2)..(trimRight ? close - 1 : close)];

            if (inner.StartsWith('-'))
            {
                inner = inner[1..];
                TrimTrailingIndent(output);
            }

            if (inner.StartsWith('='))
            {
                if (Emitting()) output.Append(Value(values, inner[1..].Trim()));
            }
            else
            {
                Control(inner.Trim(), values, conditions);
            }

            position = close + 2;
            if (trimRight)
            {
                if (body[position..].StartsWith("\r\n", StringComparison.Ordinal)) position += 2;
                else if (position < body.Length && body[position] == '\n') position++;
            }
        }

        Assert.Empty(conditions);
        return output.ToString();
    }

    private static void TrimTrailingIndent(StringBuilder output)
    {
        var i = output.Length;
        while (i > 0 && output[i - 1] is ' ' or '\t') i--;
        output.Length = i;
    }

    private static string Value(IDictionary<string, object> values, string expression)
    {
        var match = Regex.Match(expression, @"^\$(\w+)$");
        Assert.True(match.Success, $"unsupported EPP expression '{expression}'");
        Assert.True(values.TryGetValue(match.Groups[1].Value, out var value), $"no value for ${match.Groups[1].Value}");

        return value switch
        {
            bool b => b ? "true" : "false",
            int i => i.ToString(CultureInfo.InvariantCulture),
            _ => value.ToString()!
        };
    }

    private static void Control(string code, IDictionary<string, object> values, Stack<bool> conditions)
    {
        if (code == "}")
        {
            Assert.NotEmpty(conditions);
            conditions.Pop();
            return;
        }

        var match = Regex.Match(code, @"^if\s+\$(?<name>\w+)(\s*(?<op>!=|==)\s*'(?<literal>[^']*)')?\s*\{$");
        Assert.True(match.Success, $"unsupported EPP code '{code}'");
        Assert.True(values.TryGetValue(match.Groups["name"].Value, out var value), $"no value for ${match.Groups["name"].Value}");

        conditions.Push(match.Groups["op"].Success
            ? (match.Groups["op"].Value == "!=") != string.Equals(value?.ToString(), match.Groups["literal"].Value,
                StringComparison.OrdinalIgnoreCase)
            : value is not (false or null));
    }
}
