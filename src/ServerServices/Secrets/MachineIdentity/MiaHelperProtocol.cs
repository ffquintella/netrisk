using System.Buffers.Binary;
using System.Formats.Cbor;

namespace ServerServices.Secrets.MachineIdentity;

/// <summary>One answer from the agent's helper API: a minted token, or a refusal.</summary>
internal abstract record MiaHelperResponse
{
    /// <summary>A minted child token (compact JWS) and its expiry in Unix seconds.</summary>
    internal sealed record Token(string Jws, long ExpiresAtUnix) : MiaHelperResponse
    {
        public override string ToString() => $"Token {{ ExpiresAtUnix = {ExpiresAtUnix}, [jws redacted] }}";
    }

    /// <summary>A refusal: the agent's stable opcode and an optional retry hint in seconds.</summary>
    internal sealed record Error(string Code, uint? RetryAfterSeconds) : MiaHelperResponse;
}

/// <summary>
/// The FerroGate MIA helper API, protocol v1 (FerroGate <c>crates/mia-helper-proto</c>, S59 §3):
/// one request and one response per connection, each a CBOR value behind a 4-byte big-endian length.
/// v1 rather than the v2 envelope because every agent since F08 accepts it and the token operation
/// is identical in both. The decoder is checked against frames produced by the reference crate.
/// </summary>
internal static class MiaHelperProtocol
{
    /// <summary>Largest frame either side may send (<c>MAX_FRAME_LEN</c> in the reference crate).</summary>
    internal const int MaxFrameLength = 64 * 1024;

    /// <summary>Longest audience or DPoP thumbprint the agent accepts (<c>MAX_TOKEN_FIELD_BYTES</c>).</summary>
    internal const int MaxTokenFieldBytes = 2048;

    /// <summary>The v1 token request <c>{audience, dpop_jkt, ttl_secs}</c> as one length-prefixed frame.</summary>
    internal static byte[] EncodeTokenRequest(string audience, string dpopJkt, uint ttlSeconds)
    {
        ArgumentException.ThrowIfNullOrEmpty(audience);
        ArgumentException.ThrowIfNullOrEmpty(dpopJkt);

        var writer = new CborWriter(CborConformanceMode.Lax);
        writer.WriteStartMap(3);
        writer.WriteTextString("audience");
        writer.WriteTextString(audience);
        writer.WriteTextString("dpop_jkt");
        writer.WriteTextString(dpopJkt);
        writer.WriteTextString("ttl_secs");
        writer.WriteUInt32(ttlSeconds);
        writer.WriteEndMap();

        var body = writer.Encode();
        if (body.Length > MaxFrameLength)
            throw new ArgumentException("The token request would exceed the helper frame limit.", nameof(audience));

        var frame = new byte[4 + body.Length];
        BinaryPrimitives.WriteUInt32BigEndian(frame, (uint)body.Length);
        body.CopyTo(frame, 4);
        return frame;
    }

    /// <summary>The body length a 4-byte prefix announces, refused when it exceeds the frame limit.</summary>
    /// <exception cref="InvalidDataException">The announced length is over <see cref="MaxFrameLength"/>.</exception>
    internal static int ReadFrameLength(ReadOnlySpan<byte> prefix)
    {
        var length = BinaryPrimitives.ReadUInt32BigEndian(prefix);
        if (length > MaxFrameLength)
            throw new InvalidDataException($"the agent announced a {length}-byte answer, over the {MaxFrameLength}-byte limit");
        return (int)length;
    }

    /// <summary>
    /// Decodes a <c>HelperResp</c> body: serde's externally tagged enum, so a one-entry map whose key
    /// names the variant. Unknown fields inside a variant are skipped (a newer agent may add some);
    /// an unknown variant or a missing field is refused.
    /// </summary>
    /// <exception cref="InvalidDataException">The body is not a <c>HelperResp</c>.</exception>
    internal static MiaHelperResponse DecodeResponse(ReadOnlyMemory<byte> body)
    {
        try
        {
            var reader = new CborReader(body, CborConformanceMode.Lax);
            if (reader.ReadStartMap() != 1) throw new InvalidDataException("the answer is not a one-entry map");

            var variant = reader.ReadTextString();
            MiaHelperResponse response = variant switch
            {
                "Token" => ReadToken(reader),
                "Error" => ReadError(reader),
                _ => throw new InvalidDataException($"unknown answer kind '{Printable(variant)}'")
            };

            reader.ReadEndMap();
            if (reader.BytesRemaining != 0) throw new InvalidDataException("trailing bytes after the answer");
            return response;
        }
        catch (CborContentException ex)
        {
            throw new InvalidDataException($"the answer is not valid CBOR ({ex.Message})", ex);
        }
        catch (InvalidOperationException ex)
        {
            // CborReader reports a value of the wrong type this way.
            throw new InvalidDataException($"the answer has an unexpected shape ({ex.Message})", ex);
        }
    }

    private static MiaHelperResponse.Token ReadToken(CborReader reader)
    {
        string? jws = null;
        long? exp = null;

        reader.ReadStartMap();
        while (reader.PeekState() != CborReaderState.EndMap)
        {
            switch (reader.ReadTextString())
            {
                case "jws": jws = reader.ReadTextString(); break;
                case "exp": exp = reader.ReadInt64(); break;
                default: reader.SkipValue(); break;
            }
        }
        reader.ReadEndMap();

        if (string.IsNullOrEmpty(jws) || exp is null)
            throw new InvalidDataException("the token answer has no jws or no exp");

        return new MiaHelperResponse.Token(jws, exp.Value);
    }

    private static MiaHelperResponse.Error ReadError(CborReader reader)
    {
        string? code = null;
        uint? retryAfter = null;

        reader.ReadStartMap();
        while (reader.PeekState() != CborReaderState.EndMap)
        {
            switch (reader.ReadTextString())
            {
                case "code":
                    code = reader.ReadTextString();
                    break;
                case "retry_after":
                    if (reader.PeekState() == CborReaderState.Null) reader.ReadNull();
                    else retryAfter = reader.ReadUInt32();
                    break;
                default:
                    reader.SkipValue();
                    break;
            }
        }
        reader.ReadEndMap();

        if (string.IsNullOrEmpty(code)) throw new InvalidDataException("the refusal has no code");

        return new MiaHelperResponse.Error(Printable(code), retryAfter);
    }

    /// <summary>A server-chosen string made safe to quote in a message: short, and nothing but [A-Za-z0-9_].</summary>
    internal static string Printable(string value)
    {
        var kept = new string(value.Where(c => char.IsAsciiLetterOrDigit(c) || c == '_').Take(40).ToArray());
        return kept.Length == 0 ? "?" : kept;
    }
}
