namespace TeamsVoiceBot.Util;

/// <summary>
/// Rééchantillonneur PCM 16 bits mono à état, utilisable flux par flux :
/// conserve l'échantillon résiduel et la phase fractionnaire entre deux appels à <see cref="Process"/>
/// pour éviter les discontinuités (clicks) aux frontières des tampons.
/// </summary>
public sealed class StreamingPcmResampler
{
    private readonly double _step;
    private byte[] _residual = Array.Empty<byte>();
    private double _position;

    public StreamingPcmResampler(int sourceRate, int targetRate)
    {
        if (sourceRate <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(sourceRate), "Le taux source doit être positif.");
        }

        if (targetRate <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(targetRate), "Le taux cible doit être positif.");
        }

        _step = (double)sourceRate / targetRate;
    }

    /// <summary>Transforme le prochain bloc PCM 16 bits mono.</summary>
    public byte[] Process(byte[] input)
    {
        if (input.Length == 0)
        {
            return [];
        }

        byte[] data;
        if (_residual.Length == 0)
        {
            data = input;
        }
        else
        {
            data = new byte[_residual.Length + input.Length];
            Buffer.BlockCopy(_residual, 0, data, 0, _residual.Length);
            Buffer.BlockCopy(input, 0, data, _residual.Length, input.Length);
        }

        var sampleCount = data.Length / 2;
        if (sampleCount < 2)
        {
            _residual = data;
            return [];
        }

        var output = new List<short>((int)(sampleCount / _step) + 1);
        while (true)
        {
            var index = (int)_position;
            if (index + 1 >= sampleCount)
            {
                break;
            }

            var fraction = _position - index;
            var s0 = ReadSample(data, index);
            var s1 = ReadSample(data, index + 1);
            output.Add((short)Math.Clamp(s0 + (s1 - s0) * fraction, short.MinValue, short.MaxValue));
            _position += _step;
        }

        // Conserve les échantillons non encore consommés pour la continuité du bloc suivant
        // (y compris un éventuel octet orphelin si le bloc n'était pas aligné sur 2 octets).
        var keepFrom = Math.Min((int)_position, sampleCount - 1);
        var keepFromBytes = keepFrom * 2;
        _residual = new byte[data.Length - keepFromBytes];
        Buffer.BlockCopy(data, keepFromBytes, _residual, 0, _residual.Length);
        _position -= keepFrom;

        var result = new byte[output.Count * 2];
        for (var i = 0; i < output.Count; i++)
        {
            result[i * 2] = (byte)(output[i] & 0xFF);
            result[i * 2 + 1] = (byte)((output[i] >> 8) & 0xFF);
        }

        return result;
    }

    private static short ReadSample(byte[] data, int index)
    {
        return BitConverter.ToInt16(data, index * 2);
    }
}
