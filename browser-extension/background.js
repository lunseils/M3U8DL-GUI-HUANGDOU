// M3U8DL 推送器 — 后台
//
// 三条来源，按「准 → 快 → 兜底」排：
//   1) config/ 里的油猴脚本：按「站名 / 域名」匹配到对应脚本，注入页面 → 点它的「开始」→
//      读它画出来的结果行。站点规则只存在脚本里一份，插件不再复制第二份；
//   2) webRequest：浏览器真正发出去的请求，Referer / UA / Cookie / x-cdn-auth 最全；
//   3) 页面内 Hook：接口响应体 / 页面变量里的地址（webRequest 看不见响应体）。
//
// 为什么插件不再自己爬：每个站的选集结构、去广告、Referer、加密下发的地址都不一样，
// 脚本作者已经把这些写死了；插件再写一份，只会在站点改版时两套规则打架。

// 纯函数：流地址归一 / 判重（Node 里也能 require 做单测）
importScripts('sniff.js');

// 端口写死：插件侧不再提供「本机端口」设置，也不读 storage 里的 portBase。
// 程序侧 BridgeServer.DefaultPort 也是 18923，两边一个常量对齐。
// PORT_SPAN 只是「程序自己会往后顺延」时的探测范围，不是可配置项 ——
// 18923 被别的程序占着时，程序挪到 18924，插件得跟着试过去才连得上。
const DEFAULT_PORT = 18923;
const PORT_SPAN = 10;
const MAX_PER_TAB = 40;
// 脚本/批量行的配额不能跟嗅探行共用 40：一部剧 56 集就得留 56 条。
// 一集一条，600 条已经能装下任何一部短剧，同时也不至于把 session 存储撑爆。
const MAX_SCRIPT_PER_TAB = 600;
const MAX_TABS = 20;
const MAX_EP_PER_RUN = 3000;   // 集号上限：防着把时间戳之类的数字当成集号
const MEDIA_TYPES = ['main_frame', 'sub_frame', 'xmlhttprequest', 'media', 'other'];

/**
 * gmFetch（替注入脚本发跨域请求）的防线。
 *
 * 这个接口等于一个「带登录态的任意 GET/POST 代理」：host_permissions 是 <all_urls>，
 * 且默认 credentials:'include'。而请求是从页面 world 发起的（bridge.js 转发 postMessage），
 * 页面自己也能伪造同一条消息 —— 不设限的话，任意网页都能借扩展去读别的站的带 Cookie 内容，
 * 或者扫内网 / 打本机 127.0.0.1 上的服务（包括本程序自己的 18923 端口）。
 *
 * 所以只放行两类：**已经由我们注入过脚本的标签页** + **公网 http(s) 地址**。
 * 局域网地址不在短剧脚本的需求范围内，一律拒绝。
 */
const PRIVATE_HOST_RE = new RegExp(
  '^(?:localhost|127\\.|0\\.|10\\.|192\\.168\\.|169\\.254\\.|' +
  '172\\.(?:1[6-9]|2\\d|3[01])\\.|\\[?::1\\]?$|\\[?f[cd][0-9a-f]{2}:)', 'i');
const MAX_PROXY_BODY = 8 * 1024 * 1024;   // 8MB：m3u8 / JSON / HTML 都够，超出直接中止
/** tabId -> { title, pageUrl, items: [ { url, kind, referer, ua, cookie, origin, cdnAuth, ts } ] } */
const book = new Map();

/**
 * 「自动获取」开着没有 —— 记在 book 的条目上（`entry.armed`），不单独放内存。
 *
 * 默认关。打开弹窗不等于开始抓 —— 浏览器的每个标签页都在放视频，插件替你全记下来，
 * 用户看到的就是「我什么都没点，列表里怎么有东西」。现在只有点了按钮，这一页的
 * m3u8 才进列表；页面刷新（新文档）自动回到关闭，换一集要再点一次。
 *
 * 放在 entry 里是因为 MV3 的 service worker 会被回收：存内存 Map 的话，抓着一半
 * 后台一睡，醒来就忘了自己开着，用户以为在抓、其实一条都没进来。book 跟着
 * storage.session 落盘，重启也还在。
 */
function armedOf(tabId) {
  const e = book.get(tabId);
  return !!(e && e.armed);
}

/**
 * 这一页现在允许把地址写进列表吗。
 *
 * 只有两种情形算「用户授权过」：
 *   ① 弹窗里点过「自动获取」；
 *   ② 点过「运行脚本抓取」并且脚本还在跑（脚本结果是用户主动要的，不该被开关拦住）。
 * 其余一律不写 —— 这是所有入库路径的最后一道门禁，`upsert` 开头就查它。
 */
function collectAllowed(tabId) {
  if (armedOf(tabId)) return true;
  return !!(drive && drive.running && drive.tabId === tabId);
}

/**
 * tabId -> [rec]：没开「自动获取」时先攒着的流。
 *
 * 点按钮那一刻页面往往已经在播了 —— 只从「此刻起」开始听，会一条也抓不到。
 * 所以关着的时候仍然接 webRequest（它本来就在跑，不额外开销），只是不进列表，
 * 只留最近 20 条（带完整请求头，比事后猜的准），点开时一次性补进去。
 *
 * 不落盘：这批只是「点开瞬间的补偿」，丢了还有页面资源扫描兜底（scanLoadedMedia），
 * 写进 storage 反而会把整本记录撑大。
 */
const preArm = new Map();
const PRE_ARM_MAX = 20;

/**
 * tabId -> { file, host }：用户手动指定的脚本（弹窗下拉）。
 *
 * 只对「当前这个站」有效：host 一变就作废。在 A 站手选了脚本、跳去 B 站还用它，
 * 会把别的剧的规则套上去 —— 比认不出来更糟。查不到就按站名 / 域名自动匹配。
 */
const scriptPick = new Map();

function hostOfUrl(u) {
  try { return new URL(u).host; } catch (_) { return ''; }
}

/** 当前标签页手动指定的脚本文件名；没指定返回 ''。 */
function pickedFileOf(tabId) {
  const v = scriptPick.get(tabId);
  return v && v.file ? v.file : '';
}

function setPickedFile(tabId, file, url) {
  const f = String(file || '');
  if (!f || f === 'auto') { scriptPick.delete(tabId); return; }
  scriptPick.set(tabId, { file: f, host: hostOfUrl(url || '') });
}

let flushTimer = null;

/**
 * 页面版本号：每次「换页/刷新」+1。
 * 弹窗拿它判断「页面是不是换过了」——换过就整页重置再重扫，
 * 不用靠猜列表为什么突然变了。
 */
const tabRev = new Map();
function bumpRev(tabId) { tabRev.set(tabId, (tabRev.get(tabId) || 0) + 1); }

/** 这页上一个文档的痕迹该清到什么程度 —— 见 pruneForNavigation。 */
function resetTab(tabId, newUrl) {
  pruneForNavigation(tabId, newUrl);
  // 新的文档：上一页「哪些集已经推过」的记录跟着作废（刷新就是用户想重来一遍）
  pushedEpByTab.delete(tabId);
  preArm.delete(tabId);
  // 「自动获取」是**对某一个文档**的授权，不是对这个标签页的长期开关。
  // 刷新、在地址栏打开新地址、点链接跳走，都是新文档 —— 一律回到关闭，
  // 用户重新点一次。以前这里故意不清，结果就是「刷新一下列表自己又长出来了」。
  // SPA 换集不触发这个回调（不加载新文档），那种情况保持开启，用户不用每集点一次。
  const entry = book.get(tabId);
  if (entry) {
    // 新文档里脚本面板没了，「注入过脚本」这个标记也必须跟着失效 ——
    // 它同时是 gmFetch（跨域代理）的准入条件，留着就等于给新页面开了个代理口子。
    entry.hasPanel = false;
    entry.scriptFile = '';
  }
  if (entry && entry.armed) {
    entry.armed = false;
    scheduleFlush();
  }
}

function sameDocUrl(a, b) {
  try {
    const x = new URL(a);
    const y = new URL(b);
    return x.origin === y.origin && x.pathname === y.pathname && x.search === y.search;
  } catch (_) { return false; }
}

// ---------------------------------------------------------------- 存储

function sessionArea() {
  return chrome.storage.session || chrome.storage.local;
}

/** 本页最近一次脚本收尾摘要：SW 回收后弹窗靠它还原完成态。 */
const LAST_RUN_KEY = 'lastScriptRun';

async function restore() {
  try {
    const got = await sessionArea().get(['book', 'panelOwner', 'panelTainted']);
    // 面板归属（哪个文档、哪一代路由）跟着一起恢复：MV3 的 service worker 随时会被回收，
    // 存在内存里的话「换剧后不点开始」这条判定就只剩运气。
    const ow = got && got.panelOwner;
    if (ow && typeof ow === 'object') {
      for (const [k, v] of Object.entries(ow)) {
        const id = Number(k);
        if (Number.isFinite(id) && v && typeof v.doc === 'string' && Number.isFinite(Number(v.gen))) {
          panelOwner.set(id, { doc: v.doc, gen: Number(v.gen), href: String(v.href || '') });
        }
      }
    }
    const tp = got && got.panelTainted;
    if (Array.isArray(tp)) for (const k of tp) { if (Number.isFinite(Number(k))) panelTainted.add(Number(k)); }

    const raw = got && got.book;
    if (!raw || typeof raw !== 'object') return;
    for (const [k, v] of Object.entries(raw)) {
      const tabId = Number(k);
      if (!Number.isFinite(tabId) || !v || !Array.isArray(v.items)) continue;
      // 内存里已经有这一页的记录（用户刚点了按钮、或 webRequest 已经建过条目）：
      // 以内存为准，别拿落盘前的旧快照盖掉 —— 否则刚点开的开关会被恢复动作关掉。
      if (book.has(tabId)) continue;
      // hidden 存的是流指纹数组；旧版本可能写成了对象，统一成数组
      if (!Array.isArray(v.hidden)) v.hidden = v.hidden && typeof v.hidden === 'object' ? Object.keys(v.hidden) : [];
      // 「自动获取」不跨进程继承：浏览器重启、扩展重载、service worker 被回收后恢复出来的
      // 记录一律按关闭处理。授权是「此刻、这一页、我点了」，不是一个会自己复活的开关；
      // 否则用户关掉浏览器再打开，什么都没点，列表就会自己往里长。
      v.armed = false;
      book.set(tabId, v);
    }
  } catch (_) { /* 读不到就当空的 */ }
}

function scheduleFlush() {
  if (flushTimer) return;
  flushTimer = setTimeout(async () => {
    flushTimer = null;
    const out = {};
    for (const [tabId, v] of book) out[tabId] = v;
    const owner = {};
    for (const [tabId, v] of panelOwner) owner[tabId] = v;
    try {
      await sessionArea().set({ book: out, panelOwner: owner, panelTainted: [...panelTainted] });
    } catch (_) { }
  }, 800);
}

// ---------------------------------------------------------------- 工具

function headerOf(headers, name) {
  if (!Array.isArray(headers)) return '';
  const hit = headers.find(h => h.name && h.name.toLowerCase() === name);
  return hit ? String(hit.value || '') : '';
}

