# 「一键分析」重构：JS 还是 Python 实现？（架构决策与落地方案）

- 文档版本：v1.0（2026-12-10）
- 面向读者：本项目作者（非编程背景）+ 实现工程师
- 结论依据：只读审阅仓库内真实代码（`M3U8DL/Browser/*.cs`、`tools/*.py`、`browser-extension/*`、`build.ps1`、`README.md`）
- 一句话：**选 Python。** 不是因为 Python 这门语言更好，而是因为本方案里有两个动作，页面里的 JavaScript 在物理上做不到，而 Python 天生就能做。

---

## 0. 先看结论

| 问题 | 答案 |
|---|---|
| 最终选谁？ | **Python 编排器 + MCP 作为唯一的浏览器控制面**（就是现在 `tools/analyze_orchestrator.py` 的路线，继续做深） |
| JavaScript 能不能做？ | **放进网页里：不行（被浏览器安全规则硬堵死）。放进 Node.js 独立进程：技术上可行，但比 Python 多装一个运行时、没有任何增量收益，等于重写一遍。** |
| 一个画面记一辈子 | **JS 当「眼睛和手指」，Python 当「大脑」。** 页面里的 JS 只负责「看一眼 DOM 返回一串字符」（就是 MCP 的 `eval_dom`），判断、决策、并发、写文件全部在 Python 进程里。 |
| 现在这版 3/7 PASS，是语言选错了吗？ | 不是。见 §8 体检：4 个失败里 1 个是配置写错、3 个是探针/策略还没覆盖到，**没有一个是「Python 做不到」**。 |

---

## 1. 术语小抄（读后文之前先扫一眼）

| 词 | 大白话解释 |
|---|---|
| **同源策略 / 跨域** | 浏览器的安全铁律：`a.com` 的网页代码不许读 `b.com` 的数据。短剧站的播放地址几乎都在「另一个域名」的 CDN 上，因此网页里的 JS 天然摸不到。 |
| **CDP** | Chromium 内核的「后门调试协议」。程序（C#）拿到它，就能看到浏览器发出的每一个网络请求，**连请求头都能看到**。这是本项目抓 m3u8 的真正手段。 |
| **MCP** | 程序自己开的一个本机小服务（`http://127.0.0.1:18924/mcp`），把「导航 / 看页面 / 看请求 / 点鼠标」等 25 个动作包成一张「菜单」。任何外部程序（Python）都能照菜单点菜，从而遥控浏览器。（注：README 第 56 行还写着「共 11 个工具」，已过期——代码里实际是 25 个，见 `McpDebugServer.cs:290-416`） |
| **WebView2** | 程序里那个「内置浏览器」的内核（就是 Edge 的核）。它是**单实例单页面**的：同一时刻只能显示一个网页。 |
| **运行时（Runtime）** | 一段程序跑起来需要的那套底座。Python 需要装 Python，JS 在页面里靠浏览器、在进程里需要装 Node.js。 |
| **正则** | 用一串「通配符号」从文本里捞出想要的东西，比如从 HTML 里捞 `.m3u8` 网址。 |
| **iframe** | 在网页里再嵌一个小网页的框子。本站用它来「同时开多个分集页」制造并发。 |
| **三段式** | 最终产物的一行格式：`名称#地址#完整请求头`，第三段里的多个请求头之间用**字面量 `\n`**（两个字符：反斜杠 + n）连接，不是真换行。 |

---

## 2. 先把「JS」这个词拆开：它的三个落点，只有一个不是死路

很多人问「JS 还是 Python」，其实真正的问题是「这段编排逻辑跑在哪个进程里」。JS 有三个可能的家：

```mermaid
flowchart LR
    A["编排逻辑<br/>（域名池/并发/验证/写文件）"] --> B["① 网页里<br/>（油猴脚本 / 页面注入）"]
    A --> C["② 浏览器扩展里<br/>（chrome-extension 身份）"]
    A --> D["③ 独立进程里<br/>（Node.js）"]
    A --> E["④ 独立进程里<br/>（Python）"]

    B --> B1["✗ 死路：<br/>不许跨域、不许设请求头、<br/>页面一导航全部状态清零"]
    C --> C1["△ 半可行：<br/>需用户手动「加载已解压扩展」、<br/>需申请 all_urls 权限"]
    D --> D1["○ 可行：<br/>但要额外装 Node 运行时，<br/>能力与 Python 完全重叠"]
    E --> E1["◎ 推荐：<br/>标准库直接跑、<br/>任意请求头、真线程并发"]

    style B1 fill:#ffe0e0,stroke:#c00
    style C1 fill:#fff3cd,stroke:#a80
    style D1 fill:#e8f4ff,stroke:#06c
    style E1 fill:#e6f7e6,stroke:#080
```

**逐条说清为什么不选另外三个**：

