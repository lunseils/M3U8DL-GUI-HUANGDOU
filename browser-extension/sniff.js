// 嗅探与查重 —— 纯函数，无 chrome API，Node 里可直接 require 做单测。
//
// 这一层的依据来自本机 10 个短剧爬取脚本的共同做法（2048 / 57duanju / 橙果 / 荔枝 / 野果 /
// 黄果×2 / 黄瓜 / 黄豆 / 倍速合并），它们抓 m3u8 的路子只有三类，优先级也一样：
//
//   ① SSR/内嵌 payload 精确提取（ninePlayData、__NUXT_DATA__、window.__XXX__、HTML 里的 JSON 串）
//      —— 最快最准，且不会被「预加载」串到别的集；本文件负责从任意文本里把 m3u8 捞出来。
//   ② 网络嗅探（XHR/fetch Hook、Performance、video.src）—— 兜底，容易带上广告或多码率副本。
//   ③ 按 URL 模板逐集加载 —— 最后手段（插件里由后台标签页承担）。
//
// 三类都会碰到同一批问题，脚本们各自写了一遍，这里统一成纯函数：
//   · 同一集多个码率副本  → signature() 归一 + 调用方挑一条
//   · 跨集重复（A 集拿到 B 集的流）→ analyzeDuplicates()
//   · token 每次刷新都变，导致「同一个流」被当成两条 → signature() 去掉易变参数

const MAX_SCAN_TEXT = 4 * 1024 * 1024;

/** 每次刷新都变、或只跟会话相关的查询参数：判重时必须无视，否则永远判不出来。 */
const VOLATILE_PARAMS = new Set([
  'token', 'tk', 'auth', 'authorization', 'auth_key', 'authkey', 'sign', 'sig', 'signature',
  'expire', 'expires', 'exp', 'e', 't', 'ts', 'time', 'timestamp', 'nonce', 'rand', 'random',
  'r', 'k', 'key', 'secret', 'uk', 'uid', 'sid', 'session', 'hash', 'h', 'vkey', 'playid',
  'wssecret', 'wstime', 'txsecret', 'txtime', 'st', 'sk', 'cdn', 'domain', 'client_id',
]);

