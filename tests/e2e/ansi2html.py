#!/usr/bin/env python3
"""Turn a `tmux capture-pane -e -p` capture into an HTML page that looks like the terminal, for a headless browser
to screenshot. Handles the SGR codes tmux writes: reset, bold, reverse, the 16 colours, 256 colours and truecolor.

Usage: tests/e2e/ansi2html.py CAPTURE.ansi OUT.html TITLE
"""
import html
import re
import sys

BASE16 = ["#000000", "#cd0000", "#00cd00", "#cdcd00", "#0000ee", "#cd00cd", "#00cdcd", "#e5e5e5",
          "#7f7f7f", "#ff0000", "#00ff00", "#ffff00", "#5c5cff", "#ff00ff", "#00ffff", "#ffffff"]

# The page's own colours, used where the TUI left the terminal default: hermitcrab-nocturne's Bg and Neutral400.
PAGE_BG = "#161826"
PAGE_FG = "#c8c8d0"


def c256(n):
    if n < 16:
        return BASE16[n]
    if n < 232:
        n -= 16
        steps = [0, 95, 135, 175, 215, 255]
        return "#%02x%02x%02x" % (steps[n // 36], steps[n // 6 % 6], steps[n % 6])
    v = 8 + (n - 232) * 10
    return "#%02x%02x%02x" % (v, v, v)


def convert(text):
    fg = bg = None
    bold = rev = False
    parts = []
    for token in re.split(r"(\x1b\[[0-9;:]*m)", text):
        m = re.fullmatch(r"\x1b\[([0-9;:]*)m", token)
        if not m:
            if token:
                f, b = (bg or PAGE_BG, fg or PAGE_FG) if rev else (fg, bg)
                style = ""
                if f:
                    style += f"color:{f};"
                if b:
                    style += f"background:{b};"
                if bold:
                    style += "font-weight:bold;"
                parts.append(f'<span style="{style}">{html.escape(token)}</span>' if style else html.escape(token))
            continue
        codes = [int(c) if c else 0 for c in m.group(1).replace(":", ";").split(";")]
        i = 0
        while i < len(codes):
            c = codes[i]
            if c == 0:
                fg = bg = None
                bold = rev = False
            elif c == 1:
                bold = True
            elif c == 22:
                bold = False
            elif c == 7:
                rev = True
            elif c == 27:
                rev = False
            elif 30 <= c <= 37:
                fg = BASE16[c - 30]
            elif 90 <= c <= 97:
                fg = BASE16[c - 82]
            elif 40 <= c <= 47:
                bg = BASE16[c - 40]
            elif 100 <= c <= 107:
                bg = BASE16[c - 92]
            elif c == 39:
                fg = None
            elif c == 49:
                bg = None
            elif c in (38, 48) and i + 1 < len(codes):
                col = None
                if codes[i + 1] == 2 and i + 4 < len(codes):
                    col = "#%02x%02x%02x" % tuple(codes[i + 2:i + 5])
                    i += 4
                elif codes[i + 1] == 5 and i + 2 < len(codes):
                    col = c256(codes[i + 2])
                    i += 2
                if c == 38:
                    fg = col
                else:
                    bg = col
            i += 1
    return "".join(parts)


def main(src, out, title):
    with open(src, encoding="utf-8", errors="replace") as f:
        body = convert(f.read())
    page = f"""<!doctype html><meta charset="utf-8"><title>{html.escape(title)}</title>
<style>body{{margin:0;background:{PAGE_BG};}}
pre{{margin:0;padding:8px;font:13px/20px 'JetBrains Mono','Menlo',monospace;color:{PAGE_FG};background:{PAGE_BG};}}</style>
<pre>{body}</pre>"""
    with open(out, "w", encoding="utf-8") as f:
        f.write(page)


if __name__ == "__main__":
    if len(sys.argv) != 4:
        sys.exit(__doc__.strip().splitlines()[-1])
    main(*sys.argv[1:])
