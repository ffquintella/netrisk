using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using JetBrains.Annotations;
using Tools.Security;
using Xunit;

namespace Tools.Tests.Security;

/// <summary>
/// <see cref="HashTool.CreateSha256(Stream)"/> (T395, S57): the plugin sync manifest hashes every file with it on the API, and
/// the receiver compares those values with what it extracts, so both overloads must produce one format.
/// </summary>
[TestSubject(typeof(HashTool))]
public class HashToolTest
{
    [Theory]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("plugin sync — ação")]
    public void Sha256OfAStreamMatchesTheStringOverloadForTheSameBytes(string input)
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(input));

        var fromStream = HashTool.CreateSha256(stream);

        Assert.Equal(HashTool.CreateSha256(input), fromStream);
        Assert.Equal(64, fromStream.Length);
        Assert.Equal(fromStream.ToUpperInvariant(), fromStream);
    }

    /// <summary>
    /// Read in bounded chunks from a stream that cannot seek or report a length: a plugin assembly is hashed as it is read,
    /// never loaded whole into memory.
    /// </summary>
    [Fact]
    public void Sha256OfAStreamReadsInChunksWithoutSeekingOrBuffering()
    {
        var bytes = RandomNumberGenerator.GetBytes(5 * 1024 * 1024 + 17);
        using var stream = new ForwardOnlyStream(bytes);

        var hash = HashTool.CreateSha256(stream);

        Assert.Equal(Convert.ToHexString(SHA256.HashData(bytes)), hash);
        Assert.Equal(bytes.Length, stream.Position);
        Assert.InRange(stream.LargestRead, 1, 1024 * 1024);
    }

    [Fact]
    public void Sha256OfANullStreamIsRefused()
    {
        Assert.Throws<ArgumentNullException>(() => HashTool.CreateSha256((Stream)null!));
    }

    /// <summary>A read-only stream that refuses Length and Seek, and records the largest read it was asked for.</summary>
    private sealed class ForwardOnlyStream(byte[] data) : Stream
    {
        private long _position;

        public int LargestRead { get; private set; }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => _position;
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            LargestRead = System.Math.Max(LargestRead, count);
            var n = (int)System.Math.Min(count, data.Length - _position);
            if (n <= 0) return 0;
            Array.Copy(data, _position, buffer, offset, n);
            _position += n;
            return n;
        }

        public override int Read(Span<byte> buffer)
        {
            LargestRead = System.Math.Max(LargestRead, buffer.Length);
            var n = (int)System.Math.Min(buffer.Length, data.Length - _position);
            if (n <= 0) return 0;
            data.AsSpan((int)_position, n).CopyTo(buffer);
            _position += n;
            return n;
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
