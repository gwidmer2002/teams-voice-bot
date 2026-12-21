using TeamsVoiceBot.Util;

namespace TeamsVoiceBot.Tests;

public sealed class StreamingPcmResamplerTests
{
    private static byte[] MakeSine(int sampleCount, double frequency, int sampleRate)
    {
        var data = new byte[sampleCount * 2];
        for (var i = 0; i < sampleCount; i++)
        {
            var value = (short)(8000 * Math.Sin(2 * Math.PI * frequency * i / sampleRate));
            data[i * 2] = (byte)(value & 0xFF);
            data[i * 2 + 1] = (byte)((value >> 8) & 0xFF);
        }

        return data;
    }

    [Fact]
    public void Process_InChunks_MatchesOneShotResampling()
    {
        const int sourceRate = 22050;
        const int targetRate = 16000;
        var input = MakeSine(sourceRate, 440, sourceRate); // 1 seconde

        var resampler = new StreamingPcmResampler(sourceRate, targetRate);
        var chunked = new List<byte>();
        const int chunkBytes = 1001 * 2; // taille de bloc volontairement non alignée
        for (var offset = 0; offset < input.Length; offset += chunkBytes)
        {
            var length = Math.Min(chunkBytes, input.Length - offset);
            chunked.AddRange(resampler.Process(input.AsSpan(offset, length).ToArray()));
        }

        var oneShot = PcmResampler.Resample16BitMono(input, sourceRate, targetRate);

        // Même durée à un échantillon près, et même signal (aucune discontinuité aux frontières).
        Assert.InRange(chunked.Count, oneShot.Length - 4, oneShot.Length + 4);

        var chunkedArray = chunked.ToArray();
        var commonSamples = Math.Min(chunkedArray.Length, oneShot.Length) / 2;
        for (var i = 0; i < commonSamples; i++)
        {
            var a = BitConverter.ToInt16(chunkedArray, i * 2);
            var b = BitConverter.ToInt16(oneShot, i * 2);
            Assert.InRange(a, b - 1, b + 1);
        }
    }

    [Fact]
    public void Process_Silence_StaysSilent()
    {
        var resampler = new StreamingPcmResampler(22050, 16000);
        var input = new byte[4410 * 2];

        var output = resampler.Process(input);

        Assert.All(output, b => Assert.Equal(0, b));
    }

    [Fact]
    public void Process_TinyChunks_DoNotLoseSamples()
    {
        const int sourceRate = 22050;
        const int targetRate = 16000;
        var input = MakeSine(sourceRate, 440, sourceRate);

        var resampler = new StreamingPcmResampler(sourceRate, targetRate);
        var output = new List<byte>();
        for (var offset = 0; offset < input.Length; offset += 3) // 3 octets : volontairement impair
        {
            var length = Math.Min(3, input.Length - offset);
            output.AddRange(resampler.Process(input.AsSpan(offset, length).ToArray()));
        }

        // ~16000 échantillons attendus pour 1 s à 16 kHz.
        Assert.InRange(output.Count / 2, 15990, 16010);
    }

    [Fact]
    public void Constructor_InvalidRates_Throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new StreamingPcmResampler(0, 16000));
        Assert.Throws<ArgumentOutOfRangeException>(() => new StreamingPcmResampler(16000, 0));
    }
}
