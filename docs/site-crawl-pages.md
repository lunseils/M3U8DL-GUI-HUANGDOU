# 各站点「抓取页面」对照表（仅页面定位，不含任何脚本逻辑）

本文只回答一个问题：**每个站点到底该爬哪几个页面**。信息来源两部分：

1. 油猴脚本头部的 `@match` 与站点表的 `hosts`（**只取域名与页面范围**）；
2. `browser-extension/config/site-profiles.json` 的 `detailRoute` / `episodeRoute` / `concurrency`。

> 边界说明：脚本的 `hide / click / unmask` 选择器与取流流程**一律未采用**。编排器不读取、不注入、不执行任何脚本代码；页面上的遮罩只由内置浏览器做「模拟真人点击」（`Browser.dismiss_gate()`），流地址只从 CDP 网络层 / 页面 HTML / 站点公开 JSON 接口取。

## 一、七个站的页面路由

| 站点 | 种子/详情页 | 分集页 | 站内并发 | 遮罩处置 |
|---|---|---|---|---|
| 黄桃 huangtao | `/drama/{剧ID}/` | `/video/{剧ID}/{集号}/` | 4 | 无 |
| 黄果 huangguo | `/video/{剧ID}/`（该地址本身就是第 1 集） | `/video/{剧ID}/{集号}/` | 4 | 无 |
| 黄瓜 huanggua | `/video/{剧ID}/`（ep1 是根路径，不是 `ep-1/`） | `/video/{剧ID}/{集号}/` | 4 | 「已满18岁」弹窗 |
| 野果 yeguo | `/drama/detail/{剧ID}/` | `/drama/video/{剧ID}/ep-{集号}/` | 3 | 18 岁遮罩（首屏必须点掉，否则播放器不初始化） |
| 柚子 youzi | `/dramas/{剧slug}/season-1/episode-{集号}/` | 同详情页（单页播放器，无独立分集页） | 3 | 年龄确认 dialog |
| 2048 | `/media/short-dramas/{剧ID}/episodes/{集号}` | 同上（SPA） | 2 | 前贴片广告层 |
| 橙果 chengguo | `/drama/{剧ID}` | `/play/{剧ID}/{集号}` | 3 | 无 |

要点（都是实测撞出来的，不是猜的）：

- **野果的详情页与分集页不在同一条路径下**：入口是 `/drama/detail/{id}/`，分集页在 `/drama/video/{id}/ep-N/`。拿入口路径当前缀永远搜不到分集链接，必须先从详情页取剧 ID 再拼分集前缀。
- **黄瓜的第 1 集是剧集根路径** `/video/924/`，不是 `/video/924/ep-1/`；把种子当第 1 集会整体错位一集。
- **2048 是纯 SPA**：DOM 里没有分集链接，集数与地址只能来自它自己调的公开 JSON 接口（`/api/v1/short-dramas/{id}?productId=1`）。
- **柚子不分集页**：一个剧一个播放器，靠 query/路由切换集，且播放形态是 fMP4/MSE（见下）。

## 二、每站的「流从哪来」（与页面一一对应）

| 站点 | 流的来源 | 形态 | 现状 |
|---|---|---|---|
| 黄桃 | 分集页 iframe 内的播放器（CDP 网络层） | HLS（.m3u8） | PASS 8/8 |
| 黄果 | 分集页 iframe + 逐集兜底 | HLS | PASS 48/48 |
| 黄瓜 | 分集页直取 + `performance` 资源表兜底（ep1 是 MSE 起播，媒体钩子抓不到） | HLS | PASS 14/14 |
| 野果 | 分集页 iframe（点掉 18 岁遮罩后起播） | HLS | PASS 19/19 |
| 柚子 | 页面播放器 `/api/playback/{id}?mode=mse` → `init.mp4` + `*.m4s` | **fMP4/MSE，无 HLS 清单** | FAIL（站方形态限制） |
| 2048 | 公开接口给的 `videoUrl`（绝对地址，指向 `madou.*` CDN） | HLS，但对象私有 | FAIL（S3 AccessDenied） |
| 橙果 | 分集页 HTML 内的 `.m3u8`（免费集） | HLS | PASS 8/8（11 集以后是付费墙） |

## 三、柚子为什么不能出 m3u8（取证结论）

在真实浏览器（内置 WebView2）里打开 `https://youzidj.com/dramas/.../season-1/episode-7/` 并起播后，网络层记录：

- `POST /api/playback/{uuid}?mode=mse&startup=1` → 200，JSON
- `GET https://hls-pilot.youzidj.com/pilot/{id}/init.mp4` → 200 `video/mp4`
- `GET .../seg00000.m4s … seg00004.m4s` → 200（一次会话内 89 条）
- 本会话内 `.m3u8` 请求数 = **0**；`<video>.currentSrc` 是 `blob:`；`readyState=4`

页面 HTML 里那条 `master.m3u8` 是渲染时下发的旧签名，直取返回 `{"error":"播放凭证已过期，请重新开始播放"}`；带会话调 `/api/playback?mode=hls` 也没有 HLS 清单。因此这不是「换 IP 能解决」，而是**站点只发 fMP4 分片**。

## 四、2048 为什么 6 集都取不到（取证结论）

- 公开接口 `GET /api/v1/short-dramas/355?productId=1` 明确给出 6 集，每集 `videoUrl` 是绝对地址（`https://madou.ymkizv84.work/jpd/...m3u8`），**地址本身不带任何签名参数**。
- 对该地址做请求头矩阵（裸请求 / 站内 Referer / 分集页 Referer / H5 播放页 Referer / Referer+Origin / 移动端 UA / Range / Accept m3u8，共 8 种组合）→ **全部 403，响应体是 AWS S3 的 `<Code>AccessDenied</Code>`**。
- 同一 CDN 上的封面图（`/hr-ai/images/...`）却是 200 —— 说明**不是域名被封，是这些视频对象本身私有**。
- `/api/v1/video/22407`、`/api/v1/play/22407` 返回 `401 登录状态已失效，请重新登录`；页面「下载本集」按钮点击后不产生任何媒体请求（需登录）。

结论：匿名态拿不到可播地址，属内容侧限制；编排器仍会输出完整的 6 条三段式（地址+每集各自的 Referer/UA/Origin），登录后可直接复用。

## 五、57 短剧：两条入口，两种流程（实测 2026-12-11）

57 网的 URL 有两套并行结构，**一键分析对两者的处理不同**：

| 入口 | 语义 | 一键分析的行为 |
|---|---|---|
| `/dramas/{剧ID}/`（如 `/dramas/2005/`） | 整剧详情页：每集一个 `data-play` 卡片，卡片里 1~3 个 hls 地址 | 详情页播放源先整季入库 → 逐集 CDP 兜底 → 收尾按集号校验/补抓。实测 `/dramas/2005/` → 《妈妈的春梦》6/6 集、6 条 |
| `/events/{事件ID}/`（如 `/events/15703/`） | 单集发布页：一个事件只发一集，`data-hls-src` 挂播放器 | **单集模式**：只抓本页、不续跳、不按整剧算缺失。实测 → 《妈妈的春梦》单集页 · 第6集 · 1 条 |

实测要点（都是踩过的坑）：

- **`data-play-title` 的集号不带「集」字**：`「妈妈的春梦 1-3 绝美…」`、`「…7-8 怨恨员工…」`。只认 `第N集` 会把 10 集算成 6 集，收尾校验于是显示「已完整」。
- **JSON-LD 的 `numberOfEpisodes` 是「事件数」不是集数**（`/dramas/2005/` 给的是 3），不能拿它当总集数。
- **首屏 `data-play` 可能还没注入全**：只读到第一张卡（写着 `1-3`）就会得出「共 3 集」。总集数取 `max(播放入口集号, /events/ 链接集号)`。
- **canonical 指向镜像域**：`/dramas/` 页的 canonical 会指到 `57chigua.co`，反过来也一样。只有「页面本身是空壳（正文 < 400 字、没有播放器）」时才认定它是换域名公告页，否则会把正片页当公告页在镜像之间来回弹。
- **curl / HttpClient 直连 `57duanju.net` 会超时，内置浏览器正常**。所以「域名可达性」只在浏览器里这一页没有内容时才探测，避免把能用的域名换掉。
- **页面源码里的 `data-play` 是 HTML 转义 JSON（`&quot;`）**：不先还原成引号，扫描会把「.mp4 地址 + 整段 JSON + 末尾 .m3u8」拼成假地址（实测多出 3 条打不开的行）。

## 六、一键分析 与 站点脚本（油猴）彻底解耦

两条链路**互不调用、互不等待**，任一方失效都不影响另一方：

- **一键分析**：域名/广告门 → 详情识别 → 详情页播放源 → 页面源码扫描 → 逐集 CDP → 完整性校验/补抓。全程不注入、不运行任何站点脚本。
- **站点脚本**：地址栏右侧的脚本胶囊 / 工具栏单独触发，自己并发抓取、自己写结果表；`stop_analysis` 不会顺手停它。

历史教训（为什么必须解耦）：以前一键分析会「先跑脚本、抓到就跳过逐集 CDP」，结果 ①脚本面板读不到时一键分析跟着卡死（界面永远「正在分析」）；②脚本抓到几条就跳过补全，缺的集再也补不上；③脚本随站点改版失效，等于一键分析一起失效。

## 七、剧名规则（所有站点共用）

`M3U8DL/Browser/SeriesName.cs` 是唯一实现，嗅探器命名、详情识别、脚本兜底都走它：

1. **有书名号就取书名号里的内容**（`AI成人短剧《妈妈的春梦》合集 -57吃瓜·短剧频道` → `妈妈的春梦`）；
2. 没有书名号时，**取「集数标记」前的那一段**，空格前的品牌/分类词一律丢弃：
   `AI成人短剧 妈妈的春梦 第6集 同一屋檐下…` → `妈妈的春梦`；
   `麻豆传媒 垃圾堆里的帝王 第7集` → `垃圾堆里的帝王`（不认识的品牌同样能剥掉）；
3. 剧名后面紧跟的副标题不会被当剧名（`淫荡的妻子们 空姐、医生、女主播…… 第5集` → `淫荡的妻子们`）；
4. 集数标记认四种写法：`第6集` / `第1-3集` / `1-3`（无「第」「集」）/ `57-59`；年份 `2024-2025` 不会被当集号。

## 八、剧键归一：详情页与播放入口必须是同一部剧（2026-12-11）

「详情页 → 播放入口」两条路由不同键，是这一轮最常见的整站失效原因。统一规则在
`MediaSniffer.SeriesKeyOf` / `DramaToken`：

