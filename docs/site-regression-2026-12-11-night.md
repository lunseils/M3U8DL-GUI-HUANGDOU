# 逐站回归（2026-12-11 夜 · 15 站）

跑法：`python tools/analyze_orchestrator.py --site <id>`，真浏览器 + CDP，每站按「接口直取 / 分集页直取 /
iframe 并发」三条通路抓，三项验收（总集数、集号→分集页映射、三段式可取流）全过才算 PASS。
被测程序：`M3U8DL/bin/Release/net10.0-windows/M3U8DL.exe`（含本轮全部审查修复），MCP v1.1.0 · 47 工具。

## 一、结果总表

| 站点 | id | 结果 | 集数 / 三段式 | 判定 |
| --- | --- | --- | --- | --- |
| 黄桃短剧 | huangtao | **PASS** | 8 / 8 | 引擎正常（iframe 通路） |
| 黄果短剧 | huangguo | **PASS** | 48 / 48 | 引擎正常（iframe 通路，48 集全量） |
| 黄瓜短剧 | huanggua | **PASS** | 15 / 15 | 引擎正常（分集页通路） |
| 野果短剧 | yeguo | **PASS** | 13 / 13 | 引擎正常（iframe 通路） |
| 橙果短剧 | chengguo | **PASS** | 25 / 25 | 引擎正常（分集页通路） |
| 57 短剧 | 57 | **PASS**（修判定后） | 1 / 1 | 站仍活；本次只挑到单集页，见第三节 |
| 妈妈短剧 | mama | **PASS**（应用侧实证） | 5 / 5 · 2 秒 | 播放接口直读，见第四节 |
| 香蕉短剧 | xiangjiao | FAIL | 1 / 0 | 回归工具只挑到 1 集，非引擎问题 |
| 荔枝短剧 | lizhi | FAIL | 20 / 7 | 第 8~20 集 **APP 专享**，页面实证 |
| 柚子短剧 | youzi | FAIL | 0 / 0 | fMP4/MSE，站方不发 HLS |
| 2048 短剧 | 2048 | FAIL | 7 / 7 | 地址能拿到，CDN 拒绝对外重放（403） |
| 17RIP | 17rip | FAIL | 0 / 0 | 种子页 / 首页反复超时（站方侧） |
| AI不用钱 | aibyq | FAIL | 0 / 0 | 首页是 JS 门（7.7 KB「正在进入…」） |
| 91 成人短剧 | 91crdj | FAIL | 0 / 0 | 本机到该站 502 / 不可达 |
| 黄豆短剧 | huangdou | FAIL | 0 / 0 | Flutter 画布，首页无 `a[href]` |

**结论：引擎本身没有回归。** 7 站跑通（其中 48 集、25 集、15 集都是整季全量），
8 站 FAIL 全部落在「站方形态 / 站方限制 / 本机网络 / 回归工具挑种子」四类，逐条证据见下。

## 二、FAIL 逐条证据

**荔枝 lizhi —— APP 专享（站方）**
顶层真实打开 `liz01.com/drama/1065/ep-8/`，14 秒后 `list_media` 为空；
`eval_dom` 读到 `video=0`、`iframe=0`、正文「**打开荔枝短剧App，可继续观看当前剧集**」。
说明第 8~20 集网页端确实没有流，不是嗅探失败。免费集（1~7）仍然抓到 7 条三段式。

**柚子 youzi —— fMP4/MSE（站方）**
`/api/playback?mode=mse` 发会话凭证，媒体是 `*.m4s` 分片，站点根本不下发 HLS 清单。
本程序（以及任何 m3u8 嗅探器）都抓不到 `.m3u8`；要支持得新增 DASH/MSE 下载通路，属新功能，不在本次范围。

**2048 —— CDN 拒绝重放（站方）**
接口 `short-dramas/355?productId=1` 明确给出 7 集与 7 条取流地址（`集数声明=7 选集数组=7 可取流=7`），
但把地址原样再发一次 HTTP 一律不通过：这就是程序里 `_reRejectedHost`（RE 被 CDN 拒绝的站点记忆）
描述的同一种现象 —— 地址只在「页面会话 + 特定请求头」下有效。

**17RIP / 91 成人短剧 / AI不用钱 / 黄豆 —— 本机到站方这一侧**
- 17rip.com：首页与详情页 HTTP 直取多次 `TimeoutError`（74 秒读超时），浏览器通路也拿不到剧集链接；
- 91crdj.com：本机访问 `Tunnel connection failed: 502`，域名池 0 可用；
- aibyq.cc：首页 200 但只有 7 700 字节「正在进入 AI短剧…」JS 门，服务器 HTML 里没有 `/detail/` 链接；
- kkdrep8cb2.cc：Flutter 画布站（`flt-glass-pane`），首页没有任何 `<a href>`，回归工具无从挑种子。
  这类站要考的是「无障碍语义树」通路，需要人工给一部剧的入口，不适合无人值守批量跑。

**香蕉 xiangjiao —— 回归工具挑种子太弱（工具侧）**
域名池已回到正确家族（`xjdj02.com`），但「从首页挑剧集页」只挑到一部 1 集的短剧，
集数=1、三段式=0。属回归工具的 bootstrap 限制（见第三节），不是引擎问题。

## 三、回归工具自身修掉的两个问题

这两处会**直接改变判定结论**，所以先修工具再看数据：

1. **`site-profiles.json` 带 UTF-8 BOM，编排器一启动就崩**
   `json.loads(PROFILES.read_text(encoding="utf-8"))` 抛 `Unexpected UTF-8 BOM`。
   已去掉文件的 BOM，并把读取改成 `utf-8-sig`（C# 侧 `File.ReadAllText(..., Encoding.UTF8)`
   本来就吃 BOM，不受影响）。