- **① 网页里（最直觉的那个）：物理上做不到。** 三条硬理由，见 §4 的详细展开。
- **② 扩展里：能做，但代价最大。** 扩展身份确实绕过了 MCP 的 `Origin` 检查（`McpDebugServer.cs:138` 明确放行 `chrome-extension` 身份），也能申请 `webRequest` / `cookies` 权限。但代价是：用户必须手动「加载已解压的扩展程序」，还要接受 `host_permissions: <all_urls>`（读所有网站数据的权限）——`browser-extension/manifest.json` 现在正是这么申请的。而本项目刚刚花大力气做出了**内置浏览器**这条「零安装」通路（README 第 52 行），再让用户回去装扩展，等于开倒车。
- **③ Node.js：可以和 Python 打平手，但没有一分钱额外收益。** 这台机器上 Node v22.23.4 与 Python 3.13.14 都在，所以「能不能跑」不是问题。问题是：现有 Python 编排器 853 行已经跑通；换成 Node 要重写一遍同样的东西，还要处理「用户电脑上没有 Node 怎么办」；而 JS 唯一可能的优势——「复用油猴脚本里已经调好的逐站经验」——**被需求明确禁止了**（「只参考数据样例，不得参考实现逻辑」）。优势被规则抹掉，成本却全额保留。

---

## 3. 对比矩阵（11 个维度，每格给事实依据）

> 表中 `文件:行号` 均可在仓库里直接核对。三列分别代表：Python 进程 / Node 进程 / 页面内 JS。

| # | 维度 | Python 编排器（推荐） | JS · Node 进程 | JS · 页面内（油猴/扩展注入） |
|---|---|---|---|---|
| 1 | **执行位置与跨域能力** | 独立进程。`urllib` 直接发 HTTP，**不受同源策略约束**，且能任意设置 `Referer / Cookie / UA / Origin`。现有 `_http_get()`（`analyze_orchestrator.py:291`）就是靠这点直取分集页 | 同左（Node 的 `http` 也不受同源约束） | **被硬堵**：网页 `fetch`/`XHR` 受同源策略限制；`Referer / User-Agent / Cookie / Origin` 属浏览器禁止脚本修改的头。本项目自己的垫片就得把它们**丢掉**——`PageScripts.cs:178-188` 注释原话：「Referer / User-Agent 是浏览器禁止的请求头，丢掉即可」 |
| 2 | **能否产三段式第三段（完整请求头）** | **能，且是唯一能**。两条来源：① 进程自己发请求时按需构造头；② 从 CDP 嗅探结果里读浏览器真实发出的头（`list_media` 返回 `headers` 数组，`McpDebugServer.cs:796-815`） | 同左（②可行：Node 也能当 MCP 客户端读 `list_media`） | **不能**。CDP 的请求头只有宿主进程能读（页面 JS 没有 CDP 权限）；进程直发又被禁设头。**页面内 JS 天生拿不到第三段**——这是最致命的一条 |
| 3 | **CDP / MCP 接入** | 标准 HTTP JSON-RPC 客户端，`urllib` 即可，零依赖（`mcp-cli.py` 209 行、只用标准库）。但**浏览器打不开这段服务的门** | 同左 | **被安全设计挡在门外**：`McpDebugServer.cs:133-145` 的 `OriginAllowed()` 对公网来源一律返回 `false` → 403，并且**故意不回** `Access-Control-Allow-Origin: *`（第 152-159 行注释：「以前那个星号让任意站点都能读到响应，等于把本机浏览器的登录态一起交出去」）。网页发请求必然带自己的 Origin，因此**100% 被拒**；且无法伪造 |
| 4 | **并发模型** | **真并发**：`ThreadPoolExecutor`（`analyze_orchestrator.py:340` 域名探活、`368` 分集页直取）。真实吞吐取决于网络，不占浏览器 | 同左 | **假并发**：WebView2 单实例单页面，CDP **不能并发导航**（`analyze_orchestrator.py:292` 注释原话）。只能靠「一次性挂多个 iframe」（`486-503`）让浏览器自己同时渲染，受渲染/内存/站点 `X-Frame-Options` 三重限制（`site-profiles.json:181` 记录「柚子短剧禁止 iframe」） |
| 5 | **进程与超时控制** | 每个站点是独立可被外部杀掉的进程；单个 MCP 调用有 `timeout`（`analyze_orchestrator.py:67`）；MCP 侧还有 20 秒读超时（`McpDebugServer.cs:857`）、并发 16 槽饱和即 503（`McpDebugServer.cs:102-106`） | 同左 | **无法自己刹车**。页面里一旦卡在长 `await` 或死循环，只有「换页/重新导航」能打断它；而换页恰好把状态清零 |
| 6 | **文本 / 正则 / 编码处理** | 强项且已踩平坑：`sys.stdout.reconfigure(encoding="utf-8")` 解决 Windows 控制台 GBK 炸字符（`analyze_orchestrator.py:799`、`mcp-cli.py:176`）；`_extract_m3u8()` 兼容 `\/` 转义（`305`）；报告 `write_text(encoding="utf-8")` | 文本能力相当，但**控制台编码要自己踩一遍同样的坑** | **无文件系统**。写不出「全部结果写入一个文本文件」，只能靠 `localStorage`（5MB 上限、随时被清）或把结果 `postMessage` 出去让宿主写——那又回到宿主进程了 |
| 7 | **依赖与分发（单文件 WinForms）** | **零第三方包**：只用 `argparse/json/re/urllib/concurrent.futures/time/pathlib`，不产生 `requirements.txt`、不影响 `build.ps1` 的 `PublishSingleFile=true / SelfContained=true` 产物（`build.ps1:40-45`）。代价：用户机器要有 Python（本机 3.13.14 已具备；发布包不含 Python，`publish_run/` 里只有 exe + `tools/` 三个引擎） | 需额外装 Node 运行时；发布包同样不含 | **零安装**（在用户浏览器里就有），但需要扩展能被安装 & 被信任 |
| 8 | **可调试性与可观测性** | **最好**：`print` 逐行 → 可直接 pipe 回 GUI 的「分析日志」面板（`AnalysisLogPanel.cs` 已存在）；`--no-analyze`、`--site`、`--rebuild-pool` 等开关可分段验证（`analyze_orchestrator.py:788-795`）；报错落在可读的 `.txt` | 相当，但多一层运行时 | **最差**：页面 `console.log` **没有任何工具能读**——25 个 MCP 工具里没有 console 工具，`get_log` 读的是宿主自己的日志（`McpDebugServer.cs:817-831`）。等于摸黑改代码 |
| 9 | **与油猴脚本的隔离性** | **物理隔离**。Python 进程根本不加载、不注入、不执行任何站点脚本；脚本改坏/过期对本方案 0 影响（`analyze_orchestrator.py:10-12` 的设计原则第 4 条） | 同左 | **无法隔离**。要么注入脚本（违反「不得参考实现逻辑」），要么在页面里另写一套——两套代码会**抢同一个播放器、同一个面板**，正是现在「一站一脚本 720KB」（`browser-extension/config/*.js` 共 10 份、合计 720,936 字节）最难维护的地方 |
| 10 | **失败重试与状态机** | 干净：每站一个 `result` 字典 + 三个布尔校验位（`verify.total_ok / links_ok / triplet_ok`，`analyze_orchestrator.py:564`），失败换域名按 `(attempt-1)//2` 推进（`585`）。数据驱动，可写单测 | 同左 | **状态随导航蒸发**。点「下一集」= 整页跳转，页面里的一切变量全部清零。C# 侧为了对抗这件事写了大量兜底（重载前快照 `BrowserSession.cs:1163`、`seriesLinks` 记忆 `1223`、`MaxLinkJumps=200` `1219`），都是「因为状态会丢」而产生的补丁 |
| 11 | **维护成本** | **低**：1 个 853 行文件 + 1 个 209 行 CLI，改一处逻辑改一行 | 中：等量代码重写 + 一个额外运行时 | **高**：扩展侧现有约 5000 行 JS（`background.js` 2239 + `sites.js` 1055 + `popup.js` 744 + 其余），10 份逐站脚本 720KB，站点改版就要跟进 |

