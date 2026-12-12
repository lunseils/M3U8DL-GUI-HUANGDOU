#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""三段式抽检：按报告里的「名字#地址#请求头」原样发一次真实请求，验证可播。

只做 HTTP，不连 MCP、不碰浏览器，因此可以与全量编排器并行运行。

用法：
    python tools/spot_check.py tools/_eng_all1.txt                 # 默认抽 8 条
    python tools/spot_check.py tools/_eng_all1.txt --n 12
    python tools/spot_check.py tools/_eng_all1.txt --pick yeguo:7,huanggua:1
    python tools/spot_check.py tools/_eng_all1.txt --all-pass      # 所有 PASS 站每站抽 1 条

判定：HTTP 200 且响应体以 #EXTM3U 开头 = 通过；其余记失败（403/超时为站方侧）。
退出码：0=全部通过；1=有失败；2=参数/解析错误。
"""

from __future__ import annotations

import argparse
import gzip
import re
import ssl
import sys
import urllib.error
import urllib.parse
import urllib.request
from dataclasses import dataclass
from pathlib import Path

# 报告里的三段式行：`    [ 1] 剧名 第01集#https://...#Referer: ...\nUser-Agent: ...`
TRIPLET_LINE = re.compile(r"^\s*\[\s*(?P<ep>\d+)\]\s*(?P<body>\S.*)$")
SITE_HEAD = re.compile(r"^站点：(?P<name>.+?)（(?P<sid>[a-z0-9_\-]+)）\s+状态：(?P<status>PASS|FAIL)")
SEP = "#"
HEADER_JOIN = "\\n"
UA = ("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 "
      "(KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36")
# 校验 CDN 证书的严格上下文；站点证书问题不该被抽检掩盖，失败就如实报
CTX = ssl.create_default_context()


@dataclass
class Sample:
    """一条待抽检的三段式。"""

    sid: str
    site: str
    status: str
    ep: int
    name: str
    url: str
    headers: list[str]


def parse_triplets(path: Path) -> list[Sample]:
    """从报告里抽出所有三段式，带上所属站点与状态。"""
    out: list[Sample] = []
    sid = site = ""
    status = ""
    for raw in path.read_text(encoding="utf-8", errors="replace").splitlines():
        head = SITE_HEAD.match(raw.strip())
        if head:
            site, sid, status = head.group("name"), head.group("sid"), head.group("status")
            continue
        m = TRIPLET_LINE.match(raw)
        if not m or SEP not in m.group("body"):
            continue
        parts = m.group("body").split(SEP, 2)
        if len(parts) != 3:
            continue
        name, url, hdr = parts
        headers = [h for h in hdr.split(HEADER_JOIN) if h.strip()]
        out.append(Sample(sid=sid, site=site, status=status, ep=int(m.group("ep")),
                          name=name.strip(), url=url.strip(), headers=headers))
    return out


def pick(samples: list[Sample], n: int, picks: list[str], all_pass: bool) -> list[Sample]:
    """挑样本：显式 --pick 优先，其次 --all-pass 每站一条，最后均匀取样。"""
    if picks:
        chosen: list[Sample] = []
        by_key = {(s.sid, s.ep): s for s in samples}
        for token in picks:
            sid, _, ep = token.partition(":")
            s = by_key.get((sid, int(ep))) if ep.isdigit() else None
            if s is not None:
                chosen.append(s)
        return chosen
    if all_pass:
        chosen, seen = [], set()
        for s in samples:
            if s.status == "PASS" and s.sid not in seen:
                chosen.append(s)
                seen.add(s.sid)
        return chosen
    if not samples:
        return []
    if len(samples) <= n:
        return list(samples)
    step = len(samples) / float(n)
    return [samples[min(len(samples) - 1, int(i * step))] for i in range(n)]


def fetch(sample: Sample, timeout: float = 20.0) -> tuple[int, str, int]:
    """按报告里的请求头发一次 GET，返回 (状态码, 前 200 字符, 字节数)。"""
    req = urllib.request.Request(sample.url, method="GET")
    for h in sample.headers:
        if ":" in h:
            k, v = h.split(":", 1)
            req.add_header(k.strip(), v.strip())
    if not any(h.lower().startswith("user-agent") for h in sample.headers):
        req.add_header("User-Agent", UA)
    try:
        with urllib.request.urlopen(req, timeout=timeout, context=CTX) as r:
            body = r.read(4096)
            code = r.status
    except urllib.error.HTTPError as e:
        body, code = e.read(512), e.code
    except Exception as e:  # noqa: BLE001 - 网络/TLS 失败一律记失败并回显原因
        return 0, f"{type(e).__name__}: {e}", 0
    if body[:2] == b"\x1f\x8b":  # 少数 CDN 对 m3u8 也 gzip
        try:
            body = gzip.decompress(body)
        except OSError:
            pass
    text = body.decode("utf-8", errors="replace")
    return code, text, len(body)


def main() -> int:
    ap = argparse.ArgumentParser(description="三段式抽检（真实 HTTP）")
    ap.add_argument("report", help="报告文件路径")
    ap.add_argument("--n", type=int, default=8, help="均匀抽检条数（默认 8）")
    ap.add_argument("--pick", default="", help="指定样本，如 yeguo:7,huanggua:1")
    ap.add_argument("--all-pass", action="store_true", help="每个 PASS 站抽第 1 条")
    args = ap.parse_args()

    try:
        sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    except Exception:  # noqa: BLE001 - 老终端不支持 reconfigure 不是错误
        pass

    path = Path(args.report)
    if not path.exists():
        print(f"[错误] 报告不存在：{path}", file=sys.stderr)
        return 2
    samples = parse_triplets(path)
    if not samples:
        print(f"[错误] 报告里没找到三段式：{path}", file=sys.stderr)
        return 2
    picks = [t for t in (args.pick.split(",") if args.pick else []) if t.strip()]
    chosen = pick(samples, args.n, picks, args.all_pass)
    if not chosen:
        print("[错误] 没有匹配到任何样本（检查 --pick 的站 id/集号）", file=sys.stderr)
        return 2

    print(f"抽检报告：{path}（三段式共 {len(samples)} 条，抽 {len(chosen)} 条）")
    print("-" * 96)
    ok = 0
    for s in chosen:
        code, text, size = fetch(s)
        hit = code == 200 and text.lstrip().startswith("#EXTM3U")
        ok += 1 if hit else 0
        tail = urllib.parse.urlparse(s.url).netloc
        print(f"{'✓' if hit else '✗'} {s.sid:<9} 第{s.ep:02d}集 [{s.status}] {tail:<26} "
              f"HTTP {code or '---'} {('#' + 'EXTM3U' if hit else text[:40].replace(chr(10), ' ')):<14} "
              f"{size}B")
    print("-" * 96)
    print(f"通过 {ok}/{len(chosen)}")
    return 0 if ok == len(chosen) else 1


if __name__ == "__main__":
    sys.exit(main())
