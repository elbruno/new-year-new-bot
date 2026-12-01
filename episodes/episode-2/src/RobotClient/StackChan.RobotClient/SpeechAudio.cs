// Goal: Share the bounded robot speech format between backend and local bridge.
// Responsibilities: Inspect provider PCM/WAV, report safe failures and preserve the strict robot format.
// How it works: Validate RIFF chunks and wrap only complete PCM16 mono 24 kHz data, at most thirty seconds.
using System.Buffers.Binary;

namespace StackChan.RobotClient;

public sealed record SpeechAudio(byte[] Wav, string ContentType = "audio/wav",
    int SampleRate = 24000, int Channels = 1, int BitsPerSample = 16);

public sealed record SpeechFailure(string Code, string Stage, int HttpStatus, string Message);

public sealed record SpeechAudioInspection(int Bytes, int? SampleRate, int? Channels, int? BitsPerSample,
    double? DurationMs, string? Error, int DataOffset = 0, int DataBytes = 0);

public static class VoiceErrors
{
    public static string Explain(string code) => code switch
    {
        "speech_audio_too_large" => "Generated speech exceeds the robot's 30-second playback limit. The text is still available.",
        "speech_container_too_large" => "The provider WAV container exceeds the managed size bound. No audio was uploaded.",
        "speech_text_too_long" => "The response exceeds the synthesis text limit. Ask for a shorter spoken answer.",
        "empty_speech_audio" => "The speech provider returned no audio.",
        "incomplete_speech_audio" => "The speech provider returned incomplete PCM audio.",
        "malformed_speech_wav" or "invalid_speech_audio" => "Synthesized WAV failed validation and was not uploaded.",
        "unsupported_speech_format" => "Speech must be PCM16 little-endian, mono, 24000 Hz.",
        "empty_transcription" => "No speech was transcribed. Start another turn with a new Long Press.",
        "empty_agent_response" => "The agent returned no response. Start another independent turn.",
        "authentication_failed" => "Check the existing Azure sign-in and deployment permissions.",
        "rate_limited" => "The provider is rate limited. Wait before starting another turn.",
        "provider_timeout" => "Processing timed out. It was not automatically retried.",
        "connected_agent_requires_foundry" => "Dotty Connected requires Voice:Provider=Foundry. Select Foundry in the existing AppHost configuration and restart Aspire.",
        "connected_agent_not_configured" => "Dotty Connected needs a Foundry agent name and version. Run scripts\\Set-Episode2Agent.ps1, then restart Aspire.",
        "connected_agent_version_invalid" => "Foundry Agent Version must be a non-negative integer. Use 0 for the latest agent version, or a positive value to pin an exact version.",
        "configuration_error" or "tts_configuration_error" => "Check the existing backend Foundry configuration.",
        "invalid_speech_text" => "There is no text available to synthesize.",
        "provider_error" => "The provider failed. This turn was not automatically retried.",
        _ => "Voice processing failed. Inspect the content-free backend trace."
    };

    public static string SafeCode(string? code) => code is
        "speech_audio_too_large" or "speech_container_too_large" or "speech_text_too_long" or "empty_speech_audio" or
        "incomplete_speech_audio" or "malformed_speech_wav" or "invalid_speech_audio" or
        "unsupported_speech_format" or "empty_transcription" or "empty_agent_response" or
        "authentication_failed" or "rate_limited" or "provider_timeout" or
        "connected_agent_requires_foundry" or "connected_agent_not_configured" or "connected_agent_version_invalid" or
        "configuration_error" or "tts_configuration_error" or "invalid_speech_text" or "provider_error"
        ? code : "unknown_error";

    public static string StageLabel(string? stage) => stage switch
    {
        "transcription" => "Speech to Text",
        "agent" => "Agent",
        "synthesis" => "Text to Speech",
        _ => "Voice backend"
    };
}

public static class SpeechWav
{
    public const int MaximumPcmBytes = 24000 * 2 * 30;
    public const int MaximumWavBytes = MaximumPcmBytes + 44;
    // A bounded allowance for provider WAV metadata, stripped from the robot's canonical WAV.
    public const int MaximumProviderBytes = MaximumWavBytes + 4096;

    public static SpeechAudioInspection InspectProvider(ReadOnlySpan<byte> data)
    {
        if (data.Length >= 4 && data[..4].SequenceEqual("RIFF"u8)) return InspectWav(data);
        return new(data.Length, 24000, 1, 16, data.Length / 48.0,
            data.Length == 0 ? "empty_speech_audio" : data.Length > MaximumPcmBytes ? "speech_audio_too_large" :
            data.Length % 2 != 0 ? "incomplete_speech_audio" : null, 0, data.Length);
    }

    public static SpeechAudio NormalizeProvider(ReadOnlySpan<byte> data)
    {
        var inspection = InspectProvider(data);
        if (inspection.Error is not null) throw new ArgumentException(inspection.Error);
        return new(Encode(data.Slice(inspection.DataOffset, inspection.DataBytes)));
    }

    public static string? ValidationError(SpeechAudio audio)
    {
        if (audio.ContentType != "audio/wav" || audio.SampleRate != 24000 ||
            audio.Channels != 1 || audio.BitsPerSample != 16) return "unsupported_speech_format";
        if (audio.Wav is null or { Length: 0 }) return "empty_speech_audio";
        var inspection = InspectWav(audio.Wav);
        return inspection.Error ?? (IsValid(audio.Wav) ? null : "malformed_speech_wav");
    }

