# 全量代码审查报告（2026-12-13 · 发布链路与运行环境专项）

审查范围：`M3U8DL/`（含 `Browser/` 全部文件）、`M3U8DL.Tests/`、`Fake/`、`browser-extension/`、
`userscripts/`、`tools/`（工具获取与桌面快捷方式）、`build.ps1`、`refresh.ps1`、
`.github/workflows/build.yml`、`M3U8DL/M3U8DL.csproj`、`packages.lock.json`、`tools.lock.json`。

维度：① 语法 / 边界 / 空值 / 资源泄漏 ② 逻辑正确性 ③ 安全 ④ 性能 ⑤ 可维护性
⑥ 发布与运行环境 ⑦ 隐藏副作用 ⑧ MCP 工具评估 ⑨ UI。

## 结论摘要

本轮**没有发现崩溃、数据损坏、越权或注入类问题**；查出的问题全部集中在
「本机反复出包」与「下载解压后能不能直接跑」这条发布链路上 —— 共同特征是
**CI 用干净目录出包、只测一遍，所以线上一直看不出来**。

| 级别 | 数量 | 状态 |
| --- | --- | --- |
| 严重 | 0 | — |
| 高 | 2 | 全部修复 |
| 中 | 2 | 全部修复 |
| 低 | 3 | 全部修复 |
| 优化建议 | 4 | 3 已处理，1 保留（O4） |

验证基线：

- 编译：`M3U8DL` / `M3U8DL.Tests` 均 0 错误；仅剩 1 条既有 `MSB3277`（WebView2 自带 WPF 程序集的
  `WindowsBase` 版本冲突，属第三方包固有噪声，不影响运行）。
- 回归：`--units` 962/962、`--only=browser` 274/274、`--only=layout` 146/146、`--only=ui` 84/84。
- 发布：`build.ps1` 全流程跑通，产物 49.9 MB 单文件；连续 3 次发布后随包资产仍完整。
- 分发：按 CI 同款命令打包（zip 114.8 MB）→ 解压到空目录 → 启动成功，
  WebView2 正常渲染、三个引擎指示灯全绿（`ffmpeg` / `N_m3u8DL-RE` / `yt-dlp`）、插件接收端监听 18923。

---

## 1. 高

### H1 往同一目录第二次 `dotnet publish` 会清空随包脚本与站点配置

**现象**：`publish\userscripts\*.user.js`、`publish\browser-extension\config\*`（12 份站点脚本、
5 份 JSON、15 个站点图标）、`publish\browser-extension\sites.js` 在第二次发布后**全部消失**，
目录还在但是空的。第三次、第四次同样为空。

