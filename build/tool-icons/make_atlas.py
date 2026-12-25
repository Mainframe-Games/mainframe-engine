#!/usr/bin/env python3
"""Makes the icon atlas of the developer tools (docs/tools/tool-shell.md#icons) from a list of Tabler icons.

  python3 build/tool-icons/make_atlas.py [--tabler <unpacked @tabler/icons package>] [--browser <Chrome or Chromium>]

Reads   build/tool-icons/icons.txt                        one Tabler name per line ("name" = outline, "name-filled")
        build/tool-icons/svg/{outline,filled}/<name>.svg  the SVGs; only listed ones are kept
Writes  MainframeEngine.DevTools/Shell/Assets/icons-{16,24,32,48}.png  white glyphs, which RCSS image-color tints
        MainframeEngine.DevTools/Shell/Assets/icons.rcss               sprite sheets and one class per icon

Every icon is laid out once in a sheet (16-unit cells on a 20-unit pitch, so that neighbours never bleed under linear
filtering), and a headless browser draws the sheet at 1x (16 px), 1.5x (24 px, icon-lg), 2x (32 px, HiDPI) and 3x (48 px).
"""

import argparse
import glob
import os
import re
import shutil
import subprocess
import sys
import tempfile
import xml.etree.ElementTree as ET

HERE = os.path.abspath(os.path.dirname(__file__))
ROOT = os.path.abspath(os.path.join(HERE, "..", ".."))
LIST = os.path.join(HERE, "icons.txt")
SVGS = os.path.join(HERE, "svg")
OUT = os.path.join(ROOT, "MainframeEngine.DevTools", "Shell", "Assets")

COLUMNS = 16
CELL = 16  # an icon, in units of the sheet (pixels at 1x)
PITCH = 20  # 2 units of nothing on every side
SCALES = [(1, 16), (1.5, 24), (2, 32), (3, 48)]  # (scale, file suffix)

# Classes that the markup uses as modifiers; no icon may be called one of these.
RESERVED = {"sm", "lg", "audio", "dir", "muted", "accent", "info", "warn", "error", "debug", "resource"}
NAME = re.compile(r"^[a-z0-9]+(-[a-z0-9]+)*$")
SVG_NS = "http://www.w3.org/2000/svg"


def read_list():
    names = []
    with open(LIST, encoding="utf-8") as f:
        for number, raw in enumerate(f, 1):
            line = raw.split("#", 1)[0].strip()
            if not line:
                continue
            if not NAME.match(line) or line in RESERVED or line in names:
                sys.exit(f"{LIST}:{number}: '{line}' is no icon name, is taken by a modifier class, or is listed twice")
            names.append(line)
    return names


def source_of(name):
    """(style, file) of an icon."""
    if name.endswith("-filled"):
        return "filled", name[: -len("-filled")] + ".svg"
    return "outline", name + ".svg"


def sync_svgs(names, tabler):
    wanted = {os.path.join(SVGS, *source_of(name)) for name in names}
    for name in names:
        style, file = source_of(name)
        target = os.path.join(SVGS, style, file)
        if os.path.exists(target):
            continue
        source = tabler and os.path.join(tabler, "icons", style, file)
        if not source or not os.path.exists(source):
            sys.exit(f"{target} is missing: pass --tabler with an unpacked @tabler/icons package that has it (`npm pack @tabler/icons`)")
        os.makedirs(os.path.dirname(target), exist_ok=True)
        shutil.copyfile(source, target)
    if tabler:
        shutil.copyfile(os.path.join(tabler, "LICENSE"), os.path.join(SVGS, "LICENSE"))
    for path in glob.glob(os.path.join(SVGS, "*", "*.svg")):
        if path not in wanted:
            os.remove(path)


