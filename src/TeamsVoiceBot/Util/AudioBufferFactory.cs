using System.Runtime.InteropServices;
using Microsoft.CognitiveServices.Speech;
using Microsoft.Graph.Communications.Calls.Media;
using Microsoft.Skype.Bots.Media;

namespace TeamsVoiceBot.Util;

/// <summary>
/// Fabrique de tampons audio PCM 16 kHz, 16 bits, mono, découpés en trames de 20 ms (640 octets),
/// format attendu par le Real-time Media Platform pour l'envoi vers Teams.
/// </summary>
public static class AudioBufferFactory
{
    /// <summary>Taille d'une trame de 20 ms en PCM 16 kHz mono 16 bits.</summary>
    public const int FrameBytes = 640;

    /// <summary>Durée d'une trame en ticks (100 ns).</summary>
    public const long FrameTicks = 20 * TimeSpan.TicksPerMillisecond;

    /// <summary>En-tête WAV/RIFF standard (44 octets) présent dans la sortie TTS Riff16Khz16BitMonoPcm.</summary>
    private const uint WavHeaderLength = 44;

    /// <summary>
    /// Convertit du PCM 16 kHz mono en tampons <see cref="AudioSendBuffer"/> de 20 ms.
    /// Un éventuel reste est complété par des zéros pour ne pas tronquer la fin de la phrase.
    /// </summary>
    public static List<AudioMediaBuffer> FromPcm(ReadOnlySpan<byte> pcm, ILogger logger, long? startTick = null)
    {
        var buffers = new List<AudioMediaBuffer>();
        if (pcm.IsEmpty)
        {
            return buffers;
        }

        var referenceTime = startTick ?? DateTime.UtcNow.Ticks;
        var frame = new byte[FrameBytes];

        for (var offset = 0; offset < pcm.Length; offset += FrameBytes)
        {
            var chunkLength = Math.Min(FrameBytes, pcm.Length - offset);
            Array.Clear(frame, 0, FrameBytes);
            pcm.Slice(offset, chunkLength).CopyTo(frame);

            var unmanagedBuffer = Marshal.AllocHGlobal(FrameBytes);
            try
            {
                Marshal.Copy(frame, 0, unmanagedBuffer, FrameBytes);
                buffers.Add(new AudioSendBuffer(unmanagedBuffer, FrameBytes, AudioFormat.Pcm16K, referenceTime));
            }
            catch
            {
                Marshal.FreeHGlobal(unmanagedBuffer);
                DisposeAll(buffers);
                throw;
            }

            referenceTime += FrameTicks;
        }

        logger.LogTrace("{Count} tampon(s) audio créé(s) à partir de {Bytes} octets PCM.", buffers.Count, pcm.Length);
        return buffers;
    }

    /// <summary>
    /// Lit un flux audio de synthèse vocale (WAV PCM 16 kHz mono) et le convertit en tampons de 20 ms.
    /// </summary>
    public static List<AudioMediaBuffer> FromAudioDataStream(AudioDataStream stream, ILogger logger, long? startTick = null)
    {
        // La sortie est configurée en Riff16Khz16BitMonoPcm : on ignore l'en-tête RIFF de 44 octets.
        stream.SetPosition(WavHeaderLength);

        using var pcm = new MemoryStream();
        var readBuffer = new byte[FrameBytes];
        uint read;
        while ((read = stream.ReadData(readBuffer)) > 0)
        {
            pcm.Write(readBuffer, 0, (int)read);
        }

        return FromPcm(pcm.GetBuffer().AsSpan(0, (int)pcm.Length), logger, startTick);
    }

    /// <summary>
    /// Libère des tampons audio qui n'ont pas été transmis au lecteur (échec d'enqueue, arrêt).
    /// </summary>
    public static void DisposeAll(IEnumerable<AudioMediaBuffer>? buffers)
    {
        if (buffers == null)
        {
            return;
        }

        foreach (var buffer in buffers)
        {
            try
            {
                buffer.Dispose();
            }
            catch
            {
                // Ignorer : on est déjà dans un chemin d'erreur ou d'arrêt.
            }
        }
    }
}
