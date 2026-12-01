// Goal: Verify bounded local WAV encoding without recording hardware.
// Responsibilities: Check PCM format, size limits and local file lifecycle.
// How it works: Synthetic audio is encoded and saved without hardware.
using System.Buffers.Binary;
using System.Text;
using Xunit;

namespace StackChan.RobotClient.Tests;

public sealed class MicrophoneWavTests
{
    [Fact]
    public void EncodesMono16BitSamplesAt16Khz()
    {
        byte[] pcm = [0x00, 0x80, 0xff, 0x7f];
        byte[] wav = MicrophoneWav.Encode(pcm);
        Assert.Equal("RIFF", Encoding.ASCII.GetString(wav, 0, 4));
        Assert.Equal((uint)(wav.Length - 8), BinaryPrimitives.ReadUInt32LittleEndian(wav.AsSpan(4)));
        Assert.Equal("WAVEfmt ", Encoding.ASCII.GetString(wav, 8, 8));
        Assert.Equal((uint)16, BinaryPrimitives.ReadUInt32LittleEndian(wav.AsSpan(16)));
        Assert.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(wav.AsSpan(20)));
        Assert.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(wav.AsSpan(22)));
        Assert.Equal((uint)16000, BinaryPrimitives.ReadUInt32LittleEndian(wav.AsSpan(24)));
        Assert.Equal((uint)32000, BinaryPrimitives.ReadUInt32LittleEndian(wav.AsSpan(28)));
        Assert.Equal((ushort)2, BinaryPrimitives.ReadUInt16LittleEndian(wav.AsSpan(32)));
        Assert.Equal((ushort)16, BinaryPrimitives.ReadUInt16LittleEndian(wav.AsSpan(34)));
        Assert.Equal("data", Encoding.ASCII.GetString(wav, 36, 4));
        Assert.Equal((uint)pcm.Length, BinaryPrimitives.ReadUInt32LittleEndian(wav.AsSpan(40)));
        Assert.Equal(pcm, wav[44..]);
    }

    [Fact]
    public void EncodesVariableLengthCapturesWithinTheFifteenSecondLimit()
    {
        Assert.Throws<ArgumentException>(() => MicrophoneWav.Encode([]));
        Assert.Throws<ArgumentException>(() => MicrophoneWav.Encode(new byte[3]));
        Assert.Throws<ArgumentException>(() => MicrophoneWav.Encode(new byte[480002]));
        foreach (int payloadBytes in new[] { 96000, 160000, 320000, 480000 })
        {
            byte[] wav = MicrophoneWav.Encode(new byte[payloadBytes]);
            Assert.Equal(payloadBytes + 44, wav.Length);
            Assert.Equal((uint)payloadBytes,
                BinaryPrimitives.ReadUInt32LittleEndian(wav.AsSpan(40)));
        }
        Assert.Equal(44 + 2, MicrophoneWav.Encode(new byte[2]).Length);
    }

    [Fact]
    public async Task SavedWavIsAvailableExclusivelyBeforeOpeningAndCannotBeOverwritten()
    {
        string path = Path.Combine(Path.GetTempPath(), $"stackchan-wav-test-{Guid.NewGuid():N}.wav");
        byte[] wav = MicrophoneWav.Encode([0, 128, 255, 127]);
        bool opened = false;
        try
        {
            await Demo.SaveMicrophoneWavAsync(path, wav, () =>
            {
                using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
                byte[] saved = new byte[wav.Length];
                file.ReadExactly(saved);
                Assert.Equal(wav, saved);
                opened = true;
            }, CancellationToken.None);
            Assert.True(opened);
            await Assert.ThrowsAsync<IOException>(() =>
                Demo.SaveMicrophoneWavAsync(path, [1, 2], () => throw new InvalidOperationException(), CancellationToken.None));
            Assert.Equal(wav, await File.ReadAllBytesAsync(path));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
