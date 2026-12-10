using VolumeLeveler.Core.Feedback;

namespace VolumeLeveler.Tests;

/// <summary>1.2: the volume sound plays at the volume the user just set (silent at 0 %).</summary>
public sealed class WavVolumeTests
{
    private static byte[] Wav(params short[] samples)
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write("RIFF"u8); w.Write(36 + samples.Length * 2); w.Write("WAVE"u8);
        w.Write("fmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(44100); w.Write(88200); w.Write((short)2); w.Write((short)16);
        w.Write("LIST"u8); w.Write(3); w.Write(new byte[] { 1, 2, 3, 0 }); // odd-sized chunk with its pad byte
        w.Write("data"u8); w.Write(samples.Length * 2);
        foreach (var s in samples) w.Write(s);
        w.Flush();
        return ms.ToArray();
    }

    private static short[] Samples(byte[] wav, int count) =>
        Enumerable.Range(0, count).Select(i => BitConverter.ToInt16(wav, wav.Length - count * 2 + i * 2)).ToArray();

    [Fact]
    public void Half_volume_halves_every_sample_and_keeps_the_header()
    {
        var wav = Wav(1000, -1000, 32767, -32768);
        var scaled = WavVolume.Scaled(wav, 0.5);
        Assert.Equal(new short[] { 500, -500, 16384, -16384 }, Samples(scaled, 4));
        Assert.Equal(wav[..^8], scaled[..^8]);
        Assert.Equal(new short[] { 1000, -1000, 32767, -32768 }, Samples(wav, 4)); // the original is untouched
    }

    [Theory]
    [InlineData(0.0, 0)]
    [InlineData(-1.0, 0)]
    [InlineData(double.NaN, 0)]
    [InlineData(1.0, 1000)]
    [InlineData(2.0, 1000)]
    public void Factor_is_clamped(double factor, short expected) =>
        Assert.Equal(expected, Samples(WavVolume.Scaled(Wav(1000), factor), 1)[0]);

    [Fact]
    public void A_file_without_data_is_rejected() =>
        Assert.Throws<FormatException>(() => WavVolume.Scaled(Wav()[..^8], 1));
}
