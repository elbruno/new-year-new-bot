# New Year, New Bot: social cuts

Open the [preview gallery](index.html) or attach an MP4 directly to a post.
Each is **10 seconds, 1080 × 1080, 25 fps, H.264**, with no audio track.
The hook, changing action captions, and series URL are in the picture.

| Download | Suggested text for X | Suggested text for LinkedIn |
|---|---|---|
| [Make a robot grin](01-face-in-firmware.mp4) | A blink, a turn, a grin. That's StackChan's first language. Watch the real desk bot, then try the C++ and C# examples: https://aka.ms/newyearnewbot | What makes a desk robot feel responsive before it says a word? Episode 1 connects expressions in C++ firmware to a C# client. Watch the build and explore the code: https://aka.ms/newyearnewbot |
| [Give Dotty a voice](02-give-dotty-a-voice.mp4) | What happens between a long press and a robot talking back? Follow Dotty's voice through .NET and Aspire: https://aka.ms/newyearnewbot | StackChan records one voice turn. RobotHub transcribes it, an agent prepares a reply, and the robot plays it back. Episode 2 follows that path with .NET and Aspire: https://aka.ms/newyearnewbot |
| [Which ping matters?](03-which-ping-matters.mp4) | Routine mail? Skip it. Overdue meeting? Flag it. Try the fictional MCP notification example from New Year, New Bot: https://aka.ms/newyearnewbot | An agent tool doesn't need your inbox to demonstrate a useful decision. Episode 3's offline MCP example uses fictional events to filter routine updates and suppress duplicates: https://aka.ms/newyearnewbot |

## Recording cues

The gallery pairs each original animation with a ten-second window in an
official Reactor player. The links below open the full recording at the in-point.
Times refer to the **Reactor edits**; the [Episode 1 .NET simulcast](https://www.youtube.com/watch?v=9pk9HERln5k) has a different timeline.

| Episode | Real camera window | Basis for the animation |
|---|---|---|
| 1 | [03:20–03:30, hardware close-up and head turn](https://www.youtube.com/watch?v=L-zaWiyjDEU&t=200s) | Also see the recording's 24:50 expression-programming chapter and the [firmware and C# resources](../../episodes/episode-1/README.md). |
| 2 | [08:36–08:46, hands-on conversation demo](https://www.youtube.com/watch?v=irya-9K08Po&t=516s) | The recording introduces personality at 07:07 and live conversation at 08:29. The [voice pipeline](../../episodes/episode-2/docs/voice-pipeline.md) documents the listening, thinking, and speaking states. |
| 3 | [08:12–08:22, console and illuminated bot](https://www.youtube.com/watch?v=gkFLuQYKiZU&t=492s) | The recording shows the live application. The promo depicts the separate [fictional MCP notification example](../../episodes/episode-3/README.md), **not** access to a real mailbox or a hardware test. |

The MP4s use newly drawn animation, not extracts from the broadcasts. They
contain no stream frames, presenter likenesses, borrowed audio, or repository
concept/avatar art. The embedded streams remain with their publishers. To make
native social clips of the **physical** bot, use an approved recording master
and confirm social reuse rights before cutting the windows above. See the
[project's media notices](../../THIRD-PARTY-NOTICES.md).

If you have cleared full-length Reactor masters with the same starting
timecode, name them `ep1.mp4`, `ep2.mp4`, and `ep3.mp4` in a local editing
folder. Run this PowerShell there to export the camera cuts for upload. It
keeps the original widescreen framing (the robot often occupies a side
panel), removes broadcast audio, and will not overwrite existing exports.

```powershell
$starts = '00:03:20', '00:08:36', '00:08:12'
foreach ($ep in 1..3) {
    ffmpeg -n -ss $starts[$ep-1] -i "ep$ep.mp4" -t 10 -map 0:v:0 -an `
        -vf "fps=25,scale=1280:-2" -c:v libx264 -pix_fmt yuv420p `
        -movflags +faststart "stackchan-camera-0$ep.mp4"
    if ($LASTEXITCODE -ne 0) { throw "Episode $ep export failed." }
}
```

## Re-render the illustrations

The [renderer](../../tools/promos/render.py) draws all frames locally. With
Python, Pillow, and an FFmpeg build with `libx264` already available, run
`python tools/promos/render.py` from the repository root. It uses installed
Segoe UI/Consolas or DejaVu fonts; no font files are bundled.
