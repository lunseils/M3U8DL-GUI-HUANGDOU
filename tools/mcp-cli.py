#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""M3U8DL 内置浏览器调试 MCP 的命令行客户端。

程序内置的 MCP 服务（默认 http://127.0.0.1:18924/mcp，Streamable HTTP / JSON-RPC 2.0）
在没有 MCP 客户端、或客户端还没信任该服务时，也能直接调试。

用法：
    python tools/mcp-cli.py health                     # 探活 + 协议握手自检
    python tools/mcp-cli.py tools                      # 列出全部工具
    python tools/mcp-cli.py status                     # 当前分析状态（友好摘要）
    python tools/mcp-cli.py call <工具名> [JSON参数]    # 调用工具
    python tools/mcp-cli.py call navigate '{"url":"https://example.com/"}'
    python tools/mcp-cli.py resources                  # 列出可读资源

退出码：0 成功 / 1 调用失败 / 2 服务不可达
只依赖标准库，不需要 pip 安装任何东西。
"""
from __future__ import annotations

import json
import sys
import urllib.error
import urllib.request

DEFAULT_URL = "http://127.0.0.1:18924/mcp"


def _post(url: str, payload: dict, timeout: float = 60.0) -> tuple[int, str]:
    body = json.dumps(payload).encode("utf-8")
    req = urllib.request.Request(
        url,
        data=body,
        headers={
            "Content-Type": "application/json",
            # Streamable HTTP 客户端标准 Accept：服务端可能回 JSON 或 SSE
            "Accept": "application/json, text/event-stream",
            "MCP-Protocol-Version": "2025-06-18",
        },
        method="POST",
    )
    try:
        with urllib.request.urlopen(req, timeout=timeout) as r:
            raw = r.read().decode("utf-8", "replace")
            return r.status, raw
    except urllib.error.HTTPError as e:
        return e.code, e.read().decode("utf-8", "replace")
    except urllib.error.URLError as e:
        raise SystemExit(
            f"连不上 MCP 服务 {url}\n"
            f"  原因：{e.reason}\n"
            f"  处理：先启动 M3U8DL.exe，并确认设置里已勾选「启用 MCP 调试服务」（端口见 settings.json 的 mcpPort）。"
        )
    except OSError as e:
        raise SystemExit(f"连不上 MCP 服务 {url}\n  原因：{e}")


def rpc(url: str, method: str, params: dict | None = None) -> dict:
    """单次调用。服务端无状态，每次独立握手即可。"""
    status, text = _post(url, {"jsonrpc": "2.0", "id": 1, "method": method, "params": params or {}})
    if not text.strip():
        return {"_http": status, "_empty": True}
    try:
        data = json.loads(text)
    except json.JSONDecodeError:
        return {"_http": status, "_raw": text}
    if "error" in data:
        err = data["error"]
        raise SystemExit(f"服务端返回错误 {err.get('code')}：{err.get('message')}")
    return data.get("result", {})


def text_of(result: dict) -> str:
    """把 tools/call 的 content 数组拼成纯文本；工具内部普遍返回一段 JSON 字符串。

    截图类工具回的是 image 块（没有 text），以前这里会被拼成空串，终端上表现为
    「调用成功但什么都没打印」。现在给它一行摘要，至少能确认拿到了图。
    """
    parts = []
    for item in result.get("content") or []:
        kind = item.get("type")
        if kind == "text":
            parts.append(item.get("text", ""))
        elif kind == "image":
            data = item.get("data") or ""
            parts.append(f"<图片 {item.get('mimeType', 'image')} · base64 {len(data)} 字符 ≈ {len(data) * 3 // 4} 字节>")
    return "\n".join(parts)


def cmd_health(url: str) -> int:
    checks = []

    init = rpc(url, "initialize", {
        "protocolVersion": "2025-06-18",
        "capabilities": {},
        "clientInfo": {"name": "mcp-cli", "version": "1.0"},
    })
    info = init.get("serverInfo", {})
    checks.append(("initialize", True, f"{info.get('name', '?')} v{info.get('version', '?')} · 协议 {init.get('protocolVersion', '?')}"))

    rpc(url, "ping")
    checks.append(("ping", True, "ok"))

    tools = rpc(url, "tools/list")
    names = [t["name"] for t in tools.get("tools", [])]
    checks.append(("tools/list", len(names) > 0, f"{len(names)} 个工具"))

    res = rpc(url, "resources/list")
    checks.append(("resources/list", True, f"{len(res.get('resources', []))} 个资源"))

    st = text_of(rpc(url, "tools/call", {"name": "get_analysis_status", "arguments": {}}))
    analyzing = ""
    try:
        d = json.loads(st)
        analyzing = f"分析中={d.get('analyzing')} · 已抓 {d.get('mediaCount')} 条 · 当前 {d.get('currentUrl', '')[:60]}"
    except Exception:
        pass
    checks.append(("tools/call", bool(st), analyzing or st[:80]))

    print(f"MCP 服务：{url}\n")
    ok = True
    for name, good, detail in checks:
        print(f"  {'✓' if good else '✗'} {name:16s} {detail}")
        ok = ok and good
    print()
    print("工具：" + ", ".join(names))
    return 0 if ok else 1


def cmd_tools(url: str) -> int:
    tools = rpc(url, "tools/list").get("tools", [])
    for t in sorted(tools, key=lambda x: x["name"]):
        desc = (t.get("description") or "").replace("\n", " ")
        print(f"{t['name']}\n    {desc}")
    print(f"\n共 {len(tools)} 个工具")
    return 0


def cmd_status(url: str) -> int:
    st = text_of(rpc(url, "tools/call", {"name": "get_analysis_status", "arguments": {}}))
    try:
        d = json.loads(st)
    except json.JSONDecodeError:
        print(st)
        return 0
    print(f"正在分析   {d.get('analyzing')}")
    print(f"当前地址   {d.get('currentUrl')}")
    print(f"已抓媒体   {d.get('mediaCount')}")
    print(f"日志行数   {d.get('logCount')}")
    ss = d.get("siteScript") or {}
    if ss:
        print(f"站点脚本   站点={ss.get('site') or '(无)'} 运行中={ss.get('running')} 行数={ss.get('rows')} {ss.get('status') or ''}")
    return 0


def cmd_call(url: str, name: str, raw_args: str | None) -> int:
    args = {}
    if raw_args:
        try:
            args = json.loads(raw_args)
        except json.JSONDecodeError as e:
            raise SystemExit(f"参数不是合法 JSON：{e}")
    result = rpc(url, "tools/call", {"name": name, "arguments": args}, )
    txt = text_of(result)
    # 工具普遍返回一段 JSON 字符串：能格式化就格式化，方便人看
    try:
        print(json.dumps(json.loads(txt), ensure_ascii=False, indent=2))
    except Exception:
        print(txt)
    return 0 if txt and not txt.startswith("错误：") else 1


def cmd_resources(url: str) -> int:
    res = rpc(url, "resources/list").get("resources", [])
    for r in res:
        print(f"{r.get('uri')}\n    {r.get('name')}  ({r.get('mimeType')})")
    print(f"\n共 {len(res)} 个资源")
    return 0


def main(argv: list[str]) -> int:
    # Windows 控制台默认 GBK，中文/符号会炸；统一 UTF-8
    try:
        sys.stdout.reconfigure(encoding="utf-8", errors="replace")
        sys.stderr.reconfigure(encoding="utf-8", errors="replace")
    except Exception:
        pass

    url = DEFAULT_URL
    args = list(argv)
    if "--url" in args:
        i = args.index("--url")
        url = args[i + 1]
        del args[i:i + 2]

    if not args or args[0] in ("-h", "--help", "help"):
        print(__doc__)
        return 0

    cmd = args[0]
    if cmd == "health":
        return cmd_health(url)
    if cmd == "tools":
        return cmd_tools(url)
    if cmd == "status":
        return cmd_status(url)
    if cmd == "resources":
        return cmd_resources(url)
    if cmd == "call":
        if len(args) < 2:
            raise SystemExit("用法：mcp-cli.py call <工具名> [JSON参数]")
        return cmd_call(url, args[1], args[2] if len(args) > 2 else None)
    raise SystemExit(f"未知子命令：{cmd}\n" + __doc__)


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