### 三条「一票否决」的关键证据

1. **第三段（完整请求头）页面内 JS 造不出来。**
   浏览器规范禁止脚本设置 `Referer/UA/Cookie/Origin`；本项目垫片亲手把它们删掉了（`PageScripts.cs:178-188`）。而三行数据的第三段恰恰要的就是这些头。**需求本身就把「页面内 JS」排除了。**

2. **页面内 JS 连 MCP 的门都进不去。**
   `OriginAllowed()` 对公网 Origin 一律 403，且故意不回 CORS 头（`McpDebugServer.cs:133-159`）。这个设计是**对的**（否则任意网页都能遥控你本机的浏览器），但它的副作用就是：网页里的 JS 永远无法成为 MCP 客户端。

3. **`eval_dom` 是只读的，故意不让页面 JS 干活。**
   黑洞名单包含 `fetch(` / `XMLHttpRequest` / `localStorage` / `window.open` / `eval(` / `new Function(`（`McpDebugServer.cs:874-879`），表达式上限 20000 字符（`873`）。也就是说：**即使 JS 能进 MCP，MCP 也不给它发请求的能力。** 全 25 个工具里只有一个「写」动作——真实鼠标点击（`click_at`，`403-405` 注释说明这是为了穿透跨域 iframe 的 unavoidable 例外）。

---

## 4. 为什么不能把逻辑放进页面 / 油猴（四条死因，逐条对应到代码）

| 死因 | 大白话 | 本项目的证据 |
|---|---|---|
| **① 同源策略** | 网页只能读自己域的料。短剧站的 m3u8 在 CDN 域，播放接口在 API 域，第三段要的 Cookie 还是 HttpOnly 的——页面 JS 全部摸不到 | 站点脚本必须声明 `@grant GM_xmlhttpRequest`、`@connect *`（`黄桃短剧.js:9-13`）才能读播放接口；扩展也必须申请 `host_permissions: <all_urls>`（`manifest.json`）。**能力是「申请来的特权」，不是 JS 自带的** |
| **② 页面生命周期短** | 页面一导航（点「下一集」）旧世界就销毁，所有变量、定时器、Promise 全部消失 | `BrowserSession.AnalyzeAsync()` 的逐集循环必须**每集重新探测**（`EnsurePageReadyAsync`，`BrowserSession.cs:1233`），并且专门写了「重载前快照」兜底（`1163-1174`）对抗「SPA 重新水合期间 DOM 只有骨架、分集链接 17 → 0」 |
| **③ 导航后状态丢失** | 抓到第 8 集时，第 1~7 集的临时数组已经不存在了，必须由「页面之外」的东西记住 | C# 只能用一个**宿主侧**的 `CrawlTracker` + `seriesLinks` 列表来记（`1214`、`1223`）——这本身就证明了**记忆必须放在页面外面**。Python 的 `result` 字典天然在页面外 |
| **④ 脚本失效即分析失效** | 站点改版 → 脚本报错 → 整条分析链断掉，且用户看不懂 | 10 份逐站脚本 720KB，每份都要跟着站点改。而内置浏览器为脚本准备了一整套兼容层（`PageScripts.GmShim` + `FrameBridge`，`PageScripts.cs:157/226`），说明这条路的耦合极深。**需求明确要求「不依赖脚本逻辑」，就是为了斩断这条链** |

