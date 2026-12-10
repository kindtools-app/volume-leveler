namespace VolumeLeveler.Core.Feedback;

/// <summary>Scales a 16-bit PCM WAV file in memory (used to play the volume sound at the volume the user just set).</summary>
public static class WavVolume
{
    /// <summary>A copy of <paramref name="wav"/> with every sample multiplied by <paramref name="factor"/> (clamped to 0..1).</summary>
    /// <exception cref="FormatException">The file has no data chunk.</exception>
    public static byte[] Scaled(byte[] wav, double factor)
    {
        ArgumentNullException.ThrowIfNull(wav);
        factor = double.IsFinite(factor) ? Math.Clamp(factor, 0, 1) : 0;

        // RIFF header (12 bytes), then chunks: 4-byte id, 4-byte little-endian size, payload padded to an even size.
        int pos = 12;
        while (pos + 8 <= wav.Length)
        {
            int size = BitConverter.ToInt32(wav, pos + 4);
            if (size < 0) break;
            if (wav[pos] == 'd' && wav[pos + 1] == 'a' && wav[pos + 2] == 't' && wav[pos + 3] == 'a')
            {
                var copy = (byte[])wav.Clone();
                long end = Math.Min(wav.Length, (long)pos + 8 + size);
                for (int i = pos + 8; i + 1 < end; i += 2)
                {
                    short s = (short)Math.Round(BitConverter.ToInt16(wav, i) * factor);
                    copy[i] = (byte)s;
                    copy[i + 1] = (byte)(s >> 8);
                }
                return copy;
            }
            pos += 8 + size + (size & 1);
        }
        throw new FormatException("The WAV file has no data chunk.");
    }
}