**影响**：`refresh.ps1` / `build.ps1` 的输出目录（`publish_run\`）正是桌面快捷方式实际运行的那份。
跑一次刷新是好的，**跑第二次就变成「站点脚本全站失效 + 去广告退回内置精简版 + 收藏夹图标变字母块」** ——
没有任何报错，用户只会觉得「这软件最近抓不到了」。

**根因**：这些资产由 `csproj` 的 `None + CopyToOutputDirectory="PreserveNewest"` 落地。发布阶段
`CopyFilesToPublishDirectory` 默认 `SkipUnchangedFiles=true`：目标已是最新就跳过复制，于是它们
**没有进入本轮的写入清单**；而 `obj\Release\<tfm>\<rid>\PublishOutputs.<hash>.txt` 记着上一轮
发过哪些文件，MSBuild 以「上一轮有、这一轮没产出」为由当作过期产物删除。

**修复**：`M3U8DL.csproj` 新增 `ResyncRuntimeAssets` 目标，在 `Publish` 之后用
`SkipUnchangedFiles="false"` 把这几类资产按目录结构再覆盖一次（顺序在校验清理之后，所以不会再被删）。

**验证**：连续 3 次带 `-p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true` 发布，
每次都是 `userscripts=1 / config_js=12 / json=5 / icons=15 / sites.js=True`。

### H2 Release 的 zip 里没有 `userscripts\`，去广告脚本永远进不了用户机器

**现象**：`build.yml` 的 `Compress-Archive` 只压 `M3U8DL.exe / tools / browser-extension / README / LICENSE`。

**影响**：`PageScripts` 找不到脚本文件时会退回内置精简版规则（`BuiltInAdBlock`），
对「广告层直接盖在播放器上」的站点（黄桃 / 野果 / 2048 那几类），一键分析会抓不到流；
而完整版脚本里的按站精确选择器、关闭按钮点击、统计调度全部失效。

**修复**：打包命令加入 `dist/userscripts`，并加两道断言 —— 目录必须存在、里面必须有 `.user.js`，
否则构建直接失败。Release 说明里的下载表格同步补上 `userscripts\`。

**验证**：zip 解压后顶层为 `browser-extension | tools | userscripts | LICENSE | M3U8DL.exe | README.md`，
`userscripts\短剧站去广告.user.js` 在位（39 447 字节）。

---

## 2. 中

### M1 `build.ps1` 第一步必失败：NU1004 锁文件与项目依赖图不一致

**现象**：`dotnet publish ... -p:RestoreLockedMode=true` 报
`error NU1004: net10.0-windows7.0 的包引用已更改`。

**根因**：`PublishSingleFile=true` 会自动打开 `EnableSingleFileAnalyzer`，SDK 随即隐式注入
`Microsoft.NET.ILLink.Tasks`；普通 `build` / `test` 不注入。于是「编译一次」和「发布一次」
是两张依赖图，`packages.lock.json` 写给谁都不对，而且**普通 build 会顺手把锁文件改掉**
（还会把 `net10.0-windows7.0/win-x64` 段抹掉），改完再发布就必然失败。

**修复**：`csproj` 显式钉住 `<PackageReference Include="Microsoft.NET.ILLink.Tasks" Version="10.0.7" PrivateAssets="all" />`
（只作分析器，不进产物），并声明 `<RuntimeIdentifiers>win-x64</RuntimeIdentifiers>`，
让「普通编译」和「单文件发布」的依赖图恒等。修复后 `packages.lock.json` 与仓库里的版本
逐字节一致，普通 build 不再改写它。

**验证**：`dotnet restore -r win-x64 -p:RestoreLockedMode=true` 通过；`build.ps1` 全流程跑通。

### M2 受限环境下 `Get-ChildItem | Remove-Item` 空管道会中断整个发布脚本

**现象**：`build.ps1` 在「清理 `_*` 临时目录」这一步抛 `Remove-Item: missing path operand`，
发布中断（发布本身已成功，脚本却报失败）。

**根因**：管道里没有元素时仍然会去调 `Remove-Item`，带策略限制的环境把它判成「缺路径参数」。

**修复**：`build.ps1` 与 `build.yml` 都改为先收到数组、判 `Count -gt 0` 再删。

---

## 3. 低

### L1 `RowMenuItemsForTest` / `BlankMenuItemsForTest` 两处可空性告警（CS8619）

`ToolStripMenuItem.Text` 是 `string?`，`.Select(i => i.Text).ToArray()` 得到 `string?[]`，
与返回类型 `string[]` 不匹配。改为 `i.Text ?? string.Empty`。

### L2 README 的工具清单漏了 `key_at.py`

调试工具已经四件套（`probe_controls` / `shot_window` / `click_at` / `key_at`），
README 只写了三件套，缺少「发按键」这只 —— 修「关菜单但不关抽屉」这类交互要用它。已补齐。

### L3 CI 与本地脚本对随包资产的完整性没有断言

已加：`dist/userscripts` 存在 + 含 `.user.js`；扩展目录 `manifest.json` 位置 + 文件数上下限。

---

## 4. 优化建议

### O1（已处理）MCP 下线 `net_har`、`net_throttle`

- `net_har`：导出的 HAR 与「`net_detail` + `net_body` + `cdp_call`」完全重复，
  且带一个「按调用方给的路径写文件」的入口 —— 与抓取准确度无关，纯增面。
- `net_throttle`：只模拟弱网，抓取链路一次都不用。

下线后保留 21 个工具：`devtools_status/record`、`cdp_call`、
`net_list/detail/body/clear/block_urls`、`console_list/eval/clear`、
`dom_query/html/computed_style/highlight/scroll`、`app_storage`、`screenshot`、
`set_emulation/clear_emulation`、`perf_metrics`。逐个对照抓取链路：
`net_*` 是主取址面，`dom_*` 负责语义定位与懒加载触发，`console_eval` 是兜底探针，
`app_storage` 取播放凭证 / token，`set_emulation` 应对只有移动端的站点，`perf_metrics` 用于定位
「页面卡住导致超时」这类失败，均无冗余。后端死代码 `DevToolsNet.ToHar()`、
`BrowserSession.DevTools.ThrottleAsync()` 一并删除。

### O2（已处理）`PillButton.OnPaint` 每次重绘都 `new Font(...)`

抽屉按钮的图标字体每次重绘都新建一个 `Font`，长时间挂着持续产生 GDI 句柄。改为静态共享实例。

### O3（已处理）图标加载已改用共享 `HttpClient`

`FavoritesDrawer` 的站点图标加载已是 `static readonly HttpClient`（4 秒超时 + 浏览器 UA），
不再每站新建连接池；`SiteDomains` 同样共享，且设了 4 MB 响应上限。

### O4（保留）两处子进程参数仍是手工拼字符串

- `BrowserPage.cs:1212` `$"{prefix} --url {Quote(url)} --out {Quote(report)}"`
- `MainForm.Queue.cs:88` `new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"")`

`Quote()` 会把 `"` 转义，Windows 文件名又不允许引号，实际不可注入；仅当 URL 以 `\` 结尾时
才可能把收尾引号吃掉。引擎调用走的是 `ProcessStartInfo.ArgumentList`（`Engine.StartProc`），
不受影响。属「改成 ArgumentList 更稳」的整洁性问题，不影响正确性，本轮不动以免改到分析链路。

