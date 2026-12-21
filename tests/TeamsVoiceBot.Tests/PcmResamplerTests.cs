using TeamsVoiceBot.Util;

namespace TeamsVoiceBot.Tests;

public sealed class PcmResamplerTests
{
    [Fact]
    public void Resample_WithSameRate_ReturnsInputUnchanged()
    {
        var input = new byte[] { 1, 2, 3, 4 };

        var output = PcmResampler.Resample16BitMono(input, 16000, 16000);

        Assert.Same(input, output);
    }

    [Fact]
    public void Resample_Downsample_ProducesExpectedSampleCount()
    {
        // 1 seconde à 22 050 Hz -> 1 seconde à 16 000 Hz
        var input = new byte[22050 * 2];

        var output = PcmResampler.Resample16BitMono(input, 22050, 16000);

        Assert.Equal(16000 * 2, output.Length);
    }

    [Fact]
    public void Resample_Upsample_ProducesExpectedSampleCount()
    {
        var input = new byte[8000 * 2];

        var output = PcmResampler.Resample16BitMono(input, 8000, 16000);

        Assert.Equal(16000 * 2, output.Length);
    }

    [Fact]
    public void Resample_Silence_StaysSilent()
    {
        var input = new byte[4410 * 2];

        var output = PcmResampler.Resample16BitMono(input, 44100, 16000);

        Assert.All(output, b => Assert.Equal(0, b));
    }

    [Fact]
    public void Resample_ConstantSignal_PreservesAmplitude()
    {
        const short amplitude = 1000;
        var input = new byte[1000 * 2];
        for (var i = 0; i < 1000; i++)
        {
            input[i * 2] = (byte)(amplitude & 0xFF);
            input[i * 2 + 1] = (byte)((amplitude >> 8) & 0xFF);
        }

        var output = PcmResampler.Resample16BitMono(input, 22050, 16000);

        for (var i = 0; i < output.Length / 2; i++)
        {
            var sample = BitConverter.ToInt16(output, i * 2);
            Assert.InRange(sample, amplitude - 1, amplitude + 1);
        }
    }

    [Theory]
    [InlineData(0, 16000, 0)]
    [InlineData(16000, 16000, 10)]
    public void Resample_DegenerateInputs_DoNotThrow(int sourceRate, int targetRate, int sampleCount)
    {
        var input = new byte[sampleCount * 2];

        var output = PcmResampler.Resample16BitMono(input, sourceRate, targetRate);

        Assert.NotNull(output);
    }
}
