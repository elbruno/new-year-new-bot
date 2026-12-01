# Audio and avatar assets

The firmware composes personality as **Avatar + Audio + Motion + RGB**. The
behavior catalog selects a filename, visual expression, optional bounded
motion, color, and finite duration. These pieces are coordinated by the
firmware runtime; an audio filename alone does not define the complete
behavior.

## microSD organization

Local audio is read from the card's `/audio` directory. The firmware mappings
include:

| Behavior | Expected microSD filename |
| --- | --- |
| Happy | `happy.wav` |
| Angry Chihuahua | `pet-grumpy.wav` |
| Dinosaur | `dinosaur.wav` |
| DJ Dance | `dance.wav` |
| Celebration | `celebration.wav` |
| Reminder | `reminder.wav` |
| Break Time | `break-time.wav` |

These are expected names from the source mapping, not a claim that every
matching file is included in this repository or present on a particular card.
The firmware accepts PCM16, 44.1 kHz, stereo WAV files within its bounded
size and header rules. See
[`ExpressiveBehavior.h`](../firmware/usb-avatar/include/ExpressiveBehavior.h)
and [`LabAudioTest.h`](../firmware/usb-avatar/include/LabAudioTest.h).

Representative layout:

```text
microSD/
└── audio/
    ├── happy.wav
    ├── pet-grumpy.wav
    ├── dinosaur.wav
    ├── dance.wav
    ├── celebration.wav
    ├── reminder.wav
    └── break-time.wav
```

The public sample does not include audio binaries. Asset provenance and
redistribution permission are not verified for all prepared sounds. Do not
infer a license from an upstream source name or copy a private sound into a
public repository without checking its exact source, transformation and
redistribution rights.

## Avatar source and compiled firmware data

Avatar sources, reviewed production frames and the selection manifest are
separate from microSD audio. In the private development source tree, production
frames are selected from `assets/avatar/stackchan/personality/` and mapped by
`assets/avatar/stackchan/personality/selection.json`. The public repository
does not redistribute those images because the required publication rights
have not been verified.

The source exporter is
[`export_device_assets.py`](../firmware/scripts/avatar/export_device_assets.py).
It transforms permitted source images into bounded RGB565 arrays and patches
for firmware. The generated `avatar_assets.h` is a build artifact, not a
microSD file. Firmware references compiled frames such as the personality
base and mouth-frame arrays from `wifi_main.cpp`; no JPEG or PNG is loaded by
the robot for these compiled expressions.

The same source artwork must not be copied into a public build merely to make
the exporter pass. Supply only artwork whose provenance and redistribution
rights have been confirmed. This source snapshot documents the expected
pipeline but is not a self-contained firmware-asset package.

## Representative behavior

- **Happy** selects `happy.wav`, a green accent, and its finite happy behavior.
- **Angry Chihuahua** selects `pet-grumpy.wav` and a short grumpy expression.
- **Dinosaur** selects `dinosaur.wav`; the two compiled mouth frames animate
  while the owned clip is playing.
- **DJ Dance** selects `dance.wav`, alternates compiled frames, and coordinates
  bounded dance motion with changing RGB.
- **Celebration** selects `celebration.wav` and cycles colors with its bounded
  expression.
- **Reminder** selects `reminder.wav` and its finite reminder expression.

Audio, avatar, motion, and RGB ownership can be canceled or suppressed by
runtime conditions. See
[`ExpressiveBehavior.h`](../firmware/usb-avatar/include/ExpressiveBehavior.h),
[`LabRuntime.h`](../firmware/usb-avatar/include/LabRuntime.h),
and [`wifi_main.cpp`](../firmware/usb-avatar/src/wifi_main.cpp).