- **`DetailRoutes` 归一**：`detail|details|video|play|watch|view|drama|voddetail|vodplay` 这些路由，
  与同一 ID 的其它路由指向同一部剧 → 剧键统一写成 `host/@ID`。
  57 的 `dramas`（复数）与 `events` **不在名单里**：它们是两个独立入口，靠 `ScopeAliases` 连起来。
- **`.html` 后缀先摘掉**再归一：苹果CMS 的 `/voddetail/70913.html` 与 `/vodplay/70913-1-1.html`
  否则会归一成 `@70913.html` 与 `@70913` 两个键（17RIP 实测：剔光 28 条、一条不剩）。
- **`{剧ID}-{线路}-{集}` 三段式**（`/play/3690-1-4/`、`/vodplay/70913-1-1.html`）：
  剧键抹成 `@{剧ID}`，`DramaToken` 也取剧 ID —— 否则每一集都是「另一部剧」，翻到第 2 集就收手。
- **4 位纯数字 ID**（香蕉 `/detail/6591/`、黄桃 `/drama/38246/`）以前被当集号排除，
  现在「紧跟详情/播放路由词的纯数字段」算剧 ID，只有真正的末段集号才排除。

## 九、单集站与「详情页只有播放入口」的站点

香蕉（xjdj01）、黄桃（mcdkghtu.cc）这类站，详情页是纯封面，**没有播放器**，唯一的入口是
「立即播放 / 选集」链接：

- 详情页只有 1 条播放入口时直接打开它，不在封面页等结构就绪（首屏预算会白等 12 秒）；
- 本页无流但分集清单里还有没去过的集 → 直接跳到下一集，**不要 break 收手**
  （原来 break 只能等收尾补漏：香蕉 42 秒、黄桃 54 秒且 0/3 集）；
- `EnsurePageReadyAsync(mediaIsEnough: true)`：单集剧的播放页永远没有「分集链接/下一集」，
  抓到流就算就绪，否则每页白探 5.8 秒。

## 十、站点「防爬自毁」

香蕉把 `beforeunload` 写成「把 location 改成 https://www.google.com/」，我们取消那次站外
导航后，浏览器会**把我们自己这次导航一并作废**（`OperationCanceled`）。处理：

1. `NavigationStarting` 里取消一切「页面发起的站外顶层导航」（`Go()` 自己发的不拦）；
2. `NavigationCompleted` 失败时若 `cwv.Source` 已经是目标地址 → 当成功（这是被取消的站外跳转补报的错误）；
3. `OperationCanceled` 纳入可重试错误，1 秒后重试，最多 2 次；
4. 详情页 DOM 已经读出分集/播放入口时**不重载**（重载必被自毁取消）。

## 十一、单集多线路的集号归属

`AssignUnnumbered(onlyIfSingle: true)` 原来按「记录条数」判定，同一集被记成 3~4 条
（响应体挖出来的、带 `v=3&time=0` 的预检、带 `x-cdn` 头的重试）时永远 >1，集号一条都补不上。
现在按**媒体身份**去重，并且「同一集的多条线路」用**路径内容指纹的公共前缀 ≥ 32 字符**识别
（黄桃：`9b79fda1…e252478ad9` 与 `9b79fda1…e252470a2b` 前 41 字符相同）。门限很保守：
公共前缀不够长就仍然不标，避免把邻集预流的地址标成本集。

## 十二、各站现状（2026-12-11 实测）

| 站 | 入口 | 结果 |
| --- | --- | --- |
| 香蕉 xjdj01.com | `/` → `/detail/{id}/` → `/video/{id}/` | 6 秒 · 1/1 完整 |
| 黄桃 bf4a33.mcdkghtu.cc | `/` → `/drama/{id}/` → `/video/{id}/{集}/` | 5/6 · 缺第 1 集（该页插播广告档住播放器，见第十七节） |
| 黄瓜 hgaihub.com | `/` → `/video/{id}/`（分集 `/video/{id}/ep-{n}/`） | 6 秒 · 15/15 完整 |
| 17RIP 17rip.com | `/` → `/voddetail/{id}.html` → `/vodplay/{id}-1-{n}.html` | 15 秒 · 1/1 完整 |
| 橙果 chengguodj.com | `/` → `/drama/{slug}` → `/play/{slug}/{n}` | 6/13（7~13 APP 专享）· 无缺失 |
| 黄果 huangguoai.com | `/video/{id}/`（每集独立 ID） | 39 秒 · 12/12 完整 |
| 57 57duanju.net | `/dramas/{id}/`（详情页直接给播放源） | **2 秒 · 9/9 完整**；`/events/{id}/` 单集页 4.3 秒 |
| 荔枝 liz01.com | `/drama/{id}/ep-{n}/`（Nuxt 播放器，签名清单） | **2/2 完整**（第 3~9 集 APP 专享）· 见第十五节 |
| AI不用钱 aibyq.cc | 入口用 `/home/`（根路径偶发 CF Error 1034，几分钟自解） | **8/8 完整 · 39 秒**（接口式播放列表按内容指纹定身份，见第十三节） |
| 黄豆 kkdrep8cb2.cc | `/splash` → `/home`（Flutter 画布，无 URL 可分集） | **约 10 秒 · 1/11 集**（网页端只免费第 1 集，见第十六节） |

**黄豆为什么特殊**：`kkdrep8cb2.cc` 是 Flutter Web（`flt-glass-pane`），页面里没有 `a[href]`、
也没有 `<video>`，文字全画在 canvas 上；路由 `/splash → /home`，详情是站内覆盖层（地址栏不变）。
一键分析对它走**无障碍语义树**：点 `flt-semantics-placeholder` 开树 → 按坐标关闪屏与链式广告 →
从语义节点读出剧名 / 共 N 集 / 每个集数格的金币价 → 只点免费集让播放器自己发清单。
网页端没有付费集的流（只发 10 秒预览），摘要如实报「需会员或金币」。

## 十三、「接口式播放列表」：地址每集一模一样（2026-12-11）

AI不用钱（aibyq.cc）的播放器是苹果CMS MacPlayer：顶层页面没有 `<video>`，真正的播放器在同源
iframe `/static/player/huangguo.html?url={剧ID}|{集}` 里，清单靠 XHR 拉
`/huangguo.php?ac=media&t=<长 token>`，**Content-Type 是 `application/vnd.apple.mpegurl`，但地址里
没有 `.m3u8`**；同一路径返回 `binary/octet-stream` 的才是分片。

两个坑都是通用形态：

1. **顶层查不到 `<video>`**。旧 `PlayProbe` 只查 `document.querySelector('video')`，对这种站点永远返回
   `no-video`，每页白等 3 秒且从不触发 `play()`。现在探针**递归进同源 iframe**（最多 3 层），
   跨域 iframe 用 try/catch 跳过。
2. **地址判不出是哪一集**。`t` 是「易变签名」，`Identity` 会把整条查询抹掉，8 集全部归一成
   `aibyq.cc/huangguo.php?ac=media` —— 第 2~8 集全被判成第 1 集的重复，实测「8 集只入库 1 条、
   逐集补漏逐集报『仍失败』」。

判据在 `MediaSniffer.IsOpaquePlaylist`：**是播放列表**（扩展名或 Content-Type），且
**地址里没有任何内容判别符** —— 去掉签名/时效参数后，既没有 `id|ep|episode|playid|vid…` 这类参数名，
也没有纯数字值，路径里也没有纯数字段、文件名不是内容 ID。满足就推迟到响应体阶段，
用 `ContentFingerprint(body)` 定身份：抹掉所有查询串、只留清单结构与 `#EXTINF` 时长序列再取 SHA1 前 16 位。

- 同一集换一批 token 重拉 → 时长序列不变 → 指纹不变 → 并成一条；
- 不同集 → 时长序列不同（实测首段 5.600 / 5.000 就已分开）→ 各成一条；
- 正文取不到时退回按 URL 判重（宁可多条，不能零条）。

实测：`8/8 集 · 39 秒 · 无缺失`，抓到的清单地址可以直接 `curl` 200（20 KB，AES-128 明文清单，
分片 URI 全部相对 `/huangguo.php`）。

另外该站 `/huangguo.php?ac=play&id=&ep=` 的返回体也是加密二进制，拿不到明文的整季地址表，
只能逐集进播放页，39 秒已是这个形态的下限。

## 十四、播放器 SDK 的「演示流」（2026-12-11）

真实源拿不到时（会员拦截 / 需登录 / 接口失败 / 播放器初始化失败），不少站点的 hls.js / video.js
会**回落到官方 demo 地址**，页面照样能播、抓包也照样有一条 m3u8。

荔枝实测：某剧第 1 集真源被拦，播放器回落到 `test-streams.mux.dev/x36xhzz/x36xhzz.m3u8`
（hls.js 官方 demo）—— 于是「第 1 集抓到了」，校验显示「完整」，下载下来却是别人的测试片，
比缺集更糟。

`MediaSniffer.IsDemoStream` 拦掉一批公认的演示 / 示例源（hls.js demo、bitmovin demo、
shaka-demo-assets、Big Buck Bunny、W3C 示例、video.js 示例…），`Add` 里直接不入库。
拦掉之后荔枝的结果才变诚实：**0/9 集 · 缺 1,2**（第 3~9 集 APP 专享）。

顺带说明荔枝为什么真的没流：`/drama/{id}/ep-N/` 页里有 `<video>`，但整页**一条媒体请求都不发**
（网络层只有 `/api/track`、`/api/v1/site/config/brand` 这类埋点与配置），页面顶着「注册 | 登录」，
说明播放地址要登录才下发。这不是去广告或点击能解决的，属于会员墙。

## 十五、合成 play() 唤不起的播放器：只能真点击（2026-12-11）

荔枝（liz01.com）此前一直是「页面明明有 `<video>`、一集都抓不到」（0/9）。用 MCP 逐项拆开看：

1. `<video class="vp__media">` 自带 `<code>blob:</code>` 源，`video.play()` 不报错 —— 所以
   `PlayProbe` 认为「已在播放」，就此收手；
2. 但真正的清单 `https://liz01.com/api/v1/cdn/video/{uuid}/manifest.m3u8?t=&sign=&lineHost=`
   一个请求都不发。**只有真实点击播放键才会去拉**；
3. 播放器上方还盖着一层指向 `yn2.top` 的广告点击层。盲点视频中心 → 弹出广告窗（被拦下）
   → 一条流都不发。

