using System;
using System.Collections.Generic;
using System.Globalization;
using Model.Integrations;
using Model.Secrets;

namespace GUIClient.Tests.Tools.Connectors;

/// <summary>Declarations and connections shaped like what <c>GET /Connectors/kinds</c> and <c>/Connectors</c> return.</summary>
internal static class ConnectorFixtures
{
    public static readonly CultureInfo English = CultureInfo.GetCultureInfo("en-US");
    public static readonly CultureInfo Portuguese = CultureInfo.GetCultureInfo("pt-BR");

    /// <summary>A localizer that returns the key, with its placeholders, so a test can see which message was chosen.</summary>
    public static readonly Func<string, string> Keys = key => key + "|{0}";

    private static readonly IReadOnlyDictionary<string, string> None = new Dictionary<string, string>();

    public static ConnectorFieldView Field(string key, string kind = "text", bool required = false, string? defaultValue = null,
        string format = "Any", int maxLength = 100, int? minimum = null, int? maximum = null, bool readOnly = false,
        bool bindsSecrets = false, IReadOnlyDictionary<string, string>? labels = null, string? help = null) =>
        new(key, "Label " + key, help, labels ?? None, None, kind, required, defaultValue, format, maxLength, minimum, maximum,
            readOnly, bindsSecrets);

    /// <summary>A Tenable-like editor: a pinned base URL, a ranged number, a toggle, a URL that binds secrets and two keys.</summary>
    public static ConnectorKindView Kind(string engine = "plugin", bool enabled = true, string? refusal = null,
        string? declarationProblem = null, IReadOnlyList<ConnectorFieldView>? fields = null) =>
        new("TenablePlugin", "tenable-vm", "Tenable VM", enabled, refusal, declarationProblem, engine, 6,
            fields ??
            [
                Field("base_url", readOnly: true, defaultValue: "https://cloud.tenable.com"),
                Field("min_severity", "number", defaultValue: "1", minimum: 0, maximum: 4),
                Field("include_info", "toggle", defaultValue: "false"),
                Field("tenant_url", bindsSecrets: true, format: "NoWhitespace"),
                Field("access_key", "secret", required: true, maxLength: 64),
                Field("secret_key", "secret", required: true, maxLength: 64)
            ]);

    public static ConnectorConnectionView Connection(IReadOnlyDictionary<string, string>? settings = null,
        IReadOnlyList<ConnectorSecretState>? secrets = null, bool enabled = true) =>
        new(7, "tenable-vm", "TenablePlugin", "Production", 3, enabled, 12,
            settings ?? new Dictionary<string, string>
            {
                ["base_url"] = "https://cloud.tenable.com", ["min_severity"] = "2", ["include_info"] = "true",
                ["tenant_url"] = "https://tenant.example.com"
            },
            true,
            secrets ??
            [
                new ConnectorSecretState("access_key", true, null),
                new ConnectorSecretState("secret_key", true, Reference())
            ],
            4, null, null, null, null);

    public static string Reference(int connection = 3, string secret = "tenable", string? field = "secret") =>
        SecretReference.Create(connection, secret, field).ToString();
}
