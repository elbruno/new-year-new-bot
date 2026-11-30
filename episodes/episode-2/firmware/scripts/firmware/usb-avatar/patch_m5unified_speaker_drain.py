"""Goal: Expose the pinned speaker driver's DMA-drained state.

Responsibilities: Patch only the reviewed M5Unified speaker implementation.
How it works: Track playback and publish idle only after the driver's zero-fill
drain completes, so a microphone handoff does not truncate queued speaker audio.
"""

from pathlib import Path
import sys

HEADER = Path("M5Unified/src/utility/Speaker_Class.hpp")
SOURCE = Path("M5Unified/src/utility/Speaker_Class.inl")
REPLACEMENTS = {
    HEADER: [
        (b"    bool isPlaying(void) const volatile { return _play_channel_bits.load(); }",
         b"    bool isPlaying(void) const volatile { return _play_channel_bits.load(); }\n"
         b"    bool netbotOutputDrained(void) const { return !_play_channel_bits.load() && "
         b"_netbot_output_drained.load(std::memory_order_acquire); }"),
        (b"    std::atomic<uint16_t> _play_channel_bits = { 0 };",
         b"    std::atomic<uint16_t> _play_channel_bits = { 0 };\n"
         b"    std::atomic<bool> _netbot_output_drained { true };"),
    ],
    SOURCE: [
        (b"        if (0 == (self->_play_channel_bits.load() & (1 << ch))) { continue; }",
         b"        if (0 == (self->_play_channel_bits.load() & (1 << ch))) { continue; }\n"
         b"        self->_netbot_output_drained.store(false, std::memory_order_release);"),
        (b"          _play_channel_bits.fetch_or(chmask);\n#if !defined (SDL_h_)",
         b"          _play_channel_bits.fetch_or(chmask);\n"
         b"          _netbot_output_drained.store(false, std::memory_order_release);\n"
         b"#if !defined (SDL_h_)"),
        (b"          if (!retry)\n          {\n#if defined (M5UNIFIED_I2S_ADC_DAC)",
         b"          if (!retry)\n          {\n"
         b"            self->_netbot_output_drained.store(true, std::memory_order_release);\n"
         b"#if defined (M5UNIFIED_I2S_ADC_DAC)"),
    ],
}


def patch_bytes(data, replacements):
    """Apply exact, idempotent replacements or reject an unexpected driver."""
    for original, patched in replacements:
        if data.count(patched) == 1 and data.count(original) == int(original in patched):
            continue
        if data.count(original) != 1 or data.count(patched):
            raise ValueError("unexpected M5Unified speaker implementation")
        data = data.replace(original, patched, 1)
    return data


def patch_library(root):
    paths = {relative: Path(root) / relative for relative in REPLACEMENTS}
    before = {relative: path.read_bytes() for relative, path in paths.items()}
    after = {relative: patch_bytes(before[relative], replacements)
             for relative, replacements in REPLACEMENTS.items()}
    for relative, path in paths.items():
        if after[relative] != before[relative]:
            path.write_bytes(after[relative])


Import("env")
try:
    patch_library(Path(env["PROJECT_LIBDEPS_DIR"]) / env["PIOENV"])
except (OSError, ValueError) as error:
    sys.stderr.write(f"M5Unified speaker drain patch failed: {error}\n")
    env.Exit(1)