于是加了「真点击起播」兜底（`PlayPointProbe` + `ClickAtAsync`，走 CDP Input 域，`isTrusted=true`）：

- **舞台**：最大的可见 `<video>`；没有就用播放器容器 / 播放器 iframe 的矩形；
- **播放键**：只认标准大播放键（`.player__play` / `.vjs-big-play-button` / `.xgplayer-start` /
  `.dplayer-play-icon` / `[aria-label="播放"]` …），且必须「真的能点」——
  荔枝的控制条 `.vp-bar` 是 `opacity:0` + `pointer-events:none` 的隐藏层，只看 `offsetParent`
  会把它当目标，点下去落在空气里（实测踩到，白白多花 4 秒）；
- **剥遮挡**：点之前先在落点上用 `document.elementsFromPoint` 取一摞元素，把「压在目标之上、
  又不是目标自己或它的祖先」的层剥掉（站外 `<a>` 整块 `display:none`，站内遮罩只关
  `pointer-events`）。绝不碰祖先 —— `pointer-events:none` 会连子节点一起废掉；
- **不重复点**：播放器已在实际播放（`!paused && readyState>=2 && currentTime>0.2`）、
  或本页的流已经由详情页/接口给到（`PageAlreadySupplied`）时一律不点；
- **点到广告就收手**：点完弹出站外窗口且没有流 → 不再盲点，交回主循环；
- **首屏重载兜底**：分析从「已播完/暂停」的剧集页开始时，大播放键根本不再挂出来。
  这时首屏零流 + 点过播放器 → **重载一次**（同地址新鲜加载时播放器会自己起播，
  实测重载后 1 秒就来清单）。

实测：荔枝从 **0/9** 变成 **2/2 完整**（第 3~9 集入口标 `App`，网页端无流，不计缺失）；
香蕉原本 6 秒 1/1，现在真点击一出手 5 秒出流。

### 顺带修掉的一个集数误读

57 的 `/dramas/` 页每个事件挂 2~3 个锚点（封面 / 标题 / ▶播放，`href` 完全相同）。
详情探针的「无集号 → 按 DOM 顺序编号」把 12 个锚点编成 1~10 集，一部 **9 集**的剧被声明成
**10 集**，收尾校验一直报「缺 10」并去补一个不存在的集。修法：顺序编号前按地址去重。
实测 9/9 完整、2 秒跑完。

## 十六、Flutter Web 画布站：DOM 全空，只能靠无障碍语义树（2026-12-11）

黄豆（`kkdrep8cb2.cc`）是这次唯一一个「通用链路完全无效」的站。它整站是 Flutter Web：
`<flt-glass-pane>` + CanvasKit，页面里 **0 个 `a[href]`、0 个 `<video>`、`innerText` 为空**，
文字与封面全画在 canvas 上。一键分析原来在这里只会给一句「看不出是哪一部剧」，而用户
根本找不到「详情页」可以点 —— 因为详情是站内覆盖层，地址栏永远是 `/home`。

### 能读的东西只有一样：语义树

点一下 `<flt-semantics-placeholder>`（Flutter 的「Enable accessibility」），框架会往 DOM 里
铺一层 `<flt-semantics>` 节点，带真实文字与真实坐标。于是这些都能读到：

| 要读的 | 从哪读 |
|---|---|
| 剧名 | 与「连载中 · 更新至 N 集」**左边界对齐、紧贴其上**的那个短文本节点 |
| 总集数 | `共 N 集` → `更新至 N 集` → 集数格最大集号 |
| 当前第几集 | `第 x 集 / 共 N 集` |
| 哪些集免费 | 集数格的文字是「3 48」= 第 3 集要 48 金币；只有「1」的是免费 |
| 返回 / 查看剧集 / 下一集 | 同名小按钮的中心坐标 |

三个判据都踩过坑，写进 `FlutterSite.Probe` 的注释里了：

1. **`role="dialog"` 不能当弹窗判据**。Flutter 连播放舞台、整页骨架都用它。按尺寸判会把
   每一页都当成「有弹窗」，于是每轮都在点遮罩、永不收敛（实测死循环 9 轮）。
   真弹窗的硬信号是「有『取消』」「有小的『关闭』」「盖着一层全屏 `button[关闭]`」
   （`ModalBarrier`）或「有写着永久卡/解锁/金币的卡片」。
2. **集数格不能按「y 在视口内」筛掉**。Flutter 把折叠线以下的格子也铺出来、坐标是真坐标，
   滤掉只会得到「共 11 集、一格没看见」。只标 `vis`，点不到就先滚一轮再按集号找回坐标。
3. **剧名按「竖直最近」会认成「热门评论」**。必须按左边界对齐 + 紧贴「更新至」上方取。

### 清单地址里的集号是假的

`/api/drama/hls/{剧责}/{集}/play.m3u8?exp=&sig=&uid=` 里的 `{集}` **恒为 1**，每一集都是
不同的 `{剧责}`（`self_…` / `rp_…`），真正的集号只在「这次点的是第几个格子」里。
`EpisodeOfUrl` 会把整季判成第 1 集，再按 `Identity` 并成「同集多线路」→ 整季只剩一条。
修法：`MediaSniffer.ForceEpisode(urls, ep)`，只标「这一轮点击新产生的流」。

### 签名不能自己拼

`sig` 与「剧责 + 集号 + exp」绑定（把第 1 集的 sig 套到第 2 集上直接 **403**），内容接口
`/api/v2/drama/*` 是站点自己加密的二进制（`application/octet-stream`）。逆算法成本极高、
改版即废。所以不拼地址，改为**让播放器自己发请求**——永远拿到当下有效的地址。

### 付费墙挡的是播放，不是清单

- 免费集：点一下格子，`/api/drama/hls/…/play.m3u8` 立刻下发（实测 0.4 秒出流）。
- 需要金币/会员的集：`/api/drama/play` 只回一段 10 秒的 `preview-r10.mp4`，**没有 m3u8**。
  这种集不去空点（白等 7 秒 × N 集），摘要里直接写「第 2~11 集需会员或金币，网页端只发 10 秒预览」。

实测：《小姨你好香》共 11 集、免费 1 集 → 从首页起步（含清 4 层广告）到出结果 **约 10 秒**，
摘要「1/11 集（第 2,3,…,11 集需会员或金币）· 共 1 条」。

### 广告分两类，只有一类归去广告脚本管

- **整屏 iframe 广告**（`sxqirtho.top/api/compensate/combined/page?act=buchanghd`）是 DOM 元素，
  已加进 `userscripts/短剧站去广告.user.js`，一键分析也会顺手摘掉。
- **画出来的弹窗**（永久卡 → 同城约炮 → 迷情春药 → 开元棋牌，四层串联）DOM 层碰不到，
  只能按语义树坐标点「取消 / 关闭 / 卡片外的遮罩边缘」。

### 域名归档

网页版只有一个：`kkdrep8cb2.cc`。其余三类都不是网页版，别拿来抓流：

- 轮换入口：`hddj31.com` / `hddj32.com` / `hddj33.com`（「正在打开…」页，从加密 `d.txt`
  与 DoH TXT 双源取域名清单，AES-GCM 解密）；
- 官方发布页：`kmdklery.cc` / `abhcfiyh.cc` / `yqsolrsm.cc` / `wbjurrcs.cc` / `wmychldk.cc`
  （列出「APP 线路一~七」）；
- APP 下载落地页：`qmukej8r4.cc` / `yetypqgr.cc` / `c8dy2rawjg.cc` / `sxzehg3k.cc` /
  `tj9mtzwzp.cc` / `r6nywbzj.cc` / `yayqst35.cc`（推广页，正文是「点击安装」）。

## 十七、黄桃第 1 集：站点自己的插播广告把首集挡住（2026-12-11）

`bf4a33.mcdkghtu.cc` 的 `/video/38246/1/` 现在 **301 → `/video/38246/`**（首集的规范地址），
而那一页的一键分析结果是「本页新增 0 条」——不是被作用域挡掉，是页面**根本没发 m3u8**：
站点在这一页挂了 `nine-interlude.js` 插播广告，播放器初始化被广告档住。

第 2~6 集都正常（每集 0.4~1.5 秒出流），所以摘要如实报 `5/6 集 · 缺 1`。
详情页里「第 1 集」那条链接指向 `/drama/38246/`（剧详情页本身，没有播放器），
补漏按它去抓当然抓不到 —— 这是站点把首集入口写错，不是分析逻辑的问题。

> 后续（第二十节）：换 `/drama/38244/` 实测同站首集是 3/3 完整的，
> 所以这条是**单部剧**的异常，不是「黄桃首集一律无流」。

## 十八、收藏夹＝脚本网站清单 + 站点图标（2026-12-11）

收藏夹原来只是「用户手动 ★ 过的页面」，与站点脚本毫无关系，于是三个问题叠在一起：

1. 抽屉空的时候只有一句「点 ★ 收藏当前页」，看不出这台机器支持哪些站；
2. 站点换域名后，旧收藏点开是广告落地页；
3. 每行前面要么没图标，要么是现场抓 favicon 失败后的灰字母块。

现在抽屉分成两段：

| 区块 | 内容 | 数据源 |
|---|---|---|
| 脚本网站 | 一格一站：站点图标 + 短名，点一下打开**当前域名** | `site-profiles.json` 的 `sites[]` ∪ 脚本库 `index.json` |
| 我的收藏 | 原来的 ★ 书签，逐条删除 / 修改 | `%APPDATA%\NM3U8DL_GUI\favorites.json` |

### 入口域名取 `latest`，不取 hosts[0]

`hosts` 的第一位不一定能用：黄豆排第一的 `lyfxoxpf.cc` 已经变成「扫码装 APP」落地页，
真正网页版是 `kkdrep8cb2.cc`。所以入口一律先问 `SiteDomains.For(host)?.Latest`，
取不到才退回 `hosts[0]`。收藏行同理 —— 认得出是哪个站就用站点图标。

### 图标随包落地，不联网抓

`config/site-icons/{id}.png`（48×48，各站自己的 favicon，14 站齐）。理由：
短剧站换域名频繁、好几个站 `/favicon.ico` 直接 404，运行时抓只会得到一排字母块，
而且要等 200~400ms 才跳出来 —— 抽屉一打开就该是齐的。缺文件时退回「按主机名定色的字母块」。

漏打包不会崩，但会静默退回字母块 —— 所以 csproj 里那行 `site-icons\*.png` 与
回归断言 `收藏夹图标：每站都有自己的 PNG` 都是为了这条。

### 「对应脚本网站」的实质：档案 hosts 必须覆盖脚本 @match

