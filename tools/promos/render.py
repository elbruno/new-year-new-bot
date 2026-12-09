"""Goal: render the series' three silent, square social promos.
Responsibilities: draw original robot animation, captions and end cards.
How: sample deterministic Pillow scenes at 25 fps and pipe RGB frames to FFmpeg.
"""

import argparse
from functools import lru_cache
import math
from pathlib import Path
import subprocess

from PIL import Image, ImageDraw, ImageFont


SIZE, FPS, SECONDS = 1080, 25, 10
ROOT = Path(__file__).resolve().parents[2]
INK, PAPER, MUTED = "#0e1923", "#f7f3e8", "#b9c9d0"
SERIES = [
    ("01-face-in-firmware", "#ffae75", "C++  /  EXPRESSIONS",
     "Make a robot grin.", ("First, a blink.", "Then, a curious turn.", "Finish with a grin."),
     "Meet StackChan in Episode 1."),
    ("02-give-dotty-a-voice", "#83e3d4", ".NET  /  ASPIRE",
     "Give Dotty a voice.", ("Hold to record.", "A .NET agent thinks.", "Dotty answers out loud."),
     "Follow the voice turn in Episode 2."),
    ("03-which-ping-matters", "#cab1ff", "MCP  /  SIMULATED EVENTS",
     "Which ping matters?", ("Routine mail? Stay quiet.", "Meeting overdue? Flag it.", "Same event? No repeat alert."),
     "Explore the fictional tools in Episode 3."),
]


@lru_cache(maxsize=None)
def font(size, style):
    names = {
        "bold": ("segoeuib.ttf", "DejaVuSans-Bold.ttf"),
        "body": ("segoeui.ttf", "DejaVuSans.ttf"),
        "mono": ("consolab.ttf", "DejaVuSansMono-Bold.ttf"),
    }
    for name in names[style]:
        try:
            return ImageFont.truetype(name, size)
        except OSError:
            pass
    raise OSError(f"Install a supported {style} font: {names[style]}")


def text(d, xy, value, size, color=PAPER, style="body", anchor="lm"):
    d.text(xy, value, font=font(size, style), fill=color, anchor=anchor)


def blend(a, b, weight):
    return tuple(round(x + (y - x) * weight) for x, y in zip(a, b))


def ease(t, start, end):
    x = max(0, min(1, (t - start) / (end - start)))
    return x * x * (3 - 2 * x)


@lru_cache(maxsize=3)
def backdrop(ep):
    _, accent, topic, *_ = SERIES[ep]
    im = Image.new("RGB", (SIZE, SIZE), INK)
    d = ImageDraw.Draw(im)
    d.rounded_rectangle((56, 49, 114, 107), 16, fill=accent)
    d.rounded_rectangle((66, 65, 104, 92), 8, fill=INK)
    for x in (74, 90):
        d.rounded_rectangle((x, 73, x + 5, 82), 2, fill=accent)
    text(d, (134, 76), "New Year, New Bot", 43, style="bold")
    text(d, (1024, 76), f"EPISODE   0{ep + 1} / 03", 25, accent, "mono", "rm")
    stage = Image.new("RGB", (968, 500))
    sd = ImageDraw.Draw(stage)
    tint = [(55, 59, 55), (35, 67, 73), (55, 53, 78)][ep]
    for y in range(500):
        sd.line((0, y, 968, y), fill=blend((24, 37, 49), tint, y / 500))
    for x in range(-490, 1500, 80):
        sd.line((484 + (x - 484) * 0.37, 352, x, 500), fill=blend(tint, (112, 145, 147), 0.20))
    for y in (355, 362, 373, 389, 412, 444, 486):
        sd.line((0, y, 968, y), fill=blend(tint, (116, 145, 145), 0.21))
    mask = Image.new("L", stage.size)
    ImageDraw.Draw(mask).rounded_rectangle((0, 0, 967, 499), 28, fill=255)
    im.paste(stage, (56, 141), mask)
    d.rounded_rectangle((56, 141, 1023, 640), 28, outline="#52616a", width=2)
    text(d, (87, 181), topic, 23, PAPER, "mono")
    text(d, (990, 181), "ILLUSTRATED", 20, MUTED, "mono", "rm")
    for x in (91, 986):
        d.line((x - 7, 597, x + 7, 597), fill=MUTED, width=2)
        d.line((x, 590, x, 604), fill=MUTED, width=2)
    d.line((56, 958, 1024, 958), fill="#43525b", width=2)
    text(d, (57, 1003), "WATCH THE SERIES", 25, accent, "mono")
    text(d, (1024, 1001), "aka.ms/newyearnewbot", 35, PAPER, "bold", "rm")
    return im


