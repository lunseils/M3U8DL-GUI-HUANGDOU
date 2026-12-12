#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""调 eval_dom 的小封装：把 JS 从 stdin 读，避免命令行引号地狱。

用法：
    python tools/eval_dom.py < js.js
    python tools/eval_dom.py --file js.js
"""
from __future__ import annotations

import json
import subprocess
import sys
import pathlib

HERE = pathlib.Path(__file__).resolve().parent


def main() -> int:
    if len(sys.argv) > 2 and sys.argv[1] == "--file":
        js = pathlib.Path(sys.argv[2]).read_text(encoding="utf-8")
    else:
        js = sys.stdin.read()
    if not js.strip():
        print("JS 为空", file=sys.stderr)
        return 2
    payload = json.dumps({"expression": js}, ensure_ascii=False)
    p = subprocess.run([sys.executable, str(HERE / "mcp-cli.py"), "call", "eval_dom", payload],
                       capture_output=True, text=True, encoding="utf-8", errors="replace")
    sys.stdout.write(p.stdout)
    sys.stderr.write(p.stderr)
    return p.returncode


if __name__ == "__main__":
    raise SystemExit(main())