/** 只认播放列表；.ts/.m4s 分片与普通 mp4 一律不碰（几千条会把 UI 冲爆）。 */
function classify(url) {
  if (!url) return null;
  const u = String(url).split('#')[0];
  if (/\.m3u8(?:$|[?#])/i.test(u)) return 'm3u8';
  if (/\.mpd(?:$|[?#])/i.test(u)) return 'mpd';
  if (/[?&](?:format|type)=m3u8\b/i.test(u)) return 'm3u8';
  return null;
}

/** 页面标题清洗成文件名友好的一段（去掉站点尾巴与非法字符）。 */
function cleanTitle(title, pageUrl) {
  let s = String(title || '').trim();
  // 只清「- 在线观看」「_高清」这类营销尾巴；「- 第01集」要留着，那是集号
  s = s.replace(/\s*[-_|]\s*(?:在线观看|免费观看|在线播放|高清完整版|HD|完整版)\s*$/i, '');
  s = s.replace(/[<>:"/\\|?*\x00-\x1F]/g, ' ').replace(/\s+/g, ' ').trim();
  if (!s) {
    try { s = new URL(pageUrl).hostname.replace(/^www\./, ''); } catch (_) { s = 'video'; }
  }
  return s.slice(0, 80);
}

function tabTitle(tabId) {
  const entry = book.get(tabId);
  if (entry && entry.title) return entry.title;
  return '';
}

/** 拿 Cookie：请求头里有就用它（就是浏览器真正发的那份），否则按域名捞一次。 */
async function cookieFor(url, fromHeader) {
  if (fromHeader) return fromHeader;
  try {
    const list = await chrome.cookies.getAll({ url });
    return list.map(c => `${c.name}=${c.value}`).join('; ');
  } catch (_) {
    return '';
  }
}

/**
 * 推送那一刻重新捞一遍 Cookie，再和抓包快照合并。
 *
 * 有些站的播放凭证是**短时 Cookie**（开播接口下发，几分钟就过期）。快照是抓包/抓取
 * 那一刻的，用户隔几分钟才点「推送到程序」时早就废了 —— 推过去的任务必然 403。
 * 所以以现捞的为准；快照里独有的（分区 Cookie 之类的边角情况）按名字补在后面。
 */
async function cookieNow(url, snapshot) {
  let live = '';
  try {
    const list = await chrome.cookies.getAll({ url });
    live = list.map(c => `${c.name}=${c.value}`).join('; ');
  } catch (_) { live = ''; }

  const snap = String(snapshot || '').trim();
  if (!live) return snap;
  if (!snap) return live;

  const has = new Set(live.split(';').map(s => s.split('=')[0].trim()));
  const extra = snap.split(';')
    .map(s => s.trim())
    .filter(s => s && !has.has(s.split('=')[0].trim()));
  return extra.length ? `${live}; ${extra.join('; ')}` : live;
}

/**
 * 新条目的名字；同指纹已存在时返回空串（交给 upsert 保留旧名）。
 *
 * 命名格式跟脚本一致：`剧名 第01集`（脚本的 `title-ep`）。
 * 以前是「页面标题」或「页面标题 2」，于是同一集在列表里可能叫
 * `琼明神女录 第01集`（脚本给的）和 `琼明神女录 第01集 - 57吃瓜·短剧频道 2`（页面嗅到的）
 * —— 用户看到的就是「名字跟脚本不一致」。
 */
function nameFor(entry, url, title) {
  const sig = signature(url);
  if (entry && entry.items.some(x => (x.sig || signature(x.url)) === sig)) return '';
  const idx = entry ? entry.items.length : 0;
  const raw = String(title || '').replace(/\s+/g, ' ').trim();

  // 标题里带集号：把「第 N 集」之后的站名尾巴切掉，再按脚本的补零格式拼回去
  const ep = epOfName(raw);
  if (ep > 0) {
    const m = raw.match(/第\s*0*\d{1,4}\s*[集话話期]/);
    const base = m ? raw.slice(0, m.index).replace(/[\s\-_·,，。.、:：]+$/, '').trim() : '';
    return base ? `${base} 第${padEp(ep)}集` : `第${padEp(ep)}集`;
  }
  if (raw) return idx === 0 ? raw : `${raw} ${idx + 1}`;
  return 'video';
}

/**
 * 入库，顺手去重。
 *
 * 「去重」在这里做而不是在界面上做：同一个流每次刷新都会换 token，指纹（signature）却一样，
 * 所以同指纹的后来者只是把前一条原地更新（token、Cookie、请求头都以最新那份为准），
 * 列表长度不会涨。用户永远看不到重复项，也就不需要「重复 3 条」这种提示。
 */
function upsert(tabId, rec) {
  // 最后一道门禁：没点「自动获取」、也没在跑脚本时，任何路径都不许写进列表。
  // 上面几个入口各自判过一次，但入口是会增加的（页面 Hook、扫已加载资源、恢复后的补录…），
  // 漏一个就是「我什么都没点，列表里怎么有东西」。收口在这里，以后加路径不会再漏。
  if (!collectAllowed(tabId)) return;

  let entry = book.get(tabId);
  if (!entry) {
    entry = { title: '', pageUrl: '', items: [] };
    book.set(tabId, entry);
  }
  rec.sig = signature(rec.url);
  // 用户手动删掉的流：同一个指纹再被嗅到也不许回来（刷新页面时整页清空会连 hidden 一起清）
  if (entry.hidden && entry.hidden.includes(rec.sig)) return;
  const i = entry.items.findIndex(x => (x.sig || signature(x.url)) === rec.sig);
  if (i >= 0) {
    const old = entry.items[i];
    entry.items[i] = Object.assign({}, old, rec, {
      // 名字跟着旧的那份走：后来者往往是「同一集第二个码率」，
      // 用它的序号命名会变成「剧名 2」，看着像两集。
      // 例外是一键抓取抓回来的行 —— 它的名字是「剧名 第01集」，比页面嗅到的那条
      // （往往是整串页面标题）更有用，合并时反过来由它说话。
      name: (rec.fromBatch || rec.fromScript) ? (rec.name || old.name) : (old.name || rec.name),
      firstTs: old.firstTs || old.ts || rec.ts,
      // 集号同理：这一次判不出来（没有模板、地址里也没集号）不该抹掉上次判出来的
      ep: Number(rec.ep) || Number(old.ep) || 0,
    });
  } else {
    rec.firstTs = rec.ts;
    // 同一集的另一条「同套流」不再新增一行：正片会先后请求主列表 `…/master.m3u8`
    // 和它里面的码率变体 `…/1080/index.m3u8`，对一集一条的短剧来说这是同一个东西。
    // 不合并的话，列表里就是「剧名 第01集」两行，推过去就是两条同名任务。
    const epNew = Number(rec.ep) || 0;
    const j = epNew > 0
      ? entry.items.findIndex(x => Number(x.ep) === epNew && sameStreamSet(x.url, rec.url))
      : -1;
    if (j < 0) {
      entry.items.unshift(rec);
    } else {
      const old = entry.items[j];
      // 留主列表：它带全部码率；两条都不是主列表就留原来那条
      const keepNew = isMasterPlaylist(rec.url) && !isMasterPlaylist(old.url);
      entry.items[j] = Object.assign({}, old, keepNew ? rec : {}, {
        // 名字仍按「脚本/批量 > 页面嗅探」的优先级，跟同指纹合并时保持一致
        name: (rec.fromBatch || rec.fromScript) ? (rec.name || old.name) : (old.name || rec.name),
        url: keepNew ? rec.url : old.url,
        sig: keepNew ? rec.sig : (old.sig || signature(old.url)),
        referer: keepNew ? rec.referer : (old.referer || rec.referer),
        cookie: keepNew ? rec.cookie : (old.cookie || rec.cookie),
        req: keepNew ? rec.req : (old.req || rec.req),
        firstTs: old.firstTs || old.ts || rec.ts,
        ep: epNew,
      });
    }
  }
  // 裁剪按来源分开算：脚本行给 600 条配额，嗅探行仍是 40 条（详见 sniff.js trimTabItems）
  entry.items = trimTabItems(entry.items, MAX_PER_TAB, MAX_SCRIPT_PER_TAB);
  // 标签页太多时丢最旧的，避免 session 存储无限涨
  if (book.size > MAX_TABS) {
    const oldest = [...book.entries()].sort((a, b) => (b[1].items[0]?.ts || 0) - (a[1].items[0]?.ts || 0));
    for (const [id] of oldest.slice(MAX_TABS)) book.delete(id);
  }
  scheduleFlush();
}

// ---------------------------------------------------------------- 集号归属

/**
 * 这条流属于第几集 —— 按「它是在哪个页面地址上发生的」判断。
 *
 * 有模板就用模板（最准：`/video/17409/ep-3/` 里的 3，即使页面地址里还有别的数字），
 * 没有模板就退回通用集号识别（epFromUrl，`/ep-3/`、`/play/xxx/3` 这类）。
 * 判定不出来就返回 0，界面上不标集号，而不是标一个错的。
 */
function epOfUrl(url, template) {
  const s = String(url || '');
  if (!s) return 0;
  const tpl = String(template || '');
  if (tpl.includes('{ep}')) {
    const parts = tpl.split('{ep}');
    const esc = p => p.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
    let pat = '';
    for (let i = 0; i < parts.length; i++) {
      pat += esc(parts[i]);
      if (i < parts.length - 1) pat += '(\\d{1,4})';
    }
    const m = s.match(new RegExp(pat));
    if (m) {
      const n = Number(m[1]);
      if (n >= 1 && n <= MAX_EP_PER_RUN) return n;
    }
  }
  try {
    const hit = epFromUrl(s);
    if (hit >= 1) return hit;
  } catch (_) { }
  return 0;
}

/**
 * 从地址里猜集号（不再依赖适配器的模板）。
 *
 * 短剧站的集页地址就那几种形状：`/ep-3/`、`/ep3.html`、`/play/xxx/3`、`/3.html`。
 * 猜不到就返回 0 —— 界面上宁可不标「第几集」，也不能标错。
 */
function epFromUrl(u) {
  let url;
  try { url = new URL(String(u || ''), 'https://x.invalid/'); } catch (_) { return 0; }
  const p = url.pathname;
  const m = p.match(/(?:ep|episode|ji|drama)[-_/]?(\d{1,4})(?:[/._-]|$)/i)
    || p.match(/\/(\d{1,4})(?:[/._-]|$)/);
  const n = m ? Number(m[1]) : 0;
  return n >= 1 && n <= MAX_EP_PER_RUN ? n : 0;
}

/** 脚本给的行自带「第 N 集」时，比从地址猜更准。 */
function epOfName(name) {
  const s = String(name || '');
  // 「更新至第 20 集」「共 80 集」这类是在说总进度，不是当前这一集 —— 照它标会标错
  if (/更新至|更新到|全\s*\d+\s*[集话]|共\s*\d+\s*[集话]/.test(s)) return 0;
  const m = s.match(/第\s*0*(\d{1,4})\s*[集话話期]/);
  const n = m ? Number(m[1]) : 0;
  return n >= 1 && n <= MAX_EP_PER_RUN ? n : 0;
}

/**
 * 这一页属于哪部剧：模板里 `{ep}` 之前的那一段就是「剧集前缀」。
 *
 * 用途只有一个 —— 换剧时要整页清空，换集时不能。前缀一样就是同一部剧，
 * 前缀不同（`/video/17409/ep-` vs `/video/999/ep-`）就是换剧了，旧列表不能留着。
 */
function seriesKeyOf(url, template) {
  const tpl = String(template || '');
  // 模板本身就以 {ep} 结尾：前缀就是剧集键
  if (tpl.includes('{ep}')) return tpl.slice(0, tpl.indexOf('{ep}') + 4);
  try {
    const u = new URL(String(url || ''));
    const n = epFromUrl(u.href);
    // 地址里根本读不出集号（`/events/8f3c2a` 这种 id 式集页）→ 拼不出模板。
    // 这时必须返回空串：拿 pathname 当键的话，每换一集键都不一样，
    // 调用方就会把上一集刚抓到的条目当成「换剧」整页删掉。
    if (!n) return '';
    // 把路径里「第 n 集」那一段换成 {ep}：同一部剧的前缀就一致了
    const parts = u.pathname.split('/');
    for (let i = parts.length - 1; i >= 0; i--) {
      const seg = parts[i];
      const core = String(seg).replace(/\.[a-z0-9]+$/i, '').replace(/^(?:ep|episode|ji|drama)[-_]?/i, '');
      if (Number(core) === n) {
        parts[i] = '{ep}';
        return u.origin + parts.slice(0, i + 1).join('/');
      }
    }
    return '';
  } catch (_) { return ''; }
}

/** 站点身份：去掉 www 再比，`57cg9.com` 与 `www.57cg9.com` 是同一个站。 */
function siteKeyOf(url) {
  return hostOfUrl(url).toLowerCase().replace(/^www\./, '');
}

/**
 * 页面开始加载新文档（刷新 / 点选集 / 跳转）后的清理。
 *
 * 以前是「整页清空」，代价是用户点开第 2 集，第 1 集的地址就没了 —— 想攒着一起推根本攒不起来。
 * 现在按集归属清理：
 *   - 换剧（前缀对不上）→ 整页清空，回到「这是一页新内容」；
 *   - 同一部剧换集 → 只清掉「这一集」旧的嗅探条目（刷新同一集仍然从头来，token 换了不会留两条），
 *     别的集、以及「一键抓取」抓回来的行都留着 —— 列表是攒出来的，不是每页刷一次。
 */
function pruneForNavigation(tabId, newUrl) {
  bumpRev(tabId);
  const entry = book.get(tabId);
  if (!entry) return;

  const next = String(newUrl || '');
  if (!next) return;

  // 换站才是换内容：同站内点选集、刷新、前进后退都属于「同一部剧的浏览过程」，
  // 已经攒下的条目必须留着 —— 用户就是靠一集一集点，把整部剧攒齐的。
  if (entry.pageUrl && siteKeyOf(next) !== siteKeyOf(entry.pageUrl)) {
    book.delete(tabId);
    scheduleFlush();
    return;
  }

  // 同站换剧：只有两边都能拼出带 {ep} 的集页模板、且前缀不同，才敢断定是另一部剧。
  // 拼不出模板（集页地址里没有集号）时一律当作「同一部剧的下一页」，
  // 宁可多留几条也不清 —— 清掉的正是用户刚点出来的那一集。
  const prevKey = seriesKeyOf(entry.pageUrl, entry.template);
  const nextKey = seriesKeyOf(next, entry.template);
  if (prevKey && nextKey && prevKey !== nextKey && prevKey.includes('{ep}') && nextKey.includes('{ep}')) {
    book.delete(tabId);
    scheduleFlush();
    return;
  }

  const cur = epOfUrl(next, entry.template);
  if (cur) {
    // 进到某一集时，把「这一集」的手动删除记录解封：刷新同一集等于重新识别这一页，
    // 之前删掉的流该有机会回来（别的集的删除记录留着，不被这次导航带跑）。
    if (Array.isArray(entry.hidden) && entry.hidden.length && entry.hiddenEp) {
      const revive = entry.hidden.filter(s => Number(entry.hiddenEp[s]) === cur);
      if (revive.length) {
        entry.hidden = entry.hidden.filter(s => !revive.includes(s));
        for (const s of revive) delete entry.hiddenEp[s];
        scheduleFlush();
      }
    }
    const before = entry.items.length;
    entry.items = entry.items.filter(x => x.fromBatch || x.fromScript || Number(x.ep) !== cur);
    if (entry.items.length !== before) scheduleFlush();
  }
}



// ---------------------------------------------------------------- 嗅探

/**
 * 这些请求头不能原样交给下载器：
 *   · Host / Content-Length / Connection / Transfer-Encoding —— 由下载器按自己的连接生成，照抄会畸形；
 *   · Accept-Encoding —— 转发 br/zstd 后 RE 的 HttpClient 解不开清单；
 *   · Range / If-Range —— 会把整条流变成「只下第一段」；
 *   · If-None-Match / If-Modified-Since —— 命中 304 时清单/分片没有响应体。
 * 与程序侧 RequestText.NotForwardable 保持同一份名单。
 */
const REQ_DROP = /^(host|content-length|connection|keep-alive|proxy-connection|transfer-encoding|upgrade|te|trailer|http2-settings|priority|accept-encoding|range|if-range|if-none-match|if-modified-since|expect|cookie2)$/i;

/** 浏览器真正发出的请求头 → 「完整请求」的第三段（K: V 数组，推送时按 \n 拼成单行）。 */
function requestHeadersOf(list) {
  const out = [];
  for (const x of list || []) {
    const name = String(x.name || '');
    const low = name.toLowerCase();
    if (!name || low.startsWith(':') || REQ_DROP.test(low)) continue;
    const value = String(x.value == null ? '' : x.value).replace(/[\r\n]+/g, ' ').trim();
    if (!value || value.length > 2048) continue;
    out.push(`${name}: ${value}`);
    if (out.length >= 30) break;          // 极端站点会带几十个头，截断防止 storage 被单条撑爆
  }
  return out;
}

async function onBeforeSendHeaders(details) {
  const kind = classify(details.url);
  if (!kind) return;
  if (!MEDIA_TYPES.includes(details.type)) return;

  const h = details.requestHeaders || [];

  const pageUrl = details.initiator || details.documentUrl || '';
  const referer = headerOf(h, 'referer') || pageUrl;
  let origin = headerOf(h, 'origin');
  if (!origin) {
    try { origin = new URL(referer || pageUrl).origin; } catch (_) { origin = ''; }
  }

  const rec = {
    url: details.url,
    kind,
    // 完整请求：推给程序后由它拆成 RE 的 -H / yt-dlp 的 --add-headers + --cookies + --impersonate
    req: requestHeadersOf(h),
    referer,
    ua: headerOf(h, 'user-agent'),
    cookie: headerOf(h, 'cookie'),
    origin,
    cdnAuth: headerOf(h, 'x-cdn-auth'),
    ts: Date.now(),
  };

  // 没点「自动获取」：只压在暂存区，不进列表（连标题都不去查，省掉一次 tabs.get）
  if (!armedOf(details.tabId)) {
    stashPreArm(details.tabId, rec);
    return;
  }

  let title = tabTitle(details.tabId);
  if (!title && details.tabId >= 0) {
    try {
      const tab = await chrome.tabs.get(details.tabId);
      title = cleanTitle(tab.title, tab.url || pageUrl);
      const e = book.get(details.tabId);
      if (e) { e.title = title; e.pageUrl = tab.url || pageUrl; }
      else book.set(details.tabId, { title, pageUrl: tab.url || pageUrl, items: [] });
    } catch (_) { }
  }

  // 名称按「标题 + 同页序号」给，重名由程序侧自己加后缀。
  // 已存在的同指纹流不参与序号，否则「同一集的第二个码率」会把后面的条目挤成 3、4、5…
  const entry = book.get(details.tabId) || { title, pageUrl, items: [] };
  const nm = nameFor(entry, rec.url, title);
  if (nm) rec.name = nm;

  // 集号：这条流是在「哪一集」的页面上发出去的。判不出来就不标（0），
  // 界面上宁可不显示「第几集」，也不能标错 —— 标错比不标更误导人。
  // 先看页面标题里的「第 N 集」：`/events/<id>` 这类集页地址里根本没有集号，
  // 只有标题写着第几集；标题也没有才退回地址推断。
  rec.ep = epOfName(title) || epOfUrl(entry.pageUrl || referer || pageUrl, entry.template);

  upsert(details.tabId, rec);
}

chrome.webRequest.onBeforeSendHeaders.addListener(
  onBeforeSendHeaders,
  { urls: ['<all_urls>'], types: MEDIA_TYPES },
  ['requestHeaders', 'extraHeaders'],
);

// ---------------------------------------------------------------- 自动获取（按钮开关）

/** 未开启时的暂存：按流指纹去重，后来的覆盖前面的（请求头更全），只留最近 20 条。 */
function stashPreArm(tabId, rec) {
  if (tabId == null || tabId < 0) return;
  let list = preArm.get(tabId);
  if (!list) { list = []; preArm.set(tabId, list); }
  const sig = signature(rec.url);
  const i = list.findIndex(x => signature(x.url) === sig);
  if (i >= 0) list[i] = Object.assign({}, list[i], rec);
  else list.unshift(rec);
  if (list.length > PRE_ARM_MAX) list.length = PRE_ARM_MAX;
}

/** 拿（必要时建）这一页的条目，顺带把标题 / 地址刷成最新的。 */
async function ensureEntry(tabId) {
  let entry = book.get(tabId) || null;
  let tab = null;
  try { tab = await chrome.tabs.get(tabId); } catch (_) { }
  const pageUrl = (tab && tab.url) || (entry && entry.pageUrl) || '';
  const title = cleanTitle(tab && tab.title, pageUrl) || (entry && entry.title) || '';
  if (!entry) { entry = { title, pageUrl, items: [] }; book.set(tabId, entry); }
  else {
    if (title) entry.title = title;
    if (pageUrl) entry.pageUrl = pageUrl;
  }
  return entry;
}

/** 暂存的裸记录 → 能进列表的记录：补名字与集号（跟页面嗅探那条路径同一套规则）。 */
function recFromStash(entry, rec) {
  return Object.assign({}, rec, {
    name: nameFor(entry, rec.url, entry.title) || rec.name || entry.title || 'video',
    ep: epOfName(entry.title) || epOfUrl(entry.pageUrl || rec.referer || '', entry.template),
  });
}

/**
 * 扫页面里「已经加载过」的媒体地址。
 *
 * performance 的 resource 列表按 frame 分开记（allFrames 一次拿全），比 DOM 扫描全 ——
 * 短剧站的正片常在 iframe 里放，主文档的 video 标签是空的。只认 .m3u8 / .mpd，
 * 分片（.m4s / .ts）一律丢掉。
 */
async function scanLoadedMedia(tabId) {
  try {
    const res = await chrome.scripting.executeScript({
      target: { tabId, allFrames: true },
      world: 'MAIN',
      func: () => {
        const out = [];
        const push = u => {
          const s = String(u || '');
          if (!/^https?:/i.test(s)) return;
          if (!/\.(?:m3u8|mpd)(?:[?#]|$)/i.test(s)) return;
          out.push(s);
        };
        try {
          for (const e of performance.getEntriesByType('resource')) push(e.name);
        } catch (_) { }
        try {
          for (const v of document.querySelectorAll('video,audio,source')) {
            push(v.currentSrc);
            push(v.src);
          }
        } catch (_) { }
        return out;
      },
    });
    const seen = new Set();
    for (const f of res || []) {
      for (const u of (f && f.result) || []) if (u) seen.add(u);
    }
    return [...seen];
  } catch (_) {
    return [];      // chrome:// 、扩展页、被策略禁止注入的页面：静默跳过，不打断用户
  }
}

/** 把暂存区里这一页的流补进列表（带完整请求头的那批，先到的先入）。 */
function flushPreArm(tabId) {
  const list = preArm.get(tabId);
  if (!list || !list.length) return;
  preArm.delete(tabId);
  for (const rec of list.slice().reverse()) {
    const entry = book.get(tabId) || { title: '', pageUrl: rec.referer || '', items: [] };
    upsert(tabId, recFromStash(entry, rec));
  }
}

/**
 * service worker 醒来后补一次：恢复出来的记录可能已经是「自动获取开着」的。
 *
 * 重启前后那几条 m3u8 请求会因为 book 还没恢复而被当成「没开」压进暂存区 ——
 * 不补这一步，用户看着开关亮着，前几集却一条也没进来。
 */
function drainArmedPreArm() {
  for (const tabId of [...preArm.keys()]) {
    if (!armedOf(tabId)) continue;
    flushPreArm(tabId);
  }
  scheduleFlush();
}

/**
 * 开 / 关这一页的「自动获取」。
 *
 * 打开时做两件事：
 *   ① 把「没开的时候已经播过」的流从暂存区搬进列表（它们带着浏览器真的发出的请求头）；
 *   ② 再扫一遍页面已加载的资源 —— 暂存区只留 20 条，且 service worker 发的请求
 *      不一定按 tabId 归口。少了这一步，用户点按钮时页面早已播完，就会看到「0 条」。
 * 关掉只停止收集，**不清列表**：已经抓到的是用户的东西，清不清由「清空本页记录」决定。
 */
async function armTab(tabId, on) {
  if (!Number.isFinite(tabId) || tabId < 0) return { ok: false, error: '没有标签页' };

  if (!on) {
    const cur = book.get(tabId);
    if (cur) cur.armed = false;
    preArm.delete(tabId);
    scheduleFlush();
    return { ok: true, armed: false, added: 0 };
  }

  const entry = await ensureEntry(tabId);
  entry.armed = true;
  const before = (entry.items || []).length;

  flushPreArm(tabId);

  for (const url of await scanLoadedMedia(tabId)) {
    const e = book.get(tabId) || entry;
    let origin = '';
    try { origin = new URL(e.pageUrl).origin; } catch (_) { }
    upsert(tabId, recFromStash(e, {
      url,
      kind: classify(url),
      req: [],
      referer: e.pageUrl || '',
      ua: navigator.userAgent,
      cookie: '',
      origin,
      cdnAuth: '',
      ts: Date.now(),
    }));
  }

  const after = (book.get(tabId)?.items || []).length;
  scheduleFlush();
  bumpRev(tabId);                 // 弹窗不必等下一次 2s 轮询
  return { ok: true, armed: true, added: Math.max(0, after - before) };
}

// 页面刷新 / 换页：插件跟着同步
//
// status=loading 就是「这个文档重新开始加载了」——刷新、点链接都算。这时旧列表里的是
// 上一个文档的流，留着只会让人误以为「这页有好几条」，清掉重来。
chrome.tabs.onUpdated.addListener((tabId, info, tab) => {
  if (info.status === 'loading') {
    // 新文档 = 上一页注入的隐藏样式跟着没了，回到默认「藏起来」
    panelShown.delete(tabId);
    // 注意：SPA 的 pushState 也会带着 status=loading 走到这里（问了页面才知道，
    // 文档其实没换）。所以「面板归属」不能在这里清 —— 清了就等于放行上一页的残留行。
    // 真实换文档由页面代理的 doc 与记账对不上来识别，见 panelRowsStale。
    // 上一页的脚本运行状态也一并作废：面板都没了，数字留着只会骗人
    resetDrive(tabId);
    resetTab(tabId, info.url || tab.url || '');
  }

  const entry = book.get(tabId);
  if (!entry) return;
  if (info.title) entry.title = cleanTitle(info.title, tab.url || entry.pageUrl);
  if (info.url) {
    // 换站了：手动指定的脚本只属于原来那个站，跟着作废
    const f = scriptPick.get(tabId);
    if (f && f.host && hostOfUrl(info.url) !== f.host) scriptPick.delete(tabId);
    // SPA 换站/换剧不会重新加载文档（status 还是 complete，上面那一段不跑），
    // 但「当前页」确实变了：旧列表得按同一套规则清理，否则换到另一部剧之后，
    // 列表里留的还是上一部的集。正在跑脚本时不清理 —— 脚本可能自己就在换集。
    if (entry.pageUrl && !sameDocUrl(entry.pageUrl, info.url)) {
      if (drive && drive.running && drive.tabId === tabId) bumpRev(tabId);
      else pruneForNavigation(tabId, info.url);   // 内部会 bumpRev
    }
    // prune 可能整条记录删掉了，后面的写入要落到「当下还在的那一条」上
    const cur = book.get(tabId);
    if (cur) cur.pageUrl = info.url;
  }
  scheduleFlush();
});

chrome.tabs.onRemoved.addListener(tabId => {
  tabRev.delete(tabId);
  scriptPick.delete(tabId);
  panelShown.delete(tabId);
  pushedEpByTab.delete(tabId);
  panelOwner.delete(tabId);
  panelTainted.delete(tabId);
  preArm.delete(tabId);
  if (drive && drive.tabId === tabId) { drive = null; driveStopTimer(); }
  if (book.delete(tabId)) scheduleFlush();
});

// ---------------------------------------------------------------- 推送

/**
 * 任务行：name#url#完整请求（三段式）。
 *
 * 第三段是一串 `Key: Value`，用**字面量** `\n` 连接 —— 一条任务必须只占一行，
 * 否则粘贴 / 拖放时会被按行切开，程序只能看到「名字#地址#」和一地解析不了的请求头。
 * 程序侧 TaskLines 会按 RE / yt-dlp 各自的需要生成参数（-H、--add-headers、
 * --cookies、--impersonate）。
 */
function toLine(item, cookie) {
  const name = String(item.name || 'video').replace(/[#\r\n]+/g, ' ').trim() || 'video';
  const url = String(item.url || '').replace(/[\r\n]+/g, '').trim();
  return `${name}#${url}#${reqLinesOf(item, cookie).join('\\n')}`;
}

/** 组装请求头：抓包拿到的完整请求 + 推送这一刻补出来的 Cookie / UA / Referer / Origin。 */
function reqLinesOf(item, cookie) {
  const list = (Array.isArray(item.req) ? item.req : [])
    .map(s => String(s).replace(/[\r\n]+/g, ' ').trim())
    .filter(Boolean);

  // Cookie 以 cookies API 补出来的为准：页面里的 document.cookie 拿不到 HttpOnly，
  // 而登录态绝大多数正是 HttpOnly。
  const ck = String(cookie || item.cookie || '').replace(/[\r\n]+/g, ' ').trim();
  if (ck) {
    for (let i = list.length - 1; i >= 0; i--)
      if (/^cookie:/i.test(list[i])) list.splice(i, 1);
    list.push('Cookie: ' + ck);
  }

  const put = (k, v) => {
    if (!v) return;
    const low = k.toLowerCase() + ':';
    if (!list.some(h => h.toLowerCase().startsWith(low)))
      list.push(`${k}: ${String(v).replace(/[\r\n]+/g, ' ')}`);
  };
  put('User-Agent', item.ua);
  put('Referer', item.referer);
  put('Origin', item.origin);
  put('x-cdn-auth', item.cdnAuth);
  return list;
}

/**
 * 推一批任务行给程序。
 *
 * opts.wake = true 时，端口全不通报一次「自动唤醒」（自定义协议拉起程序）再重试一轮 ——
 * 只用在这两处：用户主动点的脚本抓取、手动「推送到程序」。
 * 插件不再有「嗅探到就自动推送」：页面自己发出的流只进弹窗列表，推不推、推哪几条由用户决定。
 */
async function pushLines(lines, meta, opts) {
  // 带上剧名 + 总集数，程序才能把逐条推送聚合成一条「《剧名》共 N 集」的通知。
  // 用 text/plain 发 JSON 体：服务端按 body 首字符判断格式，这样仍是 CORS 简单请求，
  // 不触发预检（批量时每批都要多一次往返，能省就省）。
  const hasMeta = meta && (meta.title || meta.total);
  const body = hasMeta
    ? JSON.stringify({ title: meta.title || '', total: meta.total || 0, lines })
    : lines.join('\n');

  let hit = await postToPorts(body, !!(opts && opts.wake));
  if (!hit.ok && opts && opts.wake) {
    const woken = await wakeProgram();
    if (woken.ok) hit = await postToPorts(body, true);
    else hit.wakeError = woken.error || '';
  }
  if (!hit.ok) {
    return {
      ok: false, offline: true, wakeError: hit.wakeError || '',
      error: hit.wakeError || '没连上程序：请确认程序已启动，且设置里勾选了「接收浏览器插件推送」',
    };
  }
  markPushed(lines);
  return { ok: true, port: hit.port, added: hit.added || 0, skipped: hit.skipped || [] };
}

/**
 * 带超时的 fetch。
 *
 * 必须要有：程序没开时，10 个候选端口的连接在部分网络环境（系统代理、防火墙 DROP）
 * 下不会立刻失败，而是挂到浏览器自己的超时（几十秒）—— 用户点了推送要等很久才看到提示，
 * 批量收尾也会被拖住。这里给每个端口一个很短的硬超时，宁可误判成「没开」也别卡着。
 */
async function fetchT(url, opts, ms) {
  const ac = new AbortController();
  const timer = setTimeout(() => ac.abort(), ms);
  try {
    return await fetch(url, { ...(opts || {}), signal: ac.signal });
  } finally {
    clearTimeout(timer);
  }
}

const PORT_PROBE_MS = 700;   // 单端口：连上就毫秒级，700ms 还没有响应就当今它没开

/**
 * 程序没开时的「负缓存」。
 *
 * postToPorts 要挨个试 10 个端口，每个 700ms —— 程序关着时一次探测就是 7 秒。
 * 脚本抓取期间每一拍（700ms）都会走一次 pushOutbox，于是整批抓取被这 7 秒钉死：
 * 面板上已经出到第 20 集，弹窗还停在 3。失败后 3 秒内不再探测（用户主动点推送 / 唤醒时
 * 用 force 跳过缓存），节奏立刻回到「一拍一条」。
 */
let offlineUntil = 0;

/** 按「上次成功的端口 → 18923 起顺延」顺序挨个 POST。全失败返回 { ok:false }。 */
async function postToPorts(body, force) {
  if (!force && Date.now() < offlineUntil) return { ok: false, offline: true };
  const saved = await chrome.storage.local.get('port');
  const tries = [];
  if (saved.port) tries.push(Number(saved.port));
  for (let i = 0; i < PORT_SPAN; i++) {
    const p = DEFAULT_PORT + i;
    if (!tries.includes(p)) tries.push(p);
  }
  for (const port of tries) {
    try {
      const res = await fetchT(`http://127.0.0.1:${port}/tasks`, {
        method: 'POST',
        headers: { 'Content-Type': 'text/plain;charset=UTF-8' },
        body,
      }, PORT_PROBE_MS);
      if (!res.ok) continue;
      await chrome.storage.local.set({ port });
      const data = await res.json();
      offlineUntil = 0;
      return { ok: true, port, added: data.added || 0, skipped: data.skipped || [] };
    } catch (_) { /* 端口没开，试下一个 */ }
  }
  offlineUntil = Date.now() + 3000;
  return { ok: false };
}

/**
 * 记下推成功过的流指纹。下次再抓同一部剧时，列表里能标「已推送」并默认不勾，
 * 用户一眼就能看出哪些是重复劳动（程序侧也会判重，但推过去再被拒是白跑一趟）。
 */
async function markPushed(lines) {
  try {
    const got = await chrome.storage.local.get('pushedSigs');
    const map = got && got.pushedSigs && typeof got.pushedSigs === 'object' ? got.pushedSigs : {};
    const now = Date.now();
    for (const line of lines || []) {
      const u = urlOfLine(line);
      if (u) map[signature(u)] = now;
    }
    // 只留最近 1500 条，按时间淘汰，避免 storage 无限长
    const keys = Object.keys(map);
    if (keys.length > 1500) {
      keys.sort((a, b) => (map[a] || 0) - (map[b] || 0));
      for (const k of keys.slice(0, keys.length - 1500)) delete map[k];
    }
    await chrome.storage.local.set({ pushedSigs: map });
  } catch (_) { }
}

/**
 * 从任务行里取地址：新格式 name#url#… 顺手兼容旧的 name|url|…。
 * 第三段可能含 '#'（Cookie / Referer 里都可能有），所以只找第二个 '#'。
 */
function urlOfLine(line) {
  const s = String(line || '').trim();
  if (!s) return '';
  const i = s.indexOf('#');
  if (i <= 0) {
    const p = s.split('|');
    return p.length > 1 ? p[1].trim() : '';
  }
  const rest = s.slice(i + 1);
  const j = rest.indexOf('#');
  return (j >= 0 ? rest.slice(0, j) : rest).trim();
}

/**
 * 记住最近一次「推送成功」，供弹窗显示持久状态。
 * 用户手动点「推送到程序」（pushTab）走这里；旧的 pushOutbox 自动推送通道已停用，
 * 不再产生「脚本自动推送」记录。只记成功的一次，失败仍由原有红字提示和 wake bar 负责。
 */
async function rememberPush(mode, res, extra) {
  try {
    const e = extra || {};
    await chrome.storage.local.set({
      lastPush: {
        mode: String(mode || '').slice(0, 20),
        added: Number(res && res.added) || 0,
        skipped: Array.isArray(res && res.skipped) ? res.skipped.length : 0,
        merged: Number(e.merged) || 0,
        port: Number(res && res.port) || 0,
        title: String(e.title || '').slice(0, 80),
        tabId: Number(e.tabId) || 0,
        at: Date.now(),
      },
    });
  } catch (_) {}
}

/**
 * 「清空本页记录」。
 *
 * 只清条目，不删整条记录：title / pageUrl 和「自动获取」的开着状态要留着，
 * 否则清一次记录，正在抓的那一页就悄悄停了。
 *
 * 面板是脚本自己画的，插件不替它擦。但「清空」的意思是这一页从头再来 ——
 * 所以给这个标签页记一个「面板里的旧行不许再收」的标记：不带这个标记的话，
 * 下一次「运行脚本抓取」会走「面板里已有结果就先收下」的老路，把刚清掉的原样捞回来，
 * 用户看到的就是「清空了，跑一遍又全回来了」。
 */
function clearTab(tabId) {
  const e = book.get(tabId);
  if (e) { e.items = []; e.hidden = []; } else book.delete(tabId);
  // 用户主动清空＝重来一遍：集号记账跟着清，否则重抓会被当成「推过了」
  pushedEpByTab.delete(tabId);
  // 归属记账留着：下一次运行还要靠它判断「面板里这批行是不是换页之前收的」
  panelTainted.add(tabId);
  // 暂存区也清：不然下一次点「自动获取」会把刚清掉的那批又补回来
  preArm.delete(tabId);
  // 上一批的收尾摘要也一起作废，否则「已清空」旁边还挂着「爬完 17 集」；
  // 正在跑的那批不动（用户清的是已收到的，不是让脚本停）。
  if (drive && drive.tabId === tabId && !drive.running) { drive = null; driveStopTimer(); }
  try { sessionArea().remove(LAST_RUN_KEY); } catch (_) { }
  scheduleFlush();
}

async function pushTab(tabId, urls, opts) {
  const entry = book.get(tabId);
  if (!entry || entry.items.length === 0) return { ok: false, error: '这个标签页还没嗅探到 m3u8' };

  const picked = urls && urls.length
    ? entry.items.filter(x => urls.includes(x.url))
    : entry.items;
  if (picked.length === 0) return { ok: false, error: '没有选中的条目' };

  // 一集一条：手动推送也很容易一次选中「第01集」的两条（页面嗅到的 + 脚本给的，
  // 或主列表 + 码率变体）。它们进队列就是两条同名任务，这里先按集号收口，留主列表。
  const finalPicked = [];
  const byEp = new Map();
  for (const it of picked) {
    const ep = Number(it.ep) || epMarkOf(it.name, it.url);
    if (ep <= 0) { finalPicked.push(it); continue; }
    const prev = byEp.get(ep);
    if (!prev) {
      byEp.set(ep, it);
      finalPicked.push(it);
      continue;
    }
    if (isMasterPlaylist(it.url) && !isMasterPlaylist(prev.url)) {
      const at = finalPicked.indexOf(prev);
      if (at >= 0) finalPicked[at] = it;
      byEp.set(ep, it);
    }
  }

  // 并发取 Cookie：一集一次 cookies.getAll，串行等 30 集就是 30 个往返
  const lines = (await Promise.all(finalPicked.map(async item =>
    toLine(item, await cookieNow(item.url, item.cookie)))));
  // 带上本页标题与条数：手动推几条时，程序同样只回一句「《剧名》· 共 N 集」。
  // 默认唤醒程序 —— 能走到这里说明是用户主动点的「推送到程序」。
  const wake = !opts || opts.wake !== false;
  const res = await pushLines(lines, { title: entry.title || '', total: finalPicked.length }, { wake });
  // 收口掉的条数一并回给弹窗：用户勾了 10 条只进来 9 条时，得能解释为什么
  const merged = picked.length - finalPicked.length;
  if (merged > 0) res.merged = merged;
  if (res.ok) {
    // 手动推过的那几集同样记账：接着点「运行脚本抓取」时不会再把它们推一遍
    const eps = pushedEpByTab.get(tabId) || new Set();
    for (const it of finalPicked) {
      const ep = Number(it.ep) || epMarkOf(it.name, it.url);
      if (ep > 0) eps.add(ep);
    }
    pushedEpByTab.set(tabId, eps);
    await rememberPush('手动推送', res, { title: entry.title || '', merged, tabId });
  }
  return res;
}

/** 探一下程序在哪个端口（18923 起顺延，见 DEFAULT_PORT 的注释）。 */
async function pingProgram() {
  const saved = await chrome.storage.local.get('port');
  const ports = [];
  if (saved.port) ports.push(Number(saved.port));
  for (let i = 0; i < PORT_SPAN; i++) {
    const p = DEFAULT_PORT + i;
    if (!ports.includes(p)) ports.push(p);
  }
  for (const port of ports) {
    try {
      const r = await fetchT(`http://127.0.0.1:${port}/ping`, { cache: 'no-store' }, PORT_PROBE_MS);
      if (r.ok) {
        const j = await r.json();
        await chrome.storage.local.set({ port });
        return { ok: true, port, app: j.app || 'M3U8DL', version: j.version || '' };
      }
    } catch (_) { }
  }
  return { ok: false };
}

/**
 * 把主程序叫起来。
 *
 * 扩展没有启动进程的能力（Chrome 的安全模型不允许，除非装 native messaging host），
 * 但可以把导航交给系统：程序启动时把 m3u8dl:// 注册进 HKCU，浏览器见到这个协议就照
 * 注册表里的命令行拉起 exe。用户可能看到系统问一句「是否打开 M3U8DL」，点允许即生效 ——
 * 所以这里不假设「一叫就起」，而是轮询 /ping 等最多 12 秒。
 *
 * 并发调用共用同一个 promise：一批里多个 worker 同时发现程序没开，也只会弹一次确认。
 */
const WAKE_WAIT_MS = 12000;
let wakePromise = null;

async function wakeProgram() {
  if (wakePromise) return wakePromise;
  wakePromise = (async () => {
    const first = await pingProgram();
    if (first.ok) return { ok: true, port: first.port, already: true };

    let tabId = 0;
    try {
      // active:false —— 别把用户正在看的播放页顶掉。
      const tab = await chrome.tabs.create({ url: 'm3u8dl://wake', active: false });
      tabId = tab && tab.id ? tab.id : 0;
    } catch (e) {
      return {
        ok: false,
        error: '系统不接受 m3u8dl:// 协议：请手动打开一次 M3U8DL（第一次启动会把协议注册好，之后就能自动唤醒）',
      };
    }

    try {
      const deadline = Date.now() + WAKE_WAIT_MS;
      let seen = false;
      while (Date.now() < deadline) {
        await sleep(600);
        if (!seen && tabId) {
          // 协议页导航出去之后会被浏览器关掉/变成错误页；看到它已经离开就说明系统接走了
          try {
            const t = await chrome.tabs.get(tabId);
            seen = !t;
          } catch (_) { seen = true; }
        }
        const p = await pingProgram();
        if (p.ok) return { ok: true, port: p.port, launched: true };
      }
    } finally {
      // 协议页本身没内容（浏览器会留一个空白页/错误页），收掉它，别在标签栏留垃圾
      if (tabId) { try { await chrome.tabs.remove(tabId); } catch (_) { } }
    }
    return {
      ok: false,
      error: '已尝试打开 M3U8DL，但它还没开始接收：可能是系统询问时点了「取消」，或程序从未启动过、协议还没注册（手动打开一次即可）',
    };
  })().finally(() => { wakePromise = null; });
  return wakePromise;
}

const sleep = ms => new Promise(r => setTimeout(r, ms));



/** 给某个帧发一条给页面代理的消息；帧没装代理（内置页、扩展页）就返回 null。 */
async function askFrame(tabId, frameId, msg) {
  try {
    return await chrome.tabs.sendMessage(tabId, msg, { frameId });
  } catch (_) {
    return null;   // Receiving end does not exist：这个帧没有内容脚本
  }
}

/** 列出所有帧的 frameId（顶层帧一定是 0）。 */

/**
 * 保证这个标签页里有页面代理。
 *
 * 为什么要这一步：扩展刚「重新加载」或刚装上时，已经开着的页面不会自动补内容脚本
 * （Chrome 只在页面加载时注入）。这时读不到脚本面板，用户会以为「脚本没跑起来」。
 */
async function ensureAgent(tabId) {
  const ping = await askFrame(tabId, 0, { cmd: 'agentPing' });
  if (ping && ping.ok) return true;
  try {
    await chrome.scripting.executeScript({
      target: { tabId, allFrames: true },
      files: ['page-agent.js'],
    });
  } catch (_) {
    return false;   // 内置页 / 扩展商店页：注入被拒，走原来的兜底
  }
  return true;
}

/** 两个地址是不是同一个文档（忽略 query / hash，token 会变） */

/**
 * 页面内 Hook / 中继报上来的命中：只并进列表，等用户核对后手动推送。
 */
async function handlePageHit(msg, sender) {
  const url = String(msg.url || '');
  if (!/^https?:/i.test(url)) return;
  const kind = classify(url);
  if (!kind) return;

  const tabId = sender && sender.tab ? sender.tab.id : -1;
  // 没点「自动获取」就不记账：页面 Hook 是最「静默」的一条路（用户连播放按钮都不用点），
  // 它要是照收，默认关着也会莫名其妙长出条目来。
  if (!armedOf(tabId)) return;
  const pageUrl = String(msg.pageUrl || (sender && sender.tab && sender.tab.url) || '');

  let title = tabTitle(tabId);
  if (!title && tabId >= 0) {
    try {
      const tab = await chrome.tabs.get(tabId);
      title = cleanTitle(tab.title, tab.url || pageUrl);
    } catch (_) { }
  }
  let entry = book.get(tabId);
  if (!entry) { entry = { title: title || '', pageUrl: pageUrl, items: [] }; book.set(tabId, entry); }
  if (!entry.title && title) entry.title = title;

  const nm = nameFor(entry, url, title);
  const rec = {
    url,
    kind,
    referer: pageUrl || entry.pageUrl || '',
    ua: navigator.userAgent,
    cookie: '',
    origin: (() => { try { return new URL(pageUrl).origin; } catch (_) { return ''; } })(),
    cdnAuth: '',
    ts: Date.now(),
    name: nm || (title || 'video'),
    // 页面内 Hook 报上来的地址一定属于「当前这一集」：标题里的第 N 集优先，
    // 地址里读不出集号（`/events/<id>`）时也能标对
    ep: epOfName(title) || epOfUrl(pageUrl || entry.pageUrl, entry.template),
  };
  upsert(tabId, rec);
}

// ---------------------------------------------------------------- 运行脚本
//
// 插件不自己爬：按站名 / 域名挑一套 config/ 里的脚本，注入页面（已经装成油猴脚本的页面
// 直接用它那个），点它的「开始」，然后读它画出来的结果行（.duanju-video-row 带 data-video-url）。
// 站点规则只在脚本里有一份，插件只认面板契约。

let drive = null;
let driveTimer = null;

/**
 * tabId -> Set(集号)：这个文档里「已经推给程序」的集。
 *
 * 为什么要跨一次运行记：脚本整块重绘面板、用户重跑一遍「运行脚本抓取」，甚至页面自己
 * 早就嗅到过第 1 集（插件自动获取的那条）—— 一次运行内的 `drive.sent` 根本拦不住，
 * 于是第 1 集被推两遍，程序队列里出现两条同名任务。
 * 只活到「这个文档卸载」为止：刷新页面（重来一次）就清空，用户可以重新推。
 */
const pushedEpByTab = new Map();

/**
 * tabId -> { doc, gen }：面板里那批行是在哪个路由下收的。
 *
 * 面板是脚本画的，插件不替它擦。SPA 站换剧不重新加载文档，面板和上一部剧的行都还在，
 * 这时「运行脚本抓取」如果沿用「面板里已有结果就先收下」的旧逻辑，就会把上一部剧的地址
 * 当成本页结果收进列表（清空记录也没用，清的是插件列表，不是面板）。
 * 记下收行时的路由代次，下次再跑时对不上就把那批行判为上一页的残留。
 */
const panelOwner = new Map();

/** tabId：用户刚点过「清空本页记录」—— 面板里的旧行一律不再收，否则清空等于没清。 */
const panelTainted = new Set();

/**
 * 面板里现有的行，能不能当成「当前这一页的结果」。
 *
 * 返回 false（可以收）/ 'route'（上一页的残留，且确定是另一部剧 / 另一页）/ 'tainted'（刚清空过）。
 * 两种「不可收」要分开：'route' 的行连流指纹一起拉黑（脚本重画后同样的地址也不收），
 * 'tainted' 只是用户想重来一遍 —— 照样点「开始」，脚本重新爬出来的结果即便地址一样也该收。
 *
 * 先看证据再看记账，避免把「同一部剧换了一集、脚本刚自动渲染出这一集」误判成残留：
 *   · 同一个文档里换过页（路由代次变了）→ 残留；
 *   · 行自己写了参考页（refFrom==='row'）且拼出的剧集前缀是别的剧 → 残留；
 *   · 都不成立 → 收（沿用「面板里已有结果就先收下」）。
 */
function panelRowsStale(tabId, route, rows, href, template) {
  if (!rows || !rows.length) return false;   // 面板是空的：没有可误收的东西
  const owner = panelOwner.get(tabId);
  // 同一个文档里换过页（SPA 换剧/换集）→ 面板里那批行是上一页留下的。
  // 记账属于另一个文档（真刷新 / 真跳转）则不算：那是一块新面板，里面就是这一页的结果。
  if (owner && route && owner.doc === route.doc && owner.gen !== route.gen) return 'route';
  // 刚点过「清空本页记录」：这批行就是要清掉的那批，不能再原样收回来。
  // 但脚本重新爬出来的结果（地址可能一模一样）要收，所以这时只点「开始」、不拉黑指纹。
  if (panelTainted.has(tabId)) return 'tainted';
  // 行里的参考页明确指向别的剧（同一集页模板下前缀不同）：管它路由怎么记，都不是这一页的
  if (rowsMatchSeries(rows, href, template) === false) return 'route';
  return false;
}

/**
 * 行里的参考页是不是都在「当前这一页」这部剧里。
 *
 * 返回 true / false / null（判断不了）：当前页不是集页（读不出剧集前缀）、或行自己没写
 * 参考页（兜底到本文档的 referer 不算证据）时返回 null，交给路由记账去判。
 */
function rowsMatchSeries(rows, href, template) {
  const curKey = seriesKeyOf(href, template);
  if (!curKey.includes('{ep}')) return null;
  let refs = 0;
  for (const r of rows) {
    if (!r || r.refFrom !== 'row') continue;
    const k = seriesKeyOf(r.referer, template);
    if (!k.includes('{ep}')) continue;
    refs++;
    if (k === curKey) return true;
  }
  return refs ? false : null;
}

function epMarkOf(name, url) {
  const byName = epOfName(name);
  if (byName > 0) return byName;
  // 媒体地址里的数字不能当集号：`…/media/<uuid>/<uuid>/1080/index.m3u8` 里的 1080 是码率，
  // epFromUrl 会把它读成「第 1080 集」—— 两集都走 1080 时就会被当成同一集并掉。
  if (classify(url)) return 0;
  return epOfUrl(url, '');
}

/** 集号补零：脚本自己的命名是 `第01集`（PAD_WIDTH=2），插件补齐才能和脚本一模一样。 */
function padEp(n) {
  return String(n).padStart(2, '0');
}

/**
 * 从脚本给的行名反推剧名。
 *
 * 为什么要推：脚本的剧名（`baseTitle`）只存在于它自己那套结果里，插件拿不到；
 * 以前这里用页面标题顶替，于是程序里的「剧名《…》」变成
 * `AI成人短剧《琼明神女录》合集 -57吃瓜·短剧频道`，而任务名却是
 * `AI成人短剧《琼明神女录》 第01集` —— 同一部剧两个名字，看着就是「跟脚本不一致」。
 * 行名里有剧名，去掉末尾的「第 N 集」（含 `_720p` 这类质量后缀）再取公共前缀即可。
 */
function dramaOfNames(names) {
  const bases = [];
  for (const raw of names || []) {
    const s = String(raw || '').replace(/\s+/g, ' ').trim();
    if (!s) continue;
    const base = s
      .replace(/\s*第\s*\d{1,4}\s*[集话話期](?:\s*[_-]?\s*[A-Za-z0-9]{2,6})?\s*$/, '')
      .trim();
    // `video` 是脚本在拿不到条目名时的占位，不是剧名
    if (!base || /^video$/i.test(base)) continue;
    bases.push(base);
  }
  if (!bases.length) return '';
  let common = bases[0];
  for (let i = 1; i < bases.length; i++) {
    let j = 0;
    while (j < common.length && j < bases[i].length && common[j] === bases[i][j]) j++;
    common = common.slice(0, j).trim();
    if (!common) break;
  }
  common = common.replace(/[\s\-_·,，。.、:：]+$/, '');
  return common.length >= 2 ? common : bases[0];
}

/**
 * 这一行最终叫什么。
 *
 * 脚本给了名字就原样用（用户核对的就是面板上那行）；只有面板行没名字时才补，
 * 补的格式与脚本的 `title-ep` 一致（`剧名 第01集`），绝不退回页面标题 ——
 * 页面标题带着站名尾巴，是「名字对不上」最常见的来源。
 */
function rowNameOf(raw, ep, drama) {
  const s = String(raw || '').replace(/\s+/g, ' ').trim();
  if (s) return s;
  const base = String(drama || '').trim();
  if (!base) return ep > 0 ? `第${padEp(ep)}集` : 'video';
  return ep > 0 ? `${base} 第${padEp(ep)}集` : base;
}

/** tabId -> true：脚本面板是「显示」的（默认隐藏，用户在弹窗里点开才显示）。 */
const panelShown = new Map();

async function setPanelShown(tabId, show) {
  const r = await askFrame(tabId, 0, { cmd: 'agentPanelShow', show: !!show });
  if (r && r.ok) panelShown.set(tabId, !!show);
  return !!(r && r.ok);
}

async function driveStart(tabId, click) {
  const probe = await askFrame(tabId, 0, { cmd: 'agentPanel' });
  if (!probe || !probe.panel || !probe.panel.present) {
    return { ok: false, error: '这个页面没有脚本面板：脚本没注入成功，或者还没渲染出来' };
  }

  let rows = { rows: [], panel: probe.panel };
  const got = await askFrame(tabId, 0, { cmd: 'agentRows' });
  if (got && got.ok) rows = got;

  const entry = book.get(tabId);
  const rowList = rows.rows || [];
  const route = (got && got.route) || (probe && probe.route) || null;
  const pageHref = (got && got.href) || (probe && probe.href) || '';
  // 面板里这批行是不是上一页留下的（换剧、换集、刚清空都算）：是的话一条都不能收
  const stale = click
    ? panelRowsStale(tabId, route, rowList, pageHref, entry && entry.template)
    : false;
  // 换成另一部剧才拉黑这些指纹；「刚清空」只是重来一遍，脚本重新爬出来的地址照样要收
  const discard = stale === 'route' ? new Set(rowList.map(x => signature(x.url))) : null;

  // 面板里已经有结果就先把已有的收下（用户可能刚手动点过），没有才替它点「开始」。
  // 结果是上一页留下的则必须点：脚本的「开始」会重画结果列表，不点它，面板里永远是旧剧。
  let clickedStart = false;
  if (click && (stale || rowList.length === 0)) {
    const s = await askFrame(tabId, 0, { cmd: 'agentStart' });
    if (!s || !s.ok) return { ok: false, error: (s && s.error) || '没能点动脚本的开始按钮' };
    // 点不动（按钮还灰着）＝ 上一轮还在跑，面板不会重画，这时候收行只会收到上一页的东西
    if (stale && s.clicked === false) {
      return {
        ok: false,
        error: '面板里还是上一个页面的结果，脚本这会儿点不动「开始」（上一轮还在跑）：等它结束或点「停止」后重试',
      };
    }
    // 点过了：脚本把列表重画了一遍，面板归属改记为当前路由
    clickedStart = true;
    panelTainted.delete(tabId);
  }
  if (route) panelOwner.set(tabId, route);

  // 换一个标签页再跑：上一个标签页的 drive 直接丢掉（注入的脚本还在那个页面上跑，
  // 但收行节奏只有一套，留着旧对象只会让两边数字串味）
  driveStopTimer();
  drive = {
    tabId,
    running: true,
    startedAt: Date.now(),
    // 按「流指纹」记已经收过的行，不按行号：脚本是整块重绘面板的（innerHTML），
    // 行序一变，按下标切片就会漏行、重推，甚至把上一集的地址当成新的推过去。
    sent: new Set(),
    // 上一页残留的行：判为残留那一刻面板里已有的流指纹。这些行即使是脚本重画后
    // 又出现在面板里，也不收 —— 用户要的是「当前这部剧」的地址。
    discard,
    // 再按「集号」记一层：同一个文档里第 1 集可能早上已经被推过一次（插件自己嗅到的
    // 那条，或上一次运行脚本的结果），这一次整批再把它带上就是重复任务。
    sentEp: new Set(pushedEpByTab.get(tabId) || []),
    rows: 0,
    title: cleanTitle(probe.title || entry?.title || '', probe.href || ''),
    // 点过「开始」＝ 上面读到的 total / done 属于上一批结果（脚本马上会把面板重画成空），
    // 不能拿它当本轮的进度，否则一开跑就被判成「已经跑完」
    total: clickedStart ? 0 : ((rows.panel && rows.panel.total) || 0),
    done: clickedStart ? 0 : ((rows.panel && rows.panel.done) || 0),
    lastGrow: Date.now(),
    error: '',
    summary: '',
  };
  // 第一轮就把已有结果收进列表
  await driveTick();
  driveKick();          // 之后由后台自己按节奏收行，弹窗关掉也不影响
  return { ok: true, total: drive.total };
}

/**
 * 后台自己跑收行节奏。
 *
 * 以前是靠弹窗每 700ms 问一次 —— 弹窗一关（或用户切到别的标签页、popup 被浏览器收掉），
 * 脚本还在页面上爬，出来的行却没人收，最后只推过去一半，看着就像「推送有 BUG」。
 * 现在节奏在后台上，弹窗只负责显示。
 */
function driveKick() {
  if (driveTimer) return;
  driveTimer = setInterval(async () => {
    if (!drive || !drive.running) {
      clearInterval(driveTimer);
      driveTimer = null;
      return;
    }
    try { await driveTick(); } catch (_) { /* 单轮失败不打断整批 */ }
  }, 700);
}

function driveStopTimer() {
  if (driveTimer) { clearInterval(driveTimer); driveTimer = null; }
}

/**
 * 页面换了文档（刷新 / 换集 / 回退）：上一页的运行状态一起作废。
 *
 * 注入的脚本是绑在文档上的，刷新之后它连面板都没了，可 drive 对象还留在 SW 里 ——
 * 弹窗再打开就会看到「脚本运行中 · 已出 17 集」、进度条停在旧位置，而那 17 集属于上一页。
 * 用户看到的「刷新后状态不重置」就是这里。不写摘要、不报错：刷新是用户主动重来，
 * 旧结论不该残留，也不该在刚刷新的页上弹一个「面板不见了」的红字。
 */
function resetDrive(tabId) {
  if (!drive || drive.tabId !== tabId) return false;
  drive.running = false;
  drive = null;
  driveStopTimer();
  return true;
}

/**
 * 抓取收尾结果落一份到 session。
 *
 * drive 只活在 service worker 内存里，MV3 一回收就没了 —— 弹窗再打开会看到「什么都没跑过」，
 * 可列表里明明躺着刚抓回来的十几集。存的是「当前页面版本 + 摘要」，换页 / 刷新后 rev 变了，
 * 弹窗就不会把上一页的战绩糊到新页上。
 */
function persistRunResult() {
  if (!drive) return;
  const rec = {
    tabId: drive.tabId,
    rev: tabRev.get(drive.tabId) || 0,
    rows: drive.rows || 0,
    total: drive.total || 0,
    done: drive.done || 0,
    error: drive.error || '',
    summary: drive.summary || '',
    at: Date.now(),
  };
  try { sessionArea().set({ [LAST_RUN_KEY]: rec }); } catch (_) { }
}

function driveStatus() {
  if (!drive) return { running: false, idle: true };
  // 只返回弹窗真正会显示的状态：旧的 imported / pushed / elapsed / scriptFile
  // 是自动推送通道留下的字段，那一路已经封存，留在响应里只会误导维护者。
  return {
    running: drive.running,
    idle: false,
    rows: drive.rows,
    total: drive.total,
    done: drive.done,
    panelShown: panelShownOf(drive.tabId),
    error: drive.error,
    summary: drive.summary,
  };
}

function panelShownOf(tabId) {
  return panelShown.get(tabId) === true;
}

/**
 * 轮询脚本面板，把新出现的行收进弹窗列表（不再自动推给程序，由用户核对后手动推）。
 * 一次调用只做一轮（几百毫秒），由弹窗按节奏驱动 —— 长任务留在 SW 里等，
 * MV3 会在中途把 worker 回收，进度就断了。
 */
async function driveTick() {
  if (!drive || !drive.running) return driveStatus();

  const r = await askFrame(drive.tabId, 0, { cmd: 'agentRows' });
  if (!r || !r.ok) {
    drive.running = false;
    drive.finishedAt = Date.now();
    drive.error = drive.error || '页面已关闭，或脚本面板不见了';
    drive.summary = drive.summary || `抓取中断：${drive.error}`;
    driveStopTimer();
    persistRunResult();
    return driveStatus();
  }

  const rows = r.rows || [];
  const panel = r.panel || {};
  // 面板被关掉（脚本的 × ）：再等下去也不会出新行，按结束处理
  if (!panel.present) {
    drive.running = false;
    drive.finishedAt = Date.now();
    driveStopTimer();
    drive.summary = drive.rows
      ? `脚本面板已关闭 · 已收 ${drive.rows} 集 · 请在弹窗核对后手动推送`
      : '脚本面板已关闭，没收到结果';
    driveStopTimer();
    persistRunResult();
    return driveStatus();
  }
  if (panel.total) drive.total = panel.total;
  if (panel.done) drive.done = panel.done;
  // 上一页残留的行不参与任何统计：它们既不是这一页的进度，也不该被收进列表
  const live = drive.discard ? rows.filter(x => !drive.discard.has(signature(x.url))) : rows;
  // 只增不减：脚本重绘面板时会先把容器清空再逐行 append，正好被 700ms 这一拍撞上
  // 就会读到「行数变少」，进度条跟着往回缩。行本来只累积，取高水位就对了。
  drive.rows = Math.max(drive.rows || 0, live.length);

  // 剧名改从脚本行名反推：面板行写的是 `剧名 第01集`，页面标题带的是站名尾巴。
  // 推给程序的「剧名《…》」和补名时用的剧名都用这一份，才和脚本一致。
  const drama = dramaOfNames(live.map(x => x.name));
  if (drama && drama !== drive.title) drive.title = drama;

  // 新行按「流指纹」认，不按行号：面板是整块重绘的，行序会变、条数会来回跳，
  // 按行号切片既会漏（补在中间的行永远轮不到）也会重（重绘后同一行被当成新的）。
  const fresh = [];
  for (const x of live) {
    if (!classify(x.url)) continue;          // 不是播放列表：推过去也是白搭
    const sig = signature(x.url);
    if (drive.sent.has(sig)) continue;
    // 一集只推一条。同一集在插件的视野里会出现好几次：页面自己嗅到的那条
    // （「自动获取第一集」）、脚本批量结果里的那条、主列表与它的码率变体。
    // 它们地址不同、指纹也不同，光靠 sent 拦不住，只能按集号收口。
    const epx = epMarkOf(x.name, x.url);
    if (epx > 0) {
      if (drive.sentEp.has(epx)) continue;
      drive.sentEp.add(epx);
    }
    drive.sent.add(sig);
    fresh.push(x);
  }

  if (fresh.length) {
    drive.lastGrow = Date.now();
    // 并发取 Cookie：串行 await 时 30 集要多花 30 次 cookies.getAll 的往返，而这一拍
    // 只有 700ms —— 脚本早跑完了，程序里还在一条条往里进，看着就是「推送很慢」。
    const withCookie = await Promise.all(
      fresh.map(async x => ({ x, cookie: await cookieFor(x.url, '') })));
    for (const { x, cookie } of withCookie) {
      const kind = classify(x.url) || 'm3u8';
      // 集号必须走 epMarkOf：它对「媒体地址」直接返回 0。这里以前用 epOfUrl(x.url)，
      // 于是 `…/1080/index.m3u8` 里的码率 1080 会被当成「第 1080 集」写进任务名。
      const ep = epMarkOf(x.name, x.url);
      const name = rowNameOf(x.name, ep, drive.title);
      // 同时回填到弹窗列表：抓取是用户点的显式动作，结果不能只落在程序队列里，
      // 否则弹窗里只有页面自己嗅到的那一条，用户以为脚本没抓到东西
      upsert(drive.tabId, {
        url: x.url,
        kind,
        name,
        referer: x.referer || '',
        ua: navigator.userAgent,
        cookie,
        origin: (() => {
          // Origin 必须是「发起页」的来源，不能取媒体地址自己的 origin：
          // 取媒体域名等于伪造一个同源请求，既没有意义，还会让 CDN 的跨域校验把请求判死。
          try { return new URL(x.referer).origin; } catch (_) { return ''; }
        })(),
        cdnAuth: '',
        ts: Date.now(),
        ep,
        fromScript: true,
      });
      // ★ 不再自动推送：上面 upsert 已经把这一集放进弹窗列表，
      // 由用户核对完再点「推送到程序」。自动推送队列就此封存，不再入队、不再发送。
    }
  }

  // 原先这里每拍调 pushOutbox 把新行推给程序；按要求改为纯采集，推送只由用户手动触发。

  const quiet = Date.now() - drive.lastGrow;
  // 开头 6 秒不判收尾：刚点完「开始」，脚本还没来得及把状态翻成「运行中」。
  // 「跑完了」也必须过这道坎 —— 摘要里的 ✓ N / 共 N 是点「开始」之前那一拍的读数时，
  // 一进 driveTick 就会被当成「已经完事」，后面脚本真正画出来的行全落空。
  const warmup = Date.now() - drive.startedAt < 6000;
  const complete = !warmup && drive.total > 0 && drive.done >= drive.total;
  // 面板状态能不能信：有停止按钮、或抓取中会把开始按钮置灰的脚本，能立刻判断「跑完了」；
  // 57短剧那种两者都没有的，只能靠静默时间（宁多等几秒，也别在慢站上提前收尾）
  const idlePanel = panel.present && panel.running === false;
  const fastIdle = idlePanel && (panel.hasStop || panel.startDisabled === true);
  // 有的脚本是「跑完才一次性画结果」（柚子 56 集一次渲染），抓的过程里行数一直是 0。
  // 单看「20 秒没行」就把轮询停掉，会把还在跑的脚本误杀成 0 条。所以先看面板自己怎么说：
  //   · 面板显示「还在跑」（停止按钮可见 / 开始按钮置灰）→ 继续等；
  //   · 面板报出进度且没到总数（✓ N / 共 M）→ 继续等；
  //   · 两者都没有、20 秒没动静才判死；再给 3 分钟硬上限，防脚本卡死不收尾。
  const waiting = panel.running === true || (drive.total > 0 && drive.done < drive.total);
  const silent = Date.now() - drive.startedAt;
  const gaveUp = drive.rows === 0 && (silent > 180000 || (!waiting && silent > 20000));
  // 光靠「静默多久」判完事会在慢站上误收尾：脚本还在逐集点、只是两集间隔超过 12 秒，
  // 这里一停轮询，后面的行就永远进不来了。面板明确说「还在跑」时给到 45 秒硬上限。
  const quietLimit = fastIdle ? 4000 : (panel.running === true ? 45000 : 12000);
  const settled = !warmup && drive.rows > 0 && quiet > quietLimit;

  if (complete || settled || gaveUp) {
    drive.running = false;
    drive.finishedAt = Date.now();
    driveStopTimer();
    drive.summary = drive.rows
      ? doneText(`脚本爬完 ${drive.rows} 集`)
      : '脚本没有产出结果（可能要手动点一下播放）';
    persistRunResult();
  }
  return driveStatus();
}

/**
 * 摘要只说「收了多少、还没推」，不再报自动推送的数字 —— 现在根本没有自动推送。
 */
function doneText(head) {
  return `${head} · 已收 ${drive.rows || 0} 集，请在弹窗核对后手动推送`;
}

/** 点脚本自己的「停止」，已产出的行照收。 */
async function driveStop() {
  if (!drive || !drive.running) return driveStatus();
  await askFrame(drive.tabId, 0, { cmd: 'agentStop' });
  // 停止前再收一次：脚本可能刚画完最后一批行，不补这一下就漏了
  await driveTick();
  drive.running = false;
  drive.finishedAt = Date.now();
  driveStopTimer();
  drive.summary = drive.rows
    ? doneText(`已停止 · 脚本出到 ${drive.rows} 集`)
    : '已请求停止';
  persistRunResult();
  return driveStatus();
}

// ---------------------------------------------------------------- 脚本库
//
// config/ 里放的就是用户自己的油猴脚本，一个站一份。插件只做三件事：
//   ① 读 config/index.json 登记的文件名，再从每个文件头里解析 @name / @match（不维护第二份站点表）；
//   ② 用「站名」和「域名」给脚本打分，挑出最像这一页的那一份（弹窗里可手动改）；
//   ③ 注入脚本（先垫 gm-shim.js 补 GM_* API），点它的「开始」，读面板。
//
// 为什么按文件名匹配：文件名就是站名（57短剧.js ↔ 57短剧），换域名、换镜像都不用改插件；
// @match 只是加分项，用来兜住「站名和标题对不上」的情况。

const CONFIG_DIR = 'config/';
let libCache = null;

async function loadScriptLib() {
  if (libCache) return libCache;
  let idx = null;
  try {
    idx = await (await fetch(chrome.runtime.getURL(CONFIG_DIR + 'index.json'))).json();
  } catch (_) { idx = null; }
  const rows = idx && Array.isArray(idx.scripts) ? idx.scripts : [];
  const out = [];
  for (const it of rows) {
    const file = typeof it === 'string' ? it : (it && it.file);
    if (!file || (it && it.enabled === false)) continue;
    let head = '';
    try {
      const txt = await (await fetch(chrome.runtime.getURL(CONFIG_DIR + file))).text();
      head = txt.slice(0, 3000);      // 只解析头部元数据，正文不进内存
    } catch (_) {
      continue;                        // 登记了却没这个文件：跳过，别拖垮整个库
    }
    out.push({
      file,
      base: String((it && it.site) || file.replace(/\.js$/i, '')),
      matches: [...head.matchAll(/^\s*\/\/\s*@match\s+(\S+)/gm)].map(m => m[1]),
      uname: ((head.match(/^\s*\/\/\s*@name\s+(.+)$/m) || [])[1] || '').trim(),
    });
  }
  libCache = out;
  return out;
}

/** `*://*.agvibdto.cc/*` → `*.agvibdto.cc`；拿不到主机名返回 ''。 */
function hostRuleOf(pattern) {
  const s = String(pattern || '').trim();
  const i = s.indexOf('://');
  let host = (i >= 0 ? s.slice(i + 3) : s).split('/')[0].replace(/:\d+$/, '').toLowerCase();
  if (!host || host === '*') return '';
  return host;
}

function hostHit(rule, host) {
  if (!rule || !host) return false;
  const h = String(host).toLowerCase().replace(/^www\./, '').replace(/:\d+$/, '');
  const r = rule.replace(/^www\./, '');
  if (r.startsWith('*.')) return h === r.slice(2) || h.endsWith(r.slice(1));
  if (r.startsWith('*')) return h.endsWith(r.slice(1));
  return h === r || h.endsWith('.' + r);
}

/**
 * 这一页可能是哪几个站：标题片段 + 域名主体。
 * 短剧站的标题几乎都写成「57短剧-免费在线观看」，第一段就是站名。
 */
function siteTokens(title, host) {
  const out = new Set();
  const h = String(host || '').toLowerCase().replace(/^www\./, '').replace(/:\d+$/, '');
  if (h) { out.add(h); out.add(h.split('.')[0]); }
  for (const seg of String(title || '').split(/[-_|｜/·—–,，:：()（）【】\[\]\s]+/)) {
    const s = seg.trim();
    if (s.length >= 2 && s.length <= 24) out.add(s);
  }
  return [...out];
}

// 这些词几乎每部剧的标题里都有，拿它做「近似匹配」会把脚本张冠李戴
const GENERIC_TOKENS = new Set([
  '短剧', '剧场', '影院', '视频', '在线', '免费', '首页', '官网', '全集', '观看',
  'www', 'com', 'net', 'app', 'html', 'm3u8',
]);

function scoreScript(s, tokens, host) {
  for (const m of s.matches) {
    if (hostHit(hostRuleOf(m), host)) return { score: 100, why: '域名 ' + host };
  }
  const b = String(s.base || '').toLowerCase();
  let best = { score: 0, why: '' };
  for (const raw of tokens) {
    const t = String(raw).toLowerCase();
    if (!t || t.length < 2) continue;
    if (t === b) return { score: 90, why: '站名「' + raw + '」' };
    if (GENERIC_TOKENS.has(t) || GENERIC_TOKENS.has(b)) continue;
    if (b.length >= 3 && t.length >= 3 && (t.includes(b) || b.includes(t)) && best.score < 75) {
      best = { score: 75, why: '站名近似「' + raw + '」' };
    }
  }
  if (best.score < 75) {
    const u = String(s.uname || '').toLowerCase();
    for (const raw of tokens) {
      const t = String(raw).toLowerCase();
      if (t.length >= 4 && !GENERIC_TOKENS.has(t) && u.includes(t)) {
        best = { score: 60, why: '脚本名含「' + raw + '」' };
        break;
      }
    }
  }
  return best;
}

/** 这一页该用哪份脚本：手动指定 > 域名 > 站名 > 脚本名。 */
async function siteInfoOf(tabId) {
  let tab = null;
  try { tab = await chrome.tabs.get(tabId); } catch (_) { }
  const host = hostOfUrl((tab && tab.url) || '');
  const title = (tab && tab.title) || '';
  const lib = await loadScriptLib();
  const tokens = siteTokens(title, host);

  // 同分时选「规则更少」的那份：`短剧合集.js` 一个文件挂了 29 条 @match，
  // 单站脚本只有 2 条。两边都命中就是同分，此时合集只会平白多载几百 KB，
  // 还会盖掉刚改过的单站脚本 —— 专的优先。
  let best = null;
  for (const s of lib) {
    const r = scoreScript(s, tokens, host);
    const tieWin = best && r.score === best.score && r.score > 0 && s.matches.length < best.matches;
    if (!best || r.score > best.score || tieWin) {
      best = { ...r, file: s.file, base: s.base, matches: s.matches.length };
    }
  }
  const auto = best && best.score >= 60 ? best : null;
  let picked = pickedFileOf(tabId);
  if (picked && !lib.some(x => x.file === picked)) {   // 记的那份脚本被删了：忘掉它
    scriptPick.delete(tabId);
    picked = '';
  }
  const use = picked || (auto && auto.file) || '';
  const meta = lib.find(x => x.file === use) || null;

  return {
    ok: true,
    title, host,
    list: lib.map(x => ({ file: x.file, name: x.base })),
    auto: auto ? { file: auto.file, name: auto.base, score: auto.score, why: auto.why } : null,
    picked: picked || '',
    file: meta ? meta.file : '',
    name: meta ? meta.base : '',
    via: picked ? 'manual' : (auto ? 'auto' : 'none'),
  };
}

/**
 * 把脚本注入页面。
 *
 * 两个 executeScript：先写 window.__m3u8dlScriptId（GM 存储按脚本分命名空间），
 * 再一次性注入 gm-shim.js + 脚本本体 —— files 数组按顺序执行，所以 shim 一定先就位。
 *
 * 备注：文件名是中文。绝大多数情况下 executeScript 的 files 走扩展资源路径没问题，
 * 万一被拒（不同平台对非 ASCII 路径的处理不一致），退回「取文本 → 页面里插 script」。
 */
async function injectScript(tabId, meta) {
  const rel = CONFIG_DIR + meta.file;
  try {
    await chrome.scripting.executeScript({
      target: { tabId }, world: 'MAIN',
      func: id => { window.__m3u8dlScriptId = id; },
      args: [meta.base],
    });
    await chrome.scripting.executeScript({
      target: { tabId }, world: 'MAIN',
      files: ['gm-shim.js', rel],
    });
    return { ok: true };
  } catch (e1) {
    try {
      const [shim, body] = await Promise.all([
        fetch(chrome.runtime.getURL('gm-shim.js')).then(r => r.text()),
        fetch(chrome.runtime.getURL(rel)).then(r => r.text()),
      ]);
      await chrome.scripting.executeScript({
        target: { tabId }, world: 'MAIN',
        func: src => {
          const s = document.createElement('script');
          s.textContent = src;
          (document.head || document.documentElement).appendChild(s);
          s.remove();
        },
        args: [shim + '\n;\n' + body],
      });
      return { ok: true };
    } catch (e2) {
      return { ok: false, error: '注入脚本失败：' + String((e2 && e2.message) || e2 || e1) };
    }
  }
}

/** 运行匹配到的脚本：注入（或复用页面上已装的）→ 点开始 → 后面交给 driveTick 收行。 */
async function scriptRun(tabId) {
  if (drive && drive.running) {
    if (drive.tabId === tabId) return { ok: false, error: '脚本已经在跑了' };
    return { ok: false, error: '另一个标签页的脚本还在跑，先在那边点「停止」' };
  }
  // 新一轮开始：上一批的收尾摘要别再挂在弹窗上
  try { sessionArea().remove(LAST_RUN_KEY); } catch (_) { }

  const info = await siteInfoOf(tabId);
  if (!info.file) {
    return { ok: false, error: '没匹配到脚本：把对应的 .js 放进 config/ 并在 index.json 里登记，或在弹窗里手动选一套' };
  }
  const lib = await loadScriptLib();
  const meta = lib.find(x => x.file === info.file);
  if (!meta) return { ok: false, error: '这份脚本读不出来：' + info.file };

  await ensureAgent(tabId);

  let probe = await askFrame(tabId, 0, { cmd: 'agentPanel' });
  if (!(probe && probe.panel && probe.panel.present)) {
    const inj = await injectScript(tabId, meta);
    if (!inj.ok) return inj;
    // 脚本自己在 document-idle / setTimeout 之后才建面板：等它一下，别刚注入就问
    for (let i = 0; i < 25; i++) {
      await sleep(200);
      probe = await askFrame(tabId, 0, { cmd: 'agentPanel' });
      if (probe && probe.panel && probe.panel.present) break;
    }
    if (!(probe && probe.panel && probe.panel.present)) {
      return { ok: false, error: '脚本注入了，但没画出面板：可能这个站的页面结构变了，或页面 CSP 拦下了注入' };
    }
  }

  // 面板默认藏起来：进度看弹窗就够，页面上那块 720px 的浮层只会盖住剧集列表。
  // 用户之前手动点过「显示脚本面板」的，就尊重那个选择。
  await setPanelShown(tabId, panelShownOf(tabId));

  // ★v17.14 必须先建条目再标记：脚本注入后的清单接口要走 gmFetch 跨域代理，
  // 而代理只放行「这一页确实注入过脚本」（entry.hasPanel）的标签页。
  // 以前这里直接 book.get，没打开过弹窗的页拿不到条目 → 接口被拒 → 退回逐集等广告。
  const entry = await ensureEntry(tabId);
  entry.scriptFile = info.file;
  entry.hasPanel = true;
  scheduleFlush();

  const r = await driveStart(tabId, true);
  return { ...r, file: info.file, name: info.name, panelShown: panelShownOf(tabId) };
}

/**
 * 替注入的脚本发跨域请求（GM_xmlhttpRequest 的「非同源」那一半）。
 *
 * 后台带 host_permissions，不受 CORS 限制；Referer / User-Agent 这类禁止脚本设置的请求头
 * 由浏览器自己决定（会被丢掉），所以脚本拿到的 Referer 是扩展发起的那个。
 * 同源请求不走到这里 —— gm-shim.js 直接在页面里发，Cookie 和 Referer 都是原生的。
 */
async function gmFetch(req) {
  const url = String(req.url || '');
  if (!/^https?:/i.test(url)) return { ok: false, error: '只允许 http(s)：' + url };
  // 内网 / 本机一律拒绝：见 PRIVATE_HOST_RE 的注释（否则就是一个带 Cookie 的内网扫描器）
  let host = '';
  try { host = new URL(url).hostname; } catch (_) { return { ok: false, error: '地址不合法：' + url }; }
  if (PRIVATE_HOST_RE.test(host)) return { ok: false, error: '不允许访问内网 / 本机地址：' + host };

  const ms = Math.max(1000, Math.min(60000, Number(req.timeout) || 20000));
  const ctl = new AbortController();
  const timer = setTimeout(() => ctl.abort(), ms);
  try {
    const headers = {};
    for (const [k, v] of Object.entries(req.headers || {})) {
      if (v == null) continue;
      const key = String(k);
      if (/^(cookie|host|content-length|user-agent|referer|origin)$/i.test(key)) continue;
      headers[key] = String(v);
    }
    const method = String(req.method || 'GET').toUpperCase();
    const init = {
      method,
      headers,
      signal: ctl.signal,
      credentials: req.anonymous ? 'omit' : 'include',
      redirect: 'follow',
    };
    if (method !== 'GET' && method !== 'HEAD' && req.data) init.body = String(req.data);

    const res = await fetch(url, init);
    // 读体带硬上限：脚本抓的是清单 / 接口 JSON，正常几 KB。没有上限时一个 1GB 的直链
    // 会被整个读进 service worker 的内存（`res.text()` 一次性分配），SW 直接 OOM 被杀，
    // 表现出来就是「抓了几集之后插件突然不响应」。
    const text = await readTextCapped(res, MAX_PROXY_BODY);
    const hs = [];
    res.headers.forEach((v, k) => hs.push(k + ': ' + v));
    return {
      ok: true,
      status: res.status,
      statusText: res.statusText,
      text,
      headers: hs.join('\r\n'),
      finalUrl: res.url,
    };
  } catch (e) {
    return { ok: false, status: 0, error: String((e && e.message) || e) };
  } finally {
    clearTimeout(timer);
  }
}

/**
 * 读取响应体，超过上限就中止（返回已读部分并截断）。
 * `res.text()` 会把整个响应先读进内存，对大文件没有刹车；这里按块累加，超限即停。
 */
async function readTextCapped(res, max) {
  const len = Number(res.headers.get('content-length') || 0);
  if (len && len > max) return '';
  if (!res.body || typeof res.body.getReader !== 'function') {
    const t = await res.text();
    return t.length > max ? t.slice(0, max) : t;
  }
  const reader = res.body.getReader();
  const chunks = [];
  let got = 0;
  try {
    for (;;) {
      const { done, value } = await reader.read();
      if (done) break;
      got += value.length;
      chunks.push(value);
      if (got >= max) { try { await reader.cancel(); } catch (_) { } break; }
    }
  } catch (_) { }
  let size = 0;
  for (const c of chunks) size += c.length;
  const all = new Uint8Array(Math.min(size, max));
  let at = 0;
  for (const c of chunks) {
    const take = Math.min(c.length, all.length - at);
    if (take <= 0) break;
    all.set(take === c.length ? c : c.subarray(0, take), at);
    at += take;
  }
  try { return new TextDecoder('utf-8').decode(all); } catch (_) { return ''; }
}

/** 弹窗问「脚本跑到哪了」：内存里的 drive 优先，SW 回收过就用落盘的收尾摘要。 */
async function scriptStatusOf(tabId) {
  // 后台定时器在跑时这里只读状态；service worker 被回收过（定时器没了）就补一拍，
  // 免得弹窗一直停在旧数字上
  if (drive && drive.running && !driveTimer) {
    await driveTick();
    driveKick();
  }
  if (drive) return { ok: true, ...driveStatus() };
  // drive 只活在内存里：SW 回收后把收尾摘要从 session 里捞回来，
  // 弹窗还能看到「爬完 N 集 / 已收 N 条」和下一步的推送入口。rev 变了（换页/刷新）就不认。
  let rec = null;
  try { rec = (await sessionArea().get(LAST_RUN_KEY))[LAST_RUN_KEY]; } catch (_) { }
  if (rec && rec.tabId === tabId && rec.rev === (tabRev.get(tabId) || 0)) {
    return {
      ok: true, running: false, idle: false, finished: true,
      rows: Number(rec.rows) || 0, total: Number(rec.total) || 0, done: Number(rec.done) || 0,
      summary: String(rec.summary || ''), error: String(rec.error || ''),
      panelShown: panelShownOf(tabId),
    };
  }
  return { ok: true, running: false, idle: true };
}

// ---------------------------------------------------------------- 消息

chrome.runtime.onMessage.addListener((msg, sender, respond) => {
  // 来源校验：除了两个「页面 → 后台」的通道，其余命令一律只接受扩展自己的页面（弹窗）。
  // content script 跑在 <all_urls> 上，页面能借 bridge.js 转发出任意 cmd —— 不拦的话，
  // 一个恶意网页就能调 push 往下载器塞任务、调 remove/clear 清掉用户抓好的列表。
  const fromTab = !!(sender && sender.tab);
  if (fromTab) {
    const pageCmd = msg && (msg.cmd === 'pageHit' || msg.cmd === 'gmFetch');
    if (!pageCmd) { respond({ ok: false, error: 'forbidden' }); return true; }
  }

  (async () => {
    try {
      if (msg.cmd === 'pageHit') {
        // 页面内 Hook / 中继报上来的地址（content script 转发的，不经过弹窗）
        await handlePageHit(msg, sender);
        respond({ ok: true });
        return;
      }
      if (msg.cmd === 'get') {
        const entry = book.get(msg.tabId);

        // 静默去重：入库时已按流指纹合并过，这里再兜一层（旧版本存下来的列表可能带重复）。
        // 重复项直接不返回 —— 列表里永远没有「重复」这个概念，也就没有需要用户处理的噪音。
        const seen = new Set();
        const items = [];
        for (const x of entry?.items || []) {
          const sig = x.sig || signature(x.url);
          if (seen.has(sig)) continue;
          seen.add(sig);
          items.push({
            url: x.url, name: x.name, kind: x.kind, ts: x.ts, sig,
            hasCookie: !!(x.cookie), hasCdnAuth: !!(x.cdnAuth),
            referer: x.referer, quality: guessQuality(x.url),
            // 集号与来源：列表里要标「第 N 集」，一键抓取抓回来的还要能被认出来
            ep: Number(x.ep) || 0, fromBatch: !!x.fromBatch, fromScript: !!x.fromScript,
          });
        }

        const got = await chrome.storage.local.get('pushedSigs');
        const pushedMap = got && got.pushedSigs && typeof got.pushedSigs === 'object' ? got.pushedSigs : {};

        respond({
          ok: true,
          rev: tabRev.get(msg.tabId) || 0,
          // 「自动获取」开着没有：弹窗据此画按钮（停止获取 / 自动获取），刷新后自己回到关
          armed: armedOf(msg.tabId),
          title: entry?.title || '',
          pageUrl: entry?.pageUrl || '',
          // 脚本信息由「scripts」命令单独问（要读 config/，不该每 2 秒算一次）
          scriptFile: entry?.scriptFile || '',
          hasPanel: !!entry?.hasPanel,
          items: items.map(x => ({ ...x, pushedBefore: !!pushedMap[x.sig] })),
        });
      } else if (msg.cmd === 'sniff') {
        // 「自动获取」开关：开的时候会把没开期间已经播过的流补进来
        respond(await armTab(msg.tabId, !!msg.on));
      } else if (msg.cmd === 'push') {
        respond(await pushTab(msg.tabId, msg.urls));
      } else if (msg.cmd === 'remove') {
        // 手动删链接：用户比脚本更清楚哪条是广告/花絮。
        // 同时记进「本页删掉的指纹」，同一集再被嗅到时不会再冒出来。
        const entry = book.get(msg.tabId);
        let removed = 0;
        if (entry) {
          const urls = new Set(msg.urls || []);
          const sigs = new Set([...urls].map(u => signature(u)));
          // 用数组而不是 Set：要跟着 book 一起写进 session 存储，Set 序列化会变空对象
          entry.hidden = Array.isArray(entry.hidden) ? entry.hidden : [];
          entry.hiddenEp = entry.hiddenEp && typeof entry.hiddenEp === 'object' ? entry.hiddenEp : {};
          // 连「这条属于第几集」一起记：重新进到那一集时删掉的流才有机会回来，
          // 进别的集则不受影响（否则删一条等于给整部剧拉黑）
          for (const x of entry.items) {
            const s = x.sig || signature(x.url);
            if (!sigs.has(s) && !urls.has(x.url)) continue;
            if (!entry.hidden.includes(s)) entry.hidden.push(s);
            entry.hiddenEp[s] = Number(x.ep) || 0;
          }
          for (const s of sigs) if (!entry.hidden.includes(s)) entry.hidden.push(s);
          const before = entry.items.length;
          entry.items = entry.items.filter(x => !urls.has(x.url) && !sigs.has(x.sig || signature(x.url)));
          removed = before - entry.items.length;
          scheduleFlush();
        }
        respond({ ok: true, removed, left: entry ? entry.items.length : 0 });
      } else if (msg.cmd === 'scripts') {
        // 弹窗打开时问一次：这一页匹配到哪份脚本、依据是什么、库里都有哪些
        const info = await siteInfoOf(msg.tabId);
        const probe = await askFrame(msg.tabId, 0, { cmd: 'agentPanel' });
        const entry = book.get(msg.tabId);
        if (entry && probe && probe.panel) entry.hasPanel = !!probe.panel.present;
        respond({
          ...info,
          hasPanel: !!(probe && probe.panel && probe.panel.present),
          panelShown: panelShownOf(msg.tabId),
        });
      } else if (msg.cmd === 'setScript') {
        // 弹窗里手动换脚本：记下这一 tab 的选择（host 变了自动作废）
        let url = '';
        try { url = (await chrome.tabs.get(msg.tabId)).url || ''; } catch (_) { }
        setPickedFile(msg.tabId, msg.file, url);
        respond(await siteInfoOf(msg.tabId));
      } else if (msg.cmd === 'scriptRun') {
        respond(await scriptRun(msg.tabId));
      } else if (msg.cmd === 'scriptStatus') {
        respond(await scriptStatusOf(msg.tabId));
      } else if (msg.cmd === 'panelShow') {
        // 页面上那块脚本面板：默认藏起来，想看时从弹窗放出来
        const ok = await setPanelShown(msg.tabId, !!msg.show);
        respond({ ok, panelShown: panelShownOf(msg.tabId) });
      } else if (msg.cmd === 'scriptStop') {
        respond({ ok: true, ...(await driveStop()) });
      } else if (msg.cmd === 'clear') {
        clearTab(msg.tabId);
        respond({ ok: true });
      } else if (msg.cmd === 'ping') {
        respond(await pingProgram());
      } else if (msg.cmd === 'wake') {
        // 弹窗上「打开主程序」按钮：显式唤醒，并把结果（含失败原因）带回去
        respond(await wakeProgram());
      } else if (msg.cmd === 'gmFetch') {
        // 注入的油猴脚本要跨域：MAIN world 的 fetch 会被 CORS 挡死，这里替它发。
        // 只接受「这一页确实被我们注入过脚本」的标签页 —— 见 PRIVATE_HOST_RE 的注释。
        const e = sender && sender.tab ? book.get(sender.tab.id) : null;
        if (!e || !e.hasPanel) {
          respond({ ok: false, error: '这个页面没有运行注入脚本，拒绝代理请求' });
          return;
        }
        respond(await gmFetch(msg.req || {}));
      } else {
        respond({ ok: false, error: 'unknown cmd' });
      }
    } catch (e) {
      respond({ ok: false, error: String(e && e.message || e) });
    }
  })();
  return true;   // 异步响应
});

// 从 URL 里猜清晰度，方便用户在多条里挑（猜不到就留空）
function guessQuality(url) {
  const m = String(url).match(/(\d{3,4})x(\d{3,4})/) || String(url).match(/\/(\d{3,4})p?\//);
  if (!m) return '';
  return m[2] ? `${m[1]}x${m[2]}` : `${m[1]}p`;
}

// 恢复出来后立刻补一次暂存区：service worker 被回收再唤醒时，醒来那几条请求
// 会因为记录还没恢复而被当成「没开自动获取」（见 drainArmedPreArm）
restore().then(drainArmedPreArm);