脚本注入靠的是油猴头里的 `@match`，站点参数靠的是档案的 `hosts`。两边对不上时，
**在镜像域名上脚本根本不注入**，收藏点开就是白页。这一轮补齐的：

| 站 | 缺什么 | 补充 |
|---|---|---|
| 黄桃 | 脚本只匹配已失效的 `aihuangdou.com` | `*://*.mcdkghtu.cc/*`、`https://mcdkghtu.cc/*` |
| 黄果 | 只匹配具体子域 `ys8y.qxeylvrkf.cc` | `*://*.qxeylvrkf.cc/*` |
| 野果 | 档案有 `ygdj34.com`，脚本没有 | `*://*.ygdj34.com/*` |
| 57 | 档案有 `57chigua.co`，脚本没有 | `*://*.57chigua.co/*` |
| 荔枝 | 档案有 `lzweifwfs.cc`，脚本没有 | `*://*.lzweifwfs.cc/*` |
| 黄豆 | 档案 hosts 只有旧落地页 | 补 `kkdrep8cb2.cc` 到第一位 |

回归断言 `站点档案：脚本 @match 的域名都在该站 hosts 里` 每次跑测试都会重新对一遍 ——
以后加镜像域忘了同步，测试会直接点出来。


## 十九、结果表「来源」列：按内容加宽 + 悬停看全文（2026-12-11）

来源列原来钉死 92px，而实际内容最长是「站点适配器 · 主清单 · 含Cookie」，
在侧栏里被裁成「站点适配器 · 主…」。现在：

- **宽度按内容量**（`TextRenderer.MeasureText`），只增不减 —— 同一次抓取里短串和长串交替出现，
  逐条重设会让列宽来回抖；
- **上限两道**：表格宽 46%、且给名称列留 ≥118px（`SourceColumnWidth` 是纯函数，测试直接锁这三档）；
- **悬停提示**：名称格给全文，来源格给「完整来源 + 真实地址」。
  窄侧栏里名称也会被裁，只修来源列等于把问题挪到隔壁。

## 二十、逐站补广告规则：AI不用钱 / 91 / 野果 / 黄桃 / 57（2026-12-11）

按「哪个站还露着广告」逐站实测（`adscan` 判据：40×20 以上、可见、`ad|ssp|promo|float|download|popup`
类名或 fixed+z≥5 覆盖层，且不在 `video|episode|player|swiper|nav` 保护名单里）。

### AI不用钱（aibyq）：查清了「为什么空规则是对的」

`.hide` 一直是空数组，本轮补齐了依据 —— 这个站（MacCMS 模板，`/template/cdj/`、`maccms.path`）
静态 HTML 与详情/播放页都很干净：没有 ssp 槽、没有下载浮标、没有覆盖层。
`home.js` 里唯一的动态弹层是 MacCMS 自带的 `.mac_pop_bg/.mac_pop` 与 `.mac_pop_msg_bg/.mac_pop_msg`，
但 `MAC.Pop.Show()` 只被「用户登录」「数据报错」两处调用，不是广告公告。
`MAC.Pop.Msg()` 那条是 2 秒自动消失的操作提示。

**所以不往 hide 里塞东西** —— `.mac_pop_bg` 是登录/报错表单的全屏遮罩，
隐藏它会让弹窗浮在页面上却点不动背景，比不处理更糟。左侧导航抽屉遮罩 `.ai-side-mask` 同理不能动。

顺手补上的是**入口路径**：`aibyq.cc/` 的根路径不是首页，是「正在进入 AI短剧…」中转页，
1.5 秒后 `location.replace('/home/')`。域名档案新增 `entry` 字段，本站在里面写 `/home/`，
收藏夹入口直接变 `https://aibyq.cc/home/`，不再先落一张空的中转页上。
（`NormEntry` 只接受以 `/` 开头的同站路径，写成 `https://别的域名/` 或 `//别的域名/` 一律丢弃。）

### 91成人短剧（91crdj）：域名已死，不是广告问题

`91crdj.com` 不再提供页面，直接 **301 → `91crdjai.com`**；而 `91crdjai.com` 的 DNS 记录是
`0.0.0.0` / `::`（黑洞），curl 报 502、TLS 连不上。也就是说这站目前没有可用入口。
已把它归档进 `site-domains.json`（latest `91crdj.com`，mirrors 带上落地域名），
note 里写明「点开只会停在跳转失败上」。等它再放新域名时改 `latest` 即可。

### 野果（yeguodj）：一个没有关闭按钮的强制弹层

首页一进来就是 `<div class="fixed inset-0 z-[1000] … bg-[#000000cc]">` 黑色 80% 全屏遮罩，
里面套 `.popup-ad`（swiper 轮播两张图），整块就是一个 `<a class="tjtagmanager" href="https://pe2bk3b.top:9414">`。
**弹层里只有两条广告链接、没有任何 close 按钮**，点不掉也绕不开 —— 只能 CSS 隐藏。

同页底部还有 2 条横幅 + 10 个「推荐」格子，全是 `a.tjtagmanager` 指向站外联盟
（`.top:端口` / `*xcgpyaol.com/aff-*` / `*hnftqmsex.cc/?code=`）。一并隐藏。

安全性是实测过的，不是推断：站内剧卡片是 `a[href^="/drama/detail/"]`，80 张卡片里
**命中 tjtagmanager 的有 0 张**；注入同样的 CSS 后，`.popup-ad` 与 `z-[1000]` 遮罩变 `display:none`，
而 **80 张卡片全部照旧可见**，广告节点仍留在 DOM（只加 `display:none`，Vue 不因少节点崩）。

### 黄桃（bf4a33.mcdkghtu.cc）：首集并不是「必然无流」

第十七节记的 `5/6 集 · 缺 1` 容易被读成「黄桃首集爬不了」。本轮换一部剧实测：
`/drama/38244/` → 一键分析 **`《门后的秘密》完整 · 3/3 集 · 共 6 条`（3 集 × 2 线路）**，
首集 `/video/38244/` 自己就发出了
`yd-ymwq-hls.tjyyjk.cn/m3m/<hash>.m3u8?auth_key=…&v=3&time=0&via=huangdou`、ts 分片与 `enc.key`。

所以缺集是**那一部剧**（`38246`）的站点插播问题，不是站点普遍行为，不该为它加「跳过首集」的容错 ——
那会把本来能爬的首集主动丢掉。真正该补的是**摘要怎么说缺**：
补抓两轮（重导航 + HTTP 预取）跑完仍缺时，摘要现在会写
`缺 1（已自动重爬两轮，仍无流）`，用户不必猜是程序偷懒还是源站不给。

### 57（57duanju.net）：三个入口页都干净

分类首页 `/aichengduanju/`、`/dramas/2036/` 详情页的 `adscan` 都是 **0 项**；
`/events/14952/` 单集页也是 0 项，但 `hidden=2 · clicked=2` —— 年龄门与评分弹窗被正常隐藏/点掉，
说明规则不是「没命中」，而是「命中并处理完了」。无需补规则。

## 二十一、学油猴脚本：播放接口逐集直读，修掉「第 1 集永远抓不到」（2026-12-11）

### 病根：这几站的页面里根本没有 m3u8

黄桃 / 黄瓜 / 香蕉 / 妈妈这类站的播放器走 MSE，`<video>` 是 `blob:` 地址，
真实清单由播放器向**播放接口**换回来（带 `auth_key` 签名、签名绑集号）。
原来的逐集链路是「打开分集页 → 点播放 → 等播放器自己发流 → CDP 嗅探」，
第 1 集恰好是这条链路最吃亏的一页：

1. 首集页往往挂整屏插播广告 / 「点击播放」遮罩（黄桃的 `nine-interlude`、各站的
   `#age-gate-boot`），播放器不初始化 → 一个请求都不发 → 0 条流；
2. 首集地址常常就是「基址」（`/video/{id}/`），和详情页、301 跳转页混在一起，
   `EpisodeOfUrl` 认不出集号，补漏再去抓这一页还是同一个空页；
3. 播放器会预取邻集，抢在它前面时还把集号标错。

结果就是「整部剧永远差第 1 集」。这一轮按授权去读了 `browser-extension/config/*.js`
（原项目的站点脚本，`@description` 里写着每站用哪条接口），把它们的做法移植过来。

### 脚本的做法：不碰播放器，直接问接口

| 站 | 接口 | 请求形态 | 地址在响应里的位置 |
|---|---|---|---|
| 黄桃 | `/api/edge/request` → `/api/videos/{id}/episodes/{ep}/playback` | 信封 `{method:POST, path, body:btoa("{}"), content_type}` | `data.streams.main` |
| 黄瓜 | `/api/edge/request` → `/api/videos/{id}/play?ep={ep}&page_texts=0&playback_shell=1` | 信封 `{method:GET, path, body:"", content_type:"", channel_code:""}` | `data.video_url` |
| 香蕉 | `/api/web/content/{id}/play` | POST `{chapter_id}` + `X-Lang` + `Bearer site-token` | `data.sources[].url` |

关键点：**同一个 `/api/edge/request`，黄桃要 POST + base64 信封，黄瓜要 GET + 空 body**。
信封猜错的表现极其隐蔽 —— HTTP **200**、`{"data":{},"status":1}`，看起来像「这集没发布」，
实际只是信封不对。所以信封做成配置里的一条模板（`edgeEnvelope`），不在代码里猜。

### 原生实现，不注入脚本

`M3U8DL/Browser/EpisodeApi.cs` + `browser-extension/config/episode-apis.json`：
按域名选适配器 → 生成一段页内 `fetch` 循环（同源、自动带 Cookie、站点 edge runtime 自己补
`x-spread-device`）→ 一次问 20 集、并发 3 → 回填「剧名 第NN集 + Referer」进嗅探表。

- **为什么在页面里 fetch，而不是 C# 发 HTTP**：播放接口认**站点会话与设备头**，
  C# 侧没有 Cookie、签名也不通过，只会拿到 401/空 data。
- **为什么不用 `ExecuteScriptAsync`**：它不等 Promise，只会返回 `[object Promise]`；
  走 CDP `Runtime.evaluate` + `awaitPromise`（同 `eval_dom` 那条通道）。
- **分块**：每块 20 集，前一块入库后再问下一块 —— 某块超时不会把已拿到的集丢掉。
- **合并规则照抄脚本**：每集只取第一条；**跨集去重**（同一地址被两集用到只认第一次出现的集号）；
  名字写「剧名 第NN集」，Referer 用当前页 —— 与脚本的 `generateM3u8Entries` 一致。

