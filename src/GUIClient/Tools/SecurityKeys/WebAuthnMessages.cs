using System;
using System.Collections.Generic;
using System.Formats.Cbor;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace GUIClient.Tools.SecurityKeys;

/// <summary>The parts of <c>PublicKeyCredentialRequestOptions</c> a native assertion needs.</summary>
public sealed record WebAuthnAssertionOptions(string Challenge, string? RelyingPartyId,
    IReadOnlyList<byte[]> AllowCredentials);

/// <summary>The parts of <c>PublicKeyCredentialCreationOptions</c> a native registration needs.</summary>
public sealed record WebAuthnCreationOptions(
    string Challenge,
    string RelyingPartyId,
    string RelyingPartyName,
    byte[] UserId,
    string UserName,
    string UserDisplayName,
    IReadOnlyList<int> Algorithms,
    IReadOnlyList<byte[]> ExcludeCredentials);

/// <summary>
/// The server's options in, the browser's <c>PublicKeyCredential</c> JSON out (T446). Fido2NetLib reads exactly what the
/// ceremony page used to send, so the server-side verification is the same code for both clients.
/// </summary>
public static class WebAuthnMessages
{
    /// <summary>Throws <see cref="FormatException"/> for options with no challenge or an unreadable credential id.</summary>
    public static WebAuthnAssertionOptions ParseAssertionOptions(string json)
    {
        var root = Parse(json);
        return new WebAuthnAssertionOptions(Required(root, "challenge"), Optional(root, "rpId"),
            CredentialIds(root["allowCredentials"]));
    }

    /// <summary>Throws <see cref="FormatException"/> for options missing the relying party, the user or the challenge.</summary>
    public static WebAuthnCreationOptions ParseCreationOptions(string json)
    {
        var root = Parse(json);
        var rp = root["rp"] as JsonObject ?? throw new FormatException("The options name no relying party.");
        var user = root["user"] as JsonObject ?? throw new FormatException("The options name no user.");

        var algorithms = (root["pubKeyCredParams"] as JsonArray ?? [])
            .Select(p => p?["alg"]?.GetValue<int>())
            .OfType<int>()
            .ToList();
        if (algorithms.Count == 0) throw new FormatException("The options name no algorithm.");

        var userName = Optional(user, "name") ?? string.Empty;
        return new WebAuthnCreationOptions(
            Required(root, "challenge"),
            Required(rp, "id"),
            Optional(rp, "name") ?? Required(rp, "id"),
            WebAuthnEncoding.FromBase64Url(Required(user, "id")),
            userName,
            Optional(user, "displayName") ?? userName,
            algorithms,
            CredentialIds(root["excludeCredentials"]));
    }

    /// <summary>An assertion as the ceremony page serialized one: base64url fields, the user handle when the key gave one.</summary>
    public static string AssertionJson(SecurityKeyAssertion assertion, byte[] clientData)
    {
        var id = WebAuthnEncoding.Base64Url(assertion.CredentialId);
        var response = new JsonObject
        {
            ["authenticatorData"] = WebAuthnEncoding.Base64Url(assertion.AuthenticatorData),
            ["clientDataJSON"] = WebAuthnEncoding.Base64Url(clientData),
            ["signature"] = WebAuthnEncoding.Base64Url(assertion.Signature)
        };
        if (assertion.UserHandle is { Length: > 0 } handle) response["userHandle"] = WebAuthnEncoding.Base64Url(handle);

        return new JsonObject
        {
            ["id"] = id, ["rawId"] = id, ["type"] = "public-key", ["response"] = response,
            ["clientExtensionResults"] = new JsonObject()
        }.ToJsonString();
    }

    /// <summary>A registration as the ceremony page serialized one, with the WebAuthn attestation object built from CTAP2's.</summary>
    public static string AttestationJson(SecurityKeyAttestation attestation, byte[] clientData)
    {
        var id = WebAuthnEncoding.Base64Url(attestation.CredentialId);
        return new JsonObject
        {
            ["id"] = id,
            ["rawId"] = id,
            ["type"] = "public-key",
            ["response"] = new JsonObject
            {
                ["attestationObject"] = WebAuthnEncoding.Base64Url(AttestationObject(attestation)),
                ["clientDataJSON"] = WebAuthnEncoding.Base64Url(clientData),
                ["transports"] = new JsonArray("usb")
            },
            ["clientExtensionResults"] = new JsonObject()
        }.ToJsonString();
    }

    /// <summary>
    /// WebAuthn's attestation object: CTAP2 answers with integer keys (1 fmt, 2 authData, 3 attStmt), WebAuthn names them.
    /// Written in canonical CBOR key order; the statement is copied byte for byte, as its signature covers nothing else.
    /// </summary>
    public static byte[] AttestationObject(SecurityKeyAttestation attestation)
    {
        var writer = new CborWriter(CborConformanceMode.Lax);
        writer.WriteStartMap(3);
        writer.WriteTextString("fmt");
        writer.WriteTextString(attestation.Format);
        writer.WriteTextString("attStmt");
        writer.WriteEncodedValue(attestation.EncodedAttestationStatement);
        writer.WriteTextString("authData");
        writer.WriteByteString(attestation.AuthenticatorData);
        writer.WriteEndMap();
        return writer.Encode();
    }

    private static JsonObject Parse(string json)
    {
        try
        {
            return JsonNode.Parse(json) as JsonObject ?? throw new FormatException("The options are not a JSON object.");
        }
        catch (JsonException ex)
        {
            throw new FormatException("The options are not JSON.", ex);
        }
    }

    private static string Required(JsonObject node, string name) =>
        Optional(node, name) ?? throw new FormatException($"The options carry no {name}.");

    private static string? Optional(JsonObject node, string name) =>
        node[name] is JsonValue value && value.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text)
            ? text
            : null;

    private static List<byte[]> CredentialIds(JsonNode? list) =>
        (list as JsonArray ?? [])
        .Select(entry => entry?["id"] is JsonValue id && id.TryGetValue<string>(out var text)
            ? WebAuthnEncoding.FromBase64Url(text)
            : throw new FormatException("A listed credential has no id."))
        .ToList();
}
