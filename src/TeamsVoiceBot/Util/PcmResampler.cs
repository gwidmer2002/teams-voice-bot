namespace TeamsVoiceBot.Util;

/// <summary>
/// Rééchantillonnage PCM 16 bits mono par interpolation linéaire
/// (ex. sortie Piper 22 050 Hz -> 16 000 Hz attendu par Teams).
/// </summary>
public static class PcmResampler
{
    /// <summary>Convertit un flux PCM 16 bits mono d'un taux d'échantillonnage vers un autre.</summary>
    public static byte[] Resample16BitMono(byte[] input, int sourceRate, int targetRate)
    {
        if (input.Length < 2 || sourceRate <= 0 || targetRate <= 0)
        {
            return input;
        }

        if (sourceRate == targetRate)
        {
            return input;
        }

        var sourceSamples = input.Length / 2;
        var targetSamples = (int)((long)sourceSamples * targetRate / sourceRate);
        if (targetSamples <= 0)
        {
            return [];
        }

        var output = new byte[targetSamples * 2];
        var ratio = (double)sourceRate / targetRate;

        for (var i = 0; i < targetSamples; i++)
        {
            var position = i * ratio;
            var index0 = (int)position;
            var index1 = Math.Min(index0 + 1, sourceSamples - 1);
            var fraction = position - index0;

            var sample0 = BitConverter.ToInt16(input, index0 * 2);
            var sample1 = BitConverter.ToInt16(input, index1 * 2);
            var value = (short)Math.Clamp(sample0 + (sample1 - sample0) * fraction, short.MinValue, short.MaxValue);

            output[i * 2] = (byte)(value & 0xFF);
            output[i * 2 + 1] = (byte)((value >> 8) & 0xFF);
        }

        return output;
    }
}
