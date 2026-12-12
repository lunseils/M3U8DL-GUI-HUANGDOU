# 全量代码审查报告（2026-12-11）

审查范围：`M3U8DL/`（含 `Browser/` 全部文件）、`M3U8DL.Tests/`、`Fake/`、`browser-extension/`、
`userscripts/`、`tools/`（工具获取与桌面快捷方式）、`build.ps1`、`refresh.ps1`、
`.github/workflows/build.yml`、`M3U8DL.csproj` / `packages.lock.json` / `tools.lock.json`。

维度：语法与资源、逻辑正确性、安全、性能、可维护性、发布与运行环境、隐藏副作用、
MCP 工具评估、UI、浏览器内核。

## 结论摘要

| 级别 | 数量 | 状态 |
| --- | --- | --- |
| 严重 | 5 | 4 已修复，1 需人工入库（§6） |
| 高 | 3 | 全部修复 |
| 中 | 7 | 全部修复 |
| 低 / 优化 | 4 | 3 已处理，1 保留 |

编译 0 错误 0 警告；回归 `--units` 946/946、`--e2e` 37/37、`--only=browser` 263/263、
`--only=ui` 41/41、`--only=layout` 140/140。

---

## 1. 严重

### S1 `MainForm.Ui()` 的 catch 顺序导致编译失败（CS0160）

```csharp
catch (InvalidOperationException) { }
catch (ObjectDisposedException) { }   // 子类：编译器判为不可达，CS0160
```

`ObjectDisposedException` 派生自 `InvalidOperationException`，后一个 catch 永远不可达。
**影响**：整个项目编译不过，发布链路完全阻断。
**修复**：只保留 `catch (InvalidOperationException)` 并注明子类关系；封送失败仍然静默忽略，
动作本身的异常仍在后面的 `try { a(); } catch (Exception e)` 里记录到详细日志与界面日志。

### S2 回归测试用反射拿 `_probe` 字段，改 `AsyncLocal` 后全量回归直接崩

`ReToYtDlpFallbackRegression()` 里 `typeof(Engine).GetField("_probe")` 返回 `null` → NRE →
`--units` 在跑到第 570 行左右整个进程退出（退出码 139）。CI 的「运行全量回归测试」步骤会红。
**修复**：改为取后备字段 `_probeLocal`（`AsyncLocal<M3U8ProbeResult?>`）并写 `.Value`；
测试与 `BuildReCmd` 同线程执行，`AsyncLocal` 语义可见。5 处断言全部恢复。

### S3 单例 `Engine` 被并发任务复用时串数据

`_probe`（清单预检结论）与 `_reRejectedHost`（RE 被 CDN 拒绝的站点记忆）都是普通字段：
A 任务写、B 任务读 → 随机漏 `--live-real-time-merge`、多加 `--append-url-params`（必 403）。
**修复**：`_probe` 改 `AsyncLocal`（随每个任务的 await 链走）；`_reRejectedHosts` 改
`HashSet` + `_rejectGate` 锁，读写收敛到 `IsReRejected` / `RememberReRejected` / `ForgetReRejected`。

### S4 引擎原始输出把 Cookie / auth_key 明文写进日志

`%APPDATA%\NM3U8DL_GUI\logs` 里能直接看到 `Cookie: ...auth_key=...`、`Authorization:`。
**修复**：`Engine.RedactText()`（URL 内嵌密钥 + `cookie/authorization/x-cdn-auth/...` 键值两条正则），
`[RE]` / `[yt-dlp]` 原始输出落盘前统一脱敏；详细日志的 `RedactUrl` 保持不变。

### S5 核心源码与锁文件未纳入版本控制（需人工入库）

`git status` 显示未跟踪：

```
M3U8DL/Browser/                整个内置浏览器子系统
M3U8DL/CrashGuard.cs  GridSafety.cs  MainForm.Browser.cs
M3U8DL/MainForm.Shutdown.cs  PlaybackRefresh.cs  RunTrace.cs
M3U8DL/RuntimeProbe.cs  SelfCheck.cs
M3U8DL/packages.lock.json  M3U8DL.Tests/packages.lock.json
M3U8DL.Tests/E2E.cs  AnalyzeTests.cs  RoundProbe.cs
browser-extension/config/site-profiles.json  site-domains.json  site-icons/
tools/create-shortcut.ps1      ← refresh.ps1 依赖它
```

`MainForm.cs` 已 `using M3U8DL.Browser`，CI 检出后 `dotnet build` 必失败；
`RestoreLockedMode=true` 找不到 `packages.lock.json` 会 NU1004；`refresh.ps1` 找不到
`tools/create-shortcut.ps1` 只能打印「需手工创建」。**这是发布前唯一的硬阻塞**，命令见 §6。

## 2. 高

### H1 MCP 工具可写任意文件

`screenshot.screen` 与 `net_har` 的 `savePath` 原样交给写文件。修复：`SafeWritePath(path, ext)` ——
只允许临时目录 / 配置目录 / 程序目录，并强制扩展名。

### H2 `batchRows`（批量勾选集）跨线程读写

UI 线程增删、下载线程遍历，`HashSet<int>` 无锁。修复：`batchGate` +
`InBatch/BatchAdd/BatchRemove/BatchClear/BatchCount/BatchSet`。

