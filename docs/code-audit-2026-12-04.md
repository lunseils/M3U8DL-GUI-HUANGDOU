# 全量代码审查报告（2026-12-04）

审查对象：`M3U8DL/`（C# WinForms .NET 10，9429 行）+ `browser-extension/`（MV3 扩展，约 2100 行 JS）+ `browser-extension/config/`（9 份油猴脚本，11126 行）+ `build.ps1` / `tools/fetch-tools.ps1`（打包链路）。

审查维度：① 语法/编译/边界/空值/越界/类型/死循环/资源泄漏 ② 逻辑正确性 ③ 安全风险 ④ 性能 ⑤ 可维护性 ⑥ 发布 & 运行环境 ⑦ 隐藏副作用。

标记说明：**【已修】** = 本次已在工作树中改掉（`dotnet build` 0 警告 0 错误、全部 JS 过 `node --check`）；**【建议】** = 属于设计取舍或需要打包流程配合，未擅自改动业务逻辑。

---

## 一、严重（会直接导致功能不可用 / 数据丢失）

### S1 【已修】8 份脚本的 `startCrawl` 没有异常兜底，一次抛错就永久卡死

- **位置**：`config/2048短剧.js:1210`、`57短剧.js:1371`、`柚子短剧.js:1179`、`橙果短剧.js:1013`、`荔枝短剧.js:1191`、`野果短剧.js:1380`、`黄果短剧.js:1072`、`黄瓜短剧.js:982`（均为原行号）
- **问题**：主流程 `isRunning = true; setStartButtonState(true);` 之后没有任何 `try/finally`。中间任何一步抛出（`document.body` 为 null、`appendChild` 失败、面板 DOM 被站点脚本清掉、`renderResults` 取到 null 元素、引擎侧 `JSON.stringify` 超长……）都会让函数在"运行中"状态退出。
- **风险**：`isRunning` 永远是 `true` → 「开始爬取」按钮永久变灰，再点也只走 `if (isRunning) return;`，用户只能刷新页面。8 份脚本全部命中，属于必现级缺陷。
- **修复**：实现体改名 `startCrawlImpl`，对外保留同名薄包装，异常统一落日志并把 `isRunning / state.shouldStop / 按钮 / 状态条` 全部复位。调用点（面板按钮、右键菜单、合集自动开跑）一行都不用改。

### S2 【已修】`asyncPool` 竞态下 `splice(-1, 1)` 会删掉"还在跑"的任务

- **位置**：`config/柚子短剧.js:1171`、`config/荔枝短剧.js:1183`
- **问题**：`executing.splice(executing.indexOf(e), 1)` 没判 `-1`。槽位一旦已被摘掉，`indexOf` 返回 `-1`，`splice(-1, 1)` 删的是**数组最后一个元素**。
- **风险**：被删掉的是另一个仍在执行的任务的槽位 → `executing.length` 变小 → 实际并发数超过 `CONFIG.CONCURRENCY`，站点侧容易触发限流/风控，书面并发限制形同虚设。
- **修复**：抽出 `release(e)`，`indexOf >= 0` 才删；同时把单集任务的 rejection 就地吞掉并转成 `null`，返回前 `filter(Boolean)`，避免 `Promise.all` 整体 reject 打断主流程。

### S3 【已修】`popup.js` 的 `listSig` 没有声明，列表一有内容就 ReferenceError

- **位置**：`browser-extension/popup.js:21`（变量区）、`renderList()` 内两处引用
- **问题**：上一版加「内容没变就不重建 DOM」的签名比对时漏了模块级声明，严格模式下读取未声明标识符直接抛 `ReferenceError`。
- **风险**：只要列表非空，`renderList` 第一次走到 `if (sig === listSig …)` 就抛错 → 弹窗列表空白、勾选/推送全部失效。**这条是我上一轮改动引入的，已修复并 `node --check` 通过。**
- **修复**：补 `let listSig = '';`。

---

## 二、高

### H1 【已修】`runPool` 用 `p.finally()` 把 rejection 往外传，主流程收尾全被跳过

