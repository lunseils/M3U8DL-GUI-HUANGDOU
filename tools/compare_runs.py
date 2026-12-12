#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""两轮全量报告对比工具：逐站比对状态/集数/映射/三段式/抓取通路/iframe 命中。

用途：`analyze_orchestrator.py --all --out A.txt` 跑完再跑一遍 `--out B.txt`，
两份报告必须**逐站完全一致**（同一主程序实例、同一代码版本）。
本工具只读报告文本、不连 MCP、不碰浏览器，可在任何时刻运行。

用法：
    python tools/compare_runs.py tools/_eng_all1.txt tools/_eng_all2.txt
    python tools/compare_runs.py A.txt B.txt --json          # 机器可读
    python tools/compare_runs.py A.txt B.txt --strict-iframe # iframe 命中数也要求一致

退出码：0=完全一致且 PASS 数达标；1=有不一致或 PASS 数不足；2=参数/解析错误。
"""

from __future__ import annotations

import argparse
import json
import re
import sys
from dataclasses import dataclass, field
from pathlib import Path

# 站点块起始行：站点：黄桃短剧（huangtao）    状态：PASS
SITE_HEAD = re.compile(r"^站点：(?P<name>.+?)（(?P<sid>[a-z0-9_\-]+)）\s+状态：(?P<status>PASS|FAIL)")
# 「识别总集数  ：8   [页面HTML=8，分集链接=8，页面正文=8]  OK」
TOTAL_LINE = re.compile(r"识别总集数\s*[：:]\s*(?P<total>-?\d+)")
COUNT_LINE = re.compile(r"(?P<label>链接映射|三段式结果)\s*[：:]\s*(?P<n>\d+)\s*条")
ROUTE_LINE = re.compile(
    r"抓取通路\s*[：:]\s*接口\s*(?P<api>\d+)\s*集\s*·\s*分集页\s*(?P<http>\d+)\s*集\s*·\s*"
    r"iframe\s*(?P<iframe>\d+)\s*集\s*·\s*逐集导航\s*(?P<navigate>\d+)\s*集"
)
IFRAME_LINE = re.compile(
    r"iframe 统计\s*[：:]\s*批次\s*(?P<batches>\d+)\s*·\s*注入\s*(?P<injected>\d+)\s*·\s*"
    r"命中\s*(?P<hit>\d+)\s*·\s*未命中\s*(?P<miss>\d+)"
)
PLAYMODE_LINE = re.compile(r"播放形态\s*[：:]\s*(?P<mode>.+)$")


@dataclass
class SiteSnapshot:
    """一站的报告快照，字段全部来自报告文本。"""

    sid: str = ""
    name: str = ""
    status: str = "?"
    total: int = -1
    links: int = -1
    triplets: int = -1
    route: dict[str, int] = field(default_factory=dict)
    iframe: dict[str, int] = field(default_factory=dict)
    play_mode: str = ""

    def signature(self, strict_iframe: bool) -> tuple:
        """可比对指纹：状态 + 集数 + 映射 + 三段式 + 通路（+ 可选 iframe 细节）。"""
        sig = (self.status, self.total, self.links, self.triplets,
               self.route.get("api", -1), self.route.get("http", -1),
               self.route.get("iframe", -1), self.route.get("navigate", -1))
        if strict_iframe:
            sig += (self.iframe.get("batches", -1), self.iframe.get("injected", -1),
                    self.iframe.get("hit", -1), self.iframe.get("miss", -1))
        return sig


def parse_report(path: Path) -> dict[str, SiteSnapshot]:
    """解析报告文本 → {站点 id: 快照}。找不到站点块抛 ValueError。"""
    text = path.read_text(encoding="utf-8", errors="replace")
    sites: dict[str, SiteSnapshot] = {}
    cur: SiteSnapshot | None = None
    for raw in text.splitlines():
        line = raw.rstrip()
        head = SITE_HEAD.match(line)
        if head:
            cur = SiteSnapshot(sid=head.group("sid"), name=head.group("name"),
                               status=head.group("status"))
            sites[cur.sid] = cur
            continue
        if cur is None:
            continue
        m = TOTAL_LINE.search(line)
        if m:
            cur.total = int(m.group("total"))
            continue
        m = COUNT_LINE.search(line)
        if m:
            if m.group("label") == "链接映射":
                cur.links = int(m.group("n"))
            else:
                cur.triplets = int(m.group("n"))
            continue
        m = ROUTE_LINE.search(line)
        if m:
            cur.route = {k: int(m.group(k)) for k in ("api", "http", "iframe", "navigate")}
            continue
        m = IFRAME_LINE.search(line)
        if m:
            cur.iframe = {k: int(m.group(k)) for k in ("batches", "injected", "hit", "miss")}
            continue
        m = PLAYMODE_LINE.search(line)
        if m:
            cur.play_mode = m.group("mode").strip()
    if not sites:
        raise ValueError(f"报告里没有识别到任何站点块：{path}")
    return sites


def fmt_iframe(s: SiteSnapshot) -> str:
    """iframe 明细：批次/注入/命中/未命中（未命中即注入后未返回流，等价于超时）。"""
    if not s.iframe:
        return "-"
    return (f"{s.iframe.get('batches', 0)}b/{s.iframe.get('injected', 0)}i/"
            f"{s.iframe.get('hit', 0)}h/{s.iframe.get('miss', 0)}t")


def fmt_route(s: SiteSnapshot) -> str:
    """通路：接(接口)/页(分集页)/框(iframe)/逐(逐集导航)。"""
    r = s.route
    if not r:
        return "-"
    return f"{r.get('api', 0)}/{r.get('http', 0)}/{r.get('iframe', 0)}/{r.get('navigate', 0)}"


def compare(a: dict[str, SiteSnapshot], b: dict[str, SiteSnapshot],
            strict_iframe: bool) -> tuple[list[str], list[str]]:
    """返回 (不一致项描述, 站序 id)。缺失站点也算不一致。"""
    order = list(a.keys()) + [k for k in b.keys() if k not in a]
    diffs: list[str] = []
    for sid in order:
        sa, sb = a.get(sid), b.get(sid)
        if sa is None or sb is None:
            diffs.append(f"{sid}: 只在一份报告里出现（{'all1' if sa else 'all2'}）")
            continue
        if sa.signature(strict_iframe) != sb.signature(strict_iframe):
            diffs.append(
                f"{sid}: 不一致 "
                f"[1] {sa.status}/集{sa.total}/映{sa.links}/三{sa.triplets}/路{fmt_route(sa)}/框{fmt_iframe(sa)} "
                f"[2] {sb.status}/集{sb.total}/映{sb.links}/三{sb.triplets}/路{fmt_route(sb)}/框{fmt_iframe(sb)}"
            )
    return diffs, order


def main() -> int:
    ap = argparse.ArgumentParser(description="两轮全量报告逐站对比")
    ap.add_argument("run1", help="第一轮报告路径")
    ap.add_argument("run2", help="第二轮报告路径")
    ap.add_argument("--json", action="store_true", help="输出 JSON（机器可读）")
    ap.add_argument("--strict-iframe", action="store_true",
                    help="iframe 批次/注入/命中/超时 也要求完全一致")
    ap.add_argument("--min-pass", type=int, default=4, help="要求的 PASS 站数下限（默认 4）")
    args = ap.parse_args()

    try:
        sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    except Exception:  # noqa: BLE001 - 老终端不支持 reconfigure 不是错误
        pass

    p1, p2 = Path(args.run1), Path(args.run2)
    for p in (p1, p2):
        if not p.exists():
            print(f"[错误] 报告不存在：{p}", file=sys.stderr)
            return 2
    try:
        a, b = parse_report(p1), parse_report(p2)
    except ValueError as e:
        print(f"[错误] {e}", file=sys.stderr)
        return 2

    diffs, order = compare(a, b, args.strict_iframe)
    pass1 = sum(1 for s in a.values() if s.status == "PASS")
    pass2 = sum(1 for s in b.values() if s.status == "PASS")

    if args.json:
        payload = {
            "run1": str(p1), "run2": str(p2),
            "pass": {"run1": pass1, "run2": pass2, "sites": len(order)},
            "stable": not diffs,
            "strict_iframe": args.strict_iframe,
            "sites": [
                {
                    "sid": sid,
                    "run1": {"status": a[sid].status, "total": a[sid].total,
                             "links": a[sid].links, "triplets": a[sid].triplets,
                             "route": a[sid].route, "iframe": a[sid].iframe,
                             "play_mode": a[sid].play_mode} if sid in a else None,
                    "run2": {"status": b[sid].status, "total": b[sid].total,
                             "links": b[sid].links, "triplets": b[sid].triplets,
                             "route": b[sid].route, "iframe": b[sid].iframe,
                             "play_mode": b[sid].play_mode} if sid in b else None,
                }
                for sid in order
            ],
            "diffs": diffs,
        }
        print(json.dumps(payload, ensure_ascii=False, indent=2))
        return 0 if (not diffs and min(pass1, pass2) >= args.min_pass) else 1

    width = max(len(s) for s in order) if order else 6
    print(f"对比：{p1.name}  vs  {p2.name}")
    print(f"{'站点':<{width}}  {'状态':<10}  {'集数':>4}  {'映射':>4}  {'三段式':>5}  "
          f"{'通路(接/页/框/逐)':<16}  {'iframe(批/注/命/超)':<20}")
    print("-" * (width + 78))
    for sid in order:
        sa, sb = a.get(sid), b.get(sid)
        if sa is None or sb is None:
            print(f"{sid:<{width}}  {'(缺失)':<10}")
            continue
        same = sa.signature(True) == sb.signature(True)
        mark = "  " if same else " ≠"
        st = sa.status if sa.status == sb.status else f"{sa.status}→{sb.status}"
        print(f"{sid:<{width}}  {st:<10}  {sa.total:>4}  {sa.links:>4}  {sa.triplets:>5}  "
              f"{fmt_route(sa):<16}  {fmt_iframe(sa):<20}{mark}")
        if not same:
            print(f"{'':<{width}}  ↳ 第二轮：{sb.status} 集{sb.total} 映{sb.links} 三{sb.triplets} "
                  f"路{fmt_route(sb)} 框{fmt_iframe(sb)}")
    print("-" * (width + 78))
    print(f"PASS：{p1.name}={pass1}/{len(a)}   {p2.name}={pass2}/{len(b)}   "
          f"要求 ≥{args.min_pass}")
    if diffs:
        print(f"\n不一致 {len(diffs)} 处：")
        for d in diffs:
            print(f"  · {d}")
        print("\n结论：两轮**不稳定**，需排查跨站状态残留。")
        return 1
    print("\n结论：两轮逐站一致" + ("（含 iframe 明细）" if args.strict_iframe else "") + "。")
    return 0 if min(pass1, pass2) >= args.min_pass else 1


if __name__ == "__main__":
    sys.exit(main())