> 一句话总结：**页面内 JS 是「住在要拆迁的房子里的租客」，Python 是「住在房子外面的房东」。** 抓流这件事需要跨域、需要记忆、需要设置请求头、需要写文件——四个需求全是「房子外面」的能力。

---

## 5. 为什么也不建议「C# 内联」写这套编排逻辑

用户的问题边界是「JS 还是 Python 二选一」，所以严格说 C# 不在选项内。但仍要说明为什么**不建议**把编排逻辑写回 `BrowserSession.AnalyzeAsync()`：

1. **自举矛盾**：编排器要调试的对象，就是它自己所处的程序。分析器坏了，你连日志面板都可能一起坏，无法自证。
2. **改一行要重编译**：`build.ps1` 是 `win-x64 / self-contained / PublishSingleFile / 压缩`（`build.ps1:40-45`），一次全量发布是几十 MB 的 exe + 覆盖桌面旧版本。调一个正则要跑一次完整发布，迭代成本高一个数量级；Python 是改完按回车。
3. **没有增量能力**：MCP 已经把浏览器的全部能力（25 个工具）暴露出来了，C# 内联能做的事 Python 都能做，反之不成立（Python 能并发直连、能写任意文件、能被外部杀掉）。
4. **但请留住它**：原 `AnalyzeAsync()` 是**唯一零依赖**的兜底通路。因此 §7 的接线方案里，它必须完整保留，作为「编排器起不来时的降级路径」。

> 备注：项目最终若要做成「用户开箱即用、不装 Python」的商业形态，收敛方向是「把 Python 编排器逐段移植进 C#」——那是一次**产品化**决策，不是这次**功能调通**决策。这次先选 Python 把方案跑通、把 7 站调绿，是正确的顺序。

---

## 6. 推荐架构：Python 编排器 + MCP 作为唯一浏览器控制面

### 6.1 架构原则（三条，其余都由此推出）

1. **单一控制面**：Python 只通过 MCP 操作浏览器，绝不用别的方式（不注入脚本、不碰扩展、不直连 CDP）。好处：换浏览器实现不用改编排器；坏处隔离在一处。
2. **两条腿走路**：需要「浏览器真实行为 + 真实请求头」的走 MCP（导航、点击、`list_media`）；需要「批量、并发、可控头」的走进程直连 HTTP（分集页、播放接口）。**二者互补，不互替**。
3. **页面内不写业务逻辑**：页面里只允许出现 `eval_dom` 的**只读表达式**（数总集数、抓分集链接、算播放按钮坐标）。文案即「JS 当传感器」。

### 6.2 模块边界（建议的目录形态）

```mermaid
flowchart TB
    subgraph GUI["M3U8DL.exe（C# / WinForms）"]
        BTN["一键分析 按钮<br/>BrowserPage.cs:885"]
        LOG["分析日志面板<br/>AnalysisLogPanel.cs"]
        MCP["MCP 调试服务<br/>McpDebugServer.cs（25 工具）"]
        OLD["原 C# 通路<br/>BrowserSession.AnalyzeAsync()"]
    end

    subgraph PY["Python 编排器（独立进程）"]
        CLI["main.py<br/>CLI/参数/站点顺序/退出码"]
        MC["mcp_client.py<br/>JSON-RPC 客户端 + 超时 + 重试"]
        DP["domain_pool.py<br/>域名池（读配置+探活+缓存+TTL）"]
        CR["crawler.py<br/>抓取策略（探针/直连/iframe 批量）"]
        VF["verifier.py<br/>集数/覆盖/格式/可用性 四道闸"]
        RP["reporter.py<br/>单一 .txt 报告"]
        ST["state.py<br/>每站状态机 + 停止信号"]
    end

    BROWSER["WebView2 内置浏览器"]

    BTN -->|配置为空| OLD
    BTN -->|配置非空 拉起子进程| CLI
    CLI --> MC --> MCP --> BROWSER
    CLI --> DP
    CLI --> CR
    CR -->|进程直连 HTTP 任意请求头| NET["站点 / CDN"]
    CR --> MC
    CLI --> VF --> RP
    CLI --> ST
    RP -->|结果 txt| GUI
    CLI -->|stdout 逐行| LOG

    style PY fill:#eef7ee,stroke:#080
    style GUI fill:#eef3ff,stroke:#06c
```

