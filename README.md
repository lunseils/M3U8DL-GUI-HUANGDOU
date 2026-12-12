# M3U8DL-GUI-HUANGDOU

[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)
[![最新版本](https://img.shields.io/github/v/release/lunseils/M3U8DL-GUI-HUANGDOU?label=最新版本)](https://github.com/lunseils/M3U8DL-GUI-HUANGDOU/releases/latest)
[![更新日志](https://img.shields.io/badge/更新日志-CHANGELOG.md-informational)](CHANGELOG.md)

本人完全不懂编程，本程序由AI基于 **.NET 10 + WinForms** 的 HLS 批量下载器图形界面，封装 [`N_m3u8DL-RE`](https://github.com/nilaoda/N_m3u8DL-RE) 与 [`yt-dlp`](https://github.com/yt-dlp/yt-dlp) 两个下载引擎，把命令行工具的常用能力收进一个卡片式桌面程序里。

从 v1.0.6 起还带一个**内置浏览器**：打开程序就是浏览器 → 打开站点点一下「一键分析」→ 整季 m3u8 地址连请求头一起进队列，不用装插件、不用抓包。站点侧差异全部收在几份 JSON 里（见下方「站点适配」）。

## 特性

**双引擎，可切换，可自动降级**

- 默认走 `yt-dlp`（站点适配面最广）
- 可切到 `N_m3u8DL-RE`（HLS 专用，分片并发与合并能力更强）
- yt-dlp 遇到 Cookie / DRM 类失败时自动降级到 RE 重试，并在日志里说明原因
- 反过来也成立：RE 的 KEY / 分片被 CDN 按 **TLS 指纹**拒绝（日志链是「获取KEY失败 → 无法识别的加密方式 → `Download first segment failed`」，但清单本身 200）时，自动改用 yt-dlp 重试 —— RE 走 .NET 的 `HttpClient`，没有 impersonate 能力，这类站点只有 yt-dlp 的 curl_cffi 指纹能过。同一批次里只要确认过一台 CDN 拒绝 RE，后续集数直接走 yt-dlp，不再每集白跑一遍
- 清单里分片 / KEY 地址**已经自带** `auth_key` 这类签名时，不再追加清单的 URL 参数（重复的签名参数会被 CDN 判为不符，表现正是整片 403）
- 起引擎前先预检 m3u8 清单：点播 / 直播、码率变体数、分片数一次看清；直播自动启用 `--live-real-time-merge` / `--live-pipe-mux` 边录边合
- 403 错误页能识别 `The referer has been blocked.` 这类防盗链正文，直接提示去补播放页 Referer，而不是一律甩「补 Cookie」
- 代理不由本程序实现：程序不读系统代理、不下发代理参数，引擎按自身默认跟随系统代理；用 Clash 一类系统代理软件或旁路由自行解决即可。TLS / DNS / 超时 / 非播放列表 / `Mux failed` 分别给不同处理建议
- yt-dlp 指纹模拟不再写死 `chrome`：先 `--list-impersonate-targets` 问清本机实际支持哪些目标，再按任务 `User-Agent` 的浏览器家族 / 主版本 / 平台挑最贴近的一个（Chrome / Edge / Firefox / Safari，桌面或 Android/iOS），并丢掉会与模拟身份打架的 `Sec-CH-UA` / `Sec-Fetch-*` 请求头
- 指纹模拟时 UA 会跟着换成与目标身份一致的版本（TLS 是 Chrome-116、UA 却写 Chrome-131 才是最明显的破绽）；失败时按 `同家族同平台 → Chrome → 不带指纹` 逐级换身份重试，不会一次判定任务死亡

**任务队列**
- 本程序是自用来下载互联网AI短剧（你懂的）
- 任务行是**三段式** `name#url#完整请求`：第三段可以贴抓包得到的请求头块、DevTools 的「Copy as cURL」或 JSON（也可留空）。程序按两个引擎各自的需要自动生成参数 —— RE 把每个头变成一条 `-H`，yt-dlp 转成 `--add-headers`，Cookie 另写成 cookiejar 走 `--cookies`（KEY / 分片 CDN 也带得上），并按请求里的 UA 自动挑 `--impersonate` 指纹目标；`Host` / `Content-Length` / `Accept-Encoding` / `Range` / `If-None-Match` 这类会破坏下载的头会被自动摘掉。旧格式 `name|url|referer|ua|cookie|origin|x-cdn-auth` 仍然能读
- **Cookie 只有任务行一个来源**：设置里没有 Cookie 文件、也不读浏览器 Cookie；第三段里的 `Cookie:` 会自动转成带域名作用域的 cookiejar 交给 yt-dlp（主机本身 + 带前导点的可注册父域，所以 KEY / 分片所在的 CDN 子域也能带上），RE 则用 `-H Cookie:`（它的请求头对所有域名生效）
- 粘贴链接批量入队，一行一条
- 下载中可继续增删任务；停止时可中断单个任务（按任务 ID 定位进程，不受表格行漂移影响）
- 右键菜单：打开所在文件夹、重命名、复制链接、复制任务、重试选中/失败任务、清空
- **「清空全部任务」连现场一起清**：中止在跑的进程 → 清队列 → 删掉这些任务名下的
  `.part` / `-FragN` / `.ytdl` 临时文件、保存目录里的 `.nm3u8dl-tmp` 临时文件夹、
  以及本程序的 yt-dlp 缓存。只清队列不动现场的话，下次跑同名任务会把上次的半成品当「已有进度」
  复用（卡 0% 或拼出坏文件），yt-dlp 缓存里过期的一次性地址被复用还会直接 403。日志会写明删了多少、释放多少
- **「清除缓存」只看现场、不看任务名**（工具栏「清空全部任务」右侧并排，开始下载之前）：删掉保存目录里所有未完成的
  `.mp4.part` / `.mp4.part-Frag42.part` / `.mp4.ytdl` / `.temp` / `.tmp`，以及 `.nm3u8dl-tmp`
  目录和 yt-dlp 缓存。队列是空的、任务早就删了、上次崩溃留下的残留也能清掉 ——
  「清空全部任务」靠任务名找文件，这两类场景它找不到。删之前会先扫一遍报出「几个文件、多大」让你确认，
  且下载中不允许执行（临时文件正被引擎写），不会碰已下载完成的成品
- 失败自动重试，可配置轮数与并发数；支持跳过已下载成品、清理 `.part` 残留
- **下载完成后自动关机**（设置 → 通用设置 →「下载完成后自动关机」，默认关闭）：所有任务（含失败自动重试的轮询轮次）结束后才会触发，由 Windows 排一个 30 秒倒计时并弹出「是否关机？」询问窗，点「不关机」即撤销（等价 `shutdown /a`）；手动点「停止下载」不会触发，失败任务会显示在弹窗里但仍按结束处理

**界面**

- PerMonitorV2 高 DPI，圆角卡片、开关、分组徽标全部自绘，无第三方 UI 库
- 队列逐任务显示下载速度，底部状态栏汇总总吞吐
- 左栏只有一张 **剧集队列** 卡片，吃满整列高度；设置浮层按作用域分五组 —— **通用设置** / **下载选项** / **性能设置** / **RE 引擎设置（关闭 yt-dlp 引擎时生效）** / **yt-dlp 引擎设置**，引擎专属项不会混进通用项。下载选项与性能设置从主界面移进设置后，左栏空间全部让给剧集队列
- 工具栏「清空全部任务」「清除缓存」并排；最右侧「yt-dlp 引擎」开关紧贴「开始下载」左边，一眼能看出当前用哪个引擎。最小窗口 1200×720（再窄会压住工具栏最右侧按钮）
- 顶栏「浏览器 / 下载队列」两个页签**水平居中**（窗口缩放跟随）；下载页「剧集队列」与「下载队列」两张卡片等高、上下边界对齐，运行日志改成两栏下方通栏
- **剧集队列**（左栏唯一卡片，占满整列）：把右侧下载队列按剧名归组，**同一部剧的多集只占一行**（「剧名 第01集 … 第20集」→ 一行「剧名 · 20 集」）。行首颜色是这部剧的汇总状态（蓝=下载中 / 红=有失败 / 灰=待下载 / 绿=已完成），鼠标悬停看各状态明细；双击一行会在右侧队列里把这部剧的每一集都选中。选中后点「删除选中剧集」（或按 `Delete`）即把这部剧在队列里的**全部任务**一次删掉 —— **包括正在下载 / 排队中的**（先杀进程再移除），已完成的成品文件不动
- 最小化或关闭到系统托盘，下载继续在后台跑
- 日志只写人能看懂的结论（`▶ 开始` / `⏳ 已下载 50%` / `✅ 完成 · 大小 · 用时` / `❌ 失败`），命令行、引擎原始输出、参数探测结果一律不进界面；需要排查时点日志卡右上角「详细日志」直接打开当次完整日志
- 底部状态栏显示引擎路径，点击可直达
- 本机回环接收浏览器插件推送（`127.0.0.1:18923`，端口被占自动顺延），推来的任务直接入队；一批推送聚合成一条通知（「《剧名》· 共 N 集 · 已加入 X 个任务」），不按单条刷日志
- **内置浏览器（无需扩展 / 油猴脚本）**：顶栏页签「浏览器」是默认首页 → 打开网站 → 点「一键分析」→ 程序通过 WebView2 的 CDP 直接从网络请求、JSON 接口响应和页面 DOM 里读取真实 m3u8/mpd 地址（连同 Cookie / Referer / UA 等请求头），然后优先按语义属性（`data-episode-nav` / `aria-label` / `id` 含 `next-episode`）识别「下一集」控件（很多站点按钮只有图标、没有文字），其次才按文本包含匹配；上滑提示、手势引导、轮播箭头这类伪控件会被排除；点一集抓一集，一直推进到本剧完结；每点一次都会校验「地址 + 标题 + 播放器源」是否真的变化，停滞判定按**本页新增**而不是全局累计，连续 2 次点了没换页或连续 3 集没新增就停，另有 500 集上限；判重保留 `playid` 等集号参数，避免同一路径不同集被误删；响应头 `Content-Type` 可兜底识别无扩展名播放列表接口，同源 iframe 内的播放器也会扫描；页面没有「下一集」按钮、或点下去页面身份没变化时都会立刻回退到分集链接逐集走完（每集重新扫 DOM —— 很多站点把 m3u8 藏在 JSON-LD 的 `contentUrl` 里），全程可随时点「停止分析」，地址栏左侧是 ← → ↻（与 Edge 一致的导航手势），地址栏右侧 ★ 一键收藏，右侧「收藏夹」是**抽屉式面板**（顶部「脚本网站」快捷区：每站一格、带各自的站点图标，点一下直接落到该站**当前发布域名**；下面是收藏条目，条目右键可「打开 / 修改… / 复制网址 / 添加… / 删除」，列表空白处与站点格子右键也能「添加」，允许存当前没打开的地址），右侧列表勾选后点「提交下载」即按三段式（名称#地址#请求头）进现有队列，并自动切到「下载队列」页把窗口置顶（点顶栏页签可随时切回浏览器），复用判重、DPAPI 加密与双引擎下载；旧的浏览器插件 / 油猴脚本通道继续保留，两条路互不依赖；窗口底部的「分析日志」实时记录导航、DOM 探测、CDP 请求 / 响应体扫描、流命中与判重、逐集推进和停止原因，可按级别筛选、复制、导出为 `.log`（抓不到流时先看这里）
  - **一键分析 ▾**：主区点一下直接分析（最高频的动作不多一次点击）；右侧 ▾ 展开三行抽屉 ——
    **一键分析 / 脚本爬取 / 补漏**，每行带副标题说清当前状态（站点脚本名、正在抓取（可点停）、
    分析中补漏为何变灰）。原来并排在工具条上的「脚本爬取」「补漏」两个按钮已收进来，
    收藏夹因此紧贴地址框。
  - **站点适配**：内置 15 个站点的抓取画像（分集形态 / 门禁类型 / 是否预取 / 是否进目录），
    其中有分集接口的 6 站（黄桃 / 黄瓜 / 香蕉 / 妈妈 / 2048 / 野果）直接问接口一次拿整季。
    站点改版多数只改 `browser-extension/config/` 里的 JSON，不改代码 —— 详见下方「站点适配」。
  - 需要 WebView2 Runtime（Win10 1809+ / Win11 多数已预装，缺失时按提示安装即可）
  - 若页面没有直接请求 m3u8，可手动点播放，抓到的结果会自动追加到右侧列表
  - 对 DRM 加密流、只通过 MSE / blob 喂播放器的站点无能为力：CDP 看不到可直接下载的清单地址
  - **MCP 调试服务**：在本机 `http://127.0.0.1:18924/mcp` 提供 MCP（Streamable HTTP / JSON-RPC 2.0），只监听回环地址；开关与端口在「设置 → MCP 调试服务」里改，改完立即生效，地址可一键复制。共 11 个工具，可直读分析状态、逐条流详情（完整请求头 / 来源 / 三段式任务行）、最近 800 条网络请求足迹、分析日志，也能 `probe_page` 读页面结构、`eval_dom` 在当前页做只读 DOM 查询、`scan_text` 扫任意文本，或远程 `navigate` / `analyze` / `stop_analysis`。在 WorkBuddy 的 `~/.workbuddy/mcp.json` 中加入 `{"mcpServers":{"m3u8dl-debug":{"url":"http://127.0.0.1:18924/mcp"}}}` 并信任该服务即可接入；需先打开内置浏览器才有页面 / 嗅探数据，端口被占时静默跳过、不影响主程序

**配置持久化**

- 任务队列与全部选项自动保存，重启即恢复
- 任务里的 `Cookie` / `Authorization` / `x-cdn-auth` 等凭据用 Windows DPAPI 加密后写入 `tasks.json`（只能被当前 Windows 账号解密；进程内仍是明文，下载行为不变）
- 配置目录默认收紧 ACL，仅当前用户可访问
- 设置页分组：通用设置（保存目录 / RE 可执行 / 全局行为 / 下载完成后自动关机）、下载选项（跳过已下载成品 / 并发下载音视频 / 仅解析不下载 / 失败自动重试）、性能设置（线程数 / 超时 / 重试）、RE 引擎设置、yt-dlp 引擎设置 —— 每组只放该作用域内真正生效的项

```
┌─ 工具栏 ───────────────────────────────────────────────┐
│ 添加任务 粘贴 删除 下移 上移 清空全部任务 清除缓存 … │
│                              [yt-dlp 引擎 ●] [开始下载]│
└────────────────────────────────────────────────────────┘
```

## 环境要求

| 依赖 | 版本 | 说明 |
|---|---|---|
| Windows | 10 1809+ / 11，x64 | 仅 Windows，单文件发布已内嵌 .NET 运行时 |
| WebView2 Runtime | Evergreen（系统自带即可） | **仅内置浏览器需要**；Win10 1809+ / Win11 多数已预装，缺失时装 [Microsoft Edge WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/) 即可 |
| .NET SDK | 10.0+ | **仅源码构建需要**，最终用户不需要 |
| N_m3u8DL-RE | 0.6.0（master 源码构建） | RE 引擎。发布 zip 在 `tools\` 内自带；源码运行需在 PATH 或设置页指定 |
| yt-dlp | 2026.10.26 | 默认引擎。发布 zip 自带；源码运行可用 `pip install "yt-dlp[curl-cffi]"` |
| FFmpeg | gyan release essentials | 合并 / 转封装。发布 zip 自带 `ffmpeg.exe`（不含 `ffprobe`） |

> **发布 zip 解压即用**：`M3U8DL.exe` + `tools\`（RE / yt-dlp / ffmpeg）+ README + LICENSE。
> 仓库不保存第三方二进制，由 `tools/fetch-tools.ps1` 在打包时下载并记录版本与 SHA256（`tools/tools.lock.json`）。
> 只下载单独的 `M3U8DL.exe` 时不含 `tools\`，需要自己把三个 exe 放进 PATH 或程序目录。

### 为什么 RE 用 master 源码构建，而不是官方 Release

`v0.6.0-beta` 是 2026-06 发的，之后 master 上积累了一批直接影响下载成功率的修复，一直没发版：

| 修复 | 治的是什么症状 |
|---|---|
| 下载请求默认 HTTP/1.1，可显式选择协议版本 | `The SSL connection could not be established` 反复失败 |
| `--http-request-timeout` 改为只限制「连续无数据等待」，不再限制整个请求 | 慢速分片被 100 秒总时长误杀，日志刷 `Timeout of 100 seconds` |
| 分片重试默认 3 → 7；直播失败分片独立补片 | 偶发失败直接判死 |
| 并发下载清理临时目录的竞态 | 多任务并发时临时文件被互相删掉 |
| HLS 超时与补片调度、序号跳变提示 | 长时间卡住不推进，CPU 却接近 0 |

随时重建最新版（需要 MSVC 链接器 + Windows SDK，AOT 编译约 1~3 分钟）：

```powershell
pwsh tools\fetch-tools.ps1 -ReSource main -SkipYtDlp -SkipFfmpeg
```

不加 `-ReSource` 时按 `-ReTag`（默认 `v0.6.0-beta`）下载官方 Release，可复现、无需编译环境；编译环境缺失时也会自动回退到这条路。

## 构建与运行

```powershell
# 构建全部四个项目
dotnet build M3U8DL.sln -c Release

# 直接运行
dotnet run --project M3U8DL

# 发布单文件（自包含 + 压缩，约 49 MB）
dotnet publish M3U8DL/M3U8DL.csproj -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:EnableCompressionInSingleFile=true -o publish

# 取随包工具（RE / yt-dlp / ffmpeg → tools\，并生成 tools.lock.json）
pwsh tools/fetch-tools.ps1

# 组一个可直接分发的包（与 CI 产物结构一致）
New-Item out -ItemType Directory -Force | Out-Null
Copy-Item publish/M3U8DL.exe, tools, README.md, LICENSE -Destination out -Recurse -Force
Compress-Archive -Path out/M3U8DL.exe, out/tools, out/README.md, out/LICENSE `
  -DestinationPath M3U8DL-win-x64.zip -Force
```

### 桌面快捷方式

```powershell
# 默认建到桌面，指向 publish_run\M3U8DL.exe（工作目录自动设为 exe 所在目录）
pwsh -File tools\create-shortcut.ps1

# 同时建到开始菜单
pwsh -File tools\create-shortcut.ps1 -Scope Both
```

快捷方式的工作目录必须等于 exe 所在目录——程序按相对路径读 `browser-extension\config\`、
`userscripts\`、`tools\`，工作目录错了会表现为「配置全丢、站点列表空白」。

## 测试

测试用自建的轻量断言框架（不依赖 xUnit），编译成控制台程序直接跑，覆盖引擎命令构造、任务解析、队列状态机、持久化、内置浏览器取址与 UI 交互，共 **962 条断言**。

分两种跑法：

```bash
# ① 端到端（默认入口）：真 WebView2 开本地站点 → 一键分析 → 逐页「补漏」→ 推送
#    → 假下载器真取分片 → 校验落盘文件。35 条断言，含真实 CDP 嗅探。
dotnet run --project M3U8DL.Tests -- --e2e

# ② 单元全量：把纯函数与装配关系一次跑完（962 条）。分组跑更快：
dotnet run --project M3U8DL.Tests -- --units
dotnet run --project M3U8DL.Tests -- --only=browser   # 嗅探 / 站点档案 / 分集接口（274 条）
dotnet run --project M3U8DL.Tests -- --only=ui        # 双页切换 / 提交闭环 / 工具条与抽屉（74 条）
dotnet run --project M3U8DL.Tests -- --only=layout    # 各窗口尺寸下的比例与最大化约束（146 条）
dotnet run --project M3U8DL.Tests -- --only=perf      # 设置页交互耗时探针（带阈值断言）

# 单个站点排障：真浏览器开页面，把识别中间值 / 源码 m3u8 / CDP 命中 / 补漏结果一次摊开
dotnet run --project M3U8DL.Tests -- --probe=https://example.com/drama/123 --dump-log=200
```

```bash
# FakeDownloader 是一个按 FAKE_MODE 环境变量模拟各种下载结局的假引擎
dotnet publish Fake/Fake.csproj -c Release -r win-x64 --self-contained true \
  -p:PublishSingleFile=true -o Fake/publish

cd M3U8DL.Tests
dotnet build
FAKE_EXE="../Fake/publish/FakeDownloader.exe" ./bin/Debug/net10.0-windows/M3U8DL.Tests.exe
```

## 自动构建与发版

仓库带了一条 GitHub Actions 流水线（`.github/workflows/build.yml`），不需要本地装任何环境：

| 触发动作 | 会发生什么 |
|---|---|
| 推送到 `main` | 编译四个项目 → 跑全量回归测试 → 版本号补丁位 +1 → 自动发一个 Release |
| 推送 `v*` 标签（如 `v1.2.0`） | 同上，但版本号改用标签名，用于发正式版 |
| 对 `main` 提 PR | 只编译 + 跑测试，不发版 |
| 手动触发（Actions 页面 Run workflow） | 走 `main` 的自动递增逻辑 |

每次发版会挂三个文件：

| 文件 | 内容 |
|---|---|
| `M3U8DL.exe` | 自包含单文件 GUI（不含第三方引擎，需自备 `tools\` 或 PATH） |
| `M3U8DL-<版本>-win-x64.zip` | **推荐**：GUI + `tools\`（RE / yt-dlp / ffmpeg）+ `README.md` + `LICENSE`，解压即用 |
| `SHA256SUMS.txt` | GUI、zip 与每个随包工具的 SHA-256，可用 `certutil -hashfile 文件名 SHA256` 核对 |

版本号取自历史 Release 中最大的语义化版本，补丁位 +1（首次为 `1.0.0`）。回归测试不通过时流水线直接失败，不会产出 Release。

**发版说明取哪里**：优先读 `CHANGELOG.md` 里与本次版本号对应的段落（`## v1.0.6`）原样放进 Release；
找不到该段落才退回「最后一条提交标题」。所以发版前要在本地把本版段落补齐 ——
一批十几个改动用一句 `feat(ui): …` 是讲不清的。写法约定见 `CHANGELOG.md` 开头。

> 只想在打标签时发版、不想每次 push 都出包？把工作流里 `on.push.branches` 那两行删掉即可，其余逻辑不变。

## 目录结构

| 路径 | 说明 |
|---|---|
| `M3U8DL/` | 主程序。`MainForm.*` 为按职责拆分的分部类（UI 布局 / 队列 / 下载 / 持久化 / 设置 / 浏览器页 / 关闭） |
| `M3U8DL/Browser/` | 内置浏览器子系统：WebView2 会话与分页、站点档案与目录、分集接口（JSON / HTTP 双路）、播放凭证、媒体嗅探与门禁、收藏抽屉、分析日志面板、自绘页签与胶囊按钮、MCP 调试端点 |
| `M3U8DL/Core.cs` | 任务模型、行格式解析（`TaskLines`）、PATH 探测（`PathProbe`）、输出文件识别 |
| `M3U8DL/Tools.cs` | 随包工具定位（PATH → 程序目录 → `tools\` → `bin\`）与配置/缓存目录约定 |
| `M3U8DL/SecretStore.cs` | tasks.json 敏感头的 DPAPI 加密 + 配置目录 ACL 收紧 |
| `M3U8DL/M3U8Probe.cs` | 清单预检：点播/直播判定、变体与分片计数、403 防盗链正文识别（仅提示，不阻断） |
| `M3U8DL/PlaybackRefresh.cs` | 短时播放凭证自愈：清单 403 且地址形如 `/media/{id}/…master.m3u8` 时，用任务行 Cookie 调同源 `/api/playback/{id}` 换新凭证（换不到就按原样继续，不影响别的站） |
| `M3U8DL/Fingerprint.cs` | yt-dlp 指纹：UA 解析、`--list-impersonate-targets` 表格解析、按家族/平台/版本选目标、Client Hints 过滤 |
| `M3U8DL/Engine.cs` | 两个引擎的命令构造与进程管理、输出解析、失败分类与降级判断 |
| `M3U8DL/BridgeServer.cs` | 浏览器插件接收端：127.0.0.1 回环上的最简 HTTP（TcpListener 自解析，绕开 http.sys 的 urlacl 限制） |
| `browser-extension/` | Edge / Chrome 插件（MV3，不依赖油猴）：页面内 Hook + 网络嗅探 + 静态 payload 三路并取 → 抓请求头 → 推送任务到本程序 |
| `browser-extension/config/` | 站点侧的**全部**差异：`site-profiles.json` / `episode-apis.json` / `playback-grants.json` / `site-domains.json`、12 份站点脚本、站点图标 |
| `tools/fetch-tools.ps1` | 下载并校验随包工具（RE / yt-dlp / ffmpeg），生成 `tools.lock.json` |
| `tools/analyze_orchestrator.py` | 逐站回归编排：`--site` / `--all` / `--seed`（钉死剧集页，跳过首页挑剧，可无人值守跑完 JS 门站点） |
| `tools/{probe_controls,shot_window,click_at,key_at}.py` | 原生窗口调试四件套：量控件矩形 / 整窗截图 / 坐标点击（可指定左/右键）/ 发送按键（Esc 等，用来验证「关菜单但不关抽屉」这类交互），ctypes + Pillow，不依赖 UI 自动化框架 |
| `M3U8DL/Controls/` | 自绘控件：圆角卡片、阴影宿主、开关、徽标、带进度条的表格 |
| `M3U8DL.Tests/` | 回归测试（含反射式访问私有成员的契约测试、`--probe` 站点排障、`--only=perf` 卡顿探针） |
| `Fake/` | 假下载引擎，供测试注入各种失败场景 |
| `_screenshot/` | 无人值守截图工具，`--shot` 模式下渲染各界面并落盘 |
| `docs/` | 架构审查、全量审计、各站抓取形态与回归记录（`site-crawl-pages.md` 是站点适配的底账） |
| `CHANGELOG.md` | 更新日志，Release 说明的来源 |
| `.github/workflows/build.yml` | GitHub Actions：编译、回归测试、自动发版 |

## 站点适配

内置浏览器的取址不是「一套规则硬套所有站」，分三条通道，谁先拿到算谁：

| 通道 | 入口 | 适用 |
|---|---|---|
| **一键分析** | 工具条主按钮 / 抽屉第一行 | 通用：CDP 嗅探网络请求与响应体 + DOM / JSON-LD 扫描；有分集接口的站直接问接口一次拿整季 |
| **脚本爬取** | 抽屉第二行 | `browser-extension/config/*.js`（原油猴脚本，12 份）——站点自己的取址逻辑，改版只改脚本 |
| **补漏** | 抽屉第三行 | 只补「当前这一集」：源码直取 → 点播放 → 监听新增请求，三档依次试 |

站点侧的差异全部收在 `browser-extension/config/` 的四份 JSON 里，`browser-extension/config` 目录随发布包一起走：

| 文件 | 管什么 | 现有条目 |
|---|---|---|
| `site-profiles.json` | 抓取画像：路由模板、分集形态、门禁类型（`prefetch` 预取详情页 HTML / `sourceHarvest` 取播放页源码 / `catalogHidden` 不进「脚本网站」目录） | 15 站 |
| `episode-apis.json` | 分集接口：`kind` = `edge`（站点边缘函数）/ `post`（逐集 POST）/ `season`（一次回整季，可带 AES 解密）；主机、路径、请求体、结果路径全在这 | 6 站：黄桃 / 黄瓜 / 香蕉 / 妈妈 / 2048 / 野果 |
| `playback-grants.json` | 「播放凭证」型站点：先 POST 换 grant 再带 `X-Playback-Binding` 取清单 | 柚子短剧 |
| `site-domains.json` | 域名池：钉住主域，避免被同名镜像站顶替 | 15 站 |

**新增一个站点**的顺序：先在 `site-domains.json` 登记域名 → `site-profiles.json` 写画像（多数站到这就够了）
→ 若站内有下发地址的接口，补 `episode-apis.json` → 最后才考虑写脚本。JSON 里带 BOM 也无所谓（读取时按 `utf-8-sig`）。

站点改版排障：`dotnet run --project M3U8DL.Tests -- --probe=<剧集页地址> --dump-log=200`
会用真浏览器开页面，把「详情识别中间值 / 页面源码里的 m3u8 / CDP 命中的请求 / 补漏结果 / 分析日志」
一次性摊开；程序运行时也可以用 MCP 服务的 `site_profile`、`get_log`、`eval_dom` 直接查。

## 浏览器插件推送

浏览器里的 m3u8 不用再「脚本导出 txt → 复制 → 粘贴」：装 `browser-extension/` 里的插件，播放页嗅探到流就能一键推进队列。

**安装**：`edge://extensions` → 打开「开发人员模式」→「加载解压缩的扩展」→ 选 `browser-extension` 目录。

**用法**：程序设置里保持「接收浏览器插件推送」勾选（默认开，日志会显示 `🧩 已开启浏览器插件接收端 · http://127.0.0.1:18923`）→ 打开播放页播几秒 → 点插件图标 → 勾选条目 → 推送到程序。

插件侧字段就是任务行的 7 段，来源比油猴脚本更准：

| 字段 | 来源 |
|---|---|
| referer / ua / origin / x-cdn-auth | `webRequest` 抓到的**浏览器真正发出去的**请求头（脚本 Hook fetch 看不到这些） |
| cookie | 请求头 `Cookie`，缺失时用 `cookies` API 按域名补全（含 HttpOnly） |
| name | 页面标题清洗 + 同页序号 |

安全边界：只连 `127.0.0.1`；程序只监听回环并校验 `Origin` 必须是扩展来源（网页伪造不了 Origin，塞不进任务）；请求体上限 256 KB。

**运行脚本抓取**：插件不再自己内置站点规则 —— 它带的是 `browser-extension/config/` 里那些油猴脚本（文件名就是站名，如 `57短剧.js`）。打开播放页 → 插件按「站名 / 域名」自动挑出对应脚本并显示依据 → 点 **运行脚本抓取** → 插件把脚本（连同 GM API 兼容层）注入页面、**把脚本面板藏起来**、点它自己的「开始」→ 后台每 700ms 读它画出来的结果行，按集号**顺序**推进程序。站点改版只改脚本，插件不用动；识别不准时下拉里可手动换一份。**不需要另外安装油猴**：`GM_getValue/GM_setValue/GM_registerMenuCommand/GM_xmlhttpRequest` 由插件补齐（同源请求在页面里发，保留原生 Cookie/Referer；跨域请求转给后台 fetch）。

脚本面板默认隐藏（`visibility:hidden` + `pointer-events:none`，DOM 与尺寸都保留，脚本自己的状态判断不受影响）—— 进度、集数在弹窗里都有，页面上不必再顶一块 720px 的浮层；想手动点脚本自己的按钮（抓当前页 / 复制命令）时，点弹窗里的 **显示脚本面板**。收行节奏也在后台，**弹窗关掉不会漏收**。

脚本行里的地址会被洗干净再用：还原 HTML 转义（`&amp;` 会让 `?token=…&sign=…` 从第二个参数起全丢，带签名的 CDN 直接 403）、还原 `\/`/`\u002F`、剪掉复制时粘上的引号与中文标点、相对地址按当前页补全；**只留 `.m3u8`/`.mpd`**，同一集出现多行时按流指纹只留第一条。

抓到的结果会**回填到上面的列表**（按集号排、带「第 N 集」标签、默认勾选），列表区自带滚动条 —— 抓完能一条条核对，
而不是只有程序队列知道发生了什么。抓失败时列表显示页面自动嗅到的地址，同样带集号；手动点下一集，地址是**加进来**的
（上一集留着，一边看一边攒），刷新某一集只重识别这一集，换另一部剧才整页清空。

判重看的是「流指纹」：`token`/`t`/`sign` 这类每次刷新都变的参数被忽略、参数顺序也不影响，所以同集的多条 token 版本、以及站点把没出流的集指到别的集都能认出来 —— 列表里标「重复」并默认不勾。列表每条右侧可单独删除，勾选后可批量删除；推过的条目会标「已推送」。

### 油猴去广告脚本（可选）

`userscripts/短剧站去广告.user.js` 可直接拖进油猴安装，覆盖上面全部站点。它只加 CSS 隐藏规则、点明确的关闭按钮：**不 hook fetch/XHR、不 remove 节点、不改跳转**，并白名单保护播放器、选集、JSON-LD 和抓链脚本面板（`#duanju-*`）。柚子的年龄确认门是自动点「继续」而不是隐藏 —— 不点播放器就不会初始化，反而抓不到流。

对照验证（黄桃 / 妈妈 / 橙果 / 2048）：装与不装时抓到的条目数、去签名后的 URL 完全一致，且链接均返回 200 + `#EXTM3U`。

程序侧判重用的是同一套指纹（`TaskLines.UrlKey`，1.0.9 起）：以前按完整 URL 比，重跑一次脚本或站点换一次签名，同一集就会在队列里多出一条同名任务（实测 17 集的剧被推了 31 条）。现在只比 host + 路径 + 稳定参数，重复推送直接算「已在队列中」跳过。

**抓取和「推送」是两件事**：抓流不走程序端口，所以程序没开也能抓（按钮不会变灰，也不会把「没连上」当成抓取失败）。手动推送时如果一条都推不进去，弹窗给一条「N 条还没推出去：程序未启动」的提示条，点 **打开主程序并推送** 会先**自动唤醒**程序再推一次。唤醒靠程序启动时注册的 `m3u8dl://` 协议（`HKCU\Software\Classes`，当前用户级、不弹 UAC）：插件导航过去让系统拉起 exe，再轮询 `/ping` 等最多 12 秒；程序已经在跑就直接复用、不会开出第二份（单实例 Mutex + 唤回事件把已有窗口拉到前台）。

和油猴脚本的关系（v3 起反过来）：**插件直接用你写好的脚本，不再复制一份规则**。

- `browser-extension/config/` 里放的就是原来的油猴脚本，文件名即站名（`57短剧.js` → 站名「57短剧」）；`config/index.json` 是索引（Chrome 扩展读不到目录列表，只能显式登记）。
- 匹配顺序：**域名**（脚本头部的 `@match`，100 分）→ **站名**（文件名与页面标题片段一致，90 分）→ **站名近似**（≥3 字才算，75 分）→ **脚本 @name 含域名主体**（60 分）；不到 60 分就不猜，弹窗可以手动指定。「短剧 / 在线 / 免费」这类到处都有的词不进近似匹配，避免张冠李戴。
- 运行方式：`gm-shim.js` 先补 `GM_getValue/GM_setValue/GM_registerMenuCommand/GM_xmlhttpRequest`，再把脚本本体注入 MAIN world（`files` 按顺序执行，中文文件名走不通时退回「取文本 → 页面插 script」），然后点脚本自己的「开始」。
- 插件只认**面板契约**：`#duanju-panel` / `.duanju-video-row[data-video-url]` / `#duanju-start` / `#duanju-stop` / `#duanju-summary`，config/ 里的脚本都照同一套模板，所以换脚本不用改插件。
- `page-hook.js`（MAIN world，`all_frames`）+ `bridge.js` 仍然保留：盯 `fetch`/XHR 的**响应体**（`webRequest` 看不到 body）与 `video.src`，作为「脚本没跑 / 跑漏了」时的兜底。
- 原来的 `sites.js`（8 套内置适配器）与批量抓取管线已经停用：不再进 `manifest`、不被任何代码引用，文件留在仓库里只为旧的单测（`.ext_test/sites.test.js`）。

验证：`MODE=tab|payload|hook|state|series` 那套批量 e2e 随批量管线一起停用了（对应脚本仍留在 `.ext_test/`，别被误当成现在的行为）；现行链路的验证点是「注入脚本后面板是否出现、行是否逐条推进程序」，由用户手工验证。两边产出的是一模一样的 7 字段行，脚本导出的 txt 也照样能拖进来，混用不冲突。

## 下载加速

程序默认下发的参数（可在设置页调整）：

| 引擎 | 参数 | 作用 |
|---|---|---|
| RE | `--auto-select true` | 多轨道片源自动选最高码率，且避免弹交互选择框导致 GUI 卡死 |
| RE | `--thread-count` | 分片下载线程数，默认 32 |
| RE | `--concurrent-download` | 音视频多轨并行下载 |
| RE | `--tmp-dir <保存目录>/.nm3u8dl-tmp` | 临时目录与成品同盘，合并后退化为 rename，省一次全量复制 |
| RE | `--use-ffmpeg-concat-demuxer` | 合并改用 concat 分离器，数千分片时不再撞命令行长度上限 |
| RE | `--disable-update-check true` | 免每次启动联网查版本 |
| yt-dlp | `--concurrent-fragments` | 分片并发，与线程数同步（不再受"并发下载音视频"开关影响） |
| yt-dlp | `--http-chunk-size 10M` | 单连接型 CDN 上按块并行拉取，提升直链吞吐 |
| yt-dlp | `--cache-dir %APPDATA%\NM3U8DL_GUI\cache\yt-dlp` | 缓存改到程序私有目录，默认保留；不再每次删除全局缓存 |
| yt-dlp | `--ffmpeg-location` | 随包 ffmpeg 不在 PATH 时显式指向 `tools\` |
| RE | `--ffmpeg-binary-path` | 同上，RE 合并时使用随包 ffmpeg |
| RE | `--live-real-time-merge` / `--live-pipe-mux` | 预检判定为直播时自动开启；也可用「边下边合并」开关强制开启 |

合并方式为严格三选一：`跳过合并` > `二进制合并` > `concat 分离器`，不会同时下发。

## yt-dlp 指纹模拟

默认开启（设置 → **yt-dlp 引擎设置** →「指纹策略」，可选 自动匹配任务 UA / 固定 Chrome 指纹 / 关闭指纹模拟）。每次进程启动只探测一次，结果按 yt-dlp 路径缓存：

1. 跑 `yt-dlp --list-impersonate-targets`，解析本机 curl_cffi 提供的目标（如 `Chrome-116 Windows-10`）。
2. 从任务行 `ua` 字段解析浏览器家族 / 主版本 / 平台（Edge / Opera 先于 Chrome 判断，Android、iOS 单独识别）。
3. 选**同家族、同平台、版本不超过 UA 主版本的最新目标**；没有同平台才退到同家族任意平台；再退 `chrome`。
4. 传 `--impersonate chrome-116:windows-10 --extractor-args generic:impersonate`，同时丢掉用户自带的 `Sec-CH-UA*` / `Sec-Fetch-*`；UA 换成与该目标身份一致的那一份（`chrome-116:windows-10` → `Chrome/116.0.0.0 … Windows NT 10.0`），避免「指纹是 116、UA 写 131」这种自相矛盾。

候选阶梯：`同家族同平台 → Chrome → 不带指纹`（最多 3 级）。只有「参数 / 目标不被支持」才会换下一级；403、Cookie 这类失败不会反复重跑。探测结果为空（没装 curl_cffi）时直接跳过并在日志里说明，不会先白跑一遍必然失败的下载；空结果缓存 5 分钟，注册表 / PATH 里换过 yt-dlp 后点一次下载即可重新探测。

选「关闭指纹模拟」后完全不带 `--impersonate`，适合「模拟指纹反而被风控或降速」的站点。

## 临时文件清理

设置 → 通用设置 →「完成后/跳过时清理 .part」，默认开启。只在**成品已存在而跳过**或**本次下载成功**时清理，失败/取消一律保留，方便 yt-dlp 断点续传。

只删本任务自己的两种形态，不会碰兄弟任务：

| 形态 | 例子 | 处理 |
|---|---|---|
| 任务名后直接跟 `.` | `剧集.mp4.part`、`剧集.f137.mp4.part`、`剧集.ytdl` | 删除 |
| 任务名后跟 `-FragN` | `剧集-Frag1.mp4.part` | 删除 |
| 任务名 + 空格/连字符后缀 | `剧集 4K.mp4.part`、`剧集-4K.part` | 保留（属于兄弟任务） |
| 成品媒体 | `剧集.mp4`、`剧集.f137.mp4` | 保留 |

删除前会独占打开一次确认没人在写，并重试 3 次；2 秒内刚创建的临时文件先放过。日志会给出删除数量与释放字节。

## 日志怎么看

界面日志只保留「人能一眼看懂」的结论：

| 界面日志 | 含义 |
|---|---|
| `▶ 开始下载 · N 个任务 · 并发 N · yt-dlp` | 本批开始，写明引擎 |
| `▶ 任务名` | 该任务开始 |
| `⏳ 已下载 25% / 50% / 75% · 速度` | 里程碑，不刷屏 |
| `✅ 完成 · 128.4 MB · 用时 3:20` | 成品已落盘 |
| `⏭ 跳过 · 任务名（已有成品 …）` | 成品已存在 |
| `❌ 失败 · 用时 …（点右上角「详细日志」查看原始输出）` | 失败，原因在详细日志 |
| `✔ 队列结束 · 成功 N · 失败 N · 已取消 N` | 批次收尾 |

命令行（含请求头与参数）、引擎原始输出、`--help` 参数探测、指纹候选、Cookie 写入情况这些排查信息**只写文件**：
点日志卡右上角「详细日志」直接打开 `%APPDATA%\NM3U8DL_GUI\Logs\yyyy-MM-dd_HH-mm-ss.log`（保留最近 20 份，运行中也能正常打开，文件是共享读写的）。

## 出错时先看这三行

| 日志 | 含义 | 处理 |
|---|---|---|
| `⚠ 清单预检：403 防盗链…` | 错误页里写了 `The referer has been blocked.` | 从播放页复制**整页地址**填进任务请求头的 `Referer`（不是站点首页），需要登录再补 Cookie |
| `⚠ 清单预检：403 播放凭证已过期…` | 站点用几分钟有效的 Cookie 当播放凭证；插件推送时取的那张到下载时已过期（程序会先用任务行 Cookie 自动续一张，日志里出现 `🔑 播放凭证已刷新` 即续期成功） | 续期仍失败说明任务行缺登录态 Cookie：在播放入口重新抓一次该集，让插件把 Cookie 一并带上 |
| `⚠ 清单预检：TLS 握手失败…` | 代理握手瞬时失败 / 证书链异常；10 次重试全撞上就是原日志里的连续 SSL WARN | 在代理软件里换节点或临时关闭代理直连试；系统时间异常也会导致同样错误。The SSL 报错不等于链接失效 |
| `❌ 音视频合并失败（RE 报 Mux failed…）` | RE 0.6.0 混流失败仍退出 0，文件可能是半成品 | 检查状态栏 FFmpeg 是否绿；仍失败改用「二进制合并 / 跳过合并」再手动 remux |
| `ℹ 清单预检：直播流…` | 清单没有 `#EXT-X-ENDLIST`，是直播 | 已自动实时合并录制；需要手动「停止」才会收尾，不会自己结束 |

预检只负责提示，失败也不会阻断：某些站点 .NET 过不去但 yt-dlp 的 TLS 指纹能过。

## 表格报「FileNotFoundException: System.ObjectModel」

看到 `The following exception occurred in the DataGridView: System.IO.FileNotFoundException: File name: 'System.ObjectModel, Version=10.0.0.0...'`，**不是文件缺失，是程序没重启**。

单文件发布把运行时和全部程序集打进 exe，运行时按需从内存映射里取。旧实例还开着、exe 文件又被新版本覆盖（网络盘上 Windows 不一定拦得住），旧进程后续再「按名字」取程序集就会读不到。`System.ObjectModel` 只在格式化单元格时才按名字加载，所以表现为「界面开到一半突然报错」。

处理：从托盘**完全退出**，再启动新 exe。v1.2.2 起这类错误不再弹模态框，只在日志里留一行并提示重启；启动时也会提前自检，环境有问题会直接写出 `⚠ 运行时自检未通过`。

排查工具（正常启动不受影响）：

```bash
M3U8DL.exe "--selfcheck-grid:D:\log\selfcheck.txt"
```

会建一张和结果表同构的网格、逐格格式化、整表绘制，把每一步写进日志 —— 用来分清「环境被破坏」还是「代码问题」。

## 配置文件

| 文件 | 位置 | 内容 |
|---|---|---|
| `settings.json` | `%APPDATA%\NM3U8DL_GUI\` | 引擎路径、全部下载选项、界面偏好（**不含 Cookie**） |
| `tasks.json` | `%APPDATA%\NM3U8DL_GUI\` | 任务队列（不含运行期 ID） |
| `cache\yt-dlp\` | `%APPDATA%\NM3U8DL_GUI\` | yt-dlp 私有缓存（默认保留，可在设置页勾选每次清空） |
| `cookies\` | `%APPDATA%\NM3U8DL_GUI\` | 由任务行 Cookie 临时生成的 cookiejar，启动时与任务结束即清理 |
| `favorites.json` | `%APPDATA%\NM3U8DL_GUI\` | 内置浏览器的收藏条目（标题 / 网址 / 分组），与「脚本网站」那栏互不影响 |
| `webview2\` | `%APPDATA%\NM3U8DL_GUI\` | WebView2 用户数据目录（Cookie、登录态、缓存都在这）；删掉等于退出所有网站登录 |
| `Logs\` | `%APPDATA%\NM3U8DL_GUI\` | 详细日志（命令行 / 引擎原始输出），保留最近 20 份 |

- 站点侧配置不在这里：它们在程序目录的 `browser-extension/config\`（随发布包一起走），改完重启程序生效。

- `tasks.json` 里 `Cookie` / `Authorization` / `x-cdn-auth` / `x-auth-token` 的值以 `dpapi1:` 前缀的 DPAPI 密文保存，只能被同一个 Windows 账号解密；旧版本留下的明文仍可正常读取，下次保存时自动加密。
- 配置目录会尝试断开继承 ACL，只授予当前用户完全控制；网络盘 / 只读卷上不生效也不会阻断保存。

## 许可证

[MIT](LICENSE) © 2026 lunseils

即你可以自由使用、修改、分发、商用本项目代码，只需保留版权声明与许可声明。

调用的第三方工具各自遵循其原始许可：`N_m3u8DL-RE`（MIT）、`yt-dlp`（Unlicense）、`FFmpeg`（LGPL/GPL，取决于构建配置）。使用时请遵守目标站点的服务条款与当地法律法规。
