# Episode 02 firmware source snapshot

This directory contains a selective educational source sample checked against
the private stable 0.8.5 implementation. The Episode 02 microphone capture,
PCM transfer, playback, conversation visuals, and representative personality
files were compared with the corresponding stable source. This is not a
complete firmware source tree, binary, installer, device identity, private
archive, or proof of the exact image installed on any robot.

## Assets and build scope

Project avatar images and audio binaries are intentionally not included:
redistribution rights for the prepared artwork and all audio variants have
not been verified. Firmware source and the exporter show the expected asset
pipeline, but a firmware build requires local source images with confirmed
rights at the paths expected by the exporter. Do not copy private assets or
generated firmware binaries into this repository.

This task updates educational source and documentation only. It does not
rebuild, install, or physically validate firmware. The public .NET sample has
separate build and test instructions in the Episode 02 README. A complete
reproducible firmware build is not established by this selective source
sample, especially while required binary asset rights and files are absent.

If preparing a local firmware build, use the Wi-Fi Lab profile and its pinned
requirements. The default `cores3` profile does not expose the Episode 02
microphone, speech, visual, and personality routes. Build availability is not
installation authorization. The API is unauthenticated and is intended only
for a trusted isolated network.

See [firmware HTTP API](../docs/firmware-http-api.md),
[audio and avatar assets](../docs/audio-assets.md), and
[attribution](ATTRIBUTION.md).