命中接口后，`⑤c 整季预取` 与逐集导航都会被跳过（这类站的 HTML 里注定挖不到地址，
探针那两集纯属白跑），实测黄桃 11 集从「逐集 20 秒+」降到 **2 秒内**。

### 实测（发布版真机）

| 场景 | 结果 |
|---|---|
| 黄桃 `/drama/38246/`（此前 `5/6 缺第 1 集`） | **`完整 · 6/6 集 · 共 10~11 条`**，接口 0.95 秒拿全 6 集，第 01 集有 |
| 黄瓜 `/video/879/`（9 集） | **`完整 · 9/9 集 · 17 条`**，接口 2.3 秒 |
| 黄瓜 `/video/15038/`（2 集） | **`完整 · 2/2 集`**，第 01 集来自源码扫描、第 02 集来自接口 |
| 57 `/dramas/1728/`（无适配器，回归） | **`完整 · 9/9 集 · 9 条`**，与改动前一致 |

`list_media` 里能看到 `来源 = 播放接口` 的行，名字分别是 `… 第01集 … 第06集`，地址逐集不同
（同一 hash 前缀是这部剧的目录，后面每个集号不同、`auth_key` 也不同）。

### 还没收进来的（各自缺一条通道，已写进配置注释）

- **香蕉**：`content_id` 和 `chapter_id` 都不在 URL 上（`<video data-id>` + `#page-data` 的
  `player_episodes[].id`）。适配器已支持 `idSelector/idAttr` + `chapters`，但分析通常从详情页起步，
  那页没有 `<video>`，取不到 id 时按 `no-id` 安静退回逐集链路。
- **妈妈**：`dramaId` 是数字、只存在于 Nuxt payload，URL 上只有 slug（`/drama/{slug}/ep-N`），
  需要另开一条「从页面 JSON 取 ID」的通道。站已在档案里补齐（主域 `mamaduanju.com` TLS 已不可达，
  备用域 `mamatest.shop` 实测 200，脚本 `@match` 里本来就有）。—— 见下表「顺带修的数据缺口」。

### 顺带补上的数据缺口：妈妈短剧

它一直「有脚本、没档案」：收藏夹里只能落在字母块上、`SiteDomains` 查不到它，
域名档案和站点档案各补一条（profile 走 `/drama/{slug}/ep-{ep}/`，latest 用 `mamatest.shop`），
图标从站点自己的 `icon-192.png` 缩成 48×48 落盘 `site-icons/mama.png`。
新增的测试断言顺带盯住这件事：**播放接口适配器的每个域名都必须能在站点档案 / 域名档案里找到**，
否则换镜像域后适配器静默失效（和 `@match` 与 `hosts` 对不上是同一类坑）。

### 这一轮新增的三条断言口径

- `播放接口：子域名命中` —— `bf4a33.mcdkghtu.cc` 要能命中 `mcdkghtu.cc` 这条配置（换镜像域不掉）；
- `播放接口：脚本占位符已全部替换` —— 留一个 `%CFG%` 在页面里就是语法错误，整块静默失败，
  且脚本里**不能把某一部剧的 id 焊死**（id 必须运行时从 URL/属性取）；
- `播放接口：返回非 JSON 时安全降级` —— 接口改版回了 HTML 错误页时，必须是「这集没拿到」，
  不能抛异常把整轮分析打断。

## 二十二、删掉「猜」的三条链路，把补漏交给用户点（2026-12-11 夜）

这一轮是**做减法**：把三套「猜着爬」的机制整体删掉，只留下可靠的那条，并给用户一个
明确的补漏入口。同时把界面日志改成「只看关键」，把最大化后的版面还给网页。

### 1) 删除 Flutter 语义树 / 逐集导航 / ScanText

| 删掉的东西 | 为什么删 |
|---|---|
| `BrowserSession.Flutter.cs` + `FlutterSite.cs` | 语义树驱动的整条链路：点无障碍占位符 → 读节点坐标 → 按金币数挑免费集。站点一改版就全错，而且它会**自己点进详情浮层**，和「用户在哪一页就爬哪一页」直接冲突 |
| 逐集导航主循环（`while` + `WalkLinksAsync` + `WaitPageChangedAsync` + `MarkVisited`/`PendingEpisodes`/`NextClick`） | 靠「点下一条链接」推进：站点没有链接、链接是广告、点了跳站外，全都会静默走偏。现在由播放接口 / 用户点页面两条路替代 |
| `MediaSniffer.ScanText(...)` + MCP `scan_text` | 通用文本扫描：把页面源码里长得像 m3u8 的字符串都捞出来。**误报极高**（把别的剧、预告片、演示流一起收进来），而且抓不到签名地址。结果表只认 CDP 真实请求与站点接口 |
| `CrawlTracker.cs` | 逐集导航的进度登记表，随导航一起删 |
| `VerifyAndRepairAsync` 的「自动重爬两轮」 | 它重爬的正是被删掉的逐集导航。现在校验只**报缺哪几集**，摘要后面附一句「可打开该集播放页后点「补漏」」 |

### 2) 整季预取：只留给 57 与橙果

`site-profiles.json` 新增 `"prefetch": "on"` 白名单（只有 `57短剧`、`橙果短剧` 两站有）。
其余站即使脚本里能推整季，也不预取 —— 因为它们要么接口拿不到整季（会白等），
要么预取会把「邻集」标成「当前集」。没开的站在 `TopUpEpisodesAsync` 入口就
`Log.Debug` 一行然后返回，主流程也用 `SiteProfilesPrefetchNow()` 早退。

### 3) 补漏按钮 = 「用户点开缺的那一集，我读懂这一页」

界面上那颗按钮从「再爬一遍全站」改成「**当前页嗅探**」：

```
用户：点开缺的第 5 集播放页（浏览器就在程序里，点一下就到位）
用户：点「补漏」
程序：EnsurePageReadyAsync → DismissGatesAsync
      → 剧名：_sniffer.SeriesName，取不到就 SeriesName.Clean(page.Title)
      → 集号：PageEpisodeOf(pageUrl)（优先级最高，就是地址里那个集号）
      → ① 有播放接口适配器且 ep>0 → HarvestOneEpisodeApiAsync（页内 fetch 或 HTTP 直取）
        ② 没新增 → ClickPlayAsync + WaitForMediaAsync（让播放器自己发流）
        ③ 仍没有 → AssignUnnumbered(ep, pageUrl) 给「这一轮新抓到的无号流」标集号
      → LabelEpisode(ep, series) 统一命名「剧名 第NN集」/「… 线路N」
      → 三段式入表：名称#地址#请求头块（Cookie / UA / Referer 齐了）
```

要点：**补漏只在用户明确指定的那一页工作**。没有导航、没有猜链接、没有「再看下一页」。
这也是成功率最高的一条路 —— 它就是用户手动点开的那一集。

### 4) 界面日志只显示关键信息，详细日志走 MCP

- `AnalysisLogEntry.Key` + `UserVisible => Key || Level >= Warn`
- `AnalysisLog.Key(cat, msg)`：流程 / 剧名与总集数 / 接口命中 / 预取 / 校验 / 补漏 / 界面 / 提交
  这些节点标成关键，用户面板默认只显示它们 + 所有警告与错误
- 面板筛选下拉：`关键信息（默认） / 全部日志 / 信息以上 / 命中以上 / 警告以上 / 仅错误`
- MCP `get_log` 加 `keyOnly` 参数（默认 `false` = 全部详细日志），
  资源 `mcp://m3u8dl/log` 同样读全部 —— 排查时看到的东西比界面多，界面只留结论

### 5) 最大化：结果表不再变宽，日志条不再变高

需求原话是「最大化时结果列表区的宽度保持原状态、高度跟随；日志区高度保持原状态、宽度跟随，
为了最大化时网页尽可能多显示」。做法是把 1280 / 1400×1050 两个基准尺寸显式写进代码：

| 宽度区间 | 结果表宽度 | 多出来的宽度 |
|---|---|---|
| ≤ 1280 | 按设计比例 970 : 305 | 等比 |
| 1280 ~ 1400 | 只拿增量的 20% | 其余给结果表 |
| > 1400（最大化） | **锁死在 1400 时的值** | **全部给网页** |

高度同理：`BasePageHeight = 1050 − 56（顶栏） − 36（状态栏）`，日志条高度按它算，
窗口再高也不增长 —— 纵向增量全给网页。主窗体的日志区用同一套判据
（`BaseClientHeight`），两页切来切去不会跳。

### 6) 浏览器页 ↔ 下载页：提交闭环

以前「提交下载」是单向的：勾选 → 入队 → 强行切到下载页。三个坑：

1. 队列按流指纹判重，**再点一次提交会全场「跳过 N 条」，却照样切页** —— 看着像失败；
2. 提交完勾选还留着，下次一点又是同一批；
3. 状态栏写「正在切到下载队列…」，切回来还是这句。

现在：`BrowserPage` 拿一个 `Func<string,bool> inQueue`（由主窗体给 `HasUrl`），提交前先分流：

- 全都在队列里 → **不切页**，状态栏「这些已经在下载队列里」；
- 一部分在 → 只提交新的，状态栏分开报「已提交 X 条，Y 条已在队列」；
- 真入队了 → 这批勾选全部清掉；状态栏只写结果，不写「正在切…」；
- 批次正在跑时提交 → 日志说「已并入当前批次，正在自动开跑」（不再让人去点已经变成
  「停止下载」的那个按钮）。

切回浏览器页时把焦点交还网页（`FocusContent()`）：WebView2 是独立子窗口，
纯 Panel 的焦点不会自动传过去，不这么做「切回来键盘没反应，得先点一下网页」。

### 这一轮的断言

- `--only=layout` **140 通过 / 0 失败**：1920 全屏结果表宽度与默认窗口一致、横向增量全给网页、
  更高的窗口日志条高度不变
- `--only=browser` **255 通过 / 0 失败**：`ScanText` 已不存在、`scan_text` 工具已下线、
  `site_topup` 在工具清单里、三段式对无请求头地址自动补 Referer/UA
- `--only=ui` **41 通过 / 0 失败**：新增 10 条提交闭环断言（只提交新的、全重复不切页、
  勾选清零、状态栏口径）+ 4 条日志筛选断言

### 补漏按钮实测姿势（真机）

1. 一键分析跑完，摘要写「12/13 集 · 缺 5」；
2. 在浏览器里点开第 5 集（地址栏里的集号就是 5 最好，没有也能靠页面标题/选集识别）；
3. 点「补漏」→ 结果表多出「剧名 第05集」一行（三段式），日志只有一行关键信息；
4. 仍然缺 → 说明这一页确实没有流（APP 专享 / 会员墙），摘要会照实写，不再空转重爬。