---

## 5. 逐维度复核结论（无问题项）

| 维度 | 结论 |
| --- | --- |
| 空值 / 下标 / 类型 | 集合访问均有 `Count` / `TryGetValue` / `?.` 兜底；`OutOfRange` 面前有守卫 |
| 死循环 | 仅剩的 `while(true)`（`Activation`、`McpDebugServer.ReadBodyAsync`）都有字节上限与 EOF 退出条件 |
| 资源泄漏 | WebView2 会话、`Process`、`FileStream`、定时器均在 `Dispose`/`finally` 释放；`_connSlots` 有上限 |
| 阻塞调用 | 无 `.Result` / `.Wait()` 卡 UI 线程的路径（少数 `.Result` 前都有 `IsCompletedSuccessfully` 守卫） |
| 命令注入 | 引擎走 `ArgumentList`；Python 侧引用见 O4 |
| 路径 | 全仓库无硬编码盘符 / 绝对路径，均按 `AppContext.BaseDirectory` 或 `%APPDATA%` 推导 |
| 网络边界 | `BridgeServer` 只绑 `IPAddress.Loopback`，`MaxBody` 1 MB，并发 32；`McpDebugServer` 有 Host / Origin 双校验（防 DNS rebinding） |
| 落盘 | `SaveTasks` 走 `.tmp` + `File.Move` 原子替换；日志保留 20 份 |
| 加密 | Cookie / 任务头走 DPAPI（`SecretStore`），日志经 `Engine.RedactArg/RedactText` 脱敏 |
| UI | 抽屉整体覆盖结果列、右键只弹菜单不跳站、顶栏页签居中、底栏贴日志条；断言 84/84 |

---

## 6. 复现步骤（下次回归可直接照做）

```powershell
# 1) 连续发布，确认随包资产不丢
./build.ps1 -SkipDesktopRefresh
./build.ps1 -SkipDesktopRefresh
Get-ChildItem publish\userscripts, publish\browser-extension\config -Recurse -File | Measure-Object
# 期望：userscripts 1 份、config 下 12 js + 5 json + 15 png、sites.js 在位

# 2) 按 CI 同款命令出包 + 干净解压
Compress-Archive -Path dist\M3U8DL.exe,dist\tools,dist\browser-extension,dist\userscripts,dist\README.md,dist\LICENSE `
  -DestinationPath out\M3U8DL-x-win-x64.zip -CompressionLevel Fastest
Expand-Archive out\M3U8DL-x-win-x64.zip -DestinationPath <空目录>
# 期望：顶层 6 项；启动后三个引擎灯全绿、插件监听 18923
```