- **位置**：`config/橙果短剧.js:940`、`黄果短剧.js:993`、`黄瓜短剧.js:911`（`短剧合集.js` 内是同一段压缩代码：`r=e.finally(()=>n.delete(r))`）
- **问题**：`promise.finally(cb)` 返回的新 promise 会**保留原 rejection**。`await Promise.race(executing)` 一旦拿到 rejected，`runPool` 抛出，`startCrawl` 后面「渲染结果 / 写日志 / `setProgress` / 复位按钮」全部跳过。
- **风险**：用户看到的是「界面卡在运行中、结果一条都不显示」，但实际大部分集已经抓到了（数据在内存里，没渲染也没落盘）。
- **修复**：任务侧 `.catch()` 就地记录，`wrapped` 用 `.then(onOk, onErr)` 替代 `.finally()`，保证 `executing` 里全是"不会 reject"的 promise。

### H2 【已修】`tasks.json` 损坏时直接丢光历史任务，同目录的 `.bak` 从未被用过

- **位置**：`M3U8DL/MainForm.Persistence.cs` `LoadTasks()`
- **问题**：`SaveTasks` 每次落盘前都会留一份 `tasks.json.bak`，但 `LoadTasks` 只有最外层 `catch` 打一句「读取历史任务失败」，从不回退 `.bak`。
- **风险**：断电写到一半 / 手工编辑出错 / 坏块 → 启动后队列空，用户以为任务全丢；实际可用备份就在旁边。
- **修复**：新增 `ReadTasksFile(out bool fromBak)`，主文件解析失败（`JsonException` / `IOException` / `NotSupportedException` / `UnauthorizedAccessException`）时回退 `.bak`；回退成功后置 `dirty`，本次启动即写回主文件并提示。

### H3 【已修】`ConfigGuard.Harden` 首次失败后永久不再尝试，配置目录 ACL 可能从未收紧

- **位置**：`M3U8DL/SecretStore.cs` `ConfigGuard.Harden`
- **问题**：`Done.Add(dir)` 放在 try 之前。第一次调用时目录往往还不存在（`ConfigDir` 由 `SaveTasks` / `CookieJar.Write` 里的 `CreateDirectory` 才建出来），`GetAccessControl()` 抛异常被吞 → 该目录在**整个进程生命周期内**都不会再尝试收紧。
- **风险**：`tasks.json`（含加密凭据与全部下载路径）、`cookies/*.txt`（明文 Cookie jar）所在的 `%APPDATA%\NM3U8DL_GUI` 保持默认继承 ACL，同机其他账号可读。加密的部分解不开，但明文 cookiejar 与元信息是实打实泄露。
- **修复**：先判 `Directory.Exists`，只有真正 `SetAccessControl` 成功后才登记 `Done`。

### H4 【建议·发布】发布包里没有 `browser-extension/`

- **位置**：`release/M3U8DL-1.0.0-win-x64/`（实测只含 `M3U8DL.exe` / `README.md` / `LICENSE` / `tools/`）、`build.ps1`
- **问题**：整个项目的「插件抓取 → 程序下载」链路依赖 `browser-extension/`，而 `build.ps1` 只 `dotnet publish` 主程序，不打扩展目录。
- **风险**：用户下载发布包后拿不到插件，README 里「加载已解压的扩展程序」这一步无从操作 —— 「下载即可直接用」对插件那半边不成立。
- **修复建议**：`build.ps1` 在 publish 之后增加一步：把 `browser-extension/`（排除 `_*` 临时目录）复制到 `publish/browser-extension/`，并在 SHA256SUMS 里列入。未改动脚本以免影响现有构建习惯，列入下文【发布部署清单】强制步骤。

### H5 【建议】`config/短剧合集.js` 与 8 份单站脚本 `@match` 完全重叠，且逻辑冻结

