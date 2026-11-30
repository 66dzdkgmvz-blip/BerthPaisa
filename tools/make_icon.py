# BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
"""Generates the BerthPaisa app icon (ICO + PNGs) using only the Python standard library.

Design: a blue rounded square with three ascending white bars resting on a "berth" baseline.
Run:  python tools/make_icon.py                       (Windows .ico and PNGs)
      python3 tools/make_icon.py --iconset DIR        (macOS .iconset, used by build/macos/package-macos.sh)
"""
import struct
import sys
import zlib
from pathlib import Path

OUT = Path(__file__).resolve().parent.parent / "src" / "BerthPaisa.App" / "Assets"
SIZES = [16, 24, 32, 48, 64, 128, 256]
SS = 4  # supersampling factor per axis

TOP = (0x3B, 0x8B, 0xF6)
BOTTOM = (0x1D, 0x4E, 0xD8)
WHITE = (255, 255, 255)


def in_round_rect(x, y, x0, y0, x1, y1, r):
    if x < x0 or x > x1 or y < y0 or y > y1:
        return False
    cx = min(max(x, x0 + r), x1 - r)
    cy = min(max(y, y0 + r), y1 - r)
    return (x - cx) ** 2 + (y - cy) ** 2 <= r * r


INSET = 0.0  # transparent margin as a fraction of the canvas (macOS icons use ~0.1)


def shade(u, v):
    """Returns RGBA for a point in unit coordinates, or None when transparent."""
    if INSET:
        u = (u - INSET) / (1 - 2 * INSET)
        v = (v - INSET) / (1 - 2 * INSET)
    if not in_round_rect(u, v, 0.0, 0.0, 1.0, 1.0, 0.225):
        return None
    t = v
    bg = tuple(int(TOP[i] * (1 - t) + BOTTOM[i] * t) for i in range(3))
    # Baseline ("berth")
    if in_round_rect(u, v, 0.20, 0.735, 0.80, 0.785, 0.025):
        return WHITE
    # Three ascending bars
    bars = [(0.24, 0.56), (0.435, 0.44), (0.63, 0.30)]
    for left, top in bars:
        if in_round_rect(u, v, left, top, left + 0.13, 0.70, 0.04):
            return WHITE
    return bg


def render(size):
    n = size * SS
    rows = []
    for py in range(size):
        row = bytearray([0])  # PNG filter type 0
        for px in range(size):
            acc = [0, 0, 0, 0]
            for sy in range(SS):
                for sx in range(SS):
                    u = (px * SS + sx + 0.5) / n
                    v = (py * SS + sy + 0.5) / n
                    c = shade(u, v)
                    if c is not None:
                        acc[0] += c[0]
                        acc[1] += c[1]
                        acc[2] += c[2]
                        acc[3] += 1
            cov = acc[3]
            if cov == 0:
                row += bytes([0, 0, 0, 0])
            else:
                row += bytes([acc[0] // cov, acc[1] // cov, acc[2] // cov, round(255 * cov / (SS * SS))])
        rows.append(bytes(row))
    return png(size, size, b"".join(rows))


def png(w, h, raw):
    def chunk(tag, data):
        return struct.pack(">I", len(data)) + tag + data + struct.pack(">I", zlib.crc32(tag + data) & 0xFFFFFFFF)

    ihdr = struct.pack(">IIBBBBB", w, h, 8, 6, 0, 0, 0)
    return b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", ihdr) + chunk(b"IDAT", zlib.compress(raw, 9)) + chunk(b"IEND", b"")


def ico(images):
    header = struct.pack("<HHH", 0, 1, len(images))
    offset = 6 + 16 * len(images)
    entries = b""
    data = b""
    for size, blob in images:
        dim = 0 if size >= 256 else size
        entries += struct.pack("<BBBBHHII", dim, dim, 0, 0, 1, 32, len(blob), offset + len(data))
        data += blob
    return header + entries + data


def iconset(folder):
    """Writes a macOS .iconset (for `iconutil -c icns`). Large sizes use lighter supersampling to stay fast."""
    global SS, INSET
    INSET = 0.1   # macOS icon grid: the shape sits inside a transparent margin
    folder = Path(folder)
    folder.mkdir(parents=True, exist_ok=True)
    for base in (16, 32, 128, 256, 512):
        for scale in (1, 2):
            px = base * scale
            SS = 4 if px <= 256 else 2
            name = f"icon_{base}x{base}{'@2x' if scale == 2 else ''}.png"
            (folder / name).write_bytes(render(px))
    print("wrote", folder)


def main():
    if len(sys.argv) == 3 and sys.argv[1] == "--iconset":
        iconset(sys.argv[2])
        return
    OUT.mkdir(parents=True, exist_ok=True)
    images = []
    for s in SIZES:
        blob = render(s)
        images.append((s, blob))
        if s in (64, 128, 256):
            (OUT / f"berthpaisa-{s}.png").write_bytes(blob)
    (OUT / "berthpaisa.ico").write_bytes(ico(images))
    print("wrote", OUT / "berthpaisa.ico")


if __name__ == "__main__":
    main()