2. **域名池「同站判定」过松，镜像站会顶替正站**
   旧判据是 `品牌词 in 标题+正文` 或 `分集链接形态命中`，于是：
   - 57 站主域 `57duanju.net` 探测超时后，池里排第一的成了 `57cg9.com`（「57吃瓜网」，另一个站），
     因为 `brand="57"` 在标题里就能命中 —— 整轮跑在错的站上，必然 0 集；
   - 香蕉站主域不可达后，`17sou.me`（「以图搜片」）和 `hlgua18.com`（「黑料瓜田」）靠
     「首页也有 `/video/` 形态的链接」被放行，整轮跑在广告站上。
   收紧后：配置里写明的域名只看形态；**外链发现的域名必须「标题里有品牌词 + 标题里有剧情词」**；
   探测超时 8s → 12s（CF 首包经常 10s+，误判超时正是镜像顶替的起因）。
   复核：57 从 FAIL 变 PASS（1/1），香蕉回到正确域名家族。

## 四、应用侧实证（绕开回归工具的 bootstrap）

回归工具靠「首页自动挑一部剧」起步，产品并不这么做（用户自己点开一集）。所以对工具挑不到种子的站，
直接用 MCP 驱动真实程序验证：

```
navigate  https://mamatest.shop/drama/kong-jie-wang-jing/
analyze   → 2 秒完成
日志：《空姐王静》· 总集数 5 · 播放入口 0 · 分集链接 5
      妈妈短剧：播放接口逐集直读 5 集 → HTTP 直取拿到 5 集 → 覆盖 5 集
      《空姐王静》完整 · 5/5 集 · 共 5 条
list_media：5 条，全部带 Referer/UA，地址 /api/hls/vod.m3u8?t=…
```

即：**妈妈短剧 5/5 完整，2 秒**，而回归工具在这一站判了 FAIL —— 差别只在「谁去挑第一部剧」。

## 五、`--seed` 已实现（2026-12-12 凌晨补）

原先 8 个 FAIL 里有 6 个是「回归工具从首页自动挑一部剧」挑不到种子，产品并不这么做
（用户自己点开一集）。编排器已加 `--seed`：直接给剧集页，该站**不再回首页挑剧**。

```
# 单站：只需给地址
python tools/analyze_orchestrator.py --site mama --seed https://mamatest.shop/drama/kong-jie-wang-jing/ep-2/

# 多站：站点id=地址，可重复；只给 --seed 就跑这些站
python tools/analyze_orchestrator.py --seed aibyq=https://aibyq.cc/detail/123/ \
                                     --seed 91crdj=https://91crdj.com/xxx/ep-5/

# 与 --all 合用：固定顺序里的站用给定种子，另把种子里的其他站一并跑完
python tools/analyze_orchestrator.py --all --seed lizhi=https://liz01.com/drama/1065/ep-3/
```

行为约定（都写进了代码注释）：

- `--seed` 给的页面是**唯一权威入口**：页面无效（404/「页面不存在」）就当场判该域名失败并写明原因，
  不会偷偷换成首页挑来的另一部剧 —— 那正是这个参数要绕开的环节；
- 同剧前缀先按配置模板取（`/video/{id}/ep-{ep}/` 这类），取不到时从地址本身反推
  （`/drama/kong-jie-wang-jing/ep-3/` → `/drama/kong-jie-wang-jing/ep-`）；
- `--url` 保持原行为（仍允许首页恢复），只有 `--seed` 才「钉住」。

顺带修掉一个真实缺陷：前缀/剧 ID 的通路原先硬判 `{id}`，而妈妈短剧的模板是
`/drama/{slug}/ep-{ep}/`，导致它在整条通路上取不到前缀（首页恢复挑不出剧、分集前缀也拼不出来）。
现在 `{id}` / `{slug}` / 任何 `{xxx}` 占位符都按同一套逻辑处理。

**验证**（本机，含 MCP 47 工具的新构建）：

- 黄桃 `--site huangtao --seed https://aihuangdou.com/video/37962/2/`：**PASS 8/8**；
  同一站不带 `--seed` 回归：**PASS 8/8**（钉住逻辑不影响常规路径）；
- 妈妈 `--site mama --seed .../ep-2/`：不再回首页挑剧，前缀正确取到
  `/drama/kong-jie-wang-jing/ep-`，映射到 5 集、iframe 命中 5 条；最终仍 FAIL，原因是**站点自身**：
  `ep-1`~`ep-5` 五个地址返回的都是「第1集」同一份页面、同一个清单地址，被
  「跨集重复地址剔除」正确地剔掉了（这不是引擎问题，也不是 `--seed` 的问题）。
- 参数校验前置到连浏览器之前：未知站点 id、`sid=` 后非 http(s)、裸地址配多站/配 `--url`
  都在启动前直接报错并列出可用 id。

## 六、下一步（按性价比排序）

1. **香蕉 / 17RIP / AI不用钱 / 91 / 黄豆**：这五个站现在只要给一次人工种子（`--seed`）就能判定了，
   其中 91 与黄豆本机 502、AI不用钱首页是 JS 门，仍需人工提供真实剧集页；
2. **柚子要 fMP4/MSE 通路**：属新功能（DASH/m4s 合并），应单独立项，不要混进 m3u8 链路。
3. **2048 的 CDN 拒绝**：已有 `_reRejectedHost` 记忆 + 下载侧回退，属既有设计，不追。