- **位置**：`config/短剧合集.js`（297 KB / 339 行，压缩产物；`@match` 覆盖 57 / 2048 / 橙果 / 黄果 / 黄瓜 / 荔枝 / 野果 / 柚子全部域名）
- **问题**：它是 8 份脚本压缩合并的产物（内含 `__chengguo_captured` / `__huanggua_captured` / `__huangguo_captured` 三套 Hook），与单站脚本命中同一批域名；`index.json` 里两者并存。
- **风险**：① 自动匹配命中合集版本时，本次对单站脚本的所有修复**对它不生效**（压缩代码里 `startCrawl` 仍是裸实现、`runPool` 仍是 `p.finally`）；② 两份脚本若被同时注入（油猴 + 扩展各装一份），会出现两套面板同时 Hook `fetch/XHR`。
- **修复建议**：把合集当作构建产物，从单站脚本重新生成；或直接从 `index.json` 摘掉合集（扩展侧按 host 只会选一个匹配，摘掉后自动落到单站脚本）。未改，因为改压缩产物风险高于收益，且属于产品取舍。

---

## 三、中

| # | 位置 | 问题 | 风险 | 处理 |
|---|---|---|---|---|
| M1 | `browser-extension/popup.js` `renderList()` 签名 | 指纹只含 `url/ep/name`，`Cookie ✓`、`x-cdn-auth ✓`、`Referer ✓`、画质、已推送标记全被冻结在首次渲染 | 用户在页面上补了 Cookie 后弹窗仍显示「Cookie —」，误判为没抓到凭据 | **已修**：指纹覆盖全部渲染字段 |
| M2 | `M3U8DL/BridgeServer.cs` `HandleAsync` body 读取 | 读 body 用不限时的 `ct`（注释本意是留给 `_ingest` 等 UI 线程），慢速客户端可以一次一个字节地把连接挂住 | 本机任意进程/网页脚本可制造长连接占满连接（每连接一个 Task） | **已修**：读 body 改用有 10s 上限的 `io` token；`_ingest` 仍用 `ct` |
| M3 | `M3U8DL/BridgeServer.cs` `ParseBody` | `lines` 数组里出现非字符串元素时 `GetString()` 抛 `InvalidOperationException`，该异常不在 `catch (JsonException)` 覆盖范围 | 插件与程序版本不一致时整条推送被当异常丢弃，用户只看到「推送失败」 | **已修**：按 `ValueKind` 过滤 + 增补 `InvalidOperationException` |
| M4 | `M3U8DL/BridgeServer.cs` `ReadHeadAsync` | 逐字节 `ReadAsync(buf.AsMemory(len, 1))`，一个 8 KB 请求头最多 8000 次系统调用 | 插件逐集推送（100 集 → 100 个请求）时白白多花几十毫秒/请求 | **已修**：整块读 + `IndexOf("\r\n\r\n")` 扫描，跨块回退 3 字节；**顺带修掉整块读会把 body 前置字节吃掉的隐患**（余量经 `Left` 归还，写入 body 缓冲区） |
| M5 | `config/*` 4 份脚本 `startStatusTimer` | 500 ms 常驻定时器永不 `clearInterval` | 实测 `renderStatusBox` 首行有 `display === 'none'` 早退，只是空转 —— 不影响功能，但页面上多一个永不停的长任务 | **建议**：抓取结束/面板收起时 `clearInterval`。未改：早退已足够廉价，改动面大于收益 |
| M6 | `M3U8DL/CookieJar.cs` `Domains()` | host 只有两级（`example.com`）时只产出 `example.com`，不产出 `.example.com` | KEY/分片在 `cdn.example.com` 时 Cookie 不生效 → 解密失败/403 | **建议**：再补一条 `.` + host。未改：这会扩大 Cookie 作用域，属于行为变更 |

---

## 四、低

| # | 位置 | 问题 | 处理 |
|---|---|---|---|
| L1 | `BridgeServer.OriginAllowed` | 空 `Origin` 一律放行（为 curl/PowerShell 排查留的口子） | 本机任意程序可推任务。设计取舍，**建议**给 `POST /tasks` 加一枚每次启动随机生成、由扩展从 `/ping` 取回的 token |
| L2 | `BridgeServer.AcceptLoopAsync` | 每条连接一个 `Task.Run`，无并发上限 | **建议** 用 `SemaphoreSlim(32)` 兜一下；本机端口，风险低 |
| L3 | `SecretStore.Protect` | 加密前 `Trim()` 了 header 值 | 极少数需要保留首尾空格的签名头会失真；现有站点无此情况 |
| L4 | `browser-extension/background.js` `gmFetch` | 已加内网拦截 + 8 MB 读体上限，但仍是「带 Cookie 的任意 GET/POST 代理」 | 已用「`sender.tab` 只允许 `pageHit`/`gmFetch`」+「`hasPanel` 为真才代理」两道门收口；**建议**再加域名白名单 |
| L5 | `Engine.Quote` | 展示用，但对反斜杠做了二次转义（`\\`） | 只写日志、不参与进程启动（实际启动走 `ArgumentList`），无功能影响；日志里的 Windows 路径会显示成 `C:\\a\\b` |

