"""Goal: Declare the exporter's artwork outputs and approved personality selection.
Responsibilities: Keep cache outputs and the eight production copies consistent.
How it works: Share fixed frame names and approved concept IDs with the exporter.
"""

from pathlib import Path

FRAME_NAMES = (
    "neutral", "blink", "wink", "smile", "look_up", "look_left",
    "look_right", "sleep", "sleepy",
)
PERSONALITY_CONCEPTS = {
    "dinosaur": ("dinosaur-b", ("dinosaur-costume-closed", "dinosaur-costume-open")),
    "dance": ("dance-b", ("dance-dj-closed", "dance-dj-open")),
    "break-time": ("break-time-a", ("break-time-single-leaf",)),
    "reminder": ("reminder-a", ("reminder-bell",)),
    "important-notification": ("important-notification-b", ("important-concerned",)),
    "celebration": ("celebration-a", ("celebration-party-hat",)),
}


def export_artifacts(root: Path) -> list[Path]:
    device = root / "assets" / "avatar" / "stackchan"
    web = root / "src" / "RobotHub" / "StackChan.RobotHub" / "wwwroot" / "avatar"
    header = root / "src" / "firmware" / "usb-avatar" / "include" / "avatar_assets.h"
    return (
        [device / f"{name}.png" for name in FRAME_NAMES]
        + [web / f"{name}.png" for name in FRAME_NAMES]
        + [device / f"{name}.rgb565" for name in FRAME_NAMES if name != "sleep"]
        + [header, device / "manifest.json", device / "lab-contact-sheet.png",
           device / "petting-grumpy-preview.png"]
        + [device / "personality" / f"{name}.png"
           for _, names in PERSONALITY_CONCEPTS.values() for name in names]
        + [device / "personality" / "selection.json"]
    )