### H3 发布包可能缺 `tools\`，「下载即用」不成立

- `build.ps1` 缺任一引擎直接 `throw`（要跳过必须显式 `-AllowMissingTools`）；
- `refresh.ps1` 发布后按「`publish_run\tools` 或 PATH」校验，缺则黄字提示补齐命令；
- 程序启动 `WarnMissingTools()`：缺 RE / ffmpeg 时三条可见提示 + 写运行日志。

## 3. 中

| 编号 | 问题 | 修复 |
| --- | --- | --- |
| M1 | `Call()` 超时放弃等待的 CDP 任务，异常无人观察 | `ContinueWith` 只取 `Exception` |
| M2 | `Dispose()` 未释放 `_crawlCts` | Cancel + Dispose + 置空 |
| M3 | `DevToolsNet/DevToolsConsole.Enabled` 默认 `true`，与「只在 MCP 监听时记录」矛盾，平时一直在抓头 / 正文 / XHR 体 | 跟随 MCP 状态 + `_enabledOverride` 显式覆盖 |
| M4 | `LoadSettings()` 解析失败静默吞掉，表现成「设置全丢」 | 可见日志 + 保留默认值 |
| M5 | `BrowserPage.Submit()` 是 `async void` 且无整体兜底；`noCookie` 统计口径错 | 整段 try/catch；统计改用 `fresh` |
| M6 | `TopUpHttp` / `SiteDomains` 的 `HttpClient` 无响应体积上限 | `MaxResponseContentBufferSize` 16MB / 4MB |
| M7 | WebView2 Runtime 缺失时报错不可操作 | `InitAsync` 启动即读内核版本，失败给出安装地址 |

## 4. 低 / 优化

- `list_requests` 下线（见 §5），同时删掉 `RequestTrace` 足迹表（800 条上限 + 每请求一次锁）。
- `docs/code-audit-2026-12-04-expanded.md 20261205 070709 0399480.bak` 这类备份文件建议不入库。
- `tools/` 下 `_probe_*.py`、`_fix*.txt`、`_r_*.txt` 是取证脚本，建议归到 `tools/lab/` 并明确取舍。
- 保留 `run_adapter` / `adblock_stats`：属站点诊断，不在主链路，只在被调用时工作，成本为零。

## 5. MCP 工具评估（爬取链路）

主链路需要的四类能力：

1. 状态与结果：`get_analysis_status` / `list_media` / `get_media_detail` / `get_log`
2. 驱动：`open_browser` / `navigate` / `analyze` / `stop_analysis` / `click_at`
3. 网络与响应体：`net_list` / `net_body` / `net_har` / `net_clear`
4. DOM 与站点脚本：`eval_dom` / `probe_page` / `site_scripts` / `site_match` / `run_site_script` / `site_topup`

**剔除 `list_requests`**：与 `net_list` 功能重叠，且缺状态文本、传输字节、耗时、`requestId`、发起页 ——
排障时永远要跳去 `net_list`，属于纯粹的重复入口。其后端 `RequestTrace` 一并删除。
工具清单断言改为「不含 `list_requests`」。

结论：主链路不再有冗余工具；新增能力一律挂在 `net_*` / `dom_*` 下，不再造第二套请求列表。

## 6. 浏览器内核

维持 **WebView2 Evergreen**（SDK `1.0.4370.26`，本机运行时 `158.0.4370.61`）：
系统级共享运行时、随 Edge 自动打补丁、CDP 与 DevTools 域完整（嗅探全靠 `Network` 域），
单文件发布不必背几百 MB Chromium。

不选 CEF / WebKit：CEF 要自带 ~200MB 二进制并自己跟安全更新；Windows 版 WebKit 的 CDP 支持不全，
`Network.getResponseBody`、`requestWillBeSentExtraInfo` 拿不到，等于放弃现有嗅探实现。

配套：启动即把内核版本写进运行痕迹；缺失 / 异常时给可点击的安装地址。

## 7. 发布前必须完成

```powershell
git add M3U8DL/Browser M3U8DL/CrashGuard.cs M3U8DL/GridSafety.cs M3U8DL/MainForm.Browser.cs `
        M3U8DL/MainForm.Shutdown.cs M3U8DL/PlaybackRefresh.cs M3U8DL/RunTrace.cs `
        M3U8DL/RuntimeProbe.cs M3U8DL/SelfCheck.cs M3U8DL/packages.lock.json `
        M3U8DL.Tests/E2E.cs M3U8DL.Tests/AnalyzeTests.cs M3U8DL.Tests/RoundProbe.cs `
        M3U8DL.Tests/packages.lock.json browser-extension/config tools/create-shortcut.ps1 `
        docs/code-audit-2026-12-11-full.md
```

发布包组成（解压即用）：

```
M3U8DL.exe            单文件自包含（含 .NET 运行时）
tools\                N_m3u8DL-RE.exe / yt-dlp.exe / ffmpeg.exe（缺一即构建失败）
browser-extension\    插件（可选通道）
userscripts\          去广告脚本
README.md / LICENSE
```

用户侧唯一外部依赖是 **WebView2 Runtime**（Win10 1809+ / Win11 多数预装），缺失时程序给安装指引。
