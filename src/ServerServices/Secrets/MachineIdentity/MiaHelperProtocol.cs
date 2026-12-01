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

/// <summary>The agent's answer to a v2 <c>RegisterSelf</c> (<c>RegistrationResp</c> in mia-helper-proto).</summary>
internal abstract record MiaRegistrationResponse
{
    /// <summary>
    /// The request as the agent's ledger holds it: <paramref name="State"/> is <c>queued</c>,
    /// <c>pending</c>, <c>approved</c>, <c>auto_approved</c>, <c>denied</c>, <c>expired</c> or
    /// <c>refused</c>; the request id exists once CMIS has the request.
    /// </summary>
    internal sealed record Submitted(string State, string? RequestId, string LocalId, string? ApprovalId,
        uint? RetryAfterSeconds) : MiaRegistrationResponse;

    /// <summary>An active approval already covers the binary.</summary>
    internal sealed record AlreadyApproved(string ApprovalId) : MiaRegistrationResponse;

    /// <summary>A refusal by the agent (<c>RegErrorCode</c>).</summary>
    internal sealed record Error(string Code, uint? RetryAfterSeconds) : MiaRegistrationResponse;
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

    /// <summary>Length of every 128-bit identifier on the wire (<c>ID_LEN</c>).</summary>
    internal const int IdLength = 16;

    /// <summary>Longest requester note the agent accepts, in characters (<c>MAX_REASON_CHARS</c>).</summary>
    internal const int MaxReasonChars = 200;

    /// <summary>
    /// The v2 envelope <c>{v: 2, op: {kind: "RegisterSelf", client_request_id, reason}}</c>: ask the
    /// agent to have this process's own executable approved. The agent identifies the executable
    /// from the kernel, never from the frame. Identifiers are CBOR arrays of 16 integers, as serde
    /// writes <c>[u8; 16]</c>; every field is one the agent knows (it denies unknown fields).
    /// </summary>
    internal static byte[] EncodeRegisterSelf(ReadOnlySpan<byte> clientRequestId, string? reason)
    {
        if (clientRequestId.Length != IdLength)
            throw new ArgumentException($"A request id is {IdLength} bytes.", nameof(clientRequestId));
        if (reason is not null && reason.Length > MaxReasonChars)
            throw new ArgumentException($"A reason is at most {MaxReasonChars} characters.", nameof(reason));

        var writer = new CborWriter(CborConformanceMode.Lax);
        writer.WriteStartMap(2);
        writer.WriteTextString("v");
        writer.WriteUInt32(2);
        writer.WriteTextString("op");
        writer.WriteStartMap(3);
        writer.WriteTextString("kind");
        writer.WriteTextString("RegisterSelf");
        writer.WriteTextString("client_request_id");
        writer.WriteStartArray(IdLength);
        foreach (var b in clientRequestId) writer.WriteUInt32(b);
        writer.WriteEndArray();
        writer.WriteTextString("reason");
        if (reason is null) writer.WriteNull();
        else writer.WriteTextString(reason);
        writer.WriteEndMap();
        writer.WriteEndMap();

        return Frame(writer.Encode());
    }