/** payload 里的斜杠常被转义成 \/ 或 \u002F，先还原再扫，否则正则一条都匹配不到。 */
function unescapePayload(text) {
  return String(text || '')
    .slice(0, MAX_SCAN_TEXT)
    .replace(/\\u002[fF]/g, '/')
    .replace(/\\\//g, '/')
    .replace(/&#0*47;|&#x0*2f;/gi, '/');
}

/** URL 末尾常粘着 JSON 标点（",  ,  ]  }  )  ;），剪掉再解析。 */
function trimTail(u) {
  return String(u || '').replace(/^[\s"'(\[=]+/, '').replace(/[,;)}\]]+$/, '');
}

/**
 * 从任意文本（HTML / JSON / JS 变量）里提取 m3u8 地址，按 first-seen 去重。
 * @param {string} text 原始文本
 * @param {string} baseUrl 相对地址的基准（就是抓这段文本的页面地址）
 */
function extractM3u8(text, baseUrl) {
  const s = unescapePayload(text);
  const out = [];
  const seen = new Set();

  const push = raw => {
    const abs = absolute(trimTail(raw), baseUrl);
    if (!abs) return;
    if (!/\.m3u8(?:$|[?#])/i.test(abs)) return;
    const sig = signature(abs);
    if (seen.has(sig)) return;
    seen.add(sig);
    out.push(abs);
  };

  // 绝对 / 协议相对
  for (const m of s.matchAll(/(?:https?:)?\/\/[^\s"'`<>\\]{1,2000}?\.m3u8(?:\?[^\s"'`<>\\]*)?/gi)) push(m[0]);
  // 根相对：payload 里常写成 /hls/1.m3u8，脚本们也都是这样捞的
  for (const m of s.matchAll(/(?:^|["'\s(=,:])(\/[^\s"'`<>\\]{1,2000}?\.m3u8(?:\?[^\s"'`<>\\]*)?)/gi)) push(m[1]);

  return out;
}

/**
 * 在一个 m3u8 地址附近找它的集号。先看地址自己（/hls/12.m3u8、/video/abc/12/index.m3u8），
 * 再看前文 320 字内最后一个「第 N 集」/ "n":N / "index":N。
 * 返回 0 表示看不出集号 —— 调用方据此决定要不要把它当成「整剧清单」。
 */
function episodeNumberNear(text, index, url) {
  // 地址自带集号：/hls/12.m3u8，或 /video/abc/12/index.m3u8
  const own = String(url || '').match(/(?:[/_=-])(\d{1,4})\.(?:m3u8|mpd)(?:\?|$)/i)
    || String(url || '').match(/(?:[/_=-])(\d{1,4})\/[^/]{1,40}\.(?:m3u8|mpd)(?:\?|$)/i);
  if (own) return Number(own[1]) || 0;

  const back = String(text || '').slice(Math.max(0, index - 320), index);
  const re = /(?:第\s*(\d{1,4})\s*[集话期]|["']?(?:n|ep|episode|epis|index|idx|ji|num|no|sort|order|chapter|seq|part)["']?\s*[:=]\s*["']?(\d{1,4}))/gi;
  let m;
  let last = 0;
  while ((m = re.exec(back))) last = Number(m[1] || m[2]) || 0;
  return last;
}

/**
 * 从整页/整段 payload 里抽「集号 → m3u8」对照表 —— 就是脚本里「一次把整部剧的地址全捞出来」。
 * 只在能看出集号时才收，所以普通页面（只有一条流、周围没有编号）会返回空数组。
 * @returns {{n:number,url:string}[]} 按集号升序
 */
function collectEpisodeUrls(text, baseUrl) {
  const s = unescapePayload(text);
  const out = new Map();
  // 绝对地址、协议相对、根相对一次匹配（前面只做「从哪儿开始」的短交替，后面不再分叉，
  // 否则惰性量词 + 长交替在 V8 上会漏掉根相对地址）
  const re = /(?:https?:\/\/|\/\/|\/)[^\s"'`<>\\]{1,1200}?\.(?:m3u8|mpd)(?:\?[^\s"'`<>\\]*)?/gi;
  let m;
  while ((m = re.exec(s))) {
    const abs = absolute(trimTail(m[0]), baseUrl);
    if (!abs) continue;
    const n = episodeNumberNear(s, m.index, abs);
    if (!n || n > 5000) continue;
    if (!out.has(n)) out.set(n, abs);       // 同集号先到先得（多半是 current 字段）
  }
  return [...out.entries()].map(([n, url]) => ({ n, url })).sort((a, b) => a.n - b.n);
}

function absolute(u, baseUrl) {
  if (!u) return '';
  try {
    const abs = baseUrl ? new URL(u, baseUrl).href : new URL(u).href;
    return /^https?:/i.test(abs) ? abs : '';
  } catch (_) {
    return '';
  }
}

/**
 * 判重用的「指纹」：忽略易变查询参数、参数顺序；保留路径与稳定参数。
 * 返回 host + path + 稳定参数（已排序），同一集的多个 token 版本因此会撞成同一个 key。
 */
function signature(url) {
  let u;
  try { u = new URL(url); } catch (_) { return String(url || ''); }

  const keep = [];
  for (const [k, v] of u.searchParams) {
    if (!VOLATILE_PARAMS.has(k.toLowerCase())) keep.push([k, v]);
  }
  keep.sort((a, b) => (a[0] === b[0] ? (a[1] < b[1] ? -1 : a[1] > b[1] ? 1 : 0) : a[0] < b[0] ? -1 : 1));

  const q = keep.map(([k, v]) => `${k}=${v}`).join('&');
  return u.host.toLowerCase() + u.pathname + (q ? '?' + q : '');
}

/**
 * 播放列表所在的目录（去掉文件名）：`…/media/a/b/1080/index.m3u8` → `…/media/a/b/1080/`。
 */
function streamDir(url) {
  try {
    const u = new URL(url);
    return u.origin + u.pathname.replace(/\/[^/]*$/, '/');
  } catch (_) { return ''; }
}

/** 主列表：`…/master.m3u8`（谁有它谁就带全部码率，优先留这条）。 */
function isMasterPlaylist(url) {
  return /\/master\.m3u8(?:$|[?#])/i.test(String(url || ''));
}

// 只有这些名字的子目录才算「码率变体」，避免把 `/media/x/1/` 和 `/media/x/10/`
// 当成同一套（纯前缀比较会犯这个错）。
const QUALITY_DIR = /^(?:\d{3,4}p?|hd|fhd|uhd|sd|ld|high|low|auto|h264|h265)$/i;

/**
 * 两条地址是不是「同一套流」。
 *
 * 一集的正片在浏览器里会出现两次请求：主列表 `…/master.m3u8` 和它里面的码率变体
 * `…/1080/index.m3u8`。对「一集一条」的短剧来说这是同一个东西，两条都留着，列表里
 * 就是「剧名 第01集」两行，推给程序就是两条同名任务。
 *
 * 判据是「同一目录」或「父目录 + 码率子目录」，所以音视频分离的站
 * （`…/video/index.m3u8` 与 `…/audio/index.m3u8`）不会被并掉。
 */
function sameStreamSet(a, b) {
  const da = streamDir(a);
  const db = streamDir(b);
  if (!da || !db) return false;
  if (da === db) return true;
  const [short, long] = da.length < db.length ? [da, db] : [db, da];
  if (!long.startsWith(short)) return false;
  return QUALITY_DIR.test(long.slice(short.length).replace(/\/$/, ''));
}

/**
 * 重复分析：同指纹只留第一条，后面的标 dupOf（=第一条的下标）并计入 dupCount。
 * 脚本里的用法是「每集只取第一条 + 跨集去重」，这里给的是同一件事的通用实现。
 */
function analyzeDuplicates(items) {
  const first = new Map();
  let dupCount = 0;
  const out = (items || []).map((it, i) => {
    const sig = signature(it && it.url);
    const of = first.get(sig);
    if (of !== undefined) {
      dupCount++;
      return Object.assign({}, it, { sig, dupOf: of });
    }
    first.set(sig, i);
    return Object.assign({}, it, { sig, dupOf: -1 });
  });
  return { items: out, dupCount };
}

/**
 * 同一集抓到多条时挑哪条：按域名分组，取「出现次数最多」那一组的第一条。
 * 依据是脚本里的实测 —— 正片会请求主列表 + 多个码率变体，广告只有孤零零一条。
 */function pickHit(hits) {
  if (!hits || !hits.length) return null;
  const byHost = new Map();
  for (const h of hits) {
    let host = '?';
    try { host = new URL(h.url).hostname; } catch (_) { }
    if (!byHost.has(host)) byHost.set(host, []);
    byHost.get(host).push(h);
  }
  let pick = hits;
  let bestN = 0;
  for (const arr of byHost.values()) {
    if (arr.length > bestN) { bestN = arr.length; pick = arr; }
  }
  return pick[0];
}

/** 从一批静态提取结果里挑正片：优先非广告域名（含 ad/preroll/promo 的排后面）。 */
function pickPlayable(urls) {
  if (!urls || !urls.length) return '';
  const isAd = u => /(?:^|[./_-])(?:ad|ads|adv|preroll|promo|trailer|preview|sample)(?:[./_-]|$)/i.test(u);
  const clean = urls.filter(u => !isAd(u));
  return (clean.length ? clean : urls)[0];
}

/**
 * 每标签列表的裁剪：脚本行与嗅探行分开算配额。
 *
 * 页面嗅探（webRequest）会随播放不停往列表里加东西 —— 广告、码率变体、下一集预加载，
 * 留太多只会把 session 存储撑爆，所以嗅探行只留最近 maxSniff 条。
 * 但脚本一次性交出来的整部剧不能按这个尺度砍：56 集的剧按 40 条裁，
 * 用户看到就是「少了一半」，被裁掉的还正好是排在后面的那些集（新条目反而在表头）。
 * 所以脚本/批量行单独给配额（一集一条，够装下一部超长剧）。
 *
 * items 按「新→旧」排列（入库用 unshift），保持原顺序返回。
 */
function trimTabItems(items, maxSniff, maxScript) {
  const list = Array.isArray(items) ? items : [];
  const sn = maxSniff > 0 ? maxSniff : 0;
  const sc = maxScript > 0 ? maxScript : 0;
  let nSn = 0, nSc = 0;
  const keep = new Set();
  for (const x of list) {
    if (x && (x.fromScript || x.fromBatch)) {
      if (nSc++ >= sc) continue;
    } else if (nSn++ >= sn) {
      continue;
    }
    keep.add(x);
  }
  if (keep.size === list.length) return list;
  return list.filter(x => keep.has(x));
}

if (typeof module !== 'undefined' && module.exports) {
  module.exports = {
    extractM3u8, collectEpisodeUrls, episodeNumberNear,
    signature, analyzeDuplicates, pickHit, pickPlayable, trimTabItems, unescapePayload, VOLATILE_PARAMS,
  };
}