## 二十三、逐站回归（2026-12-11 夜 · 15 站）

用 `tools/analyze_orchestrator.py --site <id>` 跑完整 15 站（真浏览器 + CDP 三通路）：
**7 站通过、8 站 FAIL，FAIL 全部落在站方形态 / 站方限制 / 本机网络 / 回归工具挑种子四类，
引擎没有回归。** 明细与逐条证据见 `docs/site-regression-2026-12-11-night.md`。

顺带修掉回归工具自身两个会改变结论的问题：

- `site-profiles.json` 被写成带 BOM → 编排器 `json.loads` 直接抛 `Unexpected UTF-8 BOM`（已去 BOM，
  读取改 `utf-8-sig`；C# 侧 `File.ReadAllText(..., Encoding.UTF8)` 本来就吃 BOM）；
- 域名池「同站判定」过松：`brand="57"` 只要在标题里出现就算同站，于是 57 站主域超时后
  整轮跑在「57吃瓜网」上；香蕉站则被首页挂链的 `17sou.me`（图搜站）/`hlgua18.com`（黑料站）顶替。
  收紧为「配置内域名看分集形态，外链发现的域名要品牌词 + 剧情词双证据」，探测超时 8s → 12s。
  复核：57 由 FAIL 转 PASS，香蕉回到正确域名家族。

### 23.1 回归工具 `--seed`：直接给剧集页，不再「从首页挑一部剧」

8 个 FAIL 里有 6 个是「工具自动挑种子挑不到」——产品本身并不这么做（用户自己点开一集）。
所以给编排器加了 `--seed`，指定后该站**钉在这一页**上：

```
python tools/analyze_orchestrator.py --site mama --seed https://mamatest.shop/drama/kong-jie-wang-jing/ep-2/
python tools/analyze_orchestrator.py --seed aibyq=https://aibyq.cc/detail/123/ --seed 91crdj=https://91crdj.com/x/ep-5/
python tools/analyze_orchestrator.py --all --seed lizhi=https://liz01.com/drama/1065/ep-3/
```

- 页面无效就当场判该域名失败并写明原因，**不会**换成首页挑来的另一部剧；
- 同剧前缀先按配置模板取，取不到再从地址反推（`/drama/x/ep-3/` → `/drama/x/ep-`）；
  末段纯数字要分「集号」和「剧 ID」（`/video/117/` 的 117 是剧 ID），判错会把整站混成一部；
- 顺带修掉硬判 `{id}` 的缺陷：妈妈短剧模板是 `/drama/{slug}/ep-{ep}/`，旧代码在这条通路上全是空的；
  现在 `{id}` / `{slug}` / 任意 `{xxx}` 占位符同等对待。
- 验证：黄桃带 `--seed` 与不带 `--seed` 各跑一次，均 **PASS 8/8**（钉住不影响常规路径）。

## 二十四、野果：加密整季接口 + 修「总集数被推荐位顶成 2257」（2026-12-12 夜）

**现象**：详情页点一键分析，`0/2257 集 · 缺 1,2,3…2257`，耗时 43ms 就结束。

**两层原因**（必须分开看，不然会改错地方）：

1. **总集数被推荐位污染**。野果详情页底部推荐卡带一个 `2257`，`SeriesDetailReader` 把它当集号
   （链接 `https://yeguodj.com/2257/`）。`DropEpisodeOutliers` 确实把这条链接丢了（警告里有），
   但 `Total` 留在 2257 —— 于是「共 2257 集、缺 2257 集」，而实际只有 4 集。
   修法：丢弃异常链接的同时按剩余链接重算 `Total`（`TotalSource = 分集链接（已丢弃异常集号）`）。
   这条是通用 bug，任何「详情页底部挂推荐卡」的站都会中。

2. **野果没有任何可嗅探的地址**。整站 HTML / 分集页 SSR / `_payload.json` 里**一条 m3u8 都没有**，
   `<video>` 也是 0 个（播放器点播才创建）。地址只由接口下发：

   ```
   POST https://yeguodj.com/api.php/api/playlet/play      （表单，不是 JSON）
   bundleId=com.pwa.mater&version=1.3.2&oauth_type=web&language=zh&via=pwa
   &oauth_id=…&trace_id=…&playlet_id={id}&video_id={id}&host={host}
   → {"errcode":0,"data":"<AES-CBC 密文 base64>"}
   ```

   - 发 JSON、或少了 `bundleId/via/oauth_id` 那一串，都只回 `data` 为空的 200 或 404 页；
   - `episode_id` 传不传都一样 —— 一次请求直接回**整季** `data.episodeAll[]`（`sort` 集号 + `video_url`）；
   - 响应整体是 AES-128-CBC/Pkcs7，密钥硬编码在前端 chunk `_nuxt/BIgYouz_.js`：
     `key=2acf7e91e9864673`、`iv=1c29882d3ddfcfd6`（前端还会把它转成下划线 charCode 串再转回来）。

**实现**（数据驱动，代码只加通用能力，站点差异全进 JSON）：

- `EpisodeApiAdapter` 新增 `SeasonMethod` / `SeasonBody` / `Crypto`；
- `ApiCrypto`：取 `data` 字段 → base64 → AES-CBC/Pkcs7 → 明文 JSON。密钥两种写法都收
  （`2acf…` 与 `50_97_99…` 这种 charCode 串）；
- `EpisodeApiHttp` 的 `season` 分支支持表单 POST（`PostFormAsync`，自动补 `Origin`），
  拿到响应先解密再解析；`Fill` 新增 `{host}` 占位符；
- 配置漏写 `httpMode` 时，`season + POST` 会被自动钉到 HTTP 通道 ——
  否则会退化成一次 GET → 404 → **静默 0 条**（页内脚本那份 season 只实现了 GET）。

**实测**（发布版，MCP 远程驱动）：

- 详情页 `/drama/detail/2344/`（50 集）：`完整 · 50/50 集 · 50 条`，接口 1.24 秒；
- 详情页 `/drama/detail/3483/`（4 集）：`完整 · 4/4 集`，2.3 秒（含页面加载）；
- 分集页 `/drama/video/3483/ep-2/`：同样 `4/4`，0.7 秒（`idPattern` 同时认 detail 与 video 路由）；
- 地址三段式：清单 200（26KB）· 分片 200（4.8MB）· `crypt.key` 200（16B，AES-128）；
- 每集 `Referer` 指向**该集自己的播放页**（CDN 按 Referer 校验盗链，统一填详情页会 403/串集）。

**回归**：units **959/0**（新增 6 条：野果适配器形态、解密配置、AES 往返、未登记站改判）、
browser **272/0**、ui **45/0**、layout **144/0**。已 `refresh.ps1` 发布（47.6MB / 17 份站点脚本）。

**给后来者的两条提醒**：

- 别再去页面里找野果的 m3u8，找不到是**设计如此**，不是选择器写错；
- 站点改版把接口地址/字段/密钥换掉时，只需要改 `episode-apis.json` 的 `crypto` 与 `seasonBody`，
  不用动 C#。判断「改对了没有」就看 `get_log` 里有没有 `HTTP 直取拿到 N 集`；
  出现 `crypto-fail` 就是密钥/模式不对，出现 `season-shape` 就是解密成功但字段路径变了。

## 二十五、香蕉：「全 1 集」的剧详情页没有选集列表 → 静默 no-chapters（2026-12-12 深夜）

**现象**：首页点进《黄仁勋的爱情故事》（`/detail/0r830unec3on/`，卡片写「全 1 集」）点一键分析，
跑完是 `0/1 集 · 缺 1`，日志只有一句 `HTTP 直取也没拿到地址 · no-chapters`。
同一站的多集剧（`/detail/1808/`，8 集）却是好的 —— 所以这**不是**接口挂了、也不是 ID 取错。

**根因**：单集剧的详情页不渲染选集网格。`page-data` 里 `player_episodes` 直接是**空数组**
（多集剧才有值），而适配器的 body 是 `{"chapter_id":"{chapterId}"}` —— `needsChapter` 为真、
`chapters.Count == 0`，`EpisodeApiHttp.RunAsync` 第 53 行一句话判死：`return (items, "no-chapters")`。

**关键事实**：这个接口对**空 chapter_id** 并不报错，回的是「第一个可播放集」——
`{"chapter_id":""}` / `{}` / `{"chapter_id":null}` 三种写法结果一样，直接给出 `chapter_id`
（=该集真实 id）+ `sources[].url`。所以单集剧完全能拿，只是被前置检查拦掉了。

**改法**（`EpisodeApiHttp`）：

- 新增 `AskChapterlessFirst(needsChapter, chapterCount, from)`：`needsChapter && chapters==0 && from<=1`；
- 命中时不再返回 `no-chapters`，而是照常问一次接口；
- **必须同时把 post 循环的 `to` 收到 `from`**：空 chapter_id 每问一次都回第 1 集，
  循环跑 8 次会把第 1 集的地址标到第 2…8 集上，下出来 8 个文件全是同一集。
  这条不做，症状会从「0 条」变成「集集一样」，更难发现；
- `from > 1`（用户在第 5 集点「补漏」）仍走 `no-chapters` —— 空 id 只会给第 1 集，标错集号。

**顺带修的**：`post` 一集一问在并发 3 跑几十集时，站点会偶发直接断连（curl 同样 000），
原来 `if (text.Length == 0) continue;` 是裸跳过 —— 8 集的剧实测丢过 1 集（7/8），
80 集只会更糟，而丢一集就要用户手动「补漏」。现在失败后隔 320ms 再问一次。

**实测**（发布版，MCP 远程驱动）：

| 页面 | 形态 | 结果 |
|---|---|---|
| `/detail/0r830unec3on/` | slug · 全 1 集 | **1/1 完整**（修复前 0/1） |
| `/detail/1808/` | 数字 ID · 8 集 | **8/8 完整** |
| `/detail/1ldvtxovpyp5/` | slug · 32 集 | **32/32 完整**，32 条地址两两不同 |

地址抽验：首集清单 10719 字节 / 第 32 集 9340 字节（大小不同 = 真是不同集），
`Referer` 逐集指向自己的播放页（`/video/{slug}/ep-{n}/`）。