| 模块 | 单一职责 | 现成代码的落点 | 要补的 |
|---|---|---|---|
| `mcp_client.py` | 只干 JSON-RPC：握手、`ping`、`tools/call`、超时、503 重试、SSE 兼容 | `analyze_orchestrator.py:67-111` + `mcp-cli.py:29-70` | 抽成独立文件；加 503/超时重试退避 |
| `domain_pool.py` | 「访问每站前先读出该站全部可用域名」——**需求第 1 条** | `build_domain_pool()` `131`、`_hosts_from_userscript()` `114`、`probe_domains()` `320`、缓存 `158` | 探活要排除「200 但其实是 404 页」的假可用（已有 `INVALID_PAGE_RE` `317`）；加 TTL 与「本轮可用 → 回写缓存」 |
| `crawler.py` | 三种抓法按成本排序：① 页面探针读结构 ② 进程直连批量取分集页/播放接口 ③ 页面 iframe 批量 + `click_at` 兜底 | `TOTAL_JS/META_JS/LINKS_JS` `168-217`、`prefetch_episodes()` `345`、`inject_iframes()` `486`、`cdp_fill_missing()` `443` | 把「站点画像→策略」显式化（`site-profiles.json` 已有 `strategy` 字段可复用） |
| `verifier.py` | 需求第 3 条「持续验证」的四道闸（判定标准见 §10） | `wait_stable_total()` `241`（等集数稳定）、三段式格式校验 `710-715` | 补「m3u8 正文抽样可用性」 |
| `reporter.py` | 需求第 5 条：全部结果写进**一个** txt | `write_report()` `731-782`，产物 `tools/analysis_report.txt`（当前 100,852 字节） | 报告头加「生成时间 + 域名池时间 + 签名过期时间」 |
| `state.py` | 每站独立成功/失败、重试、停止 | `debug_one()` `550-727`（已有 `result` 字典骨架） | 停止信号（文件/信号量）与「同页互斥」锁 |

### 6.3 单站内部数据流（时序图）

```mermaid
sequenceDiagram
    autonumber
    participant CLI as Python main
    participant DP as domain_pool
    participant MC as mcp_client
    participant MCP as MCP 服务
    participant WEB as WebView2
    participant SITE as 站点/CDN

    CLI->>MC: mcp_ready()（探活）
    MC->>MCP: initialize / ping / tools/list（应返回 25 个工具）
    MC->>MCP: tools/call open_browser
    CLI->>DP: 读 site-profiles.json hosts + 脚本 @match/@connect
    DP->>SITE: 并发 HEAD/GET 首页（8 线程）判可用
    DP-->>CLI: 可用域名列表（主域名排第一，缓存到 domain_pool.json）

    loop 每个候选域名（同域先试 2 次，再换备用域）
        CLI->>MC: navigate(候选首页)
        MC->>MCP: tools/call navigate
        MCP->>WEB: 打开页面
        CLI->>MC: probe_page（等 title + url 就绪）
        CLI->>MC: eval_dom(TOTAL_JS) 循环至集数连续两次相同
        CLI->>MC: eval_dom(LINKS_JS) 取分集链接映射
        alt 链接不足以覆盖总集数
            CLI->>DP: 用 episodeRoute 模板构造缺集地址（配置里已有 {id}/{ep}）
        end
        CLI->>SITE: 线程池直取各分集页 HTML（真并发，带 Referer/UA）
        CLI->>MC: list_media（CDP 已捕获的真实流 + 完整请求头）
        alt 仍有缺集
            CLI->>MC: eval_dom 注入 iframe 批量加载（站点允许 iframe 时）
            CLI->>MC: eval_dom(PLAY_POS_JS) + click_at（详情页即首集的站）
        end
        CLI->>CLI: 按集号去重、统一命名、组装三段式（字面量 \n 连接）
        CLI->>CLI: verifier 四道闸 → PASS / 换域名重试
    end

    CLI->>CLI: reporter 写单一 txt（域名池 + 每站三段式 + 汇总）
    CLI-->>CLI: exit 0（有 PASS）/ 非 0（全 FAIL）
```

### 6.4 单站状态机（把「持续验证」画出来）

```mermaid
stateDiagram-v2
    state "域名池就绪" as S0
    state "导航" as S1
    state "页面就绪" as S2
    state "结构已读" as S3
    state "抓流中" as S4
    state "验证" as S5
    state "换域名重试" as S6
    state "PASS" as SP
    state "FAIL" as SF
    state "已停止" as SX
    state "下一站" as SN

    [*] --> S0
    S0 --> S1 : 选取主域名
    S1 --> S2 : title+url 正常
    S1 --> S6 : 无标题 / 命中错误页正则
    S2 --> S3 : 总集数>0 且链接非空
    S2 --> S6 : 总集数=0
    S3 --> S4 : 直连并发 + iframe 批量
    S4 --> S5 : 本轮收割结束
    S5 --> S6 : 集数/覆盖/条数/格式 任一不达标
    S5 --> SP : 四道闸全过
    S6 --> S1 : attempt ≤ max_retry
    S6 --> SF : attempt > max_retry
    S4 --> SX : 收到停止信号
    SP --> SN
    SF --> SN : 单站失败不中断全局
    SN --> [*]
```

---

## 7. 「一键分析」按钮接线：推荐做法（配置项空 = 走原 C# 通路）

### 7.1 交互设计（一句话）：**同一个按钮，两条通路；是否走外部，看一个配置项。**

| 配置项（新增到 `%APPDATA%\NM3U8DL_GUI\settings.json`） | 值 | 行为 |
|---|---|---|
| `AnalyzeEngine` | `builtin`（默认） | 走原 `BrowserSession.AnalyzeAsync()`，行为与今天完全一致 |
| | `orchestrator` | 拉起 Python 编排器，按钮文案改为「停止分析」 |
| `AnalyzeOrchestratorCmd` | **空字符串（默认）** | **禁用外部通路**（当作没装 Python） |
| | `python "D:\...\tools\analyze_orchestrator.py" --url {url}` | 用这条命令拉起；`{url}` 由程序替换成当前页地址 |
| `AnalyzeOrchestratorTimeoutSec` | `600` | 超时保护，超时按失败处理并降级 |