    /// <summary>Decodes a <c>RegistrationResp</c> body. A <c>Status</c> list is not an answer to <c>RegisterSelf</c>.</summary>
    /// <exception cref="InvalidDataException">The body is not an answer to <c>RegisterSelf</c>.</exception>
    internal static MiaRegistrationResponse DecodeRegistration(ReadOnlyMemory<byte> body)
    {
        try
        {
            var reader = new CborReader(body, CborConformanceMode.Lax);
            if (reader.ReadStartMap() != 1) throw new InvalidDataException("the answer is not a one-entry map");

            var variant = reader.ReadTextString();
            MiaRegistrationResponse response = variant switch
            {
                "Submitted" => ReadSubmitted(reader),
                "AlreadyApproved" => ReadAlreadyApproved(reader),
                "Error" => ReadRegistrationError(reader),
                _ => throw new InvalidDataException($"unexpected registration answer '{Printable(variant)}'")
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
            throw new InvalidDataException($"the answer has an unexpected shape ({ex.Message})", ex);
        }
    }

    /// <summary>A 128-bit id as the lowercase hyphenated UUID text CMIS and <c>mia app status</c> use.</summary>
    internal static string FormatId(ReadOnlySpan<byte> id)
    {
        var hex = Convert.ToHexStringLower(id);
        return $"{hex[..8]}-{hex[8..12]}-{hex[12..16]}-{hex[16..20]}-{hex[20..]}";
    }

    private static MiaRegistrationResponse.Submitted ReadSubmitted(CborReader reader)
    {
        string? state = null, requestId = null, localId = null, approvalId = null;
        uint? retryAfter = null;

        reader.ReadStartMap();
        while (reader.PeekState() != CborReaderState.EndMap)
        {
            switch (reader.ReadTextString())
            {
                case "state": state = Printable(reader.ReadTextString()); break;
                case "request_id": requestId = ReadOptionalId(reader); break;
                case "local_id": localId = ReadOptionalId(reader); break;
                case "approval_id": approvalId = ReadOptionalId(reader); break;
                case "retry_after": retryAfter = ReadOptionalUInt(reader); break;
                default: reader.SkipValue(); break;
            }
        }
        reader.ReadEndMap();

        if (state is null || localId is null)
            throw new InvalidDataException("the registration answer has no state or no local id");

        return new MiaRegistrationResponse.Submitted(state, requestId, localId, approvalId, retryAfter);
    }

    private static MiaRegistrationResponse.AlreadyApproved ReadAlreadyApproved(CborReader reader)
    {
        string? approvalId = null;

        reader.ReadStartMap();
        while (reader.PeekState() != CborReaderState.EndMap)
        {
            if (reader.ReadTextString() == "approval_id") approvalId = ReadOptionalId(reader);
            else reader.SkipValue();
        }
        reader.ReadEndMap();

        return new MiaRegistrationResponse.AlreadyApproved(
            approvalId ?? throw new InvalidDataException("the approval has no id"));
    }

    private static MiaRegistrationResponse.Error ReadRegistrationError(CborReader reader)
    {
        string? code = null;
        uint? retryAfter = null;

        reader.ReadStartMap();
        while (reader.PeekState() != CborReaderState.EndMap)
        {
            switch (reader.ReadTextString())
            {
                case "code": code = reader.ReadTextString(); break;
                case "retry_after": retryAfter = ReadOptionalUInt(reader); break;
                default: reader.SkipValue(); break;
            }
        }
        reader.ReadEndMap();

        if (string.IsNullOrEmpty(code)) throw new InvalidDataException("the refusal has no code");

        return new MiaRegistrationResponse.Error(Printable(code), retryAfter);
    }

    private static uint? ReadOptionalUInt(CborReader reader)
    {
        if (reader.PeekState() != CborReaderState.Null) return reader.ReadUInt32();
        reader.ReadNull();
        return null;
    }

    /// <summary>A null, or a 16-byte id as serde writes it (an array of integers; a byte string is also accepted).</summary>
    private static string? ReadOptionalId(CborReader reader)
    {
        switch (reader.PeekState())
        {
            case CborReaderState.Null:
                reader.ReadNull();
                return null;
            case CborReaderState.ByteString:
                var raw = reader.ReadByteString();
                if (raw.Length != IdLength) throw new InvalidDataException("an id is not 16 bytes");
                return FormatId(raw);
        }

        var id = new byte[IdLength];
        if (reader.ReadStartArray() != IdLength) throw new InvalidDataException("an id is not 16 bytes");
        for (var i = 0; i < IdLength; i++)
        {
            var value = reader.ReadUInt32();
            if (value > byte.MaxValue) throw new InvalidDataException("an id byte is out of range");
            id[i] = (byte)value;
        }
        reader.ReadEndArray();
        return FormatId(id);
    }

    private static byte[] Frame(byte[] body)
    {
        if (body.Length > MaxFrameLength)
            throw new ArgumentException("The request would exceed the helper frame limit.");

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
