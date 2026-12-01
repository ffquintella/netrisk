using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Formats.Cbor;
using System.IO;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace ServerServices.Tests.Secrets.MachineIdentity;

/// <summary>
/// A FerroGate agent on a Unix socket in the temp directory: reads one length-prefixed frame per
/// connection, records it, and answers with whatever the test scripted. Local IPC only — no network
/// and no real agent — so the provider's socket, framing and error paths run for real.
/// </summary>
internal sealed class FakeMiaAgent : IAsyncDisposable
{
    /// <summary>What the agent does with a request.</summary>
    internal enum Behaviour { Answer, CloseWithoutAnswer, NeverAnswer }

    private readonly Socket _listener;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _loop;

    private FakeMiaAgent(string path)
    {
        SocketPath = path;
        _listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        _listener.Bind(new UnixDomainSocketEndPoint(path));
        _listener.Listen(8);
        _loop = Task.Run(LoopAsync);
    }

    /// <summary>Short on purpose: a Unix socket path is capped at 104 bytes on macOS.</summary>
    internal static string NewSocketPath() =>
        Path.Combine(Path.GetTempPath(), $"nrmia-{Guid.NewGuid().ToString("N")[..10]}.sock");

    internal static FakeMiaAgent Start() => new(NewSocketPath());

    internal string SocketPath { get; }

    /// <summary>The CBOR body of each token request received, in order.</summary>
    internal ConcurrentQueue<byte[]> Requests { get; } = new();

    /// <summary>The CBOR body of each v2 registration frame received, in order.</summary>
    internal ConcurrentQueue<byte[]> Registrations { get; } = new();

    internal Behaviour Mode { get; set; } = Behaviour.Answer;

    /// <summary>What the agent does with a registration frame.</summary>
    internal Behaviour RegistrationMode { get; set; } = Behaviour.Answer;

    /// <summary>
    /// The answer to a registration. The default is what production gets from a container: the
    /// reference crate's <c>Error { code: FileNotEligible }</c>.
    /// </summary>
    internal byte[] RegistrationAnswer { get; set; } =
        Convert.FromHexString("a1654572726f72a264636f64657166696c655f6e6f745f656c696769626c656b72657472795f6166746572f6");

    /// <summary>A v2 frame is a map whose first key is <c>v</c>; a v1 token request is not.</summary>
    internal static bool IsRegistration(byte[] body)
    {
        var reader = new CborReader(body, CborConformanceMode.Lax);
        reader.ReadStartMap();
        return reader.ReadTextString() == "v";
    }

    /// <summary>The operation of a v2 frame: its kind, its request id, its reason, and every key it carries.</summary>
    internal static (string Kind, byte[] RequestId, string? Reason, List<string> Keys) DecodeRegistration(byte[] body)
    {
        var reader = new CborReader(body, CborConformanceMode.Lax);
        string kind = "";
        var id = new List<byte>();
        string? reason = null;
        var keys = new List<string>();

        reader.ReadStartMap();
        while (reader.PeekState() != CborReaderState.EndMap)
        {
            var key = reader.ReadTextString();
            keys.Add(key);
            if (key != "op")
            {
                reader.SkipValue();
                continue;
            }

            reader.ReadStartMap();
            while (reader.PeekState() != CborReaderState.EndMap)
            {
                var field = reader.ReadTextString();
                keys.Add("op." + field);
                switch (field)
                {
                    case "kind": kind = reader.ReadTextString(); break;
                    case "client_request_id":
                        reader.ReadStartArray();
                        while (reader.PeekState() != CborReaderState.EndArray) id.Add((byte)reader.ReadUInt32());
                        reader.ReadEndArray();
                        break;
                    case "reason":
                        if (reader.PeekState() == CborReaderState.Null) reader.ReadNull();
                        else reason = reader.ReadTextString();
                        break;
                    default: reader.SkipValue(); break;
                }
            }
            reader.ReadEndMap();
        }
        reader.ReadEndMap();

        return (kind, id.ToArray(), reason, keys);
    }

    /// <summary>The CBOR body to answer with (the length prefix is added here).</summary>
    internal byte[] Answer { get; set; } = TokenAnswer("h.e.s", 1767225600);

    /// <summary>A raw frame to send instead of <see cref="Answer"/>, prefix included.</summary>
    internal byte[]? RawFrame { get; set; }

    /// <summary><c>{"Token": {"jws": …, "exp": …}}</c>, laid out as the reference crate lays it out.</summary>
    internal static byte[] TokenAnswer(string jws, long exp)
    {
        var writer = new CborWriter();
        writer.WriteStartMap(1);
        writer.WriteTextString("Token");
        writer.WriteStartMap(2);
        writer.WriteTextString("jws");
        writer.WriteTextString(jws);
        writer.WriteTextString("exp");
        writer.WriteInt64(exp);
        writer.WriteEndMap();
        writer.WriteEndMap();
        return writer.Encode();
    }

    /// <summary>The request map as field → value, for assertions.</summary>
    internal static Dictionary<string, object> Decode(byte[] body)
    {
        var reader = new CborReader(body);
        var fields = new Dictionary<string, object>();
        var count = reader.ReadStartMap();
        for (var i = 0; i < count; i++)
        {
            var name = reader.ReadTextString();
            fields[name] = reader.PeekState() == CborReaderState.UnsignedInteger
                ? reader.ReadUInt32()
                : reader.ReadTextString();
        }
        reader.ReadEndMap();
        return fields;
    }

    private async Task LoopAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            Socket client;
            try
            {
                client = await _listener.AcceptAsync(_stop.Token);
            }
            catch (Exception) when (_stop.IsCancellationRequested)
            {
                return;
            }

            using (client)
            {
                try
                {
                    await ServeAsync(client);
                }
                catch (Exception) when (_stop.IsCancellationRequested)
                {
                    return;
                }
                catch (IOException)
                {
                    // The client went away; the next test case gets a fresh connection.
                }
                catch (SocketException)
                {
                }
            }
        }
    }

    private async Task ServeAsync(Socket client)
    {
        await using var stream = new NetworkStream(client, ownsSocket: false);

        var prefix = new byte[4];
        await stream.ReadExactlyAsync(prefix, _stop.Token);
        var body = new byte[BinaryPrimitives.ReadUInt32BigEndian(prefix)];
        await stream.ReadExactlyAsync(body, _stop.Token);

        var registration = IsRegistration(body);
        (registration ? Registrations : Requests).Enqueue(body);

        switch (registration ? RegistrationMode : Mode)
        {
            case Behaviour.CloseWithoutAnswer:
                return;
            case Behaviour.NeverAnswer:
                await Task.Delay(Timeout.Infinite, _stop.Token);
                return;
        }

        var answer = registration ? RegistrationAnswer : Answer;
        var frame = registration ? null : RawFrame;
        if (frame is null)
        {
            frame = new byte[4 + answer.Length];
            BinaryPrimitives.WriteUInt32BigEndian(frame, (uint)answer.Length);
            answer.CopyTo(frame, 4);
        }

        await stream.WriteAsync(frame, _stop.Token);
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        _listener.Dispose();
        try
        {
            await _loop;
        }
        catch (Exception)
        {
            // Shutting down.
        }
        _stop.Dispose();
        File.Delete(SocketPath);
    }
}
