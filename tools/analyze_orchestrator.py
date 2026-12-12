#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""一键分析编排器（Python · MCP 全自动管线）。

为什么重写：
  旧版把「域名池」当成静态配置的副本，站点换域名/子域失效后整站直接判 0 集；
  分集抓取只走一条通路（页面 iframe），SPA 站（2048）与「接口里才给流」的站
  （橙果/黄瓜）必然抓不全。本版把两件事分开做对：

  1. 域名池 = **动态**：每次访问站点前先搜集候选域名（静态配置 + 脚本头部 @match
     元数据 + 站点首页真实外链），再并发探测可达性（可达、非错误页、品牌对得上），
     把 available/checked_at 写回 tools/domain_pool.json，主域名失败按池顺序切换。
  2. 集数与流分开取，三条通路并行：
       A 接口直取   —— 用 performance 资源表发现页面真正调的 JSON 接口，HTTP 重放，
                       从返回的 JSON 里挖出「集号 → 播放地址」（2048 就是这条）。
       B 分集页直取 —— 站内并发 HTTP 拉每个分集页，从 HTML/内联 JSON 里挖 m3u8
                       （橙果的 Nuxt payload 里直接有 source_url）。
       C 浏览器嗅探 —— CDP 网络层：页内并发 iframe 批量加载分集页，播放器自己发流请求，
                       拿到的是**带完整请求头的真实流地址**（黄瓜/黄果/黄桃一族）。
     三条路的结果按「集号」合并，浏览器捕获的优先（请求头最全），其余用页面 Referer 补齐。

三项验收（不达标就换域名/换通路重试，仍不达标明确标 FAIL 并写清缺口）：
  ① 总集数 > 0 且与分集链接自洽；② 集号 → 分集页映射覆盖 1..总集数；
  ③ 每集一条三段式 name#url#full-request，且把报告里的请求头原样发出能拿到 #EXTM3U。

一段式约定：三段式第三段是请求头块，头与头之间用**字面量 \\n**（反斜杠+n），
与程序现有队列解析一致。不读取/不注入/不执行任何油猴脚本逻辑，只用其数据样例格式。

用法：
    python tools/analyze_orchestrator.py --all
    python tools/analyze_orchestrator.py --site huangguo
    python tools/analyze_orchestrator.py --url https://hgaihub.com/video/12608/ep-2/
    python tools/analyze_orchestrator.py --all --no-analyze      # 只做域名池+集数+映射
    python tools/analyze_orchestrator.py --rebuild-pool          # 只重建域名池缓存

--seed（直接指定剧集页，跳过「从首页挑一部剧」）：
    python tools/analyze_orchestrator.py --site mama --seed https://mamatest.shop/drama/kong-jie-wang-jing/ep-3/
    python tools/analyze_orchestrator.py --seed aibyq=https://aibyq.cc/detail/123/ \
                                       --seed 91crdj=https://91crdj.com/xxx/ep-5/
    # 只给 --seed 不给 --site/--all 时，就按给定顺序跑这些站
    # 指定后该站**不再回首页挑剧**（首页没有剧集入口 / JS 门 / Flutter 画布的站靠它才能无人值守跑完）
