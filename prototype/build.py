#!/usr/bin/env python3
"""
ShadowControl v4 原型单文件构建脚本
用法: python build.py
输出: dist/shadow_control.html（按顺序内联 styles.css、各页面 css、core.js、各页面 js，跳过缺失的页面文件）
"""
from pathlib import Path
import sys

ROOT = Path(__file__).resolve().parent
SRC = ROOT / "src"
PAGES_DIR = SRC / "pages"
DIST = ROOT / "dist"
OUT_FILE = DIST / "shadow_control.html"

PAGE_ORDER = ["home", "fan", "gpu", "battery", "kb", "auto", "settings"]


def read_text(path: Path) -> str:
    return path.read_text(encoding="utf-8")


def escape_inline_style(css: str) -> str:
    return css.replace("</style>", "<\\/style>")


def escape_inline_script(js: str) -> str:
    return js.replace("</script>", "<\\/script>")


def build() -> int:
    shell_path = SRC / "shell.html"
    styles_path = SRC / "styles.css"
    core_path = SRC / "core.js"

    for req in (shell_path, styles_path, core_path):
        if not req.exists():
            print(f"[build] missing required file: {req}", file=sys.stderr)
            return 1

    css_blocks = [
        f'<style data-src="src/styles.css">\n{escape_inline_style(read_text(styles_path))}\n</style>'
    ]
    included_css = ["src/styles.css"]

    for page_id in PAGE_ORDER:
        p = PAGES_DIR / f"{page_id}.css"
        if p.exists():
            css_blocks.append(
                f'<style data-src="src/pages/{page_id}.css">\n{escape_inline_style(read_text(p))}\n</style>'
            )
            included_css.append(f"src/pages/{page_id}.css")

    js_blocks = [
        f'<script data-src="src/core.js">\n{escape_inline_script(read_text(core_path))}\n</script>'
    ]
    included_js = ["src/core.js"]

    for page_id in PAGE_ORDER:
        p = PAGES_DIR / f"{page_id}.js"
        if p.exists():
            js_blocks.append(
                f'<script data-src="src/pages/{page_id}.js">\n{escape_inline_script(read_text(p))}\n</script>'
            )
            included_js.append(f"src/pages/{page_id}.js")

    html = read_text(shell_path)
    if "<!-- INJECT:CSS -->" not in html or "<!-- INJECT:JS -->" not in html:
        print("[build] shell.html is missing <!-- INJECT:CSS --> or <!-- INJECT:JS -->", file=sys.stderr)
        return 1

    html = html.replace("<!-- INJECT:CSS -->", "\n".join(css_blocks), 1)
    html = html.replace("<!-- INJECT:JS -->", "\n".join(js_blocks), 1)

    DIST.mkdir(parents=True, exist_ok=True)
    OUT_FILE.write_text(html, encoding="utf-8")

    print(f"[build] -> {OUT_FILE}")
    print(f"[build] css ({len(included_css)}): {', '.join(included_css)}")
    print(f"[build] js  ({len(included_js)}): {', '.join(included_js)}")
    return 0


if __name__ == "__main__":
    raise SystemExit(build())