> 设计要点：**默认值是「什么都不变」**。用户不配置，程序行为与今天 100% 一致——这条原则必须写进设置面板的提示文案里，否则一次升级就把老用户的一键分析搞坏。

### 7.2 接线位置与流程

```mermaid
flowchart TB
    A["用户点「一键分析」<br/>OnAnalyzeClick()"] --> B{"AnalyzeOrchestratorCmd<br/>是否为空？"}
    B -- 空 --> C["原通路<br/>AnalyzeAsync()"]
    B -- 非空 --> D["拉起子进程<br/>RedirectStandardOutput/Error<br/>CreateNoWindow=true"]
    D --> E{"5 秒内<br/>是否成功握手<br/>MCP + 进程存活？"}
    E -- 否 --> F["降级：日志写一条 WARN<br/>自动回落到原通路 C"]
    E -- 是 --> G["逐行读 stdout → AnalysisLog 面板"]
    G --> H{"进程退出？"}
    H -- 退出码 0 --> I["读结果 txt → 填充「结果列表」<br/>（与现有媒体行同构）"]
    H -- 非 0 / 超时 --> J["保留日志 + 报告文件<br/>提示「已降级处理」"]
    I --> K["按钮复位为「一键分析」"]
    J --> K
```

### 7.3 三个必须回答的工程细节

| 问题 | 做法 | 依据 |
|---|---|---|
| **日志怎么回传？** | 子进程 `stdout`/`stderr` 逐行读出 → 直接喂给现有的 `AnalysisLog` 通道 → 底部「分析日志」面板（用户已经会用这个面板）；同时 Python 自己仍写完整 `.txt` 报告，面板只是「直播」，文件才是「存档」 | 面板已存在：`AnalysisLogPanel.cs`；日志分级 `LogLevel`（`get_log` 支持 `debug/info/hit/warn/error`，`McpDebugServer.cs:817-831`） |
| **「停止」怎么传？** | 三层兜底：① 程序侧 `stop.flag` 文件（Python 每站开头 + 每批 iframe 前检查）；② 程序侧杀掉整棵进程树（`Kill(entireProcessTree: true)`）；③ Python 退出前调 MCP `stop_analysis` + `stop_site_script` 清理浏览器侧残留 | MCP 已有停止工具（`McpDebugServer.cs:318`、`379`）；`BrowserSession.Cancel()` 同时取消 CDP 循环与站点脚本（`BrowserSession.cs:1120-1126`） |
| **失败怎么降级？** | 一律**降级不静默**：日志里必须留一条 WARN（原因：找不到 python / MCP 未启用 / 端口不通 / 5 秒未握手 / 超时），然后自动走原 C# 通路。**绝不允许「按钮点了没反应」** | 现有代码对「异常被吞」有明确教训：`McpDebugServer.cs:961-962` 注释「工具返回成功、界面毫无变化这种状态根本无从排查」 |

---

## 8. 现状体检（解释「为什么 7 站只 PASS 3 站」——不是语言问题）

| 站点 | 上一轮结果（报告原文） | 真实原因（代码/报告证据） | 归属 |
|---|---|---|---|
| 黄桃 | **PASS** 覆盖 8/8、三段式 8 条 | Python 通路已跑通，全集由「页内 iframe 并发」一次收割（`iframe 8 / 逐集 0`） | 已证 |
| 黄果 | **PASS** 覆盖 48/48、三段式 48 条 | 同上（`iframe 48 / 逐集 0`），全集一次批量拿下，说明「站点允许 iframe 时」批量策略效率极高 | 已证 |
| 柚子 | **PASS** 覆盖 17/17、三段式 17 条 | 该站禁 iframe（`site-profiles.json:181`），靠模板构造分集页 + 直连补抓兜底成功 → 证明「直连 HTTP」这条腿是必需的 | 已证 |
| **黄瓜短剧** | FAIL：**总集数=0**、映射 1 | 探针三路（`data-total` / 「共 N 集」/ 分集链接最大集号，`analyze_orchestrator.py:168-194`）**全部没读到**。该站是静态 SSR、播放器带 `data-video`（`site-profiles.json:248`），说明总集数既不在 `data-total` 也不在正文文案里，只存在于选集容器的结构里 | **探针缺口**：需按站点配置的 `episodeSelector` 数节点个数（`site-profiles.json:239` 已给出 `a[href*='/video/']`） |
| **野果短剧** | FAIL：**总集数=0**、映射 1 | Nuxt SSR、类名全部 Tailwind 化（`site-profiles.json:125`），DOM 里没有稳定属性可数 → 三路探针同样落空 | **探针缺口**：优先用配置里的 `episodeRoute`（`/drama/video/{id}/ep-{ep}/`）**反向试探**：抓第 1~N 页直到 404 为止，用「成功页数」反推集数 |
| **2048短剧** | FAIL：总集数 6、映射 1、三段式 1 | 纯 SPA（首页 HTML 仅 3KB，`site-profiles.json:90`），分集清单走接口，DOM 里只有当前这一集的链接 → `ep_pages` 只有 1 条 → 无从并发 | **策略缺口**：应走「进程直连接口 + `episodeRoute` 模板」（`/media/short-dramas/{id}/episodes/{ep}`）而非 DOM |
| **橙果短剧** | FAIL：种子页「页面不存在」 | 种子 URL 用的是示例路径 `/play/abc/3`（`analyze_orchestrator.py:58`），`abc` 不是真实剧 ID → 站点直接返回 404 页 | **配置错误**，改 `SEEDS` 一行即可 |