**注意**：`chaptersDom: "[data-ep-list] li[data-chapter-id]"` 这条 DOM 兜底**当前页面里已不存在**
（`data-ep-list` / `data-chapter-id` 出现 0 次），现在全靠 `page-data.player_episodes`。
哪天站点把 `player_episodes` 也改成懒加载，多集剧会一起失效 —— 那时**不能**靠
`AskChapterlessFirst` 救（空 id 只会给第 1 集），要去分集页抓 `chapter-id="…"` 属性
（播放页有，形如 `<div chapter-id="2131585815317401600">`）。

**回归**：units **961/0**（+2：香蕉 post 形态、空选集判定矩阵）、browser **274/0**、
ui **45/0**、layout **144/0**。已 `refresh.ps1` 发布（47.6MB / 17 份站点脚本）。

## 二十六、收藏夹：黄豆退出目录 + 补齐右键「添加」（2026-12-12 深夜）

**需求**：删除收藏夹里的黄豆，把 `pimpbunny.com` 加进去；收藏夹要有右键「修改 / 删除 / 添加」。

**第一件事先说清楚**：收藏夹抽屉里其实有两个区 ——

- 上面「脚本网站」：**由配置生成**（`site-profiles.json` 的 `sites[]` + 脚本库），不是用户数据，
  所以「黄豆魔改短剧」这一格在 `%APPDATA%\NM3U8DL_GUI\favorites.json` 里**根本不存在**；
- 下面「我的收藏」：`favorites.json`，当时是空文件（首次收藏前不会创建）。

所以「删黄豆」不能靠改 favorites.json —— 那里面没有它。

**做法**：给站点档案加 `"catalogHidden": true`（`SiteProfile.CatalogHidden`，`SiteCatalog.All` 跳过）。
**刻意不删档案**：黄豆是 0 个 `a[href]`、0 个 `video` 的 Flutter Web 站，抓取全靠
`strategy: adapter` + Flutter 语义树；档案一删，那站直接退化成「未知站」，
还会丢掉它的广告清理规则（`#bPcDownload` / `.android-modal` 那一串）。
看不见 ≠ 删掉 —— 想看它能不能抓，日志里 `site_profile` 仍会命中 `huangdou`。

**第二件事**：`favorites.json` 里加一条 PimpBunny（`title` / `url` / `group=AI短剧`，camelCase）。
注意收藏夹写盘是**整列表覆盖**（`Favorites.Save(_favorites)`），所以改这个文件必须
**先关掉程序**，否则内存里的旧列表会在下一次增删时把它写回去。

**右键菜单补齐**：

| 位置 | 原有 | 现在 |
|---|---|---|
| 收藏条目右键 | 打开 / 修改… / 复制网址 / 删除 | 再加「添加…」 |
| 空白处右键（列表空白 / 站点区 / 抽屉底色） | **什么都没有** | 添加当前页… / 添加… |
| 站点格子右键 | **没有反应** | 添加当前页… / 添加… |

- 「添加当前页…」直接复用地址栏 ★ 那条路（`BookmarkCurrent`：取 `LiveUrl` + `LiveTitle`，
  单页应用 pushState 换过地址也不会收成首页）；
- 「添加…」走 `AddFavoriteManual`：弹出「名称 + 网址」，**允许存一个当前没打开的地址** ——
  站点换域名后旧收藏失效，手工补一条是常事；
- 空白菜单只放「添加」：「修改 / 删除」必须挂在具体条目上，不能让用户对着空白右键看到「删除」。

**一个 WinForms 细节**：`MouseUp` **不从子控件冒泡**，所以列表、站点区、抽屉底色、站点格子
各挂一份。反过来也帮了大忙 —— 行控件自己的右键（`ShowRowMenu`）不会被空白菜单抢走。

**回归**：units **961/0**、browser **274/0**、ui **47/0**（+2：条目右键五项齐全、空白右键两项）、
layout **144/0**。已 `refresh.ps1` 发布（47.6MB / 17 份脚本），实例 PID 20624。

## 二十七、顶部工具条：脚本爬取 / 补漏收进「一键分析 ▾」抽屉（2026-12-13 凌晨）

**需求**：把「脚本爬取」和「补漏」两个按钮整合进「一键分析」，用抽屉样式选择；收藏夹按钮要紧贴网址框。

**改之前的样子**（右侧从右到左）：`脚本爬取(140px) · 收藏夹(96) · 补漏(72) · 一键分析(108)`。
四个并排占 416px，收藏夹被顶到离地址胶囊 100 多像素外 —— 而它本身只跟地址栏有关。

**改法：复合按钮 + 抽屉**

- `AnalyzeSplitButton`（自绘）：左主区点了直接跑一键分析，右 ▾ 区（28px）点了展开抽屉。
  **刻意不做成「点按钮先弹菜单」**：一键分析是这里最高频的动作，每次都多一次点击不值；
  脚本 / 补漏相对低频，收进抽屉刚好。
- `AnalyzeDrawer : ToolStripDropDown` + 自绘 `DrawerList`：三种动作各一行（图标 + 标题 + 副标题）。
  用 ToolStripDropDown 而不是自开无边框 Form，是因为「点外面关 / Esc 关 / 失活关」它自带。

**状态怎么显示**（原来写在胶囊文字里的信息去哪了）：

| 原来 | 现在 |
|---|---|
| 胶囊文字 `站点脚本：柚子短剧` / `无站点脚本` | 抽屉里「脚本爬取」的副标题 |
| 胶囊文字 `抓取中 · 柚子短剧`（强调色） | 按钮 ▾ 右上角一颗黄点 + 副标题「正在抓取，点击停止」 |
| 补漏按钮 `Enabled=false` + `补漏中…` | 抽屉里「补漏」变灰，副标题写明原因 |

「分析中补漏变灰」不是摆设：分析在跑时补漏会用同一个 CDP 会话，抢起来两边都废。

**收藏夹紧贴地址框**：`omniHost.Padding.Right` 6 → 4，`right.Padding.Left` 2 → 0，
`_favToggle.Margin` 左 0 —— 实测屏幕坐标间隙 8px → **4px**。

**两个实测发现**

1. `ToolStripDropDown` 展开后，再点它的锚点按钮**会先关掉抽屉、且不再触发按钮的 MouseUp**，
   所以「点 ▾ 开、再点 ▾ 关」天然成立，不需要自己记「刚关过」的时间戳。
2. `ToolStripDropDown.Show(control, point)` 的 point 允许负值（相对控件客户区）。
   抽屉(260px)比按钮(136px)宽，必须用 `anchor.Width - DrawerWidth` 负偏移做**右边缘对齐**，
   否则左对齐会伸出窗口右边（按钮本身就贴在最右）。

**联动文案**：`SiteScriptStatus` 里的「点脚本胶囊运行」改成「点「一键分析 ▾」→ 脚本爬取」，
不然用户按提示去工具条上找一个已经不存在的胶囊。

**回归**：units **961/0**、browser **274/0**、ui **56/0**（+9：复合按钮形态、右侧只剩两格、
补漏/脚本不再是独立按钮、间隙 0~6px、抽屉三项顺序、空闲态可点、分析中第一项变「停止分析」、
分析中补漏变灰且写原因、补漏中脚本/补漏一起变灰）、layout **144/0**。
已 `refresh.ps1` 发布；发布版实测野果 `/drama/detail/2344/` 50/50 集、抽屉三行正常展开。

**给后来者：沙箱里怎么验证原生 UI**

`Add-Type -AssemblyName UIAutomationClient` 会被沙箱挡（运行时加载程序集），
`click_at` 只对网页区域有效。这次改用三个 ctypes + Pillow 的小工具（不依赖 pywin32）：

- `tools/probe_controls.py <pid> [关键字]` —— EnumChildWindows 打印每个控件的类名 / 文字 / 屏幕矩形
  （WinForms 控件都是子窗口，`GetWindowText` 就是 `Control.Text`）；
- `tools/shot_window.py <pid> <out.png>` —— 按 PID 找主窗口，`ImageGrab.grab(bbox)` 截整窗；
- `tools/click_at.py <pid> <x> <y>` —— SetForegroundWindow + SetCursorPos + mouse_event 点一次。

三者配合就能在无人值守的环境里「点开抽屉 → 截图 → 量控件矩形」。

## 二十八、四件界面事：收藏夹胶囊 / 底栏贴日志 / 红色关闭 / 两卡等高（2026-12-13 凌晨）

四条需求一起改，都是「看着别扭」类：不改功能，只改眼看到的。

**1）收藏夹按钮改成一键分析那套胶囊**

原来工具条上是两种长相：`收藏夹 ▾` 是个描边方角 Ghost，`一键分析` 是圆角实心主色胶囊 ——
并排摆着像两个程序里的按钮。现在抽出 `PillButton : Control`（`AnalyzeDrawer.cs`）：

- 实心 `#1A73E8` + 白字 + 8px 圆角 + 悬停 / 按下三档底色（和「提交下载」同一个色系）；
- `SplitWidth > 0` → 右侧划出独立 ▾ 区（`AnalyzeSplitButton` 就是这种，28px，点右区开抽屉）；
- `SplitWidth = 0` + `Caret = true` → 不分段，只在右端画一个 ▾ 作「点了会弹东西」的提示（收藏夹）。

收藏夹因此是 `PillButton{ Text="收藏夹", 104×34, Caret=true }`，整块点下去就开 / 收抽屉；
抽屉开着时 `CaretUp=true`，▾ 朝上。**文字不再带 `▾/▴` 字符**（否则会和画出来的箭头叠一起），
宽度也固定为 104 —— 一开一收按钮不会左右跳。

**2）结果列表底栏要紧贴日志条**

截图里的毛病：底栏（`已抓 N 条 · 清空结果 · 提交下载`）和深色的分析日志条之间夹着一条
26px 的白带，那是状态文字独占的一行（`_status`，Dock=Bottom）。

改法：`_status` 不占行了，挂进日志条那行深色标题栏的右端（`AnalysisLogPanel.AttachHeaderControl`，
`Dock=Right`，460px，超长自动省略号，浅灰 `#96A3B8`）。WinForms 按「后加先停靠」处理 Dock，
所以先挂的按钮流是 `Fill`、后挂的状态是 `Right`，互不遮挡。带走的副作用：

- `ApplyLayout` 里「可用高度 = 客户区 − 工具条 − 状态行」改成只减工具条（日志条因此高了 26px 里的一部分，
  仍按 1/3 clamp）；
- `LayoutDrawer` 的兜底估算不再读 `_status.Height`，改用 `AnalysisLogPanel.HeaderBarHeight`。

**3）设置浮层的「关闭」改成红色高亮**

