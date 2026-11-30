# Episode 02 firmware source snapshot

This directory contains the C++ PlatformIO source for the 0.7.5 snapshot,
the required build helpers, and the avatar inputs. It does not contain a
binary, device identity, Wi-Fi credentials, build manifest, or private archive.
This snapshot is not a claim that a particular device has these exact bytes.
The [Episode 01 firmware](../../../src/firmware/usb-avatar/) remains separate.

## Build locally

Install Python 3, then from the repository root:

```powershell
Set-Location .\episodes\episode-2\firmware\usb-avatar
python -m venv .venv
.\.venv\Scripts\Activate.ps1
python -m pip install -r requirements.txt
Copy-Item .\include\wifi_setup_private.example.h .\include\wifi_setup_private.h
```

Edit the ignored private header locally to replace its intentionally invalid
setup-password placeholder. Never commit or distribute the real header or any
binary containing that password. Then build the Wi-Fi profile:

```powershell
python -m platformio run -e cores3-wifi-lab
```

The pinned exporter generates the avatar header and other local assets during
the build. The default `cores3` profile does not expose the Episode 02 Wi-Fi
routes. Building does not install firmware; installation and physical tests
require device-specific backup, recovery, identity and safety procedures.
Checked motion requires reviewed unit-specific configuration, not guessed
servo centers or limits. Missing configuration must not be bypassed.

The [HTTP API reference](../docs/firmware-http-api.md) documents microphone,
speech, visual feedback, cancellation and profile availability. The API is
unauthenticated and is intended only for a trusted isolated network.

## Attribution and dependencies

See [ATTRIBUTION.md](ATTRIBUTION.md). PlatformIO and Python dependencies are
pinned in `usb-avatar/platformio.ini` and `usb-avatar/requirements.txt`.