def cell(index):
    gutter = (PITCH - CELL) // 2
    return (index % COLUMNS) * PITCH + gutter, (index // COLUMNS) * PITCH + gutter


def glyph(name, x, y):
    with open(os.path.join(SVGS, *source_of(name)), encoding="utf-8") as f:
        root = ET.fromstring(f.read().replace("currentColor", "#ffffff"))
    attributes = {k: v for k, v in root.attrib.items() if k not in ("width", "height", "class", "x", "y")}
    attributes.update({"x": str(x), "y": str(y), "width": str(CELL), "height": str(CELL)})
    attributes.setdefault("viewBox", "0 0 24 24")
    element = ET.Element(f"{{{SVG_NS}}}svg", attributes)
    element.extend(root)
    return element


def write_sheet(names, path):
    width, height = COLUMNS * PITCH, (len(names) + COLUMNS - 1) // COLUMNS * PITCH
    ET.register_namespace("", SVG_NS)
    sheet = ET.Element(f"{{{SVG_NS}}}svg", {"width": str(width), "height": str(height), "viewBox": f"0 0 {width} {height}"})
    for index, name in enumerate(names):
        sheet.append(glyph(name, *cell(index)))
    with open(path, "w", encoding="utf-8") as f:
        f.write('<!doctype html><style>html, body { margin: 0; background: transparent; overflow: hidden } svg { display: block }</style>')
        f.write(ET.tostring(sheet, encoding="unicode"))
    return width, height


def find_browser(given):
    names = [given] if given else ["google-chrome", "chromium", "chromium-browser", "/Applications/Google Chrome.app/Contents/MacOS/Google Chrome"]
    for name in names:
        if found := shutil.which(name):
            return found
    sys.exit("No Chrome or Chromium found: pass --browser")


def render(browser, page, width, height):
    for scale, suffix in SCALES:
        out = os.path.join(OUT, f"icons-{suffix}.png")
        subprocess.run([browser, "--headless", "--no-sandbox", "--disable-gpu", "--hide-scrollbars", "--default-background-color=00000000",
                        f"--force-device-scale-factor={scale}", f"--window-size={width},{height}", f"--screenshot={out}", "file://" + page],
                       check=True, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)


def sprites(names, sheet_name, image, resolution, prefix, scale, indent):
    lines = [f"{indent}@spritesheet {sheet_name} {{", f"{indent}    src: {image};", f"{indent}    resolution: {resolution};"]
    size = int(CELL * scale)
    for index, name in enumerate(names):
        x, y = cell(index)
        lines.append(f"{indent}    {prefix}{name}: {int(x * scale)}px {int(y * scale)}px {size}px {size}px;")
    lines.append(f"{indent}}}")
    return lines


def write_rcss(names):
    lines = ["/*", " * GENERATED by build/tool-icons/make_atlas.py from icons.txt (`just tool-icons`): do not edit.",
             " * Tabler Icons (MIT, https://tabler.io/icons): see THIRD_PARTY_NOTICES.md.",
             ' * Markup: <span class="icon icon-NAME"/>; the size and colour classes are in theme.rcss.', " */", ""]
    lines += sprites(names, "tool-icons", "icons-16.png", "1x", "i-", 1, "")
    lines += sprites(names, "tool-icons-lg", "icons-24.png", "1x", "l-", 1.5, "")
    lines += ["", "/* HiDPI: these replace the sprites above. */", "@media (min-resolution: 1.5x) {"]
    lines += sprites(names, "tool-icons-2x", "icons-32.png", "2x", "i-", 2, "    ")
    lines += sprites(names, "tool-icons-lg-2x", "icons-48.png", "2x", "l-", 3, "    ")
    lines += ["}", ""]
    lines += [f".icon-{name} {{ decorator: image(i-{name}); }}" for name in names]
    lines.append("")
    lines += [f".icon-lg.icon-{name} {{ decorator: image(l-{name}); }}" for name in names]
    with open(os.path.join(OUT, "icons.rcss"), "w", encoding="utf-8", newline="\n") as f:
        f.write("\n".join(lines) + "\n")


def main():
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("--tabler", help="an unpacked @tabler/icons package (the folder with icons/ and LICENSE)")
    parser.add_argument("--browser", help="Chrome or Chromium")
    args = parser.parse_args()
    names = read_list()
    sync_svgs(names, args.tabler)
    browser = find_browser(args.browser)
    with tempfile.TemporaryDirectory() as work:
        page = os.path.join(work, "icons.html")
        render(browser, page, *write_sheet(names, page))
    write_rcss(names)
    print(f"{len(names)} icons -> {os.path.relpath(OUT, ROOT)}/icons-{{16,24,32,48}}.png, icons.rcss")


if __name__ == "__main__":
    main()