原来是 `Theme.Ghost` 浅灰底 + 深灰字，缩在 760px 卡片的右上角几乎看不见 —— 而它是浮层里唯一
「怎么退出去」的入口。现在 `Theme.Danger`（`#EF4444`）实心 + 白色粗体，悬停变浅、按下变深
（`ControlPaint.Light/Dark`）。

**4）下载队列的任务框要和剧集队列等高，去掉标题前的「③」**

现状：左边「剧集队列」一列到底（892px），右边「下载队列」被 84px 的标题+工具栏和 222px 的
运行日志夹着（612px）—— 两块卡片一高一矮、上下都不齐。用户选了「两卡完全等高」的做法：

- 右栏不再用三行 TableLayoutPanel；**标题 / 工具栏 / 表格全收进卡片**
  （`NewCard("下载队列", …, headerRight: badgeRight)`，标题下面是 44px 工具栏 + 1px 分隔线）；
- **运行日志改成两栏下方通栏**（`Dock=Bottom`，高度仍按 23.4% 走 `ApplyProportionalLayout`）；
- 队列卡的 `Margin` 从 `(0,4,0,4)` 收成 0 —— 有上下外边距就会比左卡矮 8px，等高就破功了；
- 空态面板（「还没有任务」）包进 `gridHost`，否则它会盖住卡片里新增的工具栏。

「③」序号角标删掉：①② 早就不存在了，单独一个 ③ 只会让人去找前两步；两卡现在是并列的两块，
计数仍以「N 条」角标挂在卡片头右侧（和「剧集队列 · N 部」对称）。

**回归**：units **961/0**、browser **274/0**、ui **64/0**（+8：收藏夹与一键分析同套胶囊、▾ 跟着抽屉翻向、
两卡顶端对齐 / 等高 / 底端对齐、无 ③、日志通栏比例、更高窗口日志不涨）、layout **145/0**。
新增的几何断言都用 `PointToScreen` 比屏幕坐标 —— 两张卡分属左右两个容器，比 `Top/Height` 会
被容器偏移骗过去。发布版实机截图确认：两张卡片上下边界像素级对齐，日志通栏。

## 二十九、收藏夹改白底 + 文件夹图标 / 状态两处互换 / 计数文字居中（2026-12-13 凌晨二轮）

**1）收藏夹按钮：白底 + 文字前的文件夹图标**

上一轮把它做成了「一键分析」同款实心主色，两个蓝胶囊并排 —— 反而分不清哪个是当前页的主动作。
现在 `PillButton` 多一档 `Light`（白底 + `#DADCE0` 描边 + `#3C4043` 深灰字，悬停 `#F1F3F4`、
按下 `#E8EAED`），收藏夹用它；「一键分析」仍是主色实心，一主一次。

图标是**矢量画的**（`PillButton.FolderIcon`），不是 MDL2 字形：`E8B7` 在本机 `segmdl2.ttf`
里其实是「折角页面」，渲染出来是个方框（截图一眼能看出不对）。`DrawFolder` 描一个 16×12 的
文件夹轮廓 —— 上沿左侧折出标签片，线宽 1.4px，与工具条其余图标同粗细。

图标与文字**作为一个整体水平居中**（`contentW = 图标 + 间距 + 文字` 再算起点）：
只居中文字的话，前面多一个图标整体就会偏右 8px。宽度 104 → 112 给图标留位。

**2）「图一」与「图二」互换位置（只换文字，并发不动）**

现状是两处错位：浏览器自己的状态（「内置浏览器就绪 · 已打开主页 …」）挤在分析日志条右端那一格，
460px 写不下就被截成省略号；而窗口底部整条白条（整窗宽度）却在显示「就绪 · 共 0 个任务」。

换过来：

- **底部状态栏**（`lblStatus`）显示**浏览器状态**（浏览器页时）；下载页仍显示队列状态；
- **分析日志条右端**那一格（`BrowserPage._status`）显示**下载队列状态** —— 它就在
  「提交下载 (N)」按钮正下方，提交完队列里有多少条一眼可见；
- 「并发」小方块留在底部状态栏原位，跟着文字排（不搬进深色条）。

落地方式：`MainForm` 里两路文案 `queueStatusText` / `browserStatusText`，由 `ApplyStatusBar()`
统一分发（切页、队列变化、浏览器状态变化都走它）；`BrowserPage.StatusSink` 把 `OnStatus` 的
文字转给主窗体，`BrowserPage.SetQueueStatus()` 反向写日志条那一格。
浏览器状态改成按页显示 —— 切到下载页不会残留「已打开主页 …」。

**3）「已抓 N 条 · 已选 M 条」垂直居中**

`Margin.Top` 原写死 9px，48px 高的底栏里文字重心偏上 5~6px，紧挨深色日志条时尤其明显。
改成 `CenterCountLabel()` 按底栏实际高度算：`(48 - 1 - 文字高) / 2`，并挂在 `UpdateCount()`
里（`FitActionBar` 每次尺寸变化都会调用）。实测文字中线 = 底栏中线（987 vs 987，像素级正中）。

**回归**：units **962/0**、browser **274/0**、ui **71/0**（+7：收藏夹白底 / 文件夹图标 / 文案不含
▾ 字符、状态互换三连、计数文字居中）、layout **146/0**。发布版实机截图逐条确认。

## 三十、顶栏页签水平居中（2026-12-13 凌晨三轮）

需求一句话：`浏览器` / `下载队列` 两个页签要左右居中。

原来 `BuildPageTabs` 里写死 `Location = new Point(16, 8)` —— 顶栏左侧大图标 + 产品名取消后，
两个页签孤零零贴在 16px 处，右边到「Ctrl+V 粘贴 · 齿轮」之间空出一大片，窗口拉得越宽越像漏排。

改法：页签容器提成字段 `tabHost`，新增 `CenterPageTabs()`：

- `left = (顶栏宽 − 页签容器宽) / 2`，按**顶栏总宽**算（不是"扣掉右侧工具区后再居中"——
  那样算出来的中心会整体偏左约 120px，看着仍是偏的）；
- 右侧工具区（快捷键提示 + 齿轮，Dock=Right）只在**窄窗口**下才可能被压到，
  所以只做单向让位：`left + width > 工具区左边界 - 8` 时才往左顶；
- 顶栏 `Resize` 里挂一次，窗口缩放 / DPI 变化都会重新居中；`tabHost.Left` 判等后才赋值，
  避免重复触发 `Invalidate`。

下划线不动：`SelectPage` 里仍按 `active.Left + 16` 相对容器定位，容器整体平移不影响它。

**回归**：units **962/0**、browser **274/0**、layout **146/0**、ui **74/0**（+3：默认窗口居中、
拉宽到 1920 仍居中、缩回 1400 复位）。发布版截图实测：页签中线 = 顶栏中线。

## 三十一、收藏夹右键不再「点开」/ 抽屉盖满结果列（2026-12-13 凌晨四轮）

**1）右键一按就跳走：`Click` 对右键也会触发**

用户报「右键收藏条目，菜单刚出来，页面已经打开该站、抽屉也没了」。原因不在菜单，在**打开**那一步：

```csharp
// 旧代码（RowView / SiteTileView）
c.Click += (_, _) => owner.OpenRequested?.Invoke(_item);
```

`ButtonBase`（真正的按钮）在按左右键分流，左键才发 `Click`；而 `Panel` / `Label` / 裸
`Control` 走的是 `Control.WmMouseUp`，**右键同样会发 `Click`** —— 于是右键松手时：
① 菜单弹出；② 同一个 `Click` 把该收藏/站点打开；③ `NavigateTo` 顺手 `CloseFavorites()`。
用户看到的就是「右键=打开网站 + 抽屉消失」。

改法：所有「点一下」都认按钮，不再用 `Click`：

- `RowView` 的 Root / 图标 / 标题 / ✎ / × 共用一个 `OnRowMouseUp`：右键 → 共享菜单；
  左键且松手点仍在原控件内 → 打开 / 修改 / 删除（行内按下、拖出去松手不算，和 `Click` 判定一致）；
- `SiteTileView` 从 `OnClick` 改成 `OnMouseUp(Left)`，同样判 `ClientRectangle.Contains`。

**2）抽屉要完全盖住「结果列表栏」**

原来抽屉固定 384px 贴页面右边缘：结果列比它宽时左边漏出「名称 / 来源」两列；结果列被
拖窄时又反过来压到网页上。现在抽屉矩形直接取 `SplitContainer.Panel2`：

```csharp
var r = new Rectangle(_split.Left + column.Left, _split.Top + column.Top,
                      column.Width, column.Height);   // 累加偏移，不用屏幕坐标
_drawer.Size = new Size(Math.Max(320, r.Width), Math.Min(logTop, r.Bottom) - r.Top);
_drawer.Location = new Point(r.Right - _drawer.Width, r.Top);
```

两个坑：

- **别用 `RectangleToScreen`**：`SplitterDistance` 是同步更新的，而 `Panel2` 的原生窗口要等
  下一次 `WM_SIZE` 才挪 —— 拖动那一帧会算到旧位置（抽屉原地不动，结果列已经跑左边去了）；
- **重排要挂 `_split.Layout`**：`Panel2.SizeChanged` 在分隔条被 `SplitContainer` 自己摆时
  不可靠，`OnLayout` 跑完才是新值；抽屉开着时每次重排都重新对齐。

兜底：结果列窄于 320px 时不继续收窄（行内标题 + 行尾两个按钮要位置），多出的宽度往左压到
网页区——它是覆盖层，压住一点网页不影响「结果列全被盖住」。底边与结果列底边齐平、不吃进
分析日志条（抓流进度必须始终可见）。

**3）调试工具**

- `tools/click_at.py` 加第 4 个参数 `left|right`：右键要连 Down/Up 一起发，只发 UP 控件收不到；
- 新增 `tools/key_at.py <pid> [esc|enter|tab|…]`：菜单「按 Esc 收起」这类只能用键盘验，
  点别处会先关菜单，看不出「只关菜单、不关抽屉」。

**回归**：units **962/0**、browser **274/0**、layout **146/0**、ui **84/0**（+10：条目右键不打开、
抽屉仍开、菜单确实弹出、✎/× 右键不触发、站点格右键不打开、左键两者照常、
抽屉完全覆盖结果列、拖分隔条后仍盖满、结果列变宽抽屉跟着变宽）。

新增的右键用例走**真实 WndProc**（`SendMessage` 发 `WM_RBUTTONDOWN/UP`）—— 直接调
`OnMouseUp` 复现不出这个 bug，因为 `Click` 是在 `WmMouseUp` 里发的。
