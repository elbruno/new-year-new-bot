"""Goal: Generate firmware assets for the public source snapshot.
Responsibilities: Set the snapshot version and invoke the avatar exporter.
How it works: PlatformIO runs this hook before compiling the selected profile.
"""

from pathlib import Path
import subprocess
import sys

Import("env")
project = Path(env["PROJECT_DIR"])
root = project.parent
version = (project / "firmware-version.txt").read_text(encoding="ascii").strip()
if version != "0.8.5":
    raise ValueError("This source snapshot is pinned to firmware 0.8.5.")
env.Append(CPPDEFINES=[("NETBOT_FIRMWARE_VERSION", '\\"' + version + '\\"')])
subprocess.run([sys.executable, str(root / "scripts/avatar/export_device_assets.py")], check=True)