> **一句话：四个失败里，两个是探针没覆盖到（加规则即可）、一个是策略没走接口、一个是配置写错——没有一个是「Python 做不到」。** 换 Node 重写，这四个坑会原样重踩一遍，一行代码都不会自动变好。

---

## 9. 风险与缓解

| 风险 | 触发场景 | 缓解手段 |
|---|---|---|
| **MCP 未启动** | 设置里没勾选；端口被占（`McpDebugServer.cs:80-84` 静默失败）；程序没开内置浏览器（`_session=null`） | 编排器启动第一步 `initialize+ping+tools/list`，失败即打印「请先启动 M3U8DL.exe 并打开内置浏览器、确认已启用 MCP（端口见 settings.json）」并退出；GUI 侧先调 `open_browser` 再拉起；端口从 `settings.json` 读，不写死 18924 |
| **站点反爬 / 换域名** | 短剧站每周换域名换路径（`episodes.js:8` 注释原话）；镜像站把 404 页当 200 返回 | 域名池三级来源（`site-profiles.json hosts` + 脚本 `@match/@connect` + 上一轮实测可用）；探活必须「排除错误页文本」而非只看状态码（`INVALID_PAGE_RE`，`analyze_orchestrator.py:317`）；换域名按 `(attempt-1)//2` 节奏（`585`）；缓存带 `checked_at` 时间戳便于判断新鲜度 |
| **CDN 签名过期** | 报告里的 `auth_key=1796827117-...` 是带时间戳的签名；隔一段时间就 403 | 报告头打印「生成时间」；要求**产出即用**（立刻提交下载队列）；`verifier` 抽样 `GET` 前 2KB，403/410 即判该行失效并重抓该集 |
| **WebView2 单实例 / 单页面** | 两个站点同时跑、或用户手动在浏览器里点来点去 | 编排器加**单实例文件锁**；MCP 侧并发 16 槽（`McpDebugServer.cs:36`）饱和返 503，客户端必须能重试；每站开始前 `clear_media`（`analyze_orchestrator.py:574`）+ 清理残留 iframe（`clear_iframes()`），避免把上一站的流混进本轮 |
| **Python 环境缺失** | 用户机器没装 Python（发布包不含运行时，`publish_run/` 只有 exe + 引擎） | 默认 `AnalyzeOrchestratorCmd` 为空 → 按钮走原 C# 通路，**用户完全无感**；设置面板提供「检测 Python」按钮并把绝对路径记进配置；缺失时明确提示，不静默失败 |
| **编排器与站点脚本互相踩** | 同一页既有脚本注入又在跑 iframe 批量 | 编排器**从不调用** `run_site_script`；每站开始前若 `site_status.running=true` 先 `stop_site_script`；`analyze` 工具（触发 C# 串行逐集）默认不用，只在最后兜底 |
| **长尾超时把按钮卡死** | 某站反爬导致一直转圈 | 每站硬超时（建议 180s/站）+ 全局硬超时（600s）+ 进程树可杀；GUI 侧按钮始终可点「停止」 |

---

## 10. 验收判据：什么叫「正确识别」

只有同时满足下列 **A1–A5** 才算该站 PASS。这些判据要能机械判定（编排器自己判，不是靠人眼看）。

| 编号 | 判据 | 判定方法（可自动执行） | 阈值 |
|---|---|---|---|
| **A1 集数一致性** | 「识别到的总集数」与「页面证据」一致 | 三源交叉：`[data-total]`/`data-count` → 正文「更新至/共 N 集」→ 分集链接最大集号。**按可信度取「最保守值」而不是取最大**，避免推荐位「全 N 集」把总数放大 | 必须 >0 且 ≤500（现有 `TOTAL_JS` 硬上限，`analyze_orchestrator.py:170`）；且**连续两次读取相同**才算稳定（`wait_stable_total()`） |
| **A2 映射覆盖率** | 集号 → 分集页 URL 的映射要覆盖全集 | `len(distinct 集号) >= N`，缺的集用 `episodeRoute` 模板补齐后再算 | ≥ N；允许 **N-1** 当且仅当缺的是第 1 集（详情页即首集，`703`） |
| **A3 三段式条数** | 行数要等于集数 | 按集号去重后计数（同集多码率只留一条） | = N（或 N-1，条件同 A2） |
| **A4 格式合法** | 每行严格三段 | 恰好 2 个 `#`；第二段以 `http` 开头；第三段同时含 `Referer:` 与 `User-Agent:`；第三段内是**字面量 `\n`**（2 字符）而非真换行 | 100% 行通过（现有校验 `710-715` 已实现，需补「Referer/UA 必须存在」） |
| **A5 可用性抽样** | 抽到的链接真能播 | 随机抽 `max(3, ceil(N/10))` 条，带三段式里的请求头 `GET` 前 2KB：HTTP 200 且首行以 `#EXTM3U` 开头 | 抽样 100% 通过；任一条失败 → 该站降级为 FAIL 并重抓该集 |