---

## 五、优化建议（不改行为）

1. **`popup.js` 列表轮询**：已改为签名比对 + 空列表守卫，30 行不再每 2 秒整表重建（原来会打断 hover / 焦点 / 鼠标拖选）。
2. **`background.js` 端口探测**：已加负缓存（失败后 3 秒内不再试 10 个端口 × 700 ms = 7 秒），程序没开时弹窗不再每拍卡死。
3. **`background.js` 取 Cookie / 组装任务行**：已改并发 `Promise.all`，逐集串行等待的往返消失。
4. **脚本侧并发**：`CONFIG.CONCURRENCY` 默认 3。荔枝/柚子走 HTTP 抓单集 HTML，链路稳定时可以调到 5～6；2048/57/野果走 DOM 点击 / iframe，受站点水印与广告脚本限制，**不建议**再调高。
5. **`yt-dlp` 分片并发**已与「并发下载音视频」开关解耦（`--concurrent-fragments` 取线程数），HLS/DASH 不再退化成串行。
6. **`BridgeServer` 读头**已整块读；进一步可在 `Start()` 后把 `NoDelay = true` 显式设上（默认已开，收益为 0，仅作文档化）。

---

## 六、发布部署清单

### 6.1 运行环境

| 项 | 要求 |
|---|---|
| 操作系统 | Windows 10 1809+ / Windows 11，x64（`win-x64` 单文件，`PerMonitorV2` DPI） |
| .NET 运行时 | **不需要**。`build.ps1` 用 `--self-contained true`，约 49 MB 单文件 |
| 管理员权限 | **不需要**。协议注册写 `HKCU\Software\Classes`，监听端口绑 `127.0.0.1` 且不走 http.sys |
| 浏览器 | Chrome / Edge 111+（MV3 `storage.session`、`scripting`）。扩展为**加载已解压目录**，非商店分发 |
| 磁盘 | 程序目录可写（便携版换目录后首次启动会重写协议指向）；下载目录需可写；跨盘保存会走复制而非 rename |

### 6.2 依赖与目录布局

```
M3U8DL.exe                主程序（单文件，内嵌 .NET 运行时）
tools\
  N_m3u8DL-RE.exe         RE 引擎（必需，v0.6.0-beta；--help 参数探测失败会退化成兼容模式）
  yt-dlp.exe              yt-dlp 引擎（默认引擎，必需）
  ffmpeg.exe              合并 / 转封装（必需；缺失时表现为「只留下分离的音视频流」）
  tools.lock.json         版本 + 来源 URL + SHA256 + 大小
  fetch-tools.ps1         拉取脚本（pwsh 7.0+）
browser-extension\        扩展目录（见 H4：当前发布包缺这一项，必须补上）
  manifest.json  background.js  popup.html/js  bridge.js  page-hook.js
  page-agent.js  sniff.js  gm-shim.js  icons\  config\（index.json + 9 份脚本）
```

- 工具探测顺序（`BundledTools.Find`）：**PATH → exe 同目录 → `tools\` → `bin\`**。因此「下载即可用」= 把三件工具放进 `tools\`，不要求装 PATH。
- 首次获取工具：`pwsh tools\fetch-tools.ps1`（已存在且 SHA256 与 lock 一致时复用，`-Force` 强制重下；`-ReSource main` 可源码构建 RE 拿 master 未发版修复）。
- 配置与状态（不随包）：`%APPDATA%\NM3U8DL_GUI\` → `tasks.json`(+`.bak`)、`settings.json`、`cookies\`、`cache\yt-dlp\`、`Logs\`（保留最近 20 份）。

### 6.3 构建与打包

```powershell
# 1) 主程序（单文件、自包含、压缩）
.\build.ps1                 # 产出 publish\M3U8DL.exe + .pdb，并刷新桌面旧版本
                            # 打印 size 与 sha256

