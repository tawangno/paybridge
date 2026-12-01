"""Builds the README GIFs. Needs Pillow (pip install pillow); not used by the build or the tests.

  python make_gif.py frames <framesDir> <out.gif> [--width 960]
      Admin walkthrough: the numbered PNGs and frames.json written by
      `dotnet run --project tools/screenshots -- <url> <email> <password> <framesDir> --gif-frames`.

  python make_gif.py terminal <timed.log> <out.gif> [--title "..."]
      Terminal replay of a real run. Each line of timed.log is "<seconds since start>\t<output line>",
      as written by scripts/record-demo.sh. Lines appear at the moment they were printed (long waits
      are shortened to keep the GIF short and say so on screen).
"""
import argparse
import json
import re
import sys
import textwrap
from pathlib import Path

from PIL import Image, ImageDraw, ImageFont

ANSI = re.compile(r"\x1b\[[0-9;]*m")


def frames_gif(frames_dir: Path, out: Path, width: int) -> None:
    spec = json.loads((frames_dir / "frames.json").read_text(encoding="utf-8"))
    images, durations = [], []
    for item in spec:
        image = Image.open(frames_dir / item["file"]).convert("RGB")
        if image.width > width:
            image = image.resize((width, round(image.height * width / image.width)), Image.LANCZOS)
        images.append(image)
        durations.append(item["ms"])
    save(images, durations, out)


def terminal_gif(log: Path, out: Path, title: str) -> None:
    font_path = Path("C:/Windows/Fonts/consola.ttf")
    bold_path = Path("C:/Windows/Fonts/consolab.ttf")
    font = ImageFont.truetype(str(font_path), 15)
    bold = ImageFont.truetype(str(bold_path), 15)
    cols, rows = 100, 30
    char_w = font.getbbox("M")[2]
    line_h = 20
    pad, bar = 14, 30
    size = (pad * 2 + cols * char_w, bar + pad * 2 + rows * line_h)

    events = []  # (seconds, text, is_heading)
    for raw in log.read_text(encoding="utf-8").splitlines():
        stamp, _, text = raw.partition("\t")
        heading = "\x1b[1m" in text
        text = ANSI.sub("", text)
        for i, part in enumerate(textwrap.wrap(text, cols, break_long_words=True, break_on_hyphens=False) or [""]):
            events.append((float(stamp), part, heading and i == 0))

    def render(lines, note=None):
        image = Image.new("RGB", size, (24, 26, 33))
        draw = ImageDraw.Draw(image)
        draw.rectangle([0, 0, size[0], bar], fill=(44, 47, 56))
        for i, colour in enumerate([(255, 95, 86), (255, 189, 46), (39, 201, 63)]):
            draw.ellipse([pad + i * 20, 10, pad + i * 20 + 11, 21], fill=colour)
        draw.text((pad + 70, 7), title, font=font, fill=(170, 176, 190))
        if note:
            draw.text((size[0] - pad - font.getlength(note), 7), note, font=font, fill=(240, 196, 25))
        for row, (text, heading) in enumerate(lines[-rows:]):
            y = bar + pad + row * line_h
            if text.startswith("$ "):
                draw.text((pad, y), text, font=bold, fill=(120, 220, 140))
            elif heading:
                draw.text((pad, y), text, font=bold, fill=(255, 255, 255))
            else:
                draw.text((pad, y), text, font=font, fill=(205, 210, 220))
        return image

    images, durations, shown = [], [], []
    for index, (stamp, text, heading) in enumerate(events):
        shown.append((text, heading))
        last = index + 1 == len(events)
        gap = 0.0 if last else max(events[index + 1][0] - stamp, 0.0)
        # Lines printed together appear together; long real waits are capped and labelled.
        if not last and gap < 0.05:
            continue
        note = f"(real wait {gap:.0f} s, shortened)" if gap > 3 else None
        images.append(render(shown, note))
        durations.append(max(int(min(gap, 1.6) * 1000), 120))
    durations[-1] = 4000
    save(images, durations, out)


def save(images, durations, out: Path) -> None:
    paletted = [image.quantize(colors=128, method=Image.Quantize.MEDIANCUT, dither=Image.Dither.NONE) for image in images]
    paletted[0].save(out, save_all=True, append_images=paletted[1:], duration=durations, loop=0, optimize=True, disposal=1)
    print(f"{out}: {len(images)} frames, {out.stat().st_size / 1024:.0f} KiB, {sum(durations) / 1000:.1f} s")


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("mode", choices=["frames", "terminal"])
    parser.add_argument("source", type=Path)
    parser.add_argument("out", type=Path)
    parser.add_argument("--width", type=int, default=960)
    parser.add_argument("--title", default="bash")
    args = parser.parse_args()
    if args.mode == "frames":
        frames_gif(args.source, args.out, args.width)
    else:
        terminal_gif(args.source, args.out, args.title)
    return 0


if __name__ == "__main__":
    sys.exit(main())