**附加两条工程判据（不进 PASS/FAIL，但必须记录在报告里）**：

- **A6 命名一致性**：同一部剧所有行共用同一剧名，后缀统一为「第NN集」（两位补零）。现状 `analyze_orchestrator.py:682/689` 已按此实现，但要注意报告里曾出现简繁混用（「高三爱情故事」/「高三愛情故事」），需以 `h1` 为准做一次归一。
- **A7 幂等性**：同一个种子 URL 连续跑两次都应 PASS。第一次 PASS 第二次 FAIL，说明存在时序竞争（iframe 收割时机、签名过期），必须修。

---

## 11. 证据索引（供工程师复核）

| 事实 | 位置 |
|---|---|
| MCP 25 个工具、唯一写操作是 `click_at` | `M3U8DL/Browser/McpDebugServer.cs:290-416`、`403-405` |
| `eval_dom` 只读黑洞名单与 20000 字符上限 | `McpDebugServer.cs:870-884` |
| Origin/Host 双闸、故意不回 `ACAO:*` | `McpDebugServer.cs:116-166` |
| 并发 16 槽饱和 503、请求体 1MB 上限 | `McpDebugServer.cs:33-36`、`102-107` |
| UI 线程同步等待 20 秒超时会报错（防死锁） | `McpDebugServer.cs:844-868` |
| `list_media` 返回完整请求头 | `McpDebugServer.cs:796-815` |
| C# 一键分析是**串行**逐集推进 | `BrowserSession.cs:1132-1383`（循环体 `1228-1366`） |
| 站点脚本优先、抓到就跳过 CDP 逐集 | `BrowserSession.cs:1182-1211` |
| 「状态会随导航丢失」的一堆补丁 | `BrowserSession.cs:1163-1174`、`1219`、`1223-1275` |
| 停止指令同时取消 CDP 与站点脚本 | `BrowserSession.cs:1120-1126` |
| 按钮入口 | `M3U8DL/Browser/BrowserPage.cs:885-910` |
| GM 垫片必须丢掉 Referer/UA/Cookie/Origin | `M3U8DL/Browser/PageScripts.cs:178-188` |
| 跨域 iframe 需要 FrameBridge | `M3U8DL/Browser/PageScripts.cs:226+` |
| 站点脚本注入顺序（脚本 id → GM 垫片 → 隐藏样式 → 脚本） | `BrowserSession.SiteScript.cs:437-456` |
| 三段式 `TaskLine()`（C# 侧已有同构实现） | `M3U8DL/Browser/MediaSniffer.cs:48-60` |
| 三段式字段契约 `['name','url','full-request']`、分隔符 `#` | `browser-extension/config/黄桃短剧.js:175-176` |
| 站点脚本必须靠 `GM_xmlhttpRequest` 读播放接口 | `黄桃短剧.js:9-13`、`296-319` |
| 14 个站点的域名池与策略（含「柚子禁 iframe」「2048 纯 SPA」「荔枝 750KB 慢页」） | `browser-extension/config/site-profiles.json:31-285` |
| 扩展申请 `<all_urls>` + `webRequest/cookies/tabs/scripting` | `browser-extension/manifest.json` |
| 扩展侧 JS 规模（约 5000 行）+ 10 份脚本 720KB | `browser-extension/*.js`、`config/*.js` |
| Python 编排器 853 行、只依赖标准库 | `tools/analyze_orchestrator.py`（`import` 段 `28-36`、`63-64`） |
| 单文件自包含发布（不含 Python/Node 运行时） | `build.ps1:40-45`、`publish_run/` 目录内容 |
| 本机可用运行时：Python 3.13.14、Node v22.23.4 | `python --version` / `node --version` 实测 |
| 上一轮报告 3/7 PASS、100KB 产物 | `tools/analysis_report.txt` 末尾汇总 |

---

## 12. 给工程师的落地顺序（最小改动）

1. **先修 1 行配置**：`analyze_orchestrator.py:58` 的橙果种子页换成真实剧 ID → 立刻 4/7（这是唯一「零逻辑改动」的收获，先拿到）。
2. **补 2048 的「接口型站点」策略**：链接读不到时，用 `episodeRoute` 模板（`/media/short-dramas/{id}/episodes/{ep}`）构造全集地址 → 直连并发取，再回 MCP 补签名 → 预期 5/7。
3. **补「总集数探针」第三/第四条路**（黄瓜、野果）：① 按 `episodeSelector` 数节点个数；② 用 `episodeRoute` 从第 1 页往上试探直到 404，用成功页数反推集数 → 预期 7/7。
4. **`verifier.py` 落地 A1–A5**：特别是 A5「抽样 GET 前 2KB」和 A4「Referer/UA 必须存在」。这两条是「自称 PASS 但一下载就 403」的唯一防线。
5. **拆文件**：把 853 行按 §6.2 拆成 6 个模块（纯搬移，不改逻辑），否则后续每加一站都在同一个文件里改。
6. **最后才接线 GUI**：按 §7 加三个设置项 + 一个子进程启动器；`AnalyzeEngine` 默认 `builtin`，保证零回归。

> 顺序原则：**先把「分析准」做绿，再把「按钮通」接上。** 反过来做，会得到一个「按钮能点、结果不对」的半成品，比现在更难排查。