# 2) 第三方引擎
pwsh tools\fetch-tools.ps1 -Dest publish\tools

# 3) 扩展（当前 build.ps1 未包含，必须手动执行或补进脚本）
Copy-Item browser-extension publish\browser-extension -Recurse
Remove-Item publish\browser-extension\_* -Recurse -Force -ErrorAction SilentlyContinue

# 4) 校验清单
Get-FileHash publish\M3U8DL.exe -Algorithm SHA256
Get-ChildItem publish\tools\*.exe | Get-FileHash -Algorithm SHA256
```

打包注意事项：

- `PublishSingleFile` + `EnableCompressionInSingleFile` 已开，体积约 49 MB；**不要**再加 `PublishTrimmed`（WinForms 反射 + `GetAccessor` 会被裁掉）。
- `browser-extension/config/index.json` 必须与 `config\` 下实际文件一一对应：Chrome 扩展读不到目录列表，漏登记 = 该脚本永远不被匹配。
- 扩展加载后需刷新已打开的页面（MV3 content script 不注入历史标签页）。
- 桌面快捷方式指向 `M3U8DL\publish\M3U8DL.exe`，`build.ps1` 会覆盖它；程序正在运行时会明确报错并保留旧文件。

### 6.4 已知平台限制

- 仅 Windows（`ProtectedData` DPAPI、`WindowsIdentity` ACL、注册表协议注册、`Kill(entireProcessTree)`）。
- 单实例靠 `Local\M3U8DL.SingleInstance` Mutex；多用户同时登录各自独立。
- 端口 18923 起顺延 10 个；被全占时插件侧显示「程序未连接」，需手动改端口或释放占用。
- DPAPI 加密的请求头**不可跨账号 / 跨机器**迁移：换账号或拷 `tasks.json` 过来，凭据会被丢弃并提示重填（任务本身保留）。
- `CookieJar` 生成的 cookiejar 是明文临时文件，任务结束即删、下次启动 `CleanAll` 兜底；进程被强杀时会残留到下次启动。

---

## 七、本次改动文件一览（即"修复后的完整可运行代码"）

代码就在工作树里，未做任何裁剪：所有功能保留，只改缺陷。

| 文件 | 改动 |
|---|---|
| `M3U8DL/BridgeServer.cs` | 读头整块读 + 余量归还；body 读取加超时；`ParseBody` 容忍非字符串元素 |
| `M3U8DL/SecretStore.cs` | `ConfigGuard.Harden` 成功后才登记，失败可重试 |
| `M3U8DL/MainForm.Persistence.cs` | 新增 `ReadTasksFile`，`tasks.json` 损坏回退 `.bak` |
| `M3U8DL/MainForm.Layout.cs`、`MainForm.cs` | 左栏只留剧集队列；下载选项/性能设置移入设置浮层；「yt-dlp 引擎」开关移到「开始下载」左侧；最小窗口 1200×720 |
| `browser-extension/popup.js` | 补 `listSig` 声明；列表签名覆盖全部渲染字段 |
| `browser-extension/background.js` | `gmFetch` 内网拦截 + 8 MB 读体上限；消息来源校验；`hasPanel` 随新文档失效；端口探测负缓存；Cookie/任务行并发；集号改 `epMarkOf` |
| `browser-extension/page-agent.js` | `agentStart` 的 `clicked` 改为点击前读取 |
| `config/*.js`（8 份） | `startCrawl` 异常兜底；`asyncPool` 竞态 + rejection 收口；`runPool` 不再外抛 rejection |

验证：

- `dotnet build M3U8DL/M3U8DL.csproj` → **0 警告 0 错误**
- `node --check` 全部 `browser-extension/*.js` 与 `config/*.js` → **全部通过**
- 未跑任何测试工程，未删除任何测试文件（按约定由使用者手动验证）