    public static SpeechAudioInspection InspectWav(ReadOnlySpan<byte> wav)
    {
        int? rate = null, channels = null, bits = null;
        int dataOffset = 0, dataBytes = 0;
        int length = wav.Length;
        double? duration = null;
        SpeechAudioInspection Result(string? error) =>
            new(length, rate, channels, bits, duration, error, dataOffset, dataBytes);
        if (wav.Length < 12 || !wav[..4].SequenceEqual("RIFF"u8) ||
            !wav.Slice(8, 4).SequenceEqual("WAVE"u8))
            return Result("malformed_speech_wav");
        bool containerLengthValid = BinaryPrimitives.ReadUInt32LittleEndian(wav[4..]) == wav.Length - 8;
        bool formatSeen = false, dataSeen = false;
        int encoding = 0, alignment = 0, byteRate = 0;
        for (int offset = 12; offset < wav.Length;)
        {
            if (wav.Length - offset < 8) return Result("malformed_speech_wav");
            uint size = BinaryPrimitives.ReadUInt32LittleEndian(wav[(offset + 4)..]);
            if (size > wav.Length - offset - 8) return Result("malformed_speech_wav");
            var chunk = wav.Slice(offset + 8, (int)size);
            if (wav.Slice(offset, 4).SequenceEqual("fmt "u8))
            {
                if (formatSeen || size < 16) return Result("malformed_speech_wav");
                formatSeen = true;
                encoding = BinaryPrimitives.ReadUInt16LittleEndian(chunk);
                channels = BinaryPrimitives.ReadUInt16LittleEndian(chunk[2..]);
                rate = BinaryPrimitives.ReadInt32LittleEndian(chunk[4..]);
                byteRate = BinaryPrimitives.ReadInt32LittleEndian(chunk[8..]);
                alignment = BinaryPrimitives.ReadUInt16LittleEndian(chunk[12..]);
                bits = BinaryPrimitives.ReadUInt16LittleEndian(chunk[14..]);
            }
            else if (wav.Slice(offset, 4).SequenceEqual("data"u8))
            {
                if (dataSeen) return Result("malformed_speech_wav");
                dataSeen = true;
                dataOffset = offset + 8;
                dataBytes = (int)size;
            }
            int next = offset + 8 + (int)size;
            if ((size & 1) != 0) next++;
            if (next > wav.Length) return Result("malformed_speech_wav");
            offset = next;
        }
        if (encoding == 1 && rate > 0 && channels > 0 && bits > 0)
            duration = dataBytes * 8000.0 / (rate.Value * (double)channels.Value * bits.Value);
        if (!containerLengthValid || !formatSeen || !dataSeen) return Result("malformed_speech_wav");
        if (encoding != 1 || rate != 24000 || channels != 1 || bits != 16)
            return Result("unsupported_speech_format");
        if (alignment != 2 || byteRate != 48000) return Result("malformed_speech_wav");
        if (dataBytes == 0) return Result("empty_speech_audio");
        if (dataBytes > MaximumPcmBytes) return Result("speech_audio_too_large");
        if (dataBytes % 2 != 0) return Result("incomplete_speech_audio");
        return Result(null);
    }

    public static byte[] Encode(ReadOnlySpan<byte> pcm)
    {
        if (pcm.Length == 0 || pcm.Length > MaximumPcmBytes || pcm.Length % 2 != 0)
            throw new ArgumentException("Speech PCM must be nonempty, aligned PCM16 with at most thirty seconds.");
        byte[] wav = new byte[pcm.Length + 44];
        "RIFF"u8.CopyTo(wav);
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(4), wav.Length - 8);
        "WAVEfmt "u8.CopyTo(wav.AsSpan(8));
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(16), 16);
        BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(20), 1);
        BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(22), 1);
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(24), 24000);
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(28), 48000);
        BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(32), 2);
        BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(34), 16);
        "data"u8.CopyTo(wav.AsSpan(36));
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(40), pcm.Length);
        pcm.CopyTo(wav.AsSpan(44));
        return wav;
    }

    public static bool IsValid(SpeechAudio audio) => audio is
        { ContentType: "audio/wav", SampleRate: 24000, Channels: 1, BitsPerSample: 16 } &&
        audio.Wav is { } wav && IsValid(wav);

    public static bool IsValid(ReadOnlySpan<byte> wav) =>
        wav.Length >= 46 && wav.Length <= MaximumWavBytes && wav.Length % 2 == 0 &&
        wav[..4].SequenceEqual("RIFF"u8) &&
        BinaryPrimitives.ReadInt32LittleEndian(wav[4..]) == wav.Length - 8 &&
        wav.Slice(8, 8).SequenceEqual("WAVEfmt "u8) &&
        BinaryPrimitives.ReadInt32LittleEndian(wav[16..]) == 16 &&
        BinaryPrimitives.ReadInt16LittleEndian(wav[20..]) == 1 &&
        BinaryPrimitives.ReadInt16LittleEndian(wav[22..]) == 1 &&
        BinaryPrimitives.ReadInt32LittleEndian(wav[24..]) == 24000 &&
        BinaryPrimitives.ReadInt32LittleEndian(wav[28..]) == 48000 &&
        BinaryPrimitives.ReadInt16LittleEndian(wav[32..]) == 2 &&
        BinaryPrimitives.ReadInt16LittleEndian(wav[34..]) == 16 &&
        wav.Slice(36, 4).SequenceEqual("data"u8) &&
        BinaryPrimitives.ReadInt32LittleEndian(wav[40..]) == wav.Length - 44;
}
