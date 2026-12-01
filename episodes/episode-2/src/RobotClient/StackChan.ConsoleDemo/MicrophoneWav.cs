// Goal: Encode a bounded microphone capture as a WAV payload.
// Responsibilities: Validate PCM payloads and construct the PCM WAV header.
// How it works: Callers can submit the in-memory bytes or explicitly save them.
using System.Buffers.Binary;

internal static class MicrophoneWav
{
    internal const int MaximumPayloadBytes = 480000;
    internal const int SampleRate = 16000;

    internal static byte[] Encode(ReadOnlySpan<byte> pcm)
    {
        if (pcm.Length == 0 || pcm.Length > MaximumPayloadBytes || (pcm.Length & 1) != 0)
            throw new ArgumentException("Expected 1 to 240000 PCM16 samples.", nameof(pcm));

        byte[] wav = new byte[44 + pcm.Length];
        "RIFF"u8.CopyTo(wav);
        BinaryPrimitives.WriteUInt32LittleEndian(wav.AsSpan(4), (uint)(wav.Length - 8));
        "WAVEfmt "u8.CopyTo(wav.AsSpan(8));
        BinaryPrimitives.WriteUInt32LittleEndian(wav.AsSpan(16), 16);
        BinaryPrimitives.WriteUInt16LittleEndian(wav.AsSpan(20), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(wav.AsSpan(22), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(wav.AsSpan(24), SampleRate);
        BinaryPrimitives.WriteUInt32LittleEndian(wav.AsSpan(28), SampleRate * 2);
        BinaryPrimitives.WriteUInt16LittleEndian(wav.AsSpan(32), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(wav.AsSpan(34), 16);
        "data"u8.CopyTo(wav.AsSpan(36));
        BinaryPrimitives.WriteUInt32LittleEndian(wav.AsSpan(40), (uint)pcm.Length);
        pcm.CopyTo(wav.AsSpan(44));
        return wav;
    }
}