def round_ring(w, h, r):
    points = []
    for x, y, start in ((w/2-r, -h/2+r, -90), (w/2-r, h/2-r, 0),
                        (-w/2+r, h/2-r, 90), (-w/2+r, -h/2+r, 180)):
        for i in range(9):
            a = math.radians(start + i * 90 / 8)
            points.append((x + r * math.cos(a), y + r * math.sin(a)))
    return points


def texture(im, surface, tl, tr, bl):
    # Orthographic projection maps a flat display to a parallelogram.
    ax, ay = (tr[0]-tl[0])/surface.width, (tr[1]-tl[1])/surface.width
    bx, by = (bl[0]-tl[0])/surface.height, (bl[1]-tl[1])/surface.height
    det = ax*by - ay*bx
    xs = [tl[0], tr[0], bl[0], tr[0]+bl[0]-tl[0]]
    ys = [tl[1], tr[1], bl[1], tr[1]+bl[1]-tl[1]]
    left, top = math.floor(min(xs)), math.floor(min(ys))
    x, y = left-tl[0], top-tl[1]
    mapped = surface.transform(
        (math.ceil(max(xs))-left+1, math.ceil(max(ys))-top+1),
        Image.Transform.AFFINE,
        (by/det, -bx/det, (x*by-y*bx)/det, -ay/det, ax/det, (y*ax-x*ay)/det),
        Image.Resampling.BICUBIC)
    im.paste(mapped, (left, top), mapped)


def face(ep, t, beat, accent):
    im = Image.new("RGBA", (400, 304))
    d = ImageDraw.Draw(im)
    d.rounded_rectangle((0, 0, 399, 303), 31, fill="#eceddf", outline="#fff7e6", width=4)
    d.rounded_rectangle((10, 10, 389, 294), 24, fill="#273644")
    d.rounded_rectangle((20, 28, 379, 273), 17, fill="#0b1c29", outline="#52606b", width=2)
    d.ellipse((193, 14, 201, 22), fill="#7e9ca4")
    d.rounded_rectangle((173, 282, 225, 286), 2, fill=accent)
    blink = min(1, min(abs(t-s)/0.15 for s in (0.85, 1.65, 4.65, 7.7, 9.35)))
    eye = max(3, 29 * blink)
    dx = 12 * math.sin(t*2.7) if beat == 0 else 0
    for x in (130+dx, 268+dx):
        if ep == 0 and beat >= 2:
            d.arc((x-25, 119, x+25, 166), 190, 350, fill=accent, width=10)
        else:
            d.rounded_rectangle((x-14, 138-eye, x+14, 138+eye), min(13, eye), fill=accent)
    if ep == 1 and beat == 0:
        for k in range(25):
            height = 4 + 19*abs(math.sin(k*0.54 + t*8)*math.cos(k*0.29-t*5))
            x = 102+k*8
            d.rounded_rectangle((x, 217-height, x+4, 217+height), 2, fill=accent)
    elif ep == 1 and beat == 1:
        for k in range(3):
            y = 214-8*math.sin(5*t-k*1.6)
            d.ellipse((172+k*22, y-5, 182+k*22, y+5), fill=accent)
    elif ep == 1 and beat == 2:
        height = 6+15*abs(math.sin(t*9))
        d.rounded_rectangle((175, 212-height, 225, 212+height), 10, fill=accent)
    elif ep == 2 and beat == 1:
        d.ellipse((188, 190, 212, 219), outline=accent, width=7)
    else:
        d.arc((158, 158, 241, 220 if beat >= 2 else 205), 22, 158, fill=accent, width=8)
    return im


