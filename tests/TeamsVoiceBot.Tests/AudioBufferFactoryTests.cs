using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging.Abstractions;
using TeamsVoiceBot.Util;

namespace TeamsVoiceBot.Tests;

public sealed class AudioBufferFactoryTests
{
    [Fact]
    public void FromPcm_Empty_ReturnsNoBuffers()
    {
        var buffers = AudioBufferFactory.FromPcm(ReadOnlySpan<byte>.Empty, NullLogger.Instance);

        Assert.Empty(buffers);
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(640, 1)]
    [InlineData(641, 2)]
    [InlineData(1280, 2)]
    [InlineData(1500, 3)]
    public void FromPcm_SplitsInto20MsFrames(int byteCount, int expectedFrames)
    {
        var pcm = new byte[byteCount];
        Array.Fill(pcm, (byte)0xAB);

        var buffers = AudioBufferFactory.FromPcm(pcm, NullLogger.Instance);

        try
        {
            Assert.Equal(expectedFrames, buffers.Count);
            Assert.All(buffers, b => Assert.Equal(640, (int)b.Length));

            // Le dernier tampon est complété par des zéros si les données ne sont pas un multiple de 640.
            var last = buffers[^1];
            var readBack = new byte[640];
            Marshal.Copy(last.Data, readBack, 0, 640);
            var validBytesInLastFrame = byteCount - (expectedFrames - 1) * 640;
            for (var i = 0; i < 640; i++)
            {
                var expected = i < validBytesInLastFrame ? (byte)0xAB : (byte)0;
                Assert.Equal(expected, readBack[i]);
            }
        }
        finally
        {
            AudioBufferFactory.DisposeAll(buffers);
        }
    }

    [Fact]
    public void FromPcm_AssignsIncreasingTimestampsBy20Ms()
    {
        var pcm = new byte[640 * 3];

        var buffers = AudioBufferFactory.FromPcm(pcm, NullLogger.Instance, startTick: 1000);

        try
        {
            Assert.Equal(3, buffers.Count);
            var first = buffers[0].Timestamp;
            Assert.Equal(1000, first);
            Assert.Equal(first + 20 * TimeSpan.TicksPerMillisecond, buffers[1].Timestamp);
            Assert.Equal(first + 2 * 20 * TimeSpan.TicksPerMillisecond, buffers[2].Timestamp);
        }
        finally
        {
            AudioBufferFactory.DisposeAll(buffers);
        }
    }

    [Fact]
    public void DisposeAll_HandlesNullAndAlreadyDisposedBuffers()
    {
        var buffers = AudioBufferFactory.FromPcm(new byte[640], NullLogger.Instance);

        AudioBufferFactory.DisposeAll(buffers);
        AudioBufferFactory.DisposeAll(buffers);
        AudioBufferFactory.DisposeAll(null);
    }
}