默认报告：tools/analysis_report.txt（--out 可改）
"""
from __future__ import annotations

import argparse
import concurrent.futures as futures
import html as html_lib
import json
import os
import re
import ssl
import sys
import time
import urllib.error
import urllib.parse
import urllib.request
from dataclasses import dataclass, field
from pathlib import Path

HERE = Path(__file__).resolve().parent
ROOT = HERE.parent
CONFIG_DIR = ROOT / "browser-extension" / "config"
PROFILES = CONFIG_DIR / "site-profiles.json"
POOL_CACHE = HERE / "domain_pool.json"
DEFAULT_OUT = HERE / "analysis_report.txt"
LOCK_PATH = HERE / ".orchestrator.lock"   # 单实例闸门：同一时刻只允许一个编排器驱动浏览器
MCP_URL = os.environ.get("M3U8DL_MCP_URL", "http://127.0.0.1:18924/mcp")

# 三段式数据契约（数据格式来自油猴脚本最终样例，不含任何实现逻辑）
SEP = "#"
HEADER_JOIN = "\\n"

UA = ("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 "
      "(KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36")

# 种子页：只当「入口」，域名会被域名池改写；路径不对时会自动从站点首页挑一个真实剧集页。
SEEDS: dict[str, str] = {
    "huangtao": "https://aihuangdou.com/video/37962/",
    "huangguo": "https://huangguoai.com/video/117/",
    "huanggua": "https://hgaihub.com/video/924/ep-2/",
    "yeguo": "https://yeguodj.com/drama/video/5/ep-2/",
    "youzi": "https://yzdju.cc/dramas/zhang-ruonan-and-her-sisters/season-1/episode-13/",
    "2048": "https://2048ai.vip/media/short-dramas/355/episodes/1",
    "chengguo": "https://chengguodj.com/",
}

# 域名发现时要排除的第三方主机（统计/广告/图床/社交），否则会把 CDN 当备用域名
HOST_DENY = {
    "googletagmanager.com", "google-analytics.com", "cloudflareinsights.com", "t.me",
    "telegram.me", "x.com", "twitter.com", "facebook.com", "doubleclick.net",
    "google.com", "gstatic.com", "jsdelivr.net", "unpkg.com", "bdstatic.com",
    "cpro.baidu.com", "hm.baidu.com", "cnzz.com", "51.la", "umeng.com",
}

# 接口重放时要排除的噪声接口（广告/埋点/评论），这些永远不会给播放地址
API_NOISE = re.compile(r"(analytics|track|tracking|event|rule|ad-|/ad/|ads|sdk|promotion|"
                       r"comment|danmaku|follow|collect|categories|menus|settings|config|"
                       r"cover|image|favicon|\.png|\.jpe?g|\.webp|\.gif|\.css|\.js|\.svg|\.woff)",
                      re.I)

INVALID_PAGE_RE = re.compile(r"(页面未找到|页面不存在|404\s*Not\s*Found|出错了|无法访问|"
                             r"已删除|not\s*found)", re.I)


# ================================================================ 基础工具
class HttpError(RuntimeError):
    """HTTP 取页失败（带可读原因，报告里要写清『为什么』）。"""


def _build_opener() -> urllib.request.OpenerDirector:
    """直连 opener。

    WebView2 是直连的，而本机 shell 带了 http_proxy（会把镜像站全挡成 502），
    所以站点抓取必须显式绕开环境代理，否则 Python 侧与浏览器侧看到的世界不一致。
    """
    return urllib.request.build_opener(urllib.request.ProxyHandler({}))


OPENER = _build_opener()
SSL_VERIFIED = ssl.create_default_context()
SSL_LAX = ssl.create_default_context()
SSL_LAX.check_hostname = False
SSL_LAX.verify_mode = ssl.CERT_NONE


class Http:
    """站内并发抓取用的极简 HTTP 客户端（标准库，无第三方依赖）。

    很多镜像站证书链是坏的（www.yeguodj.com 证书与域名不匹配），但浏览器能开；
    因此证书错误时自动降级一次并把过程记进 note，既不静默也不中断。
    """

    def __init__(self, timeout: float = 20.0):
        self.timeout = timeout
        self.lax_hosts: set[str] = set()

    def get(self, url: str, referer: str = "", timeout: float | None = None,
            extra: dict[str, str] | None = None) -> tuple[int, str]:
        headers = {
            "User-Agent": UA,
            "Accept": "text/html,application/xhtml+xml,application/json;q=0.9,*/*;q=0.8",
            "Accept-Language": "zh-CN,zh;q=0.9",
            "Accept-Encoding": "identity",
        }
        if referer:
            headers["Referer"] = referer
            parsed = urllib.parse.urlparse(referer)
            if parsed.netloc:
                headers.setdefault("Origin", f"{parsed.scheme}://{parsed.netloc}")
        if extra:
            headers.update(extra)
        req = urllib.request.Request(url, headers=headers)
        host = urllib.parse.urlparse(url).hostname or ""
        ctx = SSL_LAX if host in self.lax_hosts else SSL_VERIFIED
        try:
            return self._open(req, timeout, ctx)
        except HttpError as e:
            # urllib 会把 TLS 失败包进 URLError 再抛出来，所以这里按消息识别：
            # 野果的 www.yeguodj.com 证书就是给 yeguodj.com 签的，必须降级重试，
            # 否则「接口直取」连不上，整站只能靠浏览器通路。
            if ctx is not SSL_LAX and re.search(r"SSL|CERTIFICATE", str(e), re.I):
                self.lax_hosts.add(host)
                return self._open(req, timeout, SSL_LAX)
            raise
        except ssl.SSLError as e:
            if ctx is SSL_LAX:
                raise HttpError(f"TLS 失败：{e}") from e
            self.lax_hosts.add(host)
            return self._open(req, timeout, SSL_LAX)

    def _open(self, req: urllib.request.Request, timeout: float | None,
              ctx: ssl.SSLContext) -> tuple[int, str]:
        try:
            with OPENER.open(req, timeout=timeout or self.timeout) as r:
                raw = r.read()
                charset = "utf-8"
                ctype = r.headers.get("Content-Type", "")
                m = re.search(r"charset=([\w-]+)", ctype, re.I)
                if m:
                    charset = m.group(1)
                try:
                    text = raw.decode(charset, "replace")
                except LookupError:
                    text = raw.decode("utf-8", "replace")
                return r.status, text
        except urllib.error.HTTPError as e:
            body = ""
            try:
                body = e.read().decode("utf-8", "replace")[:400]
            except Exception:  # noqa: BLE001 - 读错误体失败不影响状态判断
                pass
            raise HttpError(f"HTTP {e.code} · {body[:120]}") from e
        except urllib.error.URLError as e:
            raise HttpError(f"连不上：{e.reason}") from e
        except ssl.SSLError as e:
            raise
        except Exception as e:  # noqa: BLE001 - 兜底，避免单页异常打断并发池
            raise HttpError(f"{type(e).__name__}: {e}") from e


# ================================================================ MCP 客户端
class McpError(RuntimeError):
    """MCP 层错误，消息面向使用者（含怎么修）。"""


class Mcp:
    """内置 MCP 调试服务的自动接入：握手 → 工具清单 → 调用。"""

    REQUIRED = ("navigate", "open_browser", "probe_page", "eval_dom", "list_media", "clear_media")

    def __init__(self, url: str = MCP_URL):
        self.url = url
        self.server: dict = {}
        self.tools: list[str] = []

    def _rpc(self, method: str, params: dict | None = None, timeout: float = 120.0) -> dict:
        body = json.dumps({"jsonrpc": "2.0", "id": 1, "method": method,
                           "params": params or {}}).encode("utf-8")
        req = urllib.request.Request(
            self.url, data=body, method="POST",
            headers={"Content-Type": "application/json",
                     "Accept": "application/json, text/event-stream",
                     "MCP-Protocol-Version": "2025-06-18"})
        try:
            with OPENER.open(req, timeout=timeout) as r:
                raw = r.read().decode("utf-8", "replace")
        except urllib.error.URLError as e:
            raise McpError(
                f"连不上 MCP 服务 {self.url}：{e.reason}。\n"
                f"  请确认：① M3U8DL.exe 已启动（M3U8DL/bin/Release/net10.0-windows）；"
                f"② settings.json 里 mcpEnabled=true 且 mcpPort 与本地址一致；"
                f"③ 18924 没有被其它进程占用。") from e
        if not raw.strip():
            return {}
        try:
            data = json.loads(raw)
        except json.JSONDecodeError as e:
            raise McpError(f"MCP 返回非 JSON（前 200 字符）：{raw[:200]}") from e
        if "error" in data:
            err = data["error"]
            raise McpError(f"MCP 错误 {err.get('code')}: {err.get('message')}")
        return data.get("result", {})

    def handshake(self) -> dict:
        """启动即握手：initialize → ping → tools/list，缺工具就明确报错。"""
        init = self._rpc("initialize", {
            "protocolVersion": "2025-06-18",
            "capabilities": {},
            "clientInfo": {"name": "analyze-orchestrator", "version": "2.0"}})
        self.server = init.get("serverInfo", {}) or {}
        self._rpc("ping")
        tools = self._rpc("tools/list").get("tools", [])
        self.tools = [t.get("name", "") for t in tools]
        missing = [t for t in self.REQUIRED if t not in self.tools]
        if missing:
            raise McpError(f"MCP 缺少必需工具：{', '.join(missing)}（程序版本过旧？）")
        return {"server": self.server, "tools": self.tools}

    def call(self, name: str, args: dict | None = None, timeout: float = 120.0) -> str:
        result = self._rpc("tools/call", {"name": name, "arguments": args or {}}, timeout)
        parts = [i.get("text", "") for i in (result.get("content") or [])
                 if i.get("type") == "text"]
        return "\n".join(parts)

    def call_json(self, name: str, args: dict | None = None, timeout: float = 120.0):
        txt = self.call(name, args, timeout)
        try:
            return json.loads(txt)
        except (json.JSONDecodeError, TypeError):
            return {"_raw": txt}

    def evaluate(self, js: str):
        """执行只读探测表达式；返回值可能是 JSON 字符串的二次编码，这里统一解一层。"""
        raw = self.call("eval_dom", {"expression": js}).strip()
        try:
            val = json.loads(raw)
        except (json.JSONDecodeError, TypeError):
            return raw
        if isinstance(val, str):
            try:
                return json.loads(val)
            except (json.JSONDecodeError, TypeError):
                return val
        return val


# ================================================================ 站点元数据
@dataclass
class SiteMeta:
    """site-profiles.json 里与抓取相关的字段（广告规则与本编排器无关，不读）。"""
    sid: str
    name: str
    hosts: list[str]
    script: str = ""
    detail_route: str = ""
    episode_route: str = ""
    episode_selector: str = ""
    ep_start: bool = False
    concurrency: int = 3
    settle_ms: int = 800
    episode_timeout_ms: int = 20000
    strategy: str = ""
    note: str = ""

    @property
    def brand(self) -> str:
        """品牌词：用来判断一个候选域名是不是「同一家站」（避免把镜像联盟的别名站算进来）。"""
        return re.sub(r"(短剧|魔改|原创|影视|剧场)", "", self.name).strip() or self.name


def load_sites() -> dict[str, SiteMeta]:
    raw = json.loads(PROFILES.read_text(encoding="utf-8-sig"))
    defaults = raw.get("defaults", {})
    out: dict[str, SiteMeta] = {}
    for s in raw.get("sites", []):
        crawl = s.get("crawl") or {}
        out[s["id"]] = SiteMeta(
            sid=s["id"],
            name=s.get("name", s["id"]),
            hosts=[h.lower() for h in s.get("hosts", [])],
            script=s.get("script", "") or "",
            detail_route=s.get("detailRoute", "") or "",
            episode_route=s.get("episodeRoute", "") or "",
            episode_selector=s.get("episodeSelector", "") or "",
            ep_start=bool(s.get("epStart", defaults.get("epStart", False))),
            concurrency=int(crawl.get("concurrency", defaults.get("concurrency", 3))),
            settle_ms=int(crawl.get("settleMs", defaults.get("settleMs", 800))),
            episode_timeout_ms=int(crawl.get("episodeTimeoutMs",
                                             defaults.get("episodeTimeoutMs", 20000))),
            strategy=s.get("strategy", ""),
            note=s.get("note", ""),
        )
    return out


# 剧情词：区分「同一品牌的短剧站」与「同前缀的吃瓜 / 图搜站」（57cg9 / 17sou.me 就栽在这）
DRAMA_HINT_RE = re.compile(r"(短剧|剧集|追剧|剧场|选集|第\s*\d+\s*[集话])")

# ================================================================ 域名池
class DomainPool:
    """站点域名池：搜集候选 → 并发探测 → 缓存 available / checked_at。

    为什么要动态：短剧镜像站的主域（a.hgaihub.com / a.yeguodj.com）随时会失效，
    而站点首页/footer 上永远挂着当前可用的新域名。只看静态配置必然整站抓空。
    """

    PROBE_TIMEOUT = 12.0   # CF 首包经常 10s+：8s 会把好域名判成超时，镜像反而顶上来

    def __init__(self, http: Http, sites: dict[str, SiteMeta]):
        self.http = http
        self.sites = sites
        self.data: dict[str, dict] = {}
        self.loaded_from_cache = False

    # ---------------------------------------------------------- 缓存读写
    def load(self) -> None:
        if POOL_CACHE.exists():
            try:
                self.data = json.loads(POOL_CACHE.read_text(encoding="utf-8"))
                self.loaded_from_cache = True
                return
            except (OSError, json.JSONDecodeError):
                self.data = {}
        self.data = {}

    def save(self) -> None:
        try:
            POOL_CACHE.write_text(json.dumps(self.data, ensure_ascii=False, indent=2),
                                  encoding="utf-8")
        except OSError as e:  # 缓存写不进去不该毁掉本次结果
            print(f"[warn] 域名池缓存写入失败：{e}")

    # ---------------------------------------------------------- 候选搜集
    @staticmethod
    def _hosts_from_script_header(path: Path) -> list[str]:
        """只读脚本头部的 @match/@connect 域名元数据（不读取任何实现逻辑）。"""
        hosts: set[str] = set()
        try:
            head = path.read_text(encoding="utf-8", errors="replace")[:6000]
        except OSError:
            return []
        for line in head.splitlines():
            s = line.strip()
            if not s.startswith("//") or ("@match" not in s and "@connect" not in s):
                continue
            for m in re.finditer(r"(?:https?:|\*)?//([^\s/*]+)", s):
                h = m.group(1).strip().lstrip("*.")
                if "." in h and not h.startswith("{"):
                    hosts.add(h.lower())
        return sorted(hosts)

    @staticmethod
    def _hosts_from_html(html: str) -> list[str]:
        """从站点首页里挑「同族」外链域名：只看 href/action，不碰 JS 字符串。"""
        hosts: set[str] = set()
        for m in re.finditer(r'(?:href|action)\s*=\s*["\'](?:https?:)?//([a-z0-9.\-]+\.[a-z]{2,10})',
                             html, re.I):
            hosts.add(m.group(1).lower())
        return sorted(hosts)

    def _candidates(self, meta: SiteMeta) -> list[str]:
        """候选域名 = 静态配置 ∪ 脚本头域名 ∪ 缓存里发现过的 ∪ 首页真实外链。"""
        cands: list[str] = list(meta.hosts)
        cached = self.data.get(meta.sid, {})
        for h in cached.get("discovered", []) or []:
            cands.append(h)
        if meta.script:
            sp = CONFIG_DIR / meta.script
            if sp.exists():
                cands.extend(self._hosts_from_script_header(sp))
        # 首页外链：只用当前已知可用的主机去探，避免对死域名发请求
        for base in list(cands)[:4]:
            try:
                _, html = self.http.get(f"https://{base}/", timeout=self.PROBE_TIMEOUT)
            except HttpError:
                continue
            for h in self._hosts_from_html(html):
                if any(h == d or h.endswith("." + d) for d in HOST_DENY):
                    continue
                cands.append(h)
            break  # 首页只要能取到一份就够了，全站域名通常挂在 footer
        seen, ordered = set(), []
        for h in cands:
            h = h.lower().strip()
            if not h or h in seen or any(h == d or h.endswith("." + d) for d in HOST_DENY):
                continue
            seen.add(h)
            ordered.append(h)
        return ordered

    # ---------------------------------------------------------- 可达性探测
    def _probe(self, host: str, meta: SiteMeta) -> dict:
        """探一个域名：能开、不是错误页、品牌对得上（或有分集链接）。"""
        detail = {"host": host, "ok": False, "status": 0, "title": "", "reason": ""}
        for scheme in ("https", "http"):
            url = f"{scheme}://{host}/"
            try:
                status, html = self.http.get(url, timeout=self.PROBE_TIMEOUT)
            except HttpError as e:
                detail["reason"] = str(e)[:120]
                continue
            detail["status"] = status
            m = re.search(r"<title[^>]*>(.*?)</title>", html, re.S | re.I)
            title = re.sub(r"\s+", " ", m.group(1)).strip() if m else ""
            detail["title"] = title[:60]
            if status >= 400:
                detail["reason"] = f"HTTP {status}"
                return detail
            if INVALID_PAGE_RE.search(title):
                detail["reason"] = f"错误页：{title[:20]}"
                return detail
            route_prefix = self._route_prefix(meta) or ""
            link_ok = bool(route_prefix) and route_prefix in html
            configured = host.lower() in {h.lower() for h in meta.hosts}
            brand = meta.brand or ""
            # 品牌词只认标题：正文里随便一句「57」不算同站（吃瓜站正文里全是短剧词）
            brand_in_title = bool(brand) and brand in title
            title_drama = bool(DRAMA_HINT_RE.search(title))
            # 配置内的域名放宽（站方改名是常态，形态对得上就认）；
            # 外链发现的域名必须品牌 + 剧情双证据，否则广告站会挤进可用列表。
            ok = (configured and link_ok) or (brand_in_title and (title_drama or link_ok))
            if ok:
                detail["ok"] = True
                detail["reason"] = "可达" + ("·品牌匹配" if brand_in_title else "·分集链接匹配")
                return detail
            detail["reason"] = (f"品牌不符（title={title[:24] or '空'}）"
                                if not brand_in_title else "品牌同前缀但不像同一站（无剧情特征）")
            return detail
        return detail

    @staticmethod
    def _route_prefix(meta: SiteMeta) -> str:
        """从配置的分集/详情模板里取出「到 {id} 为止」的路径前缀，用于判定是否同剧。"""
        for tpl in (meta.episode_route, meta.detail_route):
            slot = series_slot(tpl)
            if not slot:
                continue
            i = tpl.find(slot)
            if i > 0:
                return tpl[: i + len(slot)].replace(slot, "")
        return ""

    def refresh(self, meta: SiteMeta, concurrency: int = 8) -> dict:
        """刷新该站域名池：候选全量探测，写 available/checked_at 后落盘。"""
        cands = self._candidates(meta)
        if not cands:
            self.data[meta.sid] = {"name": meta.name, "hosts": [], "available": [],
                                   "checked_at": time.strftime("%Y-%m-%d %H:%M:%S"),
                                   "discovered": [], "probe": []}
            return self.data[meta.sid]
        workers = max(2, min(concurrency, len(cands)))
        with futures.ThreadPoolExecutor(max_workers=workers) as ex:
            probes = list(ex.map(lambda h: self._probe(h, meta), cands))
        # 顺序保持静态配置优先（官方域名优先于镜像），可用域名排在前面
        configured = [h for h in meta.hosts if any(p["host"] == h for p in probes)]
        others = [p["host"] for p in probes if p["host"] not in configured]
        order = {h: i for i, h in enumerate(configured + others)}
        probes.sort(key=lambda p: (0 if p["ok"] else 1, order.get(p["host"], 999)))
        entry = {
            "name": meta.name,
            "brand": meta.brand,
            "config_hosts": meta.hosts,
            "hosts": [p["host"] for p in probes],
            "available": [p["host"] for p in probes if p["ok"]],
            "checked_at": time.strftime("%Y-%m-%d %H:%M:%S"),
            "discovered": [h for h in others if h not in meta.hosts],
            "probe": probes,
        }
        self.data[meta.sid] = entry
        return entry

    def ordered_hosts(self, meta: SiteMeta) -> list[str]:
        """可用域名优先（按池顺序），其后是未通过探测的域名（仍给一次机会）。"""
        entry = self.data.get(meta.sid, {})
        avail = [h for h in entry.get("available", [])]
        rest = [h for h in entry.get("hosts", []) if h not in avail]
        return avail + rest or list(meta.hosts)


# ================================================================ 页面解析（纯函数）
EP_PATTERNS = (
    re.compile(r"第\s*(\d{1,4})\s*[集话話期]"),
    re.compile(r"[?&/](?:episodes?|ep|e|vindex|chapter)[-_=\s/]?(\d{1,4})(?=[/?#&\s]|$)", re.I),
    re.compile(r"[-_/]ep[-_]?(\d{1,4})(?=[/?#&]|$)", re.I),
    re.compile(r"/(\d{1,4})/?(?:[?#]|$)"),
)


def ep_from(text: str) -> int:
    """从文字或地址里推断集号；认不出返回 0（0 表示『这段信息里没有集号』）。"""
    s = str(text or "")
    for pat in EP_PATTERNS:
        m = pat.search(s)
        if m:
            val = int(m.group(1))
            if 0 < val <= 9999:
                return val
    return 0


def extract_m3u8(text: str) -> list[str]:
    """从 HTML / 内联 JSON / 接口响应里挖 m3u8（兼容 \\/ 与 \\u002F 转义）。

    必须做 HTML 实体解码：HTML 里的地址是 &amp;time=0&amp;v=3，
    不解码就带着 &amp; 去请求，CDN 一律回 400（黄瓜就是这么被判成取流失败的）。
    """
    if not text:
        return []
    t = html_lib.unescape(text)
    t = (t.replace("\\u002F", "/").replace("\\u002f", "/")
         .replace("\\/", "/").replace("\\u0026", "&"))
    hits = re.findall(r'https?://[^\s"\'<>\\]+?\.m3u8[^\s"\'<>\\]*', t)
    if not hits:  # 相对路径兜底：按页面地址补全
        rel = re.findall(r'["\'](/[^\s"\'<>]+?\.m3u8[^\s"\'<>]*)["\']', t)
        hits = rel
    seen, out = set(), []
    for h in hits:
        h = h.strip().rstrip("',;)")
        if h and h not in seen:
            seen.add(h)
            out.append(h)
    return out


TOTAL_TEXT_PATTERNS = (
    re.compile(r"更新(?:至|到)\s*第?\s*(\d{1,4})\s*[集话話期]"),
    re.compile(r"全\s*(\d{1,4})\s*[集话話期]"),
    re.compile(r"共\s*(\d{1,4})\s*[集话話期]"),
)
TOTAL_JSON_KEYS = ("episodeCount", "episode_count", "totalEpisodes", "total_episodes",
                   "episodeTotal", "total_serial", "totalEpisode", "total")


def detect_total_from_html(html: str) -> int:
    """从 HTML 里读总集数：data-total 优先，其次「更新至/全/共 N 集」。"""
    if not html:
        return 0
    vals: list[int] = []
    for m in re.finditer(r'data-total\s*=\s*["\']?(\d{1,4})', html):
        v = int(m.group(1))
        if 0 < v <= 500:
            vals.append(v)
    if vals:
        return max(vals)
    # 结构化数据/内联 JSON 的声明集数（野果的详情页 ld+json 里有 numberOfEpisodes，
    # 未登录也看得到；比「全N集」这种文字启发可靠得多）
    for m in re.finditer(r'"(?:numberOfEpisodes|episodeCount|episode_count|totalEpisodes)"'
                         r'\s*:\s*"?(\d{1,4})', html):
        v = int(m.group(1))
        if 1 < v <= 500:
            return v
    text = re.sub(r"<[^>]+>", " ", html)
    text = re.sub(r"\s+", " ", text)
    cands: list[int] = []
    for pat in TOTAL_TEXT_PATTERNS:
        for m in pat.finditer(text):
            v = int(m.group(1))
            if 0 < v <= 500:
                cands.append(v)
    # 页面里推荐位会有很多「全N集」，本剧的 N 一定也出现在这些里；取最小值更接近本剧
    return min(cands) if cands else 0


def detect_total_from_json(obj) -> int:
    """从接口 JSON 里读总集数（键名各站不同，统一扫一遍）。

    推荐位/关联剧的子节点必须跳过：2048 的 `?productId=1` 明明写 6 集，
    但同一个响应里 related 列表的某一项声明 8 集，把总集数撑成了 8（与页面「共 6 集」矛盾）。
    """
    best = 0
    skip = ("related", "recommend", "hot", "similar", "guess", "other", "suggest",
            "rank", "like", "popular", "trending")

    def walk(node):
        nonlocal best
        if isinstance(node, dict):
            for k, v in node.items():
                if str(k).lower().startswith(skip):
                    continue
                if k in TOTAL_JSON_KEYS and isinstance(v, (int, float)) and 0 < v <= 500:
                    best = max(best, int(v))
                walk(v)
        elif isinstance(node, list):
            for v in node:
                walk(v)

    walk(obj)
    return best


def seed_is_ep1(seed: str, prefix: str) -> bool:
    """种子页本身是否就是第 1 集（地址停在「剧集根路径」，没有集号段）。

    为什么必须单独判：黄果的种子页 https://huangguoai.com/video/117/ 里
    那个 117 是**剧 ID**，ep_from() 会把它当成第 117 集，于是总集数被撑到 117、
    还要白校验 204 个候选分集页。剧集根路径 = 第 1 集，集号必须固定为 1。
    """
    if not prefix:
        return False
    path = urllib.parse.urlparse(seed).path.rstrip("/")
    return path == prefix.rstrip("/")


def same_page(a: str, b: str) -> bool:
    """粗判两个地址是否同一页（忽略结尾斜杠）。"""
    return a.rstrip("/") == b.rstrip("/")


def detect_total_from_text(text: str) -> int:
    """从**浏览器渲染后的正文**读总集数（SPA 站的「共 6 集」只在 DOM 里，源码里没有）。"""
    if not text:
        return 0
    flat = re.sub(r"\s+", " ", text)
    cands: list[int] = []
    for pat in TOTAL_TEXT_PATTERNS:
        for m in pat.finditer(flat):
            v = int(m.group(1))
            if 0 < v <= 500:
                cands.append(v)
    return min(cands) if cands else 0


def _ep_list_note(label: str, eps: list[int]) -> str:
    """缺口说明：条数和列表必须一一对应，且**集号要打全**（旧版截断到 12 个，读数和条数对不上）。"""
    lst = sorted({int(e) for e in eps})
    return f"{label} {len(lst)} 集 [{'、'.join(str(e) for e in lst)}]"


def detect_episode_list_len(obj) -> int:
    """从接口 JSON 里找「选集数组」的长度（本剧自己的分集列表）。

    为什么它比「声明集数」可靠：2048 的 `?productId=1` 返回 episodes 数组正好 6 项
    （页面上「共 6 集」也是 6），而 related 接口声明 8 集是别的剧。
    数组长度是本剧选集容器的客观大小，推荐位再声明什么都影响不到它。
    """
    ep_keys = ("ep_num", "epNum", "episodeNo", "episode_no", "episodeNumber",
               "episode", "ep", "number", "serial", "index")
    best = 0

    def walk(node, depth=0):
        nonlocal best
        if depth > 6:
            return
        if isinstance(node, dict):
            skip = ("related", "recommend", "hot", "similar", "guess", "other", "suggest", "rank")
            for k, v in node.items():
                if str(k).lower().startswith(skip):
                    continue
                walk(v, depth + 1)
        elif isinstance(node, list):
            if 2 <= len(node) <= 500:
                hits = 0
                for item in node[:60]:
                    if not isinstance(item, dict):
                        continue
                    for k in ep_keys:
                        v = item.get(k)
                        if isinstance(v, bool):
                            continue
                        if isinstance(v, (int, float)) and 1 <= int(v) <= 500:
                            hits += 1
                            break
                        if isinstance(v, str) and v.isdigit() and 1 <= int(v) <= 500:
                            hits += 1
                            break
                if hits >= max(2, int(len(node[:60]) * 0.8)):
                    best = max(best, len(node))
            for v in node:
                walk(v, depth + 1)

    walk(obj)
    return best


SERIES_SLOT_RE = re.compile(r"\{(?!ep\})[A-Za-z_][A-Za-z0-9_]*\}")


def series_slot(template: str) -> str:
    """模板里「剧目占位符」的原始写法（{id} / {slug} …），没有就返回空串。

    旧代码到处硬判 `"{id}" not in tpl`，而妈妈短剧的模板是 /drama/{slug}/ep-{ep}/，
    于是它整条「前缀 / 剧 ID」通路全是空的 —— 首页恢复挑不出剧、分集前缀也拼不出来。
    占位符名字对逻辑没有意义，统一交给这里认，模板怎么写都行。
    """
    head = (template or "").split("{ep}")[0]
    m = SERIES_SLOT_RE.search(head)
    return m.group(0) if m else ""


def route_prefix(url: str, template: str) -> str:
    """按模板（如 /video/{id}/{ep}/）从 URL 里切出「同剧前缀」，用于过滤推荐位。

    推荐位卡片同样带 /video/xxx/ep-1/ 这种地址，只有把「剧 ID 那一段」固定住，
    才能保证抓到的都是本剧的分集页。
    """
    slot = series_slot(template)
    if not slot:
        return ""
    tpl = template.split("{ep}")[0]
    head, _, tail = tpl.partition(slot)
    path = urllib.parse.urlparse(url).path
    m = re.search(re.escape(head) + r"([^/?#]+)" + re.escape(tail), path)
    if not m:
        return ""
    return head + m.group(1) + tail


# 「上一段就是集号容器」的路径词：/episodes/1、/ep/2、/play/3 这类末段纯数字是集号，
# 而 /video/117/ 的末段纯数字是剧 ID（黄果种子页就是这种），不能一律当集号抹掉。
EP_CONTAINER_WORDS = {"ep", "eps", "episode", "episodes", "play", "vodplay", "watch", "part"}


def self_prefix(url: str) -> str:
    """从「已知剧集页地址」反推同剧前缀（--seed 用；配置模板取不到前缀时的兜底）。

    配置里没有模板（黄豆 / 91）或模板用 {slug} 时，_ep_prefix / route_prefix 都是空，
    这时只能看地址本身：
        /drama/kong-jie-wang-jing/ep-3/  → /drama/kong-jie-wang-jing/ep-   （抹掉集号）
        /vodplay/123-1-5.html            → /vodplay/123-1-                （抹掉集号）
        /video/117/ep-2/                 → /video/117/ep-
        /drama/kong-jie-wang-jing/       → /drama/kong-jie-wang-jing/     （详情页：整条当括号）
    末段是**纯数字**时分两种情况，判错会把整站所有剧混成一部，所以必须分清：
        /media/short-dramas/355/episodes/1  上一段是 episodes → 是集号，前缀 /.../episodes/
        /video/117/                        上一段是 video    → 是剧 ID，整条当前缀（=第 1 集）
    结果比「/」还短（只有一级目录）就返回空串：那是全站列表页，做成前缀等于不过滤。
    """
    path = urllib.parse.urlparse(url or "").path
    segs = [x for x in path.split("/") if x]
    if len(segs) < 2:
        return ""
    last = segs[-1]
    nums = list(re.finditer(r"\d+", last))
    if not nums:
        # 详情页 / 剧集根路径：整条路径就是这一部剧的前缀
        return "/" + "/".join(segs) + "/"
    # 末段纯数字：上一段是集号容器词 → 集号；上一段本身还带数字（/play/abc-12/3）→ 集号；
    # 上一段是纯名字（/video/117/、/detail/77/）→ 那是剧 ID，整条路径就是剧集根路径（第 1 集）
    if last.isdigit() and segs[-2].lower() not in EP_CONTAINER_WORDS \
            and not re.search(r"\d", segs[-2]):
        return "/" + "/".join(segs) + "/"
    n = nums[-1]
    prefix = "/" + "/".join(segs[:-1]) + "/" + last[: n.start()]
    # 只剩一级目录（/video/）说明上面那段才是剧 ID，当前写法不是集号形态，放弃
    if len([x for x in prefix.split("/") if x]) < 2:
        return ""
    return prefix


def infer_episode_route(urls: list[str], prefix: str = "") -> tuple[str, str]:
    """从若干真实分集链接里反推「分集页路径模板」。

    为什么需要：配置模板可能和站点现状不符（黄瓜实际是 /video/{id}/ep-{n}/，
    配置写的是 /video/{id}/{n}/）。用页面真实链接反推最可靠，配置只作兜底。
    做法：先剥掉同剧前缀（里面含剧 ID，数字不能算集号），剩下那段里唯一的数字就是集号。
    返回 (路径模板, 说明)。
    """
    best: tuple[int, str, str] = (0, "", "")
    buckets: dict[str, list[tuple[str, int, str, int, int]]] = {}
    for u in urls:
        path = urllib.parse.urlparse(u).path
        rest = path[len(prefix):] if prefix and path.startswith(prefix) else path
        nums = list(re.finditer(r"(\d{1,4})", rest))
        if len(nums) != 1:  # 剩余部分里必须只有一个数字段，否则无法判定哪个是集号
            continue
        n = nums[0]
        key = rest[: n.start()] + "{}" + rest[n.end():]
        buckets.setdefault(key, []).append((u, int(n.group(1)), rest, n.start(), n.end()))
    for key, items in buckets.items():
        if len(items) < 2 or len({v for _, v, _, _, _ in items}) < 2:
            continue
        if len(items) > best[0]:
            _, _, rest, start, end = items[0]
            tpl = prefix + rest[:start] + "{ep}" + rest[end:]
            best = (len(items), tpl, f"由 {len(items)} 条真实分集链接反推分集模板：{tpl}")
    if best[1]:
        return best[1], best[2]
    # 集号藏在查询参数里的站
    q: dict[str, set[str]] = {}
    for u in urls:
        for k, v in urllib.parse.parse_qsl(urllib.parse.urlparse(u).query):
            if v.isdigit():
                q.setdefault(k, set()).add(v)
    for k, vs in q.items():
        if len(vs) >= 2:
            return f"?{k}={{ep}}", f"由查询参数反推分集模板：?{k}={{ep}}"
    return "", ""


def build_ep_url(base_url: str, tpl: str, ep: int) -> str:
    """把模板 + 集号拼成绝对地址（模板不含 {ep} 时按 epStart 语义返回原地址）。"""
    p = urllib.parse.urlparse(base_url)
    if tpl.startswith("?"):
        return urllib.parse.urlunparse(p._replace(query=tpl[1:].replace("{ep}", str(ep))))
    path = tpl.replace("{ep}", str(ep))
    return urllib.parse.urlunparse(p._replace(path=path, params="", query="", fragment=""))


def consecutive_total(eps: set[int]) -> int:
    """从「集号集合」里取 1..N 的连续段长度，作为总集数的兜底判据。"""
    n = 0
    while n < 500 and (n + 1) in eps:
        n += 1
    return n


def total_from_eps(eps: set[int], cap: int = 500) -> int:
    """从集号集合推总集数：密度够就取最大集号，密度不够退到最长连续段。

    为什么不能只用「1..N 连续段」：选集列表里**当前那一集**的链接常常不带集号。
    黄果第 1 集的地址就是 /video/117/ 本身，DOM 里只留下 ep-2..ep-48，
    连续段判据会因为「1 不在集合里」直接归零，把 48 集的剧算成 1 集（假 PASS）。
    反过来也不能直接 max：源码内联 JSON 会混进越界地址（黄果藏着 /ep-68/），
    直接把 48 集算成 68 集。所以用密度：1..N 里集号覆盖 >= 75% 就认 N，
    越界的那几个孤点密度极低，会被挡掉并退到最长连续段。
    """
    vals = {int(e) for e in eps if 0 < int(e) <= cap}
    if not vals:
        return 0
    n = max(vals)
    dense = len([e for e in vals if e <= n]) >= max(3, int(n * 0.75))
    return n if dense else consecutive_total(vals)


def series_name_from_html(html: str, fallback: str) -> str:
    """剧名：h1 → og:title → <title>，去掉站点后缀与书名号。

    SPA 站的初始 HTML 只有几 KB、<title> 是站点广告语（不是剧名），
    这种情况直接退到浏览器标题（详情页标题才是「剧名 第N集」）。
    """
    if not html:
        return fallback
    tiny = len(html) < 20000
    patterns = (r"<h1[^>]*>(.*?)</h1>", r'property=["\']og:title["\']\s+content=["\'](.*?)["\']')
    if not tiny:
        patterns += (r"<title[^>]*>(.*?)</title>",)
    for pat in patterns:
        m = re.search(pat, html, re.S | re.I)
        if m:
            txt = re.sub(r"<[^>]+>", "", m.group(1))
            txt = re.sub(r"[《》【】]", "", txt)
            txt = re.split(r"\s*[-|｜_]\s*|第\s*\d+\s*[集话話期]|在线观看", txt)[0].strip()
            if 2 <= len(txt) <= 60:
                return txt
    return fallback


# ================================================================ 数据模型
@dataclass
class Stream:
    """一集的播放地址 + 请求头。"""
    ep: int
    url: str
    headers: list[str] = field(default_factory=list)
    via: str = ""           # api / http-page / browser-iframe / browser-nav
    page: str = ""          # 该集分集页（拼 Referer 用）
    verified: bool = False
    verify_note: str = ""
    # 发起这条流请求的页面 —— 由 CDP 记录的 Referer 头反推，是「这条流属于哪一集」的**唯一硬证据**。
    # 早期只按嗅探器给的名字（{剧名} 第NN集）定集号，而名字在某些路径上来自顶层页标题，
    # 会滞后/串集（实测野果：第04集被配到 ep-6 页的流，第05/06集同理，报告里同时出现
    # 两个 ep-7、两个 ep-8）。名字是弱推断，Referer 才是事实，所以单独存一列用于对账。
    src_page: str = ""


@dataclass
class SiteResult:
    sid: str
    site: str
    seed: str
    status: str = "FAIL"
    note: str = ""
    page_title: str = ""
    series: str = ""
    total: int = 0
    total_sources: dict = field(default_factory=dict)
    total_conflict: str = ""
    links: dict[str, str] = field(default_factory=dict)          # 分集页 -> 文字
    ep_pages: dict[int, str] = field(default_factory=dict)        # 集号 -> 分集页
    streams: dict[int, Stream] = field(default_factory=dict)
    triplets: list[str] = field(default_factory=list)
    missing_eps: list[int] = field(default_factory=list)
    unverified_eps: list[int] = field(default_factory=list)
    verify_samples: list[str] = field(default_factory=list)
    tried_hosts: list[str] = field(default_factory=list)
    host_titles: list[str] = field(default_factory=list)
    domain_available: list[str] = field(default_factory=list)
    domain_checked_at: str = ""
    api_endpoints: list[str] = field(default_factory=list)
    counts: dict = field(default_factory=dict)
    checks: dict = field(default_factory=lambda: {"total_ok": False, "links_ok": False,
                                                  "triplet_ok": False})
    timeline: list[str] = field(default_factory=list)
    preset_links: dict[str, str] = field(default_factory=dict)   # 种子恢复时预检通过的集页
    play_mode: str = ""      # 播放形态（HLS / fMP4-MSE），决定「取不到流」是否属站方限制
    host_dead: bool = False  # 本次尝试的域名是否「网络层不可达」（TLS 阻断/DNS 失败/连接被重置）
    seed_pinned: bool = False  # 种子页是 --seed 指定的：不再回首页挑剧（唯一权威入口）

    def log(self, msg: str) -> None:
        line = f"{time.strftime('%H:%M:%S')} {msg}"
        self.timeline.append(line)
        print(f"    {line}", flush=True)  # 边跑边看，长站不至于十分钟黑屏


# ================================================================ 三段式
def build_triplet(name: str, url: str, headers: list[str]) -> str:
    """三段式：name#url#full-request，请求头之间用字面量 \\n 连接。

    地址里的 #fragment 必须去掉：站点真实选集链接会带 `#main` 这种锚点，
    留着会让三段式出现 3 个 #（柚子 ep13 实测）。下载器虽然按「前两个 #」切段，
    但契约是恰好两段分隔，不能靠下游容错。
    """
    safe_name = re.sub(r"[《》【】]", "", str(name or "")).strip()
    safe_name = re.sub(r"[\r\n]", " ", safe_name).replace(SEP, "_").strip() or "video"
    safe_url = re.sub(r"[\r\n]", "", str(url or "")).strip().split("#")[0]

    def clean_header(h: str) -> str:
        """请求头也要去 #fragment：Referer 里带 #main 会让三段式出现第 3 个 #。

        柚子的选集链接就是 `.../episode-13/#main`，直接塞进 Referer 就会破坏契约
        （下载器按前两个 # 切段虽然能容错，但格式要求是恰好两段分隔）。
        """
        h = h.replace("\r", " ").replace("\n", " ").strip()
        if ":" in h:
            k, v = h.split(":", 1)
            if v.strip().lower().startswith("http"):
                return f"{k.strip()}: {v.strip().split('#')[0]}"
        return h

    req = HEADER_JOIN.join(clean_header(h) for h in headers if h and h.strip())
    return f"{safe_name}{SEP}{safe_url}{SEP}{req}"


def parse_triplet(line: str) -> tuple[str, str, list[str]] | None:
    parts = line.split(SEP)
    if len(parts) < 3:
        return None
    name, url = parts[0], parts[1]
    headers = [h for h in parts[2].split(HEADER_JOIN) if h.strip()]
    return name, url, headers


def default_headers(page_url: str) -> list[str]:
    """没有浏览器实测请求头时，用「页面 Referer + 浏览器 UA + Origin」补一份。

    短剧 CDN（hls.ohjzmm.cn 这类）普遍只校验 Referer/UA，这三条足够下载器直接用。
    """
    p = urllib.parse.urlparse(page_url)
    origin = f"{p.scheme}://{p.netloc}" if p.netloc else ""
    out = [f"Referer: {page_url}", f"User-Agent: {UA}", "Accept: */*"]
    if origin:
        out.append(f"Origin: {origin}")
    return out


def page_key(url: str) -> str:
    """把分集页地址归一成可比较的键：去掉查询串、锚点与末尾斜杠，统一小写。

    用于「这条流的 Referer 是不是这一集的分集页」的对账 —— 站点给的链接常带
    `?from=list`、`#main` 这类尾巴，不归一化会全部对不上，反而误判成串集。
    """
    p = urllib.parse.urlparse(str(url or "").strip())
    path = (p.path or "").rstrip("/")
    return f"{p.scheme.lower()}://{p.netloc.lower()}{path}"


def url_sig(url: str) -> str:
    """清单地址的「身份」：去掉只对本次请求有效的 query（auth_key/time）。

    判重必须用它：黄桃同一集两次请求的 auth_key 不同，整串比较等于永远判不出重复，
    实测报告里第 08 集直接复用了第 05 集的地址（auth_key 不同所以没被剔除）。
    """
    p = urllib.parse.urlparse(str(url or "").strip())
    return f"{p.scheme.lower()}://{p.netloc.lower()}{p.path}"


def referer_of(headers: list[str]) -> str:
    """从一份请求头里取出 Referer（大小写无关），取不到返回空串。

    为什么要有它：CDP 抓到的每条 m3u8 都带自己的 Referer，而 Referer 就是
    「哪个分集页发起了这次请求」，是判定集号归属的硬证据（见 Stream.src_page）。
    """
    for h in headers or []:
        if not h:
            continue
        key, _, val = str(h).partition(":")
        if key.strip().lower() in ("referer", "referrer"):
            return val.strip()
    return ""


def retarget_headers(headers: list[str], page_url: str) -> list[str]:
    """把一份请求头的 Referer/Origin 改写成本集的分集页，其余字段原样保留。

    接口挖出来的流，请求头里带的往往是**种子页**（甚至是第 1 集）的 Referer：
    2048 的第 5 集因此写成 `episodes/1`，下游 CDN 按 Referer 校验时会拒。
    所以只要流的归属集确定了，Referer 就必须跟着换成该集地址，而不是沿用旧值。
    """
    p = urllib.parse.urlparse(page_url)
    origin = f"{p.scheme}://{p.netloc}" if p.netloc else ""
    out: list[str] = []
    has_ref = False
    for h in headers or []:
        if not h or not h.strip():
            continue
        key = h.split(":", 1)[0].strip().lower()
        if key in ("referer", "referrer"):
            out.append(f"Referer: {page_url}")
            has_ref = True
        elif key == "origin" and origin:
            out.append(f"Origin: {origin}")
        else:
            out.append(h.strip())
    if not has_ref:
        out.insert(0, f"Referer: {page_url}")
    return out


# ================================================================ 浏览器通路
IFRAME_INJECT_JS = """(function(){{
  // 容器必须让 iframe **真的被渲染**：早期版本用 2px + overflow:hidden 把 iframe 裁掉，
  // 结果只有压在可视区那一角的第一个 iframe 会初始化播放器，其余全被 Chromium 节流，
  // 表现为「每批只抓到第一集」。现在改成铺满视口、置于页面之下、几乎透明，
  // 每个 iframe 都有正常渲染面积，播放器都会自己发流请求。
  var box=document.getElementById('__m3u8probe');
  if(!box){{box=document.createElement('div');box.id='__m3u8probe';
    box.style.cssText='position:fixed;left:0;top:0;width:100%;height:100%;'+
    'overflow:hidden;opacity:0.01;pointer-events:none;z-index:2147483000;'+
    'display:flex;flex-wrap:wrap;align-content:flex-start;background:#000';
    (document.body||document.documentElement).appendChild(box);}}
  var urls={urls};
  urls.forEach(function(u){{var f=document.createElement('iframe');f.src=u;
    f.setAttribute('data-m3u8probe','1');
    f.setAttribute('allow','autoplay; fullscreen');
    f.setAttribute('allowautoplay','true');
    // 容器 pointer-events:none 让页面本身可正常操作，但 iframe 自己必须能接收点击：
    // 没有用户手势时 Chromium 会拦截带声音的自动播放（DPlayer 这类播放器首帧就停在 readyState=0），
    // 于是「注入了 iframe 却一条流都抓不到」。让 iframe 可点，再用画面坐标补一次真实点击即可起播。
    f.style.cssText='width:320px;height:180px;border:0;display:block;pointer-events:auto';
    box.appendChild(f);}});
  return JSON.stringify({{n:document.querySelectorAll('iframe[data-m3u8probe]').length}});}})()"""

IFRAME_RECTS_JS = """JSON.stringify((function(){{
  var out=[],fs=document.querySelectorAll('iframe[data-m3u8probe]');
  for(var i=0;i<fs.length;i++){{
    var r=fs[i].getBoundingClientRect();
    if(r.width<20||r.height<20) continue;
    if(r.bottom<0||r.top>innerHeight||r.right<0||r.left>innerWidth) continue;
    out.push({{i:i,x:Math.round(r.x+r.width/2),y:Math.round(r.y+r.height/2)}});
  }}
  return out;}})())"""

IFRAME_CLEAR_JS = ("(function(){var b=document.getElementById('__m3u8probe');"
                   "if(b)b.remove();return 'cleared';})()")

# 每个 iframe 自己的 performance 资源表 —— 黄桃实测的可信归属信号。
# 为什么不用嗅探器的 name/Referer：黄桃把 Referer 写成了清单地址本身（CDN 链式请求），
# 名字来自 URL 猜（实测出现「第90集」「第482集」），两者都不能定位集号，
# 于是 20 次注入只「命中」2 条。而 iframe 内 hls.js 是 fetch 清单的，
# 该请求必然留在**这一个 iframe** 的 performance 里，配上 iframe 的 src 就是精确归属。
IFRAME_MEDIA_JS = """JSON.stringify((function(){
  var out=[],fs=document.querySelectorAll('iframe[data-m3u8probe]');
  for(var i=0;i<fs.length;i++){
    var f=fs[i],o={src:f.src||'',m3u8:[],fmp4:''};
    try{
      var w=f.contentWindow;
      if(w&&w.performance){
        var es=w.performance.getEntriesByType('resource')||[];
        for(var j=0;j<es.length;j++){
          var u=es[j].name;
          if(/\\.m3u8(\\?|$)/i.test(u)) o.m3u8.push(u);
          else if(!o.fmp4&&(/\\.m4s(\\?|$)/i.test(u)||/init\\.mp4/i.test(u))) o.fmp4=u;
        }
      }
    }catch(e){o.err=String(e).slice(0,40);}
    out.push(o);
  }
  return out;})())"""

PERF_JS = """JSON.stringify((function(){
  var out=[], seen={};
  var es=performance.getEntriesByType('resource')||[];
  for(var i=0;i<es.length;i++){
    var u=es[i].name;
    if(!/^https?:/.test(u)) continue;
    if(/\\.(png|jpe?g|webp|gif|css|js|svg|woff2?|ico|mp4|ts)(\\?|$)/i.test(u)) continue;
    if(seen[u]) continue; seen[u]=1; out.push(u);
  }
  return out.slice(-120);})())"""

PLAYER_JS = """JSON.stringify((function(){
  var sels=['.xgplayer-start','.xgplayer-play','.dplayer-play-icon','.dplayer-video-wrap',
            'hg-web-play__cover','[class*=play-btn]','[class*=playBtn]','[class*=cover]','video'];
  for(var i=0;i<sels.length;i++){
    var b=document.querySelector(sels[i]);
    if(b){var r=b.getBoundingClientRect();
      if(r.width>60&&r.height>40) return {x:Math.round(r.x+r.width/2),y:Math.round(r.y+r.height/2),sel:sels[i]};}}
  return null;})())"""

VIDEO_STATE_JS = """JSON.stringify((function(){
  var v=document.querySelector('video');
  return {src:(v&&(v.currentSrc||v.src))||'',ready:v?v.readyState:-1,err:v&&v.error?String(v.error.code):''};})())"""

# 年龄确认 / 条款遮罩：找到最像「确认」的那个可点元素，返回中心坐标给 click_at。
# 用 innerText 精确匹配而不是靠类名，各站遮罩的类名五花八门但文案高度一致。
GATE_JS = """JSON.stringify((function(){
  var keys=['已满18岁','已满十八岁','满18岁','我已成年','继续观看','进入网站',
            '我已知晓','同意并继续','同意','确定','确认','进入'];
  var nodes=document.querySelectorAll('button,a,div,span,li');
  for(var i=0;i<nodes.length;i++){
    var n=nodes[i], t=((n.innerText||'')+'').trim();
    if(!t||t.length>10) continue;
    var hit=false;
    for(var k=0;k<keys.length;k++){ if(t.indexOf(keys[k])>=0){hit=true;break;} }
    if(!hit) continue;
    var r=n.getBoundingClientRect();
    if(r.width<8||r.height<8) continue;
    if(r.top<0||r.left<0||r.top>window.innerHeight||r.left>window.innerWidth) continue;
    if(n.querySelector&&n.querySelector('button,a')) continue;  // 取最内层可点元素
    return {x:Math.round(r.left+r.width/2),y:Math.round(r.top+r.height/2),t:t};
  }
  return null;})())"""


class Browser:
    """内置浏览器（CDP）通路：单实例，所有调用串行，绝不并发导航。"""

    def __init__(self, mcp: Mcp):
        self.mcp = mcp
        self.opened = False

    def ensure(self) -> None:
        if not self.opened:
            try:
                self.mcp.call("open_browser", {})
            except McpError:
                raise
            self.opened = True

    def reset_page(self) -> None:
        """跨站前把页面清干净（about:blank）。

        为什么需要：顺序跑多个站时，上一站残留的探针 iframe 容器、页面级等待状态会让
        下一站的前几轮 iframe 注入空转，表现为「越往后越抓不到流」（QA 复验就遇到了
        黄瓜→野果 iframe 从 19 掉到 0）。换站前先回 about:blank，等于把浏览器侧状态复位。
        """
        try:
            self.mcp.call("navigate", {"url": "about:blank"}, timeout=30.0)
        except McpError:
            return
        time.sleep(0.8)

    def clear_media(self) -> None:
        try:
            self.mcp.call("clear_media", {})
        except McpError:
            pass

    def goto(self, url: str, settle: float = 3.0, wait_ready: float = 30.0) -> dict:
        """导航并等页面就绪（标题出现且地址是 http），再静置一会儿让首屏 DOM 稳定。

        顺带处理年龄/条款遮罩：不点掉它，播放器不会初始化，CDP 里一条 m3u8 都看不到。
        """
        self.ensure()
        self.mcp.call("navigate", {"url": url})
        deadline = time.time() + wait_ready
        info: dict = {}
        while time.time() < deadline:
            time.sleep(2.0)
            info = self.mcp.call_json("probe_page", {})
            # 错误页不用再等：WebView2 已经把「连不上」渲染出来了，继续等只是白烧 30 秒。
            if str(info.get("url", "")).startswith("chrome-error"):
                break
            if info.get("title") and str(info.get("url", "")).startswith("http"):
                break
        time.sleep(settle)
        self.dismiss_gate()
        return self.mcp.call_json("probe_page", {})

    def dismiss_gate(self, rounds: int = 3) -> None:
        """点掉「年龄确认 / 继续观看 / 同意条款」这类遮罩。

        野果短剧首屏有「本站内容仅适合年满 18 周岁的用户…已满18岁 继续观看」，
        不点掉它 <video> 的 readyState 一直是 0、currentSrc 为空，
        播放器根本不发流请求（CDP 里看不到任何 m3u8）。这是模拟真实用户点击，
        不是注入站点脚本，符合「只用浏览器真实通路」的约束。
        """
        for _ in range(rounds):
            hit = self.eval(GATE_JS)
            if isinstance(hit, str) and hit.strip().startswith("{"):
                try:
                    hit = json.loads(hit)
                except json.JSONDecodeError:
                    hit = None
            if not (isinstance(hit, dict) and hit.get("x")):
                return
            self.click_at(hit["x"], hit["y"])
            time.sleep(1.5)

    def info(self) -> dict:
        return self.mcp.call_json("probe_page", {})

    def eval(self, js: str):
        return self.mcp.evaluate(js)

    def body_text(self, limit: int = 4000) -> str:
        """当前页渲染后的正文（先看 DOM 才知道 SPA 的「共 N 集」）。"""
        v = self.eval(f"document.body?document.body.innerText.slice(0,{int(limit)}):''")
        return v if isinstance(v, str) else ""

    def media(self, limit: int = 500) -> list[Stream]:
        """读取 CDP 嗅探到的 m3u8（带真实请求头）。

        limit 必须给足：服务端 list_media 按 SeenAt 升序取前 N 条，小 limit 会把
        本轮后抓到的流挤出窗口（整季预取时一次就 40-80 条），表现为「越跑越抓不到」。
        """
        arr = self.mcp.call_json("list_media", {"limit": limit})
        out: list[Stream] = []
        if not isinstance(arr, list):
            return out
        for m in arr:
            url = m.get("url", "")
            if ".m3u8" not in url.lower():
                continue
            name = m.get("name", "")
            hdrs = list(m.get("headers") or [])
            # Referer 是「发起该请求的分集页」——比嗅探器拼的名字可靠得多，
            # 因此集号优先按它推，名字只作兜底（见 Stream.src_page 的说明）。
            src_page = referer_of(hdrs)
            ep = ep_from(src_page) or ep_from(name)
            out.append(Stream(ep=ep, url=url, headers=hdrs,
                              via="browser", page="", src_page=src_page))
        return out

    def inject_iframes(self, urls: list[str]) -> int:
        """注入 iframe 并返回「页面里现在真有几个探针 iframe」。

        返回值必须准：旧版 JS 返回数字，但 eval_dom 对数字回空串 → Python 解析成 0，
        于是「注入失败」和「注入成功但没抓到流」在日志里完全分不清。
        """
        payload = json.dumps(urls, ensure_ascii=False)
        v = self.eval(IFRAME_INJECT_JS.format(urls=payload))
        if isinstance(v, str):
            try:
                v = json.loads(v)
            except json.JSONDecodeError:
                return 0
        if isinstance(v, dict):
            return int(v.get("n") or 0)
        return int(v) if isinstance(v, (int, float)) else 0

    def clear_iframes(self) -> None:
        try:
            self.eval(IFRAME_CLEAR_JS)
        except McpError:
            pass

    def click_iframes(self, limit: int = 8) -> int:
        """在探针 iframe 的画面上补一次真实点击，返回点了几个。

        用途：Chromium 的自动播放策略要求「用户与文档有过交互」。整季并发注入时
        播放器一上来就停在 readyState=0（尤其新开浏览器、还没有媒体互动指数时），
        光靠可见面积不够 —— 实测野果/黄桃都会因此整批零命中。点一下画面即可起播。
        """
        try:
            v = self.eval(IFRAME_RECTS_JS)
        except McpError:
            return 0
        try:
            pts = json.loads(v) if isinstance(v, str) else v
        except json.JSONDecodeError:
            return 0
        if not isinstance(pts, list):
            return 0
        n = 0
        for p in pts[:limit]:
            try:
                self.click_at(int(p["x"]), int(p["y"]))
                n += 1
            except (McpError, KeyError, TypeError, ValueError):
                continue
        return n

    def perf_urls(self) -> list[str]:
        v = self.eval(PERF_JS)
        return [u for u in v if isinstance(u, str)] if isinstance(v, list) else []

    def player_point(self) -> dict | None:
        v = self.eval(PLAYER_JS)
        return v if isinstance(v, dict) and v.get("x") else None

    def click_at(self, x: int, y: int) -> None:
        try:
            self.mcp.call("click_at", {"x": int(x), "y": int(y)})
        except McpError:
            pass


# ================================================================ 抓取编排
class SiteAnalyzer:
    """单站点分析流水线：域名池 → 集数 → 集页映射 → 三段式 → 三项验证。"""

    def __init__(self, mcp: Mcp, browser: Browser, http: Http,
                 pool: DomainPool, sites: dict[str, SiteMeta], opts: argparse.Namespace):
        self.mcp = mcp
        self.browser = browser
        self.http = http
        self.pool = pool
        self.sites = sites
        self.opts = opts

    # ------------------------------------------------------------ 入口
    def run(self, sid: str, url: str | None = None, pinned: bool = False) -> SiteResult:
        meta = self.sites.get(sid) or SiteMeta(sid=sid, name=sid, hosts=[""],
                                               concurrency=self.opts.concurrency)
        seed = url or SEEDS.get(sid, "")
        if not seed:
            seed = f"https://{meta.hosts[0]}/" if meta.hosts else ""
        res = SiteResult(sid=sid, site=meta.name, seed=seed)
        res.seed_pinned = pinned and bool(seed)
        if not seed:
            res.note = "无种子页且域名池为空，跳过"
            return res
        if res.seed_pinned:
            res.log(f"--seed 指定剧集页：{seed}（该站不再回首页挑剧）")

        # 〇 站点级完整复位：about:blank → 清探针容器 → 清媒体缓冲 → 确认无残留 iframe。
        # 顺序跑多站时，上一站残留的探针容器/播放器监听会让下一站首轮 iframe 空转
        # （QA 复验看到的「黄桃 3 → 黄果 47 → 黄瓜 1 → 野果 0」就是这类串味），
        # 所以每站动手前必须先回到干净页面，并把复位结果写进日志便于下次定位。
        self.browser.reset_page()
        self.browser.clear_iframes()
        self.browser.clear_media()
        left = self.browser.eval(
            "JSON.stringify({iframes:document.querySelectorAll('iframe').length,"
            "probe:!!document.getElementById('__m3u8probe'),url:location.href})")
        res.log(f"浏览器复位：{left}")

        # ① 域名池：访问前先刷新（可关掉，用缓存）
        if self.opts.pool_refresh:
            entry = self.pool.refresh(meta, concurrency=max(4, meta.concurrency))
        else:
            entry = self.pool.data.get(sid) or self.pool.refresh(meta)
        res.domain_available = list(entry.get("available", []))
        res.domain_checked_at = entry.get("checked_at", "")
        res.log(f"域名池刷新：候选 {len(entry.get('hosts', []))} 个，可用 "
                f"{len(res.domain_available)} 个")
        hosts = self.pool.ordered_hosts(meta)
        if not hosts:
            res.note = "域名池为空"
            return res

        # ② 逐域名尝试：可用域名优先（池顺序），种子域名只有在「探测可用」时才排第一。
        # 关键：一个域名若出现网络层失败（TLS 阻断 / DNS 失败 / chrome-error 页），
        # 立刻换下一个备用域名，不再在这条死域名上空烧重试 —— 2026-12-10 实测
        # 黄瓜主域名 hgaihub.com 被 TLS 阻断、备用域名 6930.ntgcgasy.cc 等 4 个全通，
        # 旧逻辑把两轮 max-retry 全花在主域名上，于是「可用域名=4 却集数=0」。
        seed_host = urllib.parse.urlparse(seed).hostname or ""
        avail = [h for h in res.domain_available]
        ordered = [h for h in hosts if h in avail] or list(hosts)
        if seed_host and seed_host in ordered:
            ordered = [seed_host] + [h for h in ordered if h != seed_host]
        attempts_budget = max(2, int(self.opts.max_retry) * 2)
        attempt = 0
        dead_streak: dict[str, int] = {}
        for host in ordered[:4]:
            for _try in range(1, 3):          # 同一域名最多两次（一次可能是抖动）
                if attempt >= attempts_budget:
                    break
                attempt += 1
                cand_seed = self._rewrite_host(seed, host)
                res.tried_hosts.append(cand_seed)
                # 每次尝试先复位浏览器（about:blank），避免上一站/上一轮的状态串味
                self.browser.reset_page()
                try:
                    ok = self._attempt(meta, res, cand_seed, host)
                except McpError:
                    raise
                except Exception as e:  # noqa: BLE001 - 单站异常不能中断整条流水线
                    res.log(f"第{attempt}次异常：{type(e).__name__}: {e}")
                    res.note = f"第{attempt}次异常：{type(e).__name__}: {e}"
                    ok = False
                if ok:
                    res.status = "PASS"
                    break
                res.log(f"第{attempt}次未达标：{res.note}")
                if res.host_dead:
                    # 连接层失败可能是「间歇性 TLS 重置」（实测同一域名隔几十秒又能通），
                    # 所以同一域名先重试一次，连续两次都拿不到页面才判定该域名不可用。
                    dead_streak[host] = dead_streak.get(host, 0) + 1
                    if dead_streak[host] >= 2:
                        res.log(f"{host} 连续 {dead_streak[host]} 次网络层失败，换备用域名")
                        break
                    res.log(f"{host} 首次网络层失败，同域名再试一次（可能是间歇性阻断）")
            if res.status == "PASS" or attempt >= attempts_budget:
                break
        if res.status != "PASS" and not res.note:
            res.note = "全部尝试均未达标"
        self._finalize(res)
        return res

    @staticmethod
    def _rewrite_host(url: str, host: str) -> str:
        if not host:
            return url
        p = urllib.parse.urlparse(url)
        return urllib.parse.urlunparse(p._replace(netloc=host))

    # ------------------------------------------------------------ 单次尝试
    @staticmethod
    def _reset_attempt(res: SiteResult) -> None:
        """每次尝试前清空「这一轮」的结论，避免上一轮的成功样本污染报告。

        旧版把 verify_samples / unverified_eps 跨轮累积，报告里出现过
        「抽检全部 200 #EXTM3U、同时 12 集取流未通过」的自相矛盾。
        """
        res.play_mode = ""
        res.streams = {}
        res.triplets = []
        res.missing_eps = []
        res.unverified_eps = []
        res.verify_samples = []
        res.ep_pages = {}
        res.counts = {}
        res.total = 0
        res.total_sources = {}
        res.total_conflict = ""
        res.note = ""
        res.host_dead = False
        res.checks = {"total_ok": False, "links_ok": False, "triplet_ok": False}

    def _attempt(self, meta: SiteMeta, res: SiteResult, seed: str, host: str) -> bool:
        """一次完整尝试：页面 → 集数 → 集页 → 流 → 三段式 → 验证。返回是否三项全过。"""
        self._reset_attempt(res)
        self.browser.clear_media()
        info = self.browser.goto(seed, settle=6.0)
        title = (info.get("title") or "").strip()
        res.page_title = title
        res.host_titles.append(f"{host} → {title[:40] or '无标题'}")
        # chrome-error 页 = WebView2 根本没拿到网页（TLS 阻断 / 连接被重置 / DNS 失败）。
        # 这和「页面存在但结构变了」是两类问题：前者必须立刻换备用域名，后者才值得重试同一域名。
        if "chrome-error" in str(info.get("url", "")):
            res.host_dead = True
            res.note = f"{host} 网络层不可达（浏览器错误页 chrome-error），换备用域名"
            return False

        # 种子不是「剧集页」的两种情况都要恢复：① 页面无效（橙果 /play/abc/3）；
        # ② 种子是站点首页（拿不到剧 ID，链接全是各剧的推荐位）。
        # 同剧前缀：优先「分集页前缀」（从详情页/分集页里取出剧目 ID 后拼出来的），
        # 这样详情页入口（野果）也能在 HTML 里认出 /drama/video/{id}/ep-N/ 这类分集链接。
        prefix = (self._ep_prefix(seed, meta)
                  or route_prefix(seed, meta.episode_route)
                  or route_prefix(seed, meta.detail_route))
        is_home = urllib.parse.urlparse(seed).path.strip("/") == ""
        invalid = (not title) or bool(INVALID_PAGE_RE.search(title))
        need_recover = invalid or is_home or not prefix
        if need_recover and res.seed_pinned:
            # --seed 给的就是这一部剧的入口，它是唯一权威答案：绝不回首页换成别的剧
            # （首页挑不到种子的站正是因为这一步才必须用 --seed，换掉就等于没加这个参数）。
            if invalid:
                res.note = f"{host} --seed 指定页无效（{title[:24] or '空标题'}）：{seed}"
                return False
            if is_home:
                # 首页没法固定剧 ID，只能按整页链接匹配；如实说清风险，结论交给人看
                res.log(f"--seed 指向站点首页（{seed}），无法固定剧 ID，按整页链接匹配")
                prefix = ""
            else:
                prefix = prefix or self_prefix(seed)
                res.log(f"--seed 直接使用剧集页：{seed}（同剧前缀 {prefix or '未识别，按整页匹配'}）")
                if not prefix:
                    res.log("该站配置无路径模板且地址里认不出集号，只能整页匹配（可能混入别的剧）")
            need_recover = False
        if need_recover:
            why = "无效页" if (not title or INVALID_PAGE_RE.search(title)) else (
                "站点首页" if is_home else "种子路径无法确定剧 ID")
            res.log(f"种子页{why}（{title[:20] or '空标题'}），尝试从首页挑剧集页")
            recovered, preset_links = self._recover_seed(meta, seed, host, res)
            if not recovered:
                res.note = f"{host} 种子页{why}且首页找不到剧集入口"
                return False
            seed = recovered
            res.seed = seed
            res.preset_links = preset_links
            info = self.browser.goto(seed, settle=6.0)
            title = (info.get("title") or "").strip()
            res.page_title = title
            if "chrome-error" in str(info.get("url", "")):
                res.host_dead = True
                res.note = f"{host} 网络层不可达（浏览器错误页 chrome-error），换备用域名"
                return False
            if not title or INVALID_PAGE_RE.search(title):
                res.note = f"{host} 首页挑到的剧集页也无效：{seed}"
                return False
            prefix = (self._ep_prefix(seed, meta)
                      or route_prefix(seed, meta.episode_route)
                      or route_prefix(seed, meta.detail_route))
            res.log(f"改用剧集页：{seed}（同剧前缀 {prefix or '-'}）")

        # ---- 集页映射 + 集数（DOM 链接为主，配置模板为底）
        dom_links = self._collect_links(info, seed, prefix)
        links = dict(dom_links)
        html = ""
        try:
            _, html = self.http.get(seed, referer="")
        except HttpError as e:
            res.log(f"种子页 HTTP 直取失败（不影响浏览器通路）：{e}")
        # 源码里补分集链接（选集在折叠面板/虚拟列表时 DOM 里看不到）。
        # 只在「DOM 列出的集不够 3 集」时才逐条校验 —— 页面上本来就给了 48 集的站，
        # 再去校验 53 条补链纯属浪费几分钟，而且源码里的 /ep-68/ 这种越界链接会把集数撑大。
        # 集号推断：种子页若是「剧集根路径」，它就是第 1 集，地址里的数字是剧 ID 不是集号
        ep1 = seed_is_ep1(seed, prefix)
        dom_eps = {ep_from(u) or ep_from(t) for u, t in dom_links.items()
                   if not same_page(u, seed)} - {0}
        if ep1:
            dom_eps.add(1)
        extra = self._links_from_html(html, seed, prefix)
        extra = {u: t for u, t in extra.items() if u not in links}
        if extra:
            if len(dom_eps) >= 3:
                for u in extra:
                    links.setdefault(u, "")
                res.log(f"DOM 已列出 {len(dom_eps)} 集，源码补链 {len(extra)} 条直接并入（不再逐条校验）")
            else:
                pairs = [(ep_from(u) or 0, u) for u in extra]
                oks = self._validate_pages(pairs, meta.concurrency)
                kept = [u for (u, ok) in zip(extra, oks) if ok]
                for u in kept:
                    links.setdefault(u, "")
                res.log(f"源码补到 {len(extra)} 条分集链接，校验通过 {len(kept)} 条")
        # 种子恢复时预检通过的集页（已确认含 m3u8），直接并入
        for u in res.preset_links:
            links.setdefault(u, "")
        total_html = detect_total_from_html(html) if html else 0
        # 集数的第一证据：集号密度（页面**渲染出来的**选集为主，源码补链只补漏）。
        dom_max = max(dom_eps) if dom_eps else 0
        all_eps = {ep_from(u) for u in links if not same_page(u, seed)} - {0}
        if ep1:
            all_eps.add(1)
        total_links = max(total_from_eps(dom_eps), total_from_eps(all_eps)) \
            if (dom_eps or all_eps) else 0
        res.total_sources = {"页面HTML": total_html, "分集链接": total_links}

        # ---- 接口直取（并发重放页面真实调用的 JSON 接口）
        # 即使 --no-analyze 也跑：SPA 站（2048）的总集数只有接口知道，不跑就等于瞎判
        api_streams, api_total, endpoints, api_title = self._harvest_api(seed, meta, res)
        res.api_endpoints = endpoints
        if api_total:
            res.total_sources["接口"] = api_total
        # 剧名：接口 title 最准，其次页面 HTML，最后浏览器标题（SPA 的 <title> 是站点广告语）
        res.series = api_title or series_name_from_html(html, title)

        # 总集数：页面真列出多集时以「分集链接最大集号」为准（接口常把未上线的集也算进去，
        # 黄果接口声明的集数就比页面实际放出的多 20 集）；纯 SPA 页面上只有 1 个链接，
        # 这时才用接口声明 —— 但接口声明与「渲染后正文的共N集」冲突时，以正文为准
        # （2048 接口 related 节点声明 8 集，页面正文写共 6 集、实际也只有 6 集）。
        total_dom = detect_total_from_text(self.browser.body_text())
        if total_dom:
            res.total_sources["页面正文"] = total_dom
        if total_links >= 3:
            res.total = total_links
        elif api_total:
            # 接口（已剔除关联/推荐端点）对「本剧」的声明优先于正文：
            # 正文里的「共 N 集」常常来自下方的推荐位卡片（2048 正文抓到 3，本剧实际 6）。
            res.total = api_total
        elif total_dom:
            res.total = total_dom
        else:
            res.total = max(total_links, total_html, total_dom)
        if res.total <= 0:
            res.note = f"总集数识别失败（HTML={total_html} 链接={total_links} 接口={api_total}）"
            return False
        # 硬证据护栏：同剧前缀过滤后的 DOM 分集链接 >= 3 条时，总集数不可能小于它们的最大集号。
        # 这一步专治「页面明明列了 48 集、却因为第 1 集链接不带集号而退到 1 集」的假 PASS。
        if prefix and len(dom_eps) >= 3 and dom_max > res.total:
            res.log(f"总集数按页面实际分集链接修正：{res.total} → {dom_max}（同剧前缀已锁定）")
            res.total = dom_max
        self._check_total_consistency(res, total_html, total_links, api_total,
                                      dom_max, len(dom_eps))

        # ---- 集页映射：链接 + 配置模板 + 链接反推模板，全部并发校验可达性
        ep_pages = self._build_ep_pages(seed, meta, links, prefix, res.total, res)
        res.ep_pages = ep_pages
        res.links = dict(sorted(links.items(), key=lambda kv: ep_from(kv[0]) or ep_from(kv[1])))
        covered = len({e for e in ep_pages if 1 <= e <= res.total})
        res.checks["links_ok"] = covered >= res.total

        if not self.opts.analyze:
            res.counts = {"covered": covered, "streams": 0}
            res.checks["triplet_ok"] = True  # 只做结构时不做三段式，不能因此判 FAIL
            res.note = (f"仅结构分析：总集数 {res.total}，覆盖 {covered}/{res.total} 集"
                        + ("" if res.checks["links_ok"] else "（映射不全）"))
            return res.checks["total_ok"] and res.checks["links_ok"]

        # ---- 流：接口结果 + 分集页并发直取 + 浏览器 iframe 并发 + 逐集兜底
        streams: dict[int, Stream] = {}
        for ep, s in api_streams.items():
            if 1 <= ep <= res.total:
                # 接口挖出来的流，Referer/Origin 必须指到**这一集**的分集页。
                # 早前只在「没有请求头」时才补，导致 2048 第 5 集带着种子页的 Referer
                # （episodes/1）进报告；现在无条件改写 Referer/Origin，其余字段保留。
                page = ep_pages.get(ep) or seed
                s.headers = retarget_headers(s.headers or default_headers(page), page)
                s.page = page
                streams[ep] = s
        http_streams = self._harvest_episode_pages(ep_pages, seed, meta, res.total)
        for ep, s in http_streams.items():
            streams.setdefault(ep, s)
        res.counts = {"api": len(api_streams), "http": len(http_streams)}

        missing = [e for e in range(1, res.total + 1) if e not in streams]
        if missing:
            iframe_hits = self._harvest_iframes(ep_pages, missing, meta, res)
            for ep, s in iframe_hits.items():
                streams.setdefault(ep, s)
            res.counts["iframe"] = len(iframe_hits)
            missing = [e for e in range(1, res.total + 1) if e not in streams]
        if missing:
            nav_hits = self._harvest_by_navigation(ep_pages, missing, meta)
            for ep, s in nav_hits.items():
                streams.setdefault(ep, s)
            res.counts["navigate"] = len(nav_hits)
            missing = [e for e in range(1, res.total + 1) if e not in streams]

        # ---- 三段式（按集号，名字统一「剧名 第NN集」）
        # 同一地址只能属于一集：跨集重复说明抓到的是推荐位/预览流，剔除后如实记缺口
        seen_url: dict[str, int] = {}
        dups: list[int] = []
        for ep in sorted(streams):
            # 按「去掉 query 的身份」判重：黄桃第 08 集曾复用第 05 集地址，
            # 只因 auth_key 不同就没被识别，报告里两条地址看起来不同、内容却是同一集。
            u = url_sig(streams[ep].url)
            if u in seen_url:
                dups.append(ep)
            else:
                seen_url[u] = ep
        for ep in dups:
            streams.pop(ep, None)
        if dups:
            res.log(f"跨集重复地址已剔除：{dups[:12]}（同一清单地址只能属于一集，判定为推荐位/预览流）")

        name = res.series or meta.name
        triplets: list[str] = []
        ordered: dict[int, Stream] = {}
        # 浏览器通路的请求头里，Referer 常常是清单地址本身（CDN 链式请求），对下载器毫无用处；
        # 归属集此刻已经确定（分集页导航 / iframe 归属 / 接口集号），所以统一把
        # Referer/Origin 改写成本集分集页，其余头（UA、sec-ch-ua、Cookie）原样保留。
        for ep, s in streams.items():
            if s.via in ("browser", "browser-nav", "browser-iframe", "iframe-weak", "iframe-perf"):
                page = s.page or ep_pages.get(ep, seed)
                s.headers = retarget_headers(s.headers or default_headers(page), page)
                s.page = page
        for ep in sorted(streams):
            s = streams[ep]
            hdrs = s.headers or default_headers(s.page or ep_pages.get(ep, seed))
            triplets.append(build_triplet(f"{name} 第{ep:02d}集", s.url, hdrs))
            ordered[ep] = s
        res.streams = ordered
        res.triplets = triplets
        res.missing_eps = [e for e in range(1, res.total + 1) if e not in ordered]

        # ---- 集页一致性（防「集号对、内容错」这种最难发现的假 PASS）
        # 只对「Referer 能对上已知分集页」的流做判定：很多 CDN 会把 Referer 写成清单自身的地址
        # （黄桃实测 Referer=yd-ymwq-hls…），那不是归属信号，不能据此判错。
        # 真正被判错的是「Referer 明明白白指向另一集的分集页」——那说明这条流属于别的集。
        # 但只有 browser-nav（导航到该集分集页后抓到的）才算归属证据：
        # iframe 注入 / 接口直读 / 预取的流，src_page 是「抓取时所在的页面」（常常是种子页），
        # 不代表流属于哪一集。黄瓜实测：种子页 ep-2，页面内注入的第 1 集流 Referer=ep-2，
        # 按旧逻辑被判「错配 1 集」，而三段式里的 Referer 明明是 ep-1 —— 纯误判。
        rev_all = {page_key(u): e for e, u in ep_pages.items() if u}
        bad_page = [ep for ep, s in ordered.items()
                    if s.via == "browser-nav" and s.src_page
                    and rev_all.get(page_key(s.src_page), ep) != ep]
        res.counts["page_mismatch"] = len(bad_page)
        if bad_page:
            res.log(f"集页错配 {len(bad_page)} 集：{bad_page[:12]}（流的 Referer 指向别的分集页）")

        # ---- 验证：格式 + 真取一次 m3u8（带报告里的请求头）
        self._verify_triplets(res)

        res.checks["triplet_ok"] = (
            len(res.triplets) >= res.total
            and not res.unverified_eps
            and not res.counts.get("page_mismatch")
            # 契约是**恰好**两段分隔：`>= 2` 会让「请求头里混进 #」的行蒙混过关，
            # 下游严格按 # 切的消费者会切坏，所以自检必须和契约一样严。
            and all((t.count(SEP) == 2 and (SEP + "http") in t) for t in res.triplets)
        )
        # 一条都没验过 ⇒ 该看看到底是「站方不用 HLS」还是「CDN 拒绝本机」。
        # 判定放在验证之后：只有全都取不到流时才需要给结论，PASS 的站不会被误标。
        if not any(s.verified for s in res.streams.values()):
            self._detect_play_mode(res, html)
        covered = len({e for e in ep_pages if 1 <= e <= res.total})
        res.checks["links_ok"] = covered >= res.total
        ok = all(res.checks.values())
        if ok:
            res.note = (f"三项验证通过：总集数 {res.total} · 映射 {covered}/{res.total} · "
                        f"三段式 {len(res.triplets)} 条（接口 {res.counts.get('api', 0)} / "
                        f"分集页 {res.counts.get('http', 0)} / iframe {res.counts.get('iframe', 0)} / "
                        f"逐集 {res.counts.get('navigate', 0)}）· 集页错配 0")
        else:
            gaps = []
            if not res.checks["total_ok"]:
                gaps.append(f"总集数不可信（{res.total_conflict or res.total}）")
            if not res.checks["links_ok"]:
                gaps.append(f"集页映射缺 {res.total - covered} 集")
            if res.counts.get("page_mismatch"):
                gaps.append(f"集页错配 {res.counts['page_mismatch']} 集（流的 Referer 与集号不符）")
            if not res.checks["triplet_ok"]:
                if res.missing_eps:
                    gaps.append(_ep_list_note("缺三段式", res.missing_eps))
                if res.unverified_eps:
                    gaps.append(_ep_list_note("三段式取流未通过", res.unverified_eps)
                                + (f"（播放形态：{res.play_mode}）" if res.play_mode else ""))
            res.note = "缺口：" + "；".join(gaps)
        return ok

    # ------------------------------------------------------------ 集数自洽
    @staticmethod
    def _check_total_consistency(res: SiteResult, total_html: int, total_links: int,
                                 api_total: int, dom_max: int = 0,
                                 dom_count: int = 0) -> None:
        """总集数必须 >0 且与「分集链接 / 接口声明」自洽；冲突一律写进报告。

        页面上的「全N集」是最小值启发（推荐位会干扰），只当弱证据；
        真正的硬证据是分集链接的最大集号与接口声明的集数。
        页面自己列出的同剧分集链接（>=3 条）是最强证据：总集数小于它的最大集号
        说明漏了集，直接判 total_ok=False，绝不允许 1 集的假 PASS 混过去。
        """
        res.checks["total_ok"] = res.total > 0
        problems: list[str] = []
        if dom_count >= 3 and dom_max > res.total:
            problems.append(f"页面已列出 {dom_count} 集（最大集号 {dom_max}），"
                            f"但取定总集数只有 {res.total}")
            res.checks["total_ok"] = False
        if dom_count >= 3 and res.total < 2:
            problems.append(f"总集数 {res.total} 与页面可选的 {dom_count} 集矛盾（疑似抓到单集页）")
            res.checks["total_ok"] = False
        if total_links and api_total and total_links != api_total:
            problems.append(f"分集链接最大集号 {total_links} ≠ 接口声明 {api_total}")
        if total_links and total_html > total_links:
            problems.append(f"页面文字暗示 {total_html} 集，多于链接可见的 {total_links} 集")
        if res.total < max(total_links, api_total):
            problems.append(f"取定总集数 {res.total} 小于已知 {max(total_links, api_total)}")
            res.checks["total_ok"] = False
        res.total_conflict = "；".join(problems)

    # ------------------------------------------------------------ 链接采集
    def _collect_links(self, info: dict, seed: str, prefix: str) -> dict[str, str]:
        """从 probe_page 的链接表里挑「本剧分集页」。

        推荐位卡片也带 /video/xxx/ep-1/ 这类地址，必须用「同剧前缀」过滤，
        否则会把别的剧集当成这一部（旧版就是这么把集数放大到 62 的）。
        """
        out: dict[str, str] = {}
        for item in info.get("links") or []:
            u = (item or {}).get("url", "")
            t = ((item or {}).get("text") or "").strip()
            if not u or not u.startswith("http"):
                continue
            if prefix and prefix not in urllib.parse.urlparse(u).path:
                continue
            ep = ep_from(u) or ep_from(t)
            if ep or prefix:
                out.setdefault(u, t)
        out.setdefault(seed, "当前页")
        return out

    def _links_from_html(self, html: str, seed: str, prefix: str) -> dict[str, str]:
        """从页面源码里补分集链接。

        为什么 DOM 不够：选集列表常常是折叠面板 / 虚拟滚动，页面加载后 DOM 里只有当前集，
        但 SSR 的内联 JSON 里 18 集地址一个不少（橙果、野狗这类）。所以两条来源都要看。
        """
        out: dict[str, str] = {}
        if not html or not prefix:
            return out
        p = urllib.parse.urlparse(seed)
        base = f"{p.scheme}://{p.netloc}"
        for m in re.finditer(re.escape(prefix) + r'([^"\'\s<>\\]{1,24})', html):
            tail = m.group(1).rstrip("/")
            if not tail:
                continue
            url = base + prefix + tail
            if ep_from(url):
                out.setdefault(url, "")
        return out

    def _build_ep_pages(self, seed: str, meta: SiteMeta, links: dict[str, str],
                        prefix: str, total: int, res: SiteResult) -> dict[int, str]:
        """集号 → 分集页。

        第一优先是把页面上真实存在的分集链接直接采信（那是站点自己给的，不必再验）；
        只有页面没给全的集，才用「链接反推模板 / 配置模板」拼地址并**并发校验**。
        这样既快（页面上有 48 集就不发 48 个探测请求）又不会把死模板算进映射。
        """
        picked: dict[int, str] = {}
        for u, t in links.items():
            ep = ep_from(u) or ep_from(t)
            if ep and 1 <= ep <= total and ep not in picked:
                picked[ep] = u
        # 种子页对应的集号要按它自己的地址算：种子是 /video/924/ep-2/ 时它就是第 2 集，
        # 硬塞成第 1 集会整套错位（黄瓜曾把 ep-2 的地址标成「第01集」，
        # 结果第 1 集永远拿不到、其余集号整体偏移一位）。剧集根路径才算第 1 集。
        seed_ep = 1 if seed_is_ep1(seed, prefix) else ep_from(seed)
        if seed_ep and 1 <= seed_ep <= total and seed_ep not in picked:
            picked[seed_ep] = seed

        todo = [ep for ep in range(1, total + 1) if ep not in picked]
        if not todo:
            return picked

        # 反推模板（配置模板与站点现状不一致时靠它纠偏）
        inferred, why = infer_episode_route(list(links), prefix)
        if inferred:
            res.log(why)
        ident = self._series_id(seed, meta.episode_route or meta.detail_route)
        ep_slot = series_slot(meta.episode_route or "")
        tpl_cfg = meta.episode_route.replace(ep_slot, ident) if (ident and ep_slot) else ""
        if tpl_cfg and ep_slot and ep_slot in tpl_cfg:
            tpl_cfg = ""

        candidates: dict[int, list[str]] = {}
        for ep in todo:
            cands: list[str] = []
            # 第 1 集的「标准页」在多数短剧站就是剧集根路径（黄瓜 /video/924/、黄果 /video/117/），
            # 而不是模板拼出来的 /ep-1/（那会 302 回根路径，浏览器通路里会白等一轮）。放最前面试。
            if ep == 1 and prefix:
                p = urllib.parse.urlparse(seed)
                cands.append(urllib.parse.urlunparse(p._replace(
                    path=prefix.rstrip("/") + "/", params="", query="", fragment="")))
            if inferred:
                cands.append(build_ep_url(seed, inferred, ep))
            if tpl_cfg and "{ep}" in tpl_cfg:
                cands.append(build_ep_url(seed, tpl_cfg, ep))
                cands.append(build_ep_url(seed, tpl_cfg.replace("{ep}", "ep-{ep}"), ep))
                if meta.ep_start and ep == 1:
                    cands.append(build_ep_url(seed, tpl_cfg.split("{ep}")[0], 1))
            if meta.detail_route and ident and meta.ep_start:
                d_slot = series_slot(meta.detail_route) or "{id}"
                cands.append(build_ep_url(seed, meta.detail_route.replace(d_slot, ident), 1))
            candidates[ep] = list(dict.fromkeys(cands))

        ordered = [(ep, u) for ep in todo for u in candidates[ep]]
        if ordered:
            res.log(f"为 {len(todo)} 个未覆盖的集并发校验 {len(ordered)} 个候选分集页")
            validated = self._validate_pages(ordered, meta.concurrency)
            for (ep, url), ok in zip(ordered, validated):
                if ok and ep not in picked:
                    picked[ep] = url
        # 校验全挂但有唯一候选：仍然保留（有些站拒绝非浏览器请求，浏览器通路还能补）
        for ep in todo:
            if ep not in picked and candidates.get(ep):
                picked[ep] = candidates[ep][0]
        missing = [e for e in range(1, total + 1) if e not in picked]
        if missing:
            res.log(f"集页映射缺口：{missing[:12]}")
        return picked

    @staticmethod
    def _series_id(url: str, template: str) -> str:
        """从 URL 里按模板取出剧 ID（用于从详情页模板拼第 1 集地址）。"""
        slot = series_slot(template)
        if not slot:
            return ""
        head, _, tail = template.split("{ep}")[0].partition(slot)
        path = urllib.parse.urlparse(url).path
        m = re.search(re.escape(head) + r"([^/?#]+)" + re.escape(tail), path)
        return m.group(1) if m else ""

    def _series_ident(self, url: str, meta: "SiteMeta") -> str:
        """剧目 ID：详情页模板优先，其次分集页模板（入口可能是详情页，也可能是分集页）。"""
        for tpl in (meta.detail_route or "", meta.episode_route or ""):
            ident = self._series_id(url, tpl)
            if ident:
                return ident
        return ""

    def _ep_prefix(self, url: str, meta: "SiteMeta") -> str:
        """同剧「分集页前缀」（含剧目 ID，已固定到这一部剧）。

        为什么必须单独算：野果的入口是详情页 /drama/detail/3935/，分集页却在
        /drama/video/3935/ep-N/ 这条完全不同的路径上。只按入口地址取前缀，
        就会拿着 /drama/detail/3935/ 去 HTML 里搜分集链接，永远搜不到那 12 条
        （旧版因此在野果上一集都映射不出来）。
        """
        tpl = (meta.episode_route or "").split("{ep}")[0]
        slot = series_slot(meta.episode_route or "")
        if not slot:
            return ""
        ident = self._series_ident(url, meta)
        return tpl.replace(slot, ident) if ident else ""

    def _validate_pages(self, pairs: list[tuple[int, str]], concurrency: int) -> list[bool]:
        """并发确认分集页可用：状态 200 且不是错误页。"""
        if not pairs:
            return []

        def one(pair: tuple[int, str]) -> bool:
            _, url = pair
            try:
                status, html = self.http.get(url, timeout=15)
            except HttpError:
                return False
            if status >= 400:
                return False
            head = html[:4000]
            return not INVALID_PAGE_RE.search(head)

        workers = max(2, min(concurrency + 2, len(pairs)))
        with futures.ThreadPoolExecutor(max_workers=workers) as ex:
            return list(ex.map(one, pairs))

    # ------------------------------------------------------------ 接口直取
    def _harvest_api(self, seed: str, meta: SiteMeta,
                     res: SiteResult) -> tuple[dict[int, Stream], int, list[str], str]:
        """接口直取：发现页面真实调的 JSON 接口 → 并发重放 → 从 JSON 里挖「集号→地址」。

        为什么这么做：2048 这类纯 SPA 的播放器一次性从接口拿全剧地址，
        逐集点播放（iframe/导航）只会拿到第 1 集，旧版就是卡在这里。
        返回 (集号→流, 接口声明集数, 命中接口, 接口给的剧名)。
        """
        urls = self.browser.perf_urls()
        cands: list[str] = []
        for u in urls:
            path = urllib.parse.urlparse(u).path.lower()
            if not path.endswith((".json", "/")) and "/api" not in path and ".json" not in u:
                continue
            if API_NOISE.search(u):
                continue
            if u not in cands:
                cands.append(u)
        if not cands:
            return {}, 0, [], ""
        res.log(f"页面暴露的候选接口 {len(cands)} 个")

        def replay(u: str) -> tuple[str, object]:
            try:
                _, body = self.http.get(u, referer=seed, timeout=15)
                return u, json.loads(body)
            except (HttpError, json.JSONDecodeError):
                return u, None

        workers = max(2, min(meta.concurrency + 2, len(cands)))
        with futures.ThreadPoolExecutor(max_workers=workers) as ex:
            results = list(ex.map(replay, cands))

        best: dict[int, Stream] = {}
        best_total = 0
        best_ep = ""
        best_title = ""
        best_listed = 0
        # 关联/推荐接口里的「集数」说的是别的剧：2048 的 /short-dramas/355/related 声明 8 集，
        # 而本剧 /short-dramas/355?productId=1 声明 6 集、页面正文也是 6 —— 不排除它必然把集数撑大。
        recommend_url = re.compile(r"(related|recommend|similar|guess|hot|rank|like)", re.I)
        for endpoint, data in results:
            if data is None:
                continue
            found = self._episodes_from_json(data, endpoint, seed)
            total = detect_total_from_json(data)
            # 选集数组长度是本剧选集容器的大小，比任何「声明集数」都可信
            listed = detect_episode_list_len(data)
            res.log(f"接口 {endpoint[:70]} → 集数声明={total} 选集数组={listed} 可取流={len(found)}")
            if recommend_url.search(urllib.parse.urlparse(endpoint).path):
                total = 0
                listed = 0
            if listed:
                # 选集数组长度优先（本剧选集容器的客观大小）
                total = listed
                best_listed = max(best_listed, listed)
            if len(found) > len(best) or (len(found) == len(best) and total > best_total):
                best, best_ep = found, endpoint
                best_title = self._title_from_json(data) or best_title
            elif total > best_total and not best_title:
                best_title = self._title_from_json(data) or best_title
            best_total = max(best_total, total)
            if len(found) >= 2:
                res.log(f"接口命中 {len(found)} 集：{endpoint[:80]}")
        if best_listed:
            res.total_sources["选集数组"] = best_listed
        return best, best_total, ([best_ep] if best_ep else []), best_title

    @staticmethod
    def _title_from_json(data) -> str:
        """从接口 JSON 里取剧名（短剧站的详情接口几乎都带 title / dramaName）。"""
        found: list[str] = []

        def walk(node, depth=0):
            if depth > 6:
                return
            if isinstance(node, dict):
                for k in ("title", "dramaName", "drama_name", "name", "videoTitle"):
                    v = node.get(k)
                    if isinstance(v, str) and 2 <= len(v) <= 60 and not found:
                        found.append(v.strip())
                for v in node.values():
                    walk(v, depth + 1)
            elif isinstance(node, list):
                for v in node[:20]:
                    walk(v, depth + 1)

        walk(data)
        if not found:
            return ""
        # 优先取不含「第N集」的整体剧名
        for t in found:
            if not re.search(r"第\s*\d+\s*[集话話期]", t):
                return t
        return found[0]

    @staticmethod
    def _episodes_from_json(data, endpoint: str, referer: str) -> dict[int, Stream]:
        """从任意 JSON 里挖「集号 + 播放地址」对。

        不假设字段名：任何对象里只要同时有「集号样字段」和「地址样字段」就算一条，
        地址必须像媒体（.m3u8/.mp4），最终还要真取一次确认。
        Referer 用页面地址而不是接口地址 —— 下载器拿到的是页面级请求头。
        """
        ep_keys = ("episodeNo", "episode_no", "episodeNumber", "ep_num", "episode",
                   "ep", "number", "index", "sort", "serial", "n")
        url_keys = ("videoUrl", "video_url", "playUrl", "play_url", "source_url", "sourceUrl",
                    "hls_url", "hlsUrl", "m3u8", "m3u8Url", "url", "src", "contentUrl")
        out: dict[int, Stream] = {}

        # 2048 这类接口把「第 1 集」写成完整 URL，其余集却只给相对路径
        # （jpe/20261204/.../x.m3u8）。旧代码只收 http 开头的地址，于是一整季只剩 1-2 集，
        # 报告里被误写成「接口只给 2 集」。这里先在同批 JSON 里找一个完整媒体地址当 base，
        # 再把相对路径补全 —— 不猜域名，只复用接口自己给出的源站。
        base_origin = ""

        def find_base(node):
            nonlocal base_origin
            if base_origin:
                return
            if isinstance(node, dict):
                for v in node.values():
                    find_base(v)
            elif isinstance(node, list):
                for v in node:
                    find_base(v)
            elif isinstance(node, str) and node.startswith("http") and (
                    ".m3u8" in node.lower() or ".mp4" in node.lower()):
                p = urllib.parse.urlparse(node)
                if p.scheme and p.netloc:
                    base_origin = f"{p.scheme}://{p.netloc}"

        find_base(data)
        if not base_origin:
            p = urllib.parse.urlparse(endpoint)
            base_origin = f"{p.scheme}://{p.netloc}" if p.scheme and p.netloc else ""

        def absolute(v: str) -> str:
            """把「相对媒体路径」补成绝对地址；补不了就返回空串（宁可没有，也不编地址）。"""
            if v.startswith("//"):
                return urllib.parse.urljoin(base_origin or endpoint, v)
            if v.startswith("/"):
                return urllib.parse.urljoin(base_origin, v) if base_origin else ""
            if base_origin and not v.startswith(("data:", "blob:", "javascript:")):
                return urllib.parse.urljoin(base_origin + "/", v)
            return ""

        def walk(node):
            if isinstance(node, dict):
                ep = 0
                for k in ep_keys:
                    v = node.get(k)
                    if isinstance(v, bool):
                        continue
                    if isinstance(v, (int, float)) and 0 < int(v) <= 999:
                        ep = int(v)
                        break
                    if isinstance(v, str) and v.isdigit() and 0 < int(v) <= 999:
                        ep = int(v)
                        break
                url = ""
                for k in url_keys:
                    v = node.get(k)
                    if not isinstance(v, str):
                        continue
                    low = v.lower()
                    if ".m3u8" not in low and ".mp4" not in low:
                        continue
                    if v.startswith("http"):
                        url = v
                        break
                    fixed = absolute(v)
                    if fixed:
                        url = fixed
                        break
                if ep and url:
                    out.setdefault(ep, Stream(ep=ep, url=url, headers=default_headers(referer),
                                              via="api", page=referer))
                for v in node.values():
                    walk(v)
            elif isinstance(node, list):
                for v in node:
                    walk(v)

        walk(data)
        return out

    # ------------------------------------------------------------ 分集页并发
    def _harvest_episode_pages(self, ep_pages: dict[int, str], seed: str, meta: SiteMeta,
                               total: int) -> dict[int, Stream]:
        """站内并发拉分集页，从 HTML 里挖该集 m3u8（橙果这类 SSR 站一条即中）。"""
        targets = [(ep, url) for ep, url in sorted(ep_pages.items()) if 1 <= ep <= total]
        if not targets:
            return {}

        def score(url: str) -> int:
            """多个候选 m3u8 时挑最像「真流」的：带签名参数的优先，其次更长的（哈希更长）。"""
            s = 0
            if re.search(r"(auth_key|token|sign|expire|st=|e=)", url, re.I):
                s += 100
            return s + min(len(url) // 40, 40)

        def one(item: tuple[int, str]) -> tuple[int, Stream | None]:
            ep, page = item
            try:
                _, html = self.http.get(page, referer=seed, timeout=20)
            except HttpError:
                return ep, None
            hits = extract_m3u8(html)
            if not hits:
                return ep, None
            hits.sort(key=score, reverse=True)
            url = hits[0]
            if url.startswith("/"):
                url = urllib.parse.urljoin(page, url)
            return ep, Stream(ep=ep, url=url, headers=default_headers(page),
                              via="http-page", page=page)

        out: dict[int, Stream] = {}
        workers = max(2, min(meta.concurrency + 2, len(targets)))
        with futures.ThreadPoolExecutor(max_workers=workers) as ex:
            for ep, s in ex.map(one, targets):
                if s:
                    out[ep] = s
        return out

    # ------------------------------------------------------------ 浏览器 iframe 并发
    def _attr_iframes(self, chunk: list[int], ep_pages: dict[int, str],
                      got: dict[int, Stream]) -> int:
        """按「iframe 自己的 performance」精确归属，返回本轮新增集数。

        归属链：iframe.src（分集页地址）→ 集号；iframe 内部 performance 里的 m3u8 → 地址；
        再用 url_sig 到 CDP 嗅探结果里取一份**带真实请求头**的同一条流。
        嗅探不到也不放弃：performance 里那条地址本身就是播放器真实请求过的，
        请求头退回该集分集页的默认头（后续三段式校验会真拉一次，取不到就会被判不合格）。
        """
        raw = self.browser.eval(IFRAME_MEDIA_JS)
        if isinstance(raw, str):
            try:
                items = json.loads(raw)
            except json.JSONDecodeError:
                return 0
        else:
            items = raw
        if not isinstance(items, list):
            return 0
        sniff: dict[str, Stream] = {}
        for s in self.browser.media():
            sniff.setdefault(url_sig(s.url), s)
        # 顺序兜底：有些站第 1 集的分集页不带集号（黄桃 /video/37962/、黄果 /video/117/），
        # 从地址里推不出集号。探针 iframe 是按注入顺序追加的，DOM 顺序 == 本批集号顺序，
        # 数量对得上就按序回填，避免第 1 集只能靠「名字猜」这种弱证据归属。
        order_fallback: dict[int, int] = {}
        if len(items) == len(chunk):
            order_fallback = {i: ep for i, ep in enumerate(chunk)}
        added = 0
        for idx, it in enumerate(items):
            if not isinstance(it, dict):
                continue
            src = str(it.get("src") or "")
            ep = ep_from(src)
            if ep not in chunk:
                ep = order_fallback.get(idx, 0)
            if ep not in chunk or ep in got:
                continue
            urls = [u for u in (it.get("m3u8") or []) if isinstance(u, str)]
            if not urls:
                continue
            # 优先取能与嗅探结果对上号的那条（说明它确实是网络层真实发生的请求）；
            # 都对不上就取最后一条（hls.js 先 master 后 media 清单，末尾更具体）。
            hit = next((u for u in urls if url_sig(u) in sniff), "")
            url = hit or urls[-1]
            src = sniff.get(url_sig(url))
            page = ep_pages.get(ep, "")
            if src:
                g = Stream(ep=ep, url=src.url, headers=list(src.headers),
                           via="browser-iframe", page=page, src_page=src.src_page)
            else:
                g = Stream(ep=ep, url=url, headers=default_headers(page),
                           via="iframe-perf", page=page)
            got[ep] = g
            added += 1
        return added

    def _harvest_iframes(self, ep_pages: dict[int, str], missing: list[int],
                         meta: SiteMeta, res: SiteResult | None = None) -> dict[int, Stream]:
        """页内并发 iframe：浏览器单实例不能并发导航，但可以并发渲染多个 iframe。

        每个 iframe 里的播放器会自己发流请求，CDP 抓到的是**带真实请求头**的地址，
        这是黄瓜/黄果/黄桃一族唯一可靠的取流方式。
        """
        todo = [e for e in missing if ep_pages.get(e)]
        if not todo:
            return {}
        # 反向表：分集页地址 → 集号。判定归属只看**流自己的 Referer**：
        # 名字（{剧名} 第NN集）在某些路径上取自顶层页标题，会滞后一两集甚至连集
        # （交付报告实测：野果第04集配到 ep-6 页的流，于是 ep-7/ep-8 各出现两次，
        # 第04、05 集的内容实际是第 6、7 集）。Referer 是浏览器自己写的，不会说谎。
        rev = {page_key(u): e for e, u in ep_pages.items() if u}
        batch = max(2, min(meta.concurrency, 8))
        # 播放器初始化 + 首帧请求有随机性：单轮固定等待必然会漏掉最后几集（实测黄桃 8 集漏 7、8）。
        # 所以按「轮」来：每轮只重试还缺的集，等待时间逐轮加长，最多 3 轮。
        base_settle = max(10.0, meta.settle_ms / 1000.0 + 9.0)
        got: dict[int, Stream] = {}
        injected = 0          # 实际成功注入的 iframe 个数（跨轮累加）
        batches = 0           # 发起的批次
        for round_no in range(3):
            if not todo:
                break
            settle = base_settle + round_no * 4.0
            for i in range(0, len(todo), batch):
                chunk = todo[i:i + batch]
                batches += 1
                self.browser.clear_iframes()
                n = self.browser.inject_iframes([ep_pages[e] for e in chunk])
                if n < len(chunk):
                    # 注入没生效就没必要干等：清一次再注（上一站的探针容器偶尔会残留）
                    self.browser.clear_iframes()
                    time.sleep(1.0)
                    n = self.browser.inject_iframes([ep_pages[e] for e in chunk])
                    print(f"    iframe 重新注入：{n}/{len(chunk)}", flush=True)
                injected += n
                last_attr = 0.0
                wait_until = time.time() + settle
                while time.time() < wait_until:
                    time.sleep(2.0)
                    for s in self.browser.media():
                        # 只有当这条流的 Referer 正好是本批某一集的分集页时才收；
                        # 拿不到 Referer 的（极少）退回名字推断，并记为弱证据，报告里可追溯。
                        true_ep = rev.get(page_key(s.src_page)) if s.src_page else 0
                        if true_ep and true_ep in todo and true_ep not in got:
                            s.ep = true_ep
                            s.page = ep_pages[true_ep]
                            s.via = "browser-iframe"
                            got[true_ep] = s
                        elif len(chunk) == 1 and s.ep == chunk[0]:
                            # 单 iframe 批次不存在「谁发的」歧义：缓冲里此刻的流只能来自它。
                            # 很多 CDN 的 Referer 是清单自身地址（黄桃实测），映射不上时走这条。
                            s.page = ep_pages.get(chunk[0], "")
                            s.via = "browser-iframe"
                            got[chunk[0]] = s
                        elif not s.src_page and s.ep in chunk and s.ep not in got:
                            s.page = ep_pages.get(s.ep, "")
                            s.via = "iframe-weak"
                            got[s.ep] = s
                    # 每 4 秒按 iframe 自己的 performance 归属一次：这是黄桃这类
                    # 「Referer 写成清单地址、名字靠猜」站点的唯一精确归属通路。
                    if time.time() - last_attr >= 4.0:
                        last_attr = time.time()
                        self._attr_iframes(chunk, ep_pages, got)
                    if all(e in got for e in chunk):
                        break
            todo = [e for e in todo if e not in got]
            if todo and round_no == 0 and not got:
                # 一轮下来一条都没拿到：先补一次真实点击（自动播放被拦是首因，见 click_iframes），
                # 再点页面遮罩（年龄/条款门）。两者都不做就会白等后面两轮。
                clicks = self.browser.click_iframes()
                if clicks:
                    print(f"    iframe 首轮零命中，已补点 {clicks} 个播放器画面", flush=True)
                    time.sleep(8.0)
                    for s in self.browser.media():
                        true_ep = rev.get(page_key(s.src_page)) if s.src_page else 0
                        if true_ep and true_ep in todo and true_ep not in got:
                            s.ep = true_ep
                            s.page = ep_pages[true_ep]
                            s.via = "browser-iframe"
                            got[true_ep] = s
                    self._attr_iframes(chunk, ep_pages, got)
                else:
                    # 点不到探针层（说明页面自己弹了遮罩/弹窗），才去点页面遮罩。
                    # 必须先清掉探针层：它在最上层，不清就挡着遮罩按钮，点了也没用。
                    self.browser.clear_iframes()
                    print("    iframe 首轮零命中，补点一次页面遮罩后重试", flush=True)
                    self.browser.dismiss_gate()
            if todo:
                print(f"    iframe 第{round_no + 1}轮后仍缺 {len(todo)} 集：{todo[:8]}", flush=True)
        self.browser.clear_iframes()
        if res is not None:
            # 每站都留下「注入 / 命中 / 缺」三个数，跨站退化一眼能看出来
            res.counts["iframe_inject"] = injected
            res.counts["iframe_batches"] = batches
            res.counts["iframe_miss"] = len(todo)
        print(f"    iframe 统计：批次 {batches} · 注入 {injected} · 命中 {len(got)} · "
              f"未命中 {len(todo)}", flush=True)
        return got

    # ------------------------------------------------------------ 逐集导航兜底
    def _detect_play_mode(self, res: SiteResult, html: str) -> None:
        """判定「取不到流」的形态：fMP4/MSE 直取（无 HLS 清单）还是 HLS 被拒。

        柚子是前者：播放走 POST /api/playback 拿会话凭证 + /media/.../init.mp4 + *.m4s 分片，
        页面里那条 master.m3u8 是它的历史遗留，凭证过期后一律 403。把这种情况写成
        「CDN 封本机 IP」会让下游以为换 IP 就能解决，实际上换了也没用（站点根本不发 m3u8）。
        """
        perf = self.browser.perf_urls()
        mse_hint = bool(re.search(r"mode=mse|init\.mp4|/api/playback", html or "", re.I)) or any(
            re.search(r"/api/playback|init\.mp4|\.m4s(?:\?|$)", u, re.I) for u in perf)
        if mse_hint:
            res.play_mode = ("fMP4/MSE（/api/playback?mode=mse 取会话凭证，媒体是 *.m4s 分片；"
                             "站点不发 HLS 清单）")
            res.log(f"播放形态：{res.play_mode}")

    def _harvest_by_navigation(self, ep_pages: dict[int, str], missing: list[int],
                               meta: SiteMeta) -> dict[int, Stream]:
        """最后一招：逐集导航 + 真实鼠标点击播放（穿透跨域 iframe），单线程。

        只对仍然缺的集做，且不超过 6 集 —— 单集要等 15 秒左右，缺得多时应该先接受
        「如实记缺口」，而不是把整站拖到十分钟以上。

        嗅探器抓不到时再用 `performance` 资源表兜底：黄瓜第 1 集（剧集根路径）的播放器
        是 MSE(blob) 起播，但加载过程中确实发过一条 m3u8 请求，CDP 的媒体钩子没记录、
        `performance` 里却留着 —— 这条兜底就是给这种情况用的（请求头用页面 Referer 补）。
        """
        todo = [e for e in missing if ep_pages.get(e)]
        settle = max(3.5, meta.settle_ms / 1000.0 + 2.0)
        rev3 = {page_key(u): e for e, u in ep_pages.items() if u}
        got: dict[int, Stream] = {}
        for ep in todo:
            page = ep_pages[ep]
            self.browser.clear_media()
            self.browser.goto(page, settle=settle)
            # 导航是一次一集：清过缓冲之后，此刻出现的流只能来自本集页面。
            # 唯一要挡的是「Referer 明明白白指向另一集分集页」的迟到请求；
            # Referer 是 CDN 地址/空的情况（黄桃、野果都这样）不能当反证，否则永远抓不到流。
            def on_page(s, _ep=ep):
                r = page_key(s.src_page) if s.src_page else ""
                return not r or rev3.get(r, _ep) == _ep
            hits = [s for s in self.browser.media() if on_page(s)]
            if not hits:
                pt = self.browser.player_point()
                if pt:
                    self.browser.click_at(pt["x"], pt["y"])
                    time.sleep(8.0)
                    hits = [s for s in self.browser.media() if on_page(s)]
            if not hits:
                perf = [u for u in self.browser.perf_urls() if ".m3u8" in u.lower()]
                if perf:
                    best = max(perf, key=lambda u: len(u.split("?")[0]))
                    hits = [Stream(ep=ep, url=best, headers=default_headers(page),
                                   via="perf", page=page)]
                    print(f"    第{ep}集嗅探为空，改用 performance 资源表兜底：{best[:80]}",
                          flush=True)
            if hits:
                s = hits[0]
                s.ep = ep
                s.page = page
                s.via = s.via if s.via in ("perf",) else "browser-nav"
                got[ep] = s
        return got

    # ------------------------------------------------------------ 三段式验证
    def _verify_triplets(self, res: SiteResult, sample: int = 4) -> None:
        """把三段式里的 url + 请求头原样发一次，确认拿到 #EXTM3U。

        这是「三段式可被下载器直接使用」的唯一硬证据；全量校验（短剧集数不多，
        m3u8 只有几 KB），失败集号写进报告，绝不假装通过。
        """
        items: list[tuple[int, str, str, list[str]]] = []
        for ep, s in res.streams.items():
            parsed = parse_triplet(build_triplet("x", s.url, s.headers))
            if not parsed:
                res.unverified_eps.append(ep)
                continue
            items.append((ep, s.url, s.url, s.headers))
        if not items:
            return

        def check(item: tuple[int, str, str, list[str]]) -> tuple[int, bool, str]:
            ep, url, _, headers = item
            header_map: dict[str, str] = {}
            for h in headers:
                if ":" in h:
                    k, v = h.split(":", 1)
                    header_map[k.strip()] = v.strip()
            header_map.setdefault("User-Agent", UA)
            try:
                req = urllib.request.Request(url, headers=header_map)
                with OPENER.open(req, timeout=20) as r:
                    body = r.read(1024).decode("utf-8", "replace")
                    status = r.status
            except urllib.error.HTTPError as e:
                return ep, False, f"HTTP {e.code}"
            except Exception as e:  # noqa: BLE001 - 校验失败只影响该集判定
                return ep, False, f"{type(e).__name__}: {str(e)[:60]}"
            ok = status == 200 and "#EXTM3U" in body
            return ep, ok, (f"HTTP {status} #EXTM3U" if ok else f"HTTP {status} 非 m3u8")

        with futures.ThreadPoolExecutor(max_workers=8) as ex:
            results = list(ex.map(check, items))
        for ep, ok, note in results:
            s = res.streams.get(ep)
            if s:
                s.verified = ok
                s.verify_note = note
            if not ok:
                res.unverified_eps.append(ep)
            elif len(res.verify_samples) < sample:
                res.verify_samples.append(
                    f"第{ep:02d}集 {res.streams[ep].url[:96]}… → {note}")
        res.unverified_eps = sorted(set(res.unverified_eps))

    # ------------------------------------------------------------ 种子页恢复
    def _recover_seed(self, meta: SiteMeta, seed: str, host: str,
                      res: SiteResult | None = None) -> str:
        """种子路径失效/是首页时，从站点首页挑一部「真有多集」的剧。

        做法：先按配置模板的路径前缀筛出候选剧集页，再逐个取 HTML 数一下同剧分集链接，
        取集数最多的那部 —— 单集短剧（橙果首页上就有）会把验证变成「1/1 集」的假通过。
        """
        base = f"https://{host}/"
        try:
            _, html = self.http.get(base, timeout=20)
        except HttpError:
            return "", {}
        prefixes = [p.split("{")[0] for p in (meta.episode_route, meta.detail_route) if p]
        cands: list[str] = []
        for href in re.findall(r'href=["\']([^"\']+)["\']', html):
            if href.startswith(("javascript:", "#", "mailto:")):
                continue
            u = urllib.parse.urljoin(base, href)
            if urllib.parse.urlparse(u).netloc.lower() != host.lower():
                continue
            path = urllib.parse.urlparse(u).path
            if any(p and path.startswith(p) for p in prefixes) or ep_from(path):
                cands.append(u)
        # 候选要放宽：全集免费的往往不是首页排最前的大剧（橙果首页前几部都是 13-18 集、
        # 后段带付费墙）。16 个候选 × 每部一次 HTML，成本约十几秒，换来「能挑到全免剧」。
        cands = list(dict.fromkeys(cands))[:8]
        if not cands:
            return "", {}

        ranked: list[tuple[int, str, str, dict[int, str], bool]] = []
        for u in cands:
            try:
                _, h = self.http.get(u, timeout=15)
            except HttpError:
                continue
            # 站点会把「剧被删」的地址渲染成 404 页，但 404 页里仍有推荐位的分集链接，
            # 只看链接数会把它当成集数最多的好候选（野果上一轮的 3506 就是这样：
            # 标题是「404页 - 页面不存在」，链接却有 18 条）。标题带 404 的一律排到最后。
            tm = re.search(r"<title>([^<]*)</title>", h, re.I)
            title_txt = tm.group(1) if tm else ""
            dead = ("404" in title_txt) or ("页面不存在" in title_txt) or ("找不到" in title_txt)
            # 只数「同剧」的分集链接：同一部剧可能分多个段落/季，别的段落会把集数虚高
            # （橙果的 /play/{slug}/{ep} 就是这样）。分集地址大多在内联 JSON 里而非 <a href>，
            # 所以在整段 HTML 文本里数；前缀只取路径，页面存的是相对路径。
            # 优先用「分集页前缀」（野果详情页里的分集链接在 /drama/video/{id}/ep-N/ 下），
            # 拿不到模板时退回「同目录 + 数字」的粗匹配。
            p = urllib.parse.urlparse(u)
            root = f"{p.scheme}://{p.netloc}"
            eps: dict[int, str] = {}
            ep_prefix = self._ep_prefix(u, meta)
            if ep_prefix:
                for m in re.finditer(re.escape(ep_prefix) + r'([^"\'\s<>\\]{1,16})', h):
                    tail = m.group(1).rstrip("/")
                    if not tail:
                        continue
                    ep = ep_from(ep_prefix + tail)
                    if 1 <= ep <= 200:
                        eps.setdefault(ep, root + ep_prefix + tail)
            if not eps:
                dir_prefix = p.path.rsplit("/", 1)[0] + "/"
                for m in re.finditer(re.escape(dir_prefix) + r"(\d{1,3})(?![0-9])", h):
                    ep = int(m.group(1))
                    if 1 <= ep <= 200:
                        eps.setdefault(ep, root + dir_prefix + str(ep))
            ranked.append((len(eps), u, h, eps, dead))
            if res is not None:
                res.log(f"候选剧集页 {u} → 同剧分集链接 {len(eps)} 条"
                        f"{'（404 页，降级）' if dead else ''}")
            # 早停：只要碰到一部「活页 + 十几集」的剧就没必要继续扫。
            # 每个候选一次 HTML 要十几秒（站点慢），16 个候选能白花三四分钟，
            # 而集数最多的一般就在首页前几个（野果 3506 在第 4 个，橙果前 3 个就够挑）。
            if not dead and len(eps) >= 15:
                break
        if not ranked:
            return cands[0], {}

        # 死链排最后，其余按集数降序
        ranked.sort(key=lambda x: (x[4], -x[0]))

        # 非 SSR 出流的站（野果/黄桃这类：流在播放器/iframe 里，分集页源码根本没有 m3u8）
        # 做「页面是否含 m3u8」的抽样毫无意义，只会把恢复流程拖成十几个 15 秒超时。
        if not any(".m3u8" in item[2] for item in ranked[:3]):
            best = ranked[0]
            if res is not None:
                res.log(f"分集页源码不含 m3u8（非 SSR 出流站），跳过取流预检，"
                        f"按集数选 {best[1]}")
            return best[1], {best[3][e]: "" for e in best[3]}

        # 集数多的剧常常「前 N 集免费、后面付费墙」（橙果 13 集剧只免费 10 集）。
        # 所以按集数降序逐部预检，规则是「抽样全过 → 全量逐集复检 → 一集不缺才用它」：
        #   · 抽样只花 5 个请求，能快速刷掉付费墙剧；
        #   · 全量复检保证选中的剧确实全集免费，宁可选集数少一点的，也不要交一部缺集的报告。
        best_free: tuple[int, str, dict[int, str]] = (0, "", {})
        # 最多试 10 部：橙果实测第 7 部就是「8 集全免」，再往后只会更小
        for n, u, h, eps, _dead in ranked[:10]:
            if len(eps) < 2:
                continue
            order = sorted(eps)
            if len(order) <= 5:
                probe_eps = order
            else:
                # 首尾 + 正中：付费墙既可能在后段，也可能在中间插「会员解锁」
                mid = order[len(order) // 2]
                probe_eps = list(dict.fromkeys([order[0], order[1], mid, order[-2], order[-1]]))
            probe = [eps[e] for e in probe_eps]
            ok = self._count_stream_pages(probe, meta.concurrency)
            if res is not None:
                res.log(f"取流预检 {u} → {ok}/{len(probe)} 集页面含 m3u8（抽样）")
            if ok > best_free[0]:
                best_free = (ok, u, eps)
            if ok < len(probe):
                continue
            # 抽样全过才值得花全量请求：确认「整部剧没有一集是付费墙」
            all_ok = self._count_stream_pages([eps[e] for e in order], meta.concurrency)
            if res is not None:
                res.log(f"全量复检 {u} → {all_ok}/{len(order)} 集含 m3u8")
            if all_ok == len(order):
                return u, {eps[e]: "" for e in eps}
        if best_free[1]:
            # 全都过不了预检：退到「免费集最多」的那部，缺口交给上层如实记 FAIL
            return best_free[1], {best_free[2][e]: "" for e in best_free[2]}
        best = ranked[0]
        return best[1], {best[3][e]: "" for e in best[3]}

    def _count_stream_pages(self, urls: list[str], concurrency: int) -> int:
        """并发统计这些分集页里有多少页直接带 m3u8（用于挑一部「全免费」的剧）。"""

        def one(u: str) -> bool:
            try:
                _, h = self.http.get(u, timeout=10)
            except HttpError:
                return False
            return ".m3u8" in h

        workers = max(2, min(concurrency + 4, len(urls)))
        with futures.ThreadPoolExecutor(max_workers=workers) as ex:
            return sum(1 for ok in ex.map(one, urls) if ok)

    # ------------------------------------------------------------ 收尾
    @staticmethod
    def _finalize(res: SiteResult) -> None:
        res.checks["links_ok"] = bool(res.ep_pages) and len(res.ep_pages) >= res.total > 0
        if res.status == "PASS" and not all(res.checks.values()):
            res.status = "FAIL"
            res.note = (res.note + " · 复核未通过："
                        + ",".join(k for k, v in res.checks.items() if not v))


# ================================================================ 报告
def write_report(results: list[SiteResult], pool: DomainPool, sites: dict[str, SiteMeta],
                 out: Path, mcp_info: dict) -> None:
    lines: list[str] = []
    add = lines.append
    add("=" * 96)
    add("一键分析 · 编排器报告（域名池 / 逐站独立调试 / 站点内多线程 / 三段式）")
    add(f"生成时间：{time.strftime('%Y-%m-%d %H:%M:%S')}")
    add(f"MCP 服务：{MCP_URL}")
    add(f"服务端：{mcp_info.get('server', {}).get('name', '?')} "
        f"v{mcp_info.get('server', {}).get('version', '?')} · 工具 {len(mcp_info.get('tools', []))} 个")
    add("三段式格式：name#url#full-request（第三段请求头之间用字面量 \\n 连接）")
    add("抓流通路：接口直取(HTTP) / 分集页直取(HTTP 并发) / 浏览器 CDP 网络层(iframe 并发)")
    add("说明：全程不读取、不注入、不执行任何油猴脚本逻辑；脚本只用于提供域名元数据与数据样例格式。")
    add("=" * 96)

    # 页面前置动作：只取脚本 SITES 表里 click/unmask 声明的「事实」（哪些站有年龄门/广告接管态），
    # 不复制、不调用脚本的任何抓取实现。用途是解释「为什么某站必须点一下才出流」，
    # 以及让报告能对上「脚本覆盖的域名」与「本次实际爬取的页面」两张皮。
    page_acts = {
        "yeguo": "年龄门：必须点「已满18岁/继续观看」，不点则 video.readyState=0",
        "youzi": "年龄门：必须点「继续」；点掉后播放器才初始化（本站为 fMP4/MSE）",
        "2048": "播放器存在广告接管态（is-media-hidden）与 .v32-preroll 贴片，需等广告结束/解除隐藏态",
        "huangguo": "年龄/登录弹窗：点「进入/关闭」后播放器才挂载",
        "huangtao": "登录/永久地址弹窗：点关闭；播放器本身直接可用",
        "huanggua": "年龄弹窗：点「进入/关闭」；首集走剧集根路径",
        "chengguo": "无强制前置（SSR 分集页正文直接带 m3u8）",
    }
    add("")
    add("【零、站点页面形态（脚本覆盖域名 ↔ 本次实际爬取页面）】")
    add("说明：域名与页面前置动作只取脚本 @match / SITES 的声明（元数据），"
        "不读取、不复制其抓取实现；页面模板取自站点配置。")
    add("-" * 96)
    for r in results:
        meta = sites.get(r.sid)
        add(f"● {r.site}（{r.sid}）")
        add(f"   脚本覆盖域名：{', '.join(meta.hosts) if meta and meta.hosts else '(无)'}")
        add(f"   详情页模板  ：{(meta.detail_route if meta else '') or '(无)'}"
            f"    分集页模板：{(meta.episode_route if meta else '') or '(无)'}")
        add(f"   页面前置动作：{page_acts.get(r.sid, '无强制前置')}")
        add(f"   实际爬取页面：{r.seed}")
        add(f"   实测播放形态：{r.play_mode or ('HLS（m3u8 直取/嗅探成功）' if r.triplets else '未判定')}")

    add("")
    add("【一、站点域名池（访问前刷新：可用域名 + 检查时间）】")
    add(f"缓存文件：{POOL_CACHE}")
    add("-" * 96)
    for sid, meta in sites.items():
        entry = pool.data.get(sid, {})
        if not entry:
            continue
        add(f"● {meta.name}（{sid}）  检查时间 {entry.get('checked_at', '-')}")
        add(f"   可用域名：{', '.join(entry.get('available', [])) or '(均不可达)'}")
        add(f"   候选域名：{', '.join(entry.get('hosts', [])) or '(无)'}")
        if entry.get("discovered"):
            add(f"   动态发现：{', '.join(entry['discovered'])}")
        for p in entry.get("probe", []):
            flag = "✓" if p.get("ok") else "✗"
            add(f"     {flag} {p['host']:<24} {p.get('status', 0):<4} "
                f"{p.get('title', '')[:28]:<30} {p.get('reason', '')}")

    add("")
    add("【二、逐站点调试（顺序独立 · 单站失败不中断）】")
    passed = 0
    for r in results:
        if r.status == "PASS":
            passed += 1
        add("")
        add("-" * 96)
        add(f"站点：{r.site}（{r.sid}）    状态：{r.status}")
        add(f"  结论        ：{r.note}")
        add(f"  种子页      ：{r.seed}")
        add(f"  页面标题    ：{r.page_title}")
        add(f"  剧名        ：{r.series or '-'}")
        add(f"  可用域名池  ：{', '.join(r.domain_available) or '(均不可达)'}"
            f"   检查时间 {r.domain_checked_at or '-'}")
        add(f"  尝试过的入口：{' → '.join(r.tried_hosts) or '(无)'}")
        for t in r.host_titles:
            add(f"     · {t}")
        src = "，".join(f"{k}={v}" for k, v in r.total_sources.items() if v is not None)
        add(f"  识别总集数  ：{r.total}   [{src}]  "
            f"{'OK' if r.checks['total_ok'] else 'FAIL'}")
        if r.total_conflict:
            add(f"  集数冲突    ：{r.total_conflict}")
        add(f"  链接映射    ：{len(r.ep_pages)} 条   "
            f"[{'OK' if r.checks['links_ok'] else 'FAIL'}]")
        add(f"  三段式结果  ：{len(r.triplets)} 条   "
            f"[{'OK' if r.checks['triplet_ok'] else 'FAIL'}]")
        if r.counts:
            add(f"  抓取通路    ：接口 {r.counts.get('api', 0)} 集 · "
                f"分集页 {r.counts.get('http', 0)} 集 · "
                f"iframe {r.counts.get('iframe', 0)} 集 · "
                f"逐集导航 {r.counts.get('navigate', 0)} 集")
            if r.counts.get("iframe_batches") is not None:
                add(f"  iframe 统计 ：批次 {r.counts.get('iframe_batches', 0)} · "
                    f"注入 {r.counts.get('iframe_inject', 0)} · "
                    f"命中 {r.counts.get('iframe', 0)} · "
                    f"未命中 {r.counts.get('iframe_miss', 0)}")
        if r.play_mode:
            add(f"  播放形态    ：{r.play_mode}")
        if r.api_endpoints:
            add(f"  命中接口    ：{', '.join(r.api_endpoints)}")
        if r.missing_eps:
            add(f"  缺三段式的集：{r.missing_eps}")
        if r.unverified_eps:
            add(f"  取流未通过的集：{r.unverified_eps}")
        if r.verify_samples:
            add("  抽检（带报告请求头真实请求）：")
            for s in r.verify_samples:
                add(f"     · {s}")
        if r.timeline:
            add("  调试日志    ：")
            for t in r.timeline:
                add(f"     {t}")
        if r.ep_pages:
            add("  --- 集号 → 分集页 ---")
            for ep in sorted(r.ep_pages):
                add(f"    {ep:>3}  {r.ep_pages[ep]}")
        if r.streams:
            add("  --- 集号 → 直播地址（来源 / 校验）---")
            for ep in sorted(r.streams):
                s = r.streams[ep]
                add(f"    {ep:>3}  [{s.via:<13}] {'✓' if s.verified else '✗'} "
                    f"{s.verify_note or '-'}  {s.url[:110]}")
        if r.triplets:
            add("  --- 三段式结果（name#url#full-request，可直接粘进任务队列）---")
            for i, t in enumerate(r.triplets, 1):
                add(f"    [{i:>2}] {t}")

    add("")
    add("=" * 96)
    add(f"汇总：{passed}/{len(results)} 个站点三项全过")
    for r in results:
        add(f"  {'PASS' if r.status == 'PASS' else 'FAIL'}  {r.site:<10} 集数={r.total:<3} "
            f"映射={len(r.ep_pages):<3} 三段式={len(r.triplets):<3} 域名="
            f"{len(r.domain_available)}")
    add("=" * 96)
    out.parent.mkdir(parents=True, exist_ok=True)
    out.write_text("\n".join(lines) + "\n", encoding="utf-8")


# ================================================================ main
def acquire_instance_lock() -> object | None:
    """拿单实例排他锁；已被别的进程占用则返回 None。

    用文件字节锁（Windows 走 msvcrt.locking / 其它平台走 fcntl.flock）而不是
    「看 PID 是否活着」：进程被强杀时锁由操作系统自动释放，不会留下死锁文件。
    """
    try:
        LOCK_PATH.parent.mkdir(parents=True, exist_ok=True)
        fh = open(LOCK_PATH, "a+", encoding="utf-8")
    except OSError:
        return None
    try:
        if os.name == "nt":
            import msvcrt
            fh.seek(0)
            msvcrt.locking(fh.fileno(), msvcrt.LK_NBLCK, 1)
        else:
            import fcntl
            fcntl.flock(fh.fileno(), fcntl.LOCK_EX | fcntl.LOCK_NB)
    except OSError:
        fh.close()
        return None
    try:
        fh.seek(0)
        fh.truncate()
        fh.write(f"pid={os.getpid()} started={time.strftime('%Y-%m-%d %H:%M:%S')}\n")
        fh.flush()
    except OSError:
        pass  # 写不进 PID 只影响排障，不影响互斥本身
    return fh


def parse_seed_args(items: list[str]) -> tuple[dict[str, str], str]:
    """解析 --seed：`站点id=地址` 可重复，单站调试时也可只给地址（裸地址）。

    返回 (站点id → 地址, 裸地址)。裸地址与多站混用没有唯一含义，交给调用方报错，
    不做「猜一个」的容错 —— 猜错就是整轮跑在别的剧上，比直接报错代价大得多。
    """
    per: dict[str, str] = {}
    bare = ""
    for raw in items or []:
        val = (raw or "").strip()
        if not val:
            continue
        sid, sep, url = val.partition("=")
        if sep and sid and "/" not in sid and ":" not in sid:
            key = sid.strip()
            if key in per:
                raise ValueError(f"--seed 重复指定了同一站点：{key}")
            if not url.strip().lower().startswith(("http://", "https://")):
                raise ValueError(f"--seed {key}= 后面必须是以 http(s):// 开头的剧集页地址")
            per[key] = url.strip()
        else:
            if not val.lower().startswith(("http://", "https://")):
                raise ValueError(f"--seed 无法解析：{val}（写成 站点id=地址 或完整 URL）")
            if bare:
                raise ValueError("--seed 只能给一个裸地址；多站请写 --seed 站点id=地址")
            bare = val
    return per, bare


def main() -> int:
    ap = argparse.ArgumentParser(description="一键分析 · Python MCP 编排器")
    ap.add_argument("--url", help="直接调试指定 URL")
    ap.add_argument("--site", help="调试指定站点 id")
    ap.add_argument("--all", action="store_true", help="按固定顺序调试全部站点")
    ap.add_argument("--out", default=str(DEFAULT_OUT), help="报告路径")
    ap.add_argument("--max-retry", type=int, default=3, help="每站最大尝试次数（含换域名）")
    ap.add_argument("--concurrency", type=int, default=4, help="站点内并发数（配置缺失时用）")
    ap.add_argument("--no-analyze", action="store_true", help="只做域名池+集数+映射，不抓流")
    ap.add_argument("--no-pool-refresh", action="store_true", help="域名池用缓存，不重新探测")
    ap.add_argument("--rebuild-pool", action="store_true", help="只重建域名池缓存后退出")
    ap.add_argument("--seed", action="append", default=[], metavar="SID=URL",
                    help="直接指定剧集页（种子），跳过「从首页挑一部剧」。可重复："
                         "--seed aibyq=https://... --seed 91crdj=https://...；"
                         "单站调试也可只给地址：--site mama --seed https://...")
    args = ap.parse_args()

    # 内部开关：命令行用「--no-xxx」更好读，内部统一成正向语义，避免双否定
    args.analyze = not args.no_analyze
    args.pool_refresh = not args.no_pool_refresh

    # 单实例闸门：MCP 背后只有一个浏览器和一个嗅探器，两个编排器同时跑会互相
    # navigate / clear_media，表现为「第一站正常、后面几站突然全抓不到流」。
    lock = acquire_instance_lock()
    if lock is None:
        print(f"[并发冲突] 另一个编排器实例正在运行（锁文件：{LOCK_PATH}）。\n"
              f"          浏览器与嗅探器只有一份，两个进程同时跑会互相清状态，\n"
              f"          请等它结束，或先 taskkill 掉旧进程再重试。", file=sys.stderr)
        return 4

    try:
        sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    except Exception:  # noqa: BLE001 - 老终端不支持 reconfigure 不算错误
        pass

    http = Http(timeout=25.0)
    sites = load_sites()
    try:
        seed_map, bare_seed = parse_seed_args(args.seed)
    except ValueError as e:
        print(str(e), file=sys.stderr)
        return 2
    # 站点 id 拼错是最常见的误用：当场报错，别等整轮跑完才发现 seed 根本没生效
    unknown = [k for k in seed_map if k not in sites]
    if unknown:
        print(f"--seed 里的站点 id 不存在：{', '.join(unknown)}\n"
              f"可用：{', '.join(sites)}", file=sys.stderr)
        return 2
    # 裸地址（不带 站点id=）只能对单站生效；这类用法错误必须在连浏览器之前就报出来，
    # 否则 MCP 没启动时会先弹「连不上 MCP」，让人以为是环境问题而不是参数问题。
    if bare_seed:
        if args.url:
            print("--url 已经给了地址，不要再给裸 --seed；指定站点请写 --seed 站点id=地址",
                  file=sys.stderr)
            return 2
        if args.all or not args.site:
            print("--seed 只给地址（不带 站点id=）时只能对单站使用："
                  "请配 --site，或写成 --seed 站点id=地址", file=sys.stderr)
            return 2
    pool = DomainPool(http, sites)
    pool.load()

    if args.rebuild_pool:
        for sid, meta in sites.items():
            entry = pool.refresh(meta)
            print(f"  {meta.name:<10} 可用 {len(entry['available'])}/{len(entry['hosts'])}："
                  f"{', '.join(entry['available']) or '(均不可达)'}")
        pool.save()
        print(f"\n域名池已重建：{POOL_CACHE}")
        return 0

    mcp = Mcp()
    try:
        info = mcp.handshake()
    except McpError as e:
        print(f"[MCP 接入失败] {e}", file=sys.stderr)
        return 3
    print(f"MCP 已连接：{info['server'].get('name')} v{info['server'].get('version')} · "
          f"{len(info['tools'])} 个工具")
    print(f"站点配置：{len(sites)} 个 · 域名池缓存：{POOL_CACHE}")

    # 目标 = (站点 id, 直接给的种子地址)。种子地址来自 --seed 时记进 pinned，
    # 该站就不许再回首页挑剧（--url 仍然保持原来的「可被首页恢复」行为）。
    targets: list[tuple[str, str | None]] = []
    pinned: dict[str, str] = dict(seed_map)
    if args.url:
        host = urllib.parse.urlparse(args.url).hostname or ""
        sid = next((k for k, v in sites.items()
                    if any(host == h or host.endswith("." + h) for h in v.hosts)), "")
        if not sid:
            sid = "custom"
            sites[sid] = SiteMeta(sid=sid, name=host, hosts=[host],
                                  concurrency=args.concurrency)
        targets.append((sid, args.url))
    elif args.site:
        if args.site not in sites:
            print(f"未知站点 id：{args.site}（可用：{', '.join(sites)}）", file=sys.stderr)
            return 2
        targets.append((args.site, seed_map.get(args.site)))
    elif args.all:
        targets = [(sid, seed_map.get(sid)) for sid in SEEDS if sid in sites]
        # --seed 里给了不在固定顺序里的站（妈妈/荔枝/香蕉…）也一并跑：一条命令覆盖全部已知站
        targets += [(sid, url) for sid, url in seed_map.items()
                    if sid in sites and sid not in {t[0] for t in targets}]
    elif seed_map:
        # 只给了 --seed：就按给定顺序跑这些站
        targets = [(sid, url) for sid, url in seed_map.items()]
    else:
        print("请指定 --url / --site / --all / --seed（或 --rebuild-pool）", file=sys.stderr)
        return 2

    if bare_seed:
        # 前面已校验过「必须是单站」，这里只剩把地址安到那唯一的目标上
        sid0 = targets[0][0]
        targets[0] = (sid0, bare_seed)
        pinned[sid0] = bare_seed

    # 给了 --seed 却没被选中（例如 --site huangtao 配了一条 aibyq 的种子）：明确说出来，
    # 否则「我明明给了种子怎么还用首页挑」会变成一轮白跑的排查。
    unused = [sid for sid in pinned if sid not in {t[0] for t in targets}]
    if unused:
        print(f"提示：--seed 里的 {', '.join(unused)} 不在本次目标里，已忽略"
              f"（本次只跑 {', '.join(t[0] for t in targets)}）", file=sys.stderr)

    analyzer = SiteAnalyzer(mcp, Browser(mcp), http, pool, sites, args)
    results: list[SiteResult] = []
    out = Path(args.out)
    subset = {sid: sites[sid] for sid, _ in targets}
    for sid, url in targets:
        meta = sites[sid]
        print(f"\n▶ 调试 {meta.name}（{sid}）…")
        res = analyzer.run(sid, url, pinned=sid in pinned and url == pinned[sid])
        results.append(res)
        print(f"  {res.status} · 集数={res.total} 映射={len(res.ep_pages)} "
              f"三段式={len(res.triplets)} 可用域名={len(res.domain_available)}")
        print(f"  {res.note}")
        pool.save()  # 每站落盘：中途被打断也不丢已探测结果
        # 每站增量写报告：整条流水线可能跑十几分钟，中途被打断也必须留下一份可用报告
        write_report(results, pool, subset, out, info)

    write_report(results, pool, subset, out, info)
    print(f"\n报告已写入：{out}")
    passed = sum(1 for r in results if r.status == "PASS")
    print(f"汇总：{passed}/{len(results)} 个站点三项全过")
    return 0 if passed == len(results) else 1


if __name__ == "__main__":
    sys.exit(main())