def robot(im, ep, t, beat, accent):
    d = ImageDraw.Draw(im)
    turn = ease(t, 2.0, 3.2) - ease(t, 4.2, 5.35)
    yaw = -0.22 + 0.13*math.sin(1.7*t) + (0.95 if ep == 0 else 0.45)*turn
    pitch = -0.13 + 0.055*math.sin(3*t) + (0.16*math.sin(6*t) if ep == 0 and beat == 2 else 0)
    roll = 0.033*math.sin(2*t) - turn*(0.10 if ep == 0 else 0.04)
    cx = 542
    cy = 384 + 3*math.sin(2*t)
    ca, sa = math.cos(yaw), math.sin(yaw)
    cp, sp = math.cos(pitch), math.sin(pitch)
    cr, sr = math.cos(roll), math.sin(roll)

    def project(x, y, z):
        xx, zz = ca*x+sa*z, -sa*x+ca*z
        yy = cp*y-sp*zz
        return (cx+cr*xx-sr*yy, cy+sr*xx+cr*yy)

    for i in range(14):
        d.ellipse((cx-214+i*6, 566+i, cx+224-i*6, 617-i),
                  fill=blend((49, 60, 63), (15, 23, 31), i/13))
    d.rounded_rectangle((cx-122, 526, cx+119, 581), 20, fill="#596b71", outline="#aab7b4", width=3)
    d.rounded_rectangle((cx-126, 513, cx+120, 559), 18, fill="#cad0c6", outline="#e9e9d8", width=3)
    d.rounded_rectangle((cx-51, 484, cx+51, 538), 13, fill="#374b55")
    d.rounded_rectangle((cx-61, 563, cx+60, 568), 2, fill=accent)
    w, h, z = 368, 280, 76
    ring = round_ring(w, h, 28)
    back = [project(x, y, -z) for x, y in ring]
    front = [project(x, y, z) for x, y in ring]
    d.polygon(back, fill="#a4aca7")
    for i, (x, y) in enumerate(ring):
        j = (i+1) % len(ring)
        nx, ny = ring[j][1]-y, x-ring[j][0]
        length = math.hypot(nx, ny)
        if (-sa*cp*nx + sp*ny) <= 0:
            continue
        shade = 0.48 - 0.29*ny/length - 0.08*nx/length
        d.polygon((back[i], back[j], front[j], front[i]),
                  fill=blend((94, 103, 105), (230, 229, 207), shade))
    side = w/2 if sa < 0 else -w/2
    for k in range(5):
        d.line((project(side, 13+k*9, -38), project(side, 13+k*9, 22)),
               fill="#556269", width=3)
    texture(im, face(ep, t, beat, accent), project(-w/2, -h/2, z),
            project(w/2, -h/2, z), project(-w/2, h/2, z))


def indicator(d, ep, beat, t, accent):
    labels = (("BLINK", "TURN", "GRIN"), ("CAPTURE", "THINK", "REPLY"),
              ("ROUTINE", "OVERDUE", "FILTERED"))
    x, y = 99, 375
    text(d, (x, y-41), "STATE", 20, MUTED, "mono")
    text(d, (x, y), labels[ep][beat], 28, accent, "mono")
    for i in range(3):
        d.rounded_rectangle((x+30*i, y+27, x+30*i+21, y+32), 2,
                            fill=accent if i == beat else "#667680")
    x = 880
    if ep == 1:
        for i in range(9):
            amp = (10 + 31*abs(math.sin(t*6+i)*math.cos(i*0.3-t*3))) if beat != 1 else 4
            d.rounded_rectangle((x-36+i*9, y-amp, x-31+i*9, y+amp), 2, fill=accent)
    elif ep == 2:
        d.rounded_rectangle((x-45, y-34, x+45, y+34), 10, outline=accent, width=3)
        if beat == 0:
            d.line((x-42, y-30, x, y+3, x+42, y-30), fill=accent, width=3)
        elif beat == 1:
            text(d, (x, y-1), "!", 42, accent, "bold", "mm")
        else:
            d.line((x-19, y, x-5, y+13, x+19, y-15), fill=accent, width=5)
    else:
        points = [(x-41+i*2, y + 23*math.sin(i*0.13+t*3)) for i in range(42)]
        d.line(points, fill=accent, width=4)


def frame(ep, i):
    t = i/FPS
    beat = 0 if t < 2.35 else 1 if t < 4.85 else 2
    end = t >= 7.4
    _, accent, _, hook, captions, outro = SERIES[ep]
    im = backdrop(ep).copy()
    d = ImageDraw.Draw(im)
    robot(im, ep, t, beat, accent)
    indicator(d, ep, beat, t, accent)
    text(d, (57, 702), "WATCH THE REPLAY" if end else f"FIELD NOTE  /  0{ep+1}",
         26, accent, "mono")
    text(d, (52, 791), "See the real bot." if end else hook, 81, PAPER, "bold")
    text(d, (58, 890), outro if end else captions[beat], 41, MUTED)
    return im


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--out", type=Path, default=ROOT/"docs"/"promos")
    args = parser.parse_args()
    args.out.mkdir(parents=True, exist_ok=True)
    for ep, (slug, *_) in enumerate(SERIES):
        frame(ep, 0).resize((540, 540), Image.Resampling.LANCZOS).save(
            args.out/f"{slug}.jpg", quality=88)
        with subprocess.Popen([
            "ffmpeg", "-hide_banner", "-loglevel", "error", "-y", "-f", "rawvideo",
            "-pixel_format", "rgb24", "-video_size", f"{SIZE}x{SIZE}", "-framerate", str(FPS),
            "-i", "-", "-an", "-c:v", "libx264", "-pix_fmt", "yuv420p", "-crf", "19",
            "-movflags", "+faststart", str(args.out/f"{slug}.mp4")
        ], stdin=subprocess.PIPE) as encoder:
            for i in range(SECONDS*FPS):
                encoder.stdin.write(frame(ep, i).tobytes())
            encoder.stdin.close()
            if encoder.wait():
                raise RuntimeError(f"Encoding {slug} failed")


if __name__ == "__main__":
    main()
