// 选集列表推断 —— 纯函数，无 chrome API，Node 里可直接 require 做单测。
//
// 输入是「页面抓到的原始素材」（同源链接 + 正文文本），输出是「集数模板」：
//   template: https://host/play/slug/{ep}
//   total:    42
// 有了这两样，批量抓取就只是把 {ep} 换成 1..42 逐页加载。
//
// 为什么不直接认站点：短剧站每周换域名、换路径风格，写死规则一周就废。
// 只用「同一路径模板下集号连续递增」这个通用特征，加上正文里的「共 N 集」校正。

const MAX_HREF = 4000;
const MAX_EP = 3000;

function safeUrl(href, base) {
  try {
    const u = new URL(String(href), base);
    if (u.protocol !== 'http:' && u.protocol !== 'https:') return null;
    return u;
  } catch (_) {
    return null;
  }
}

// 集号在 URL 里的位置：优先路径最后一段纯数字，其次常见 query 键
function detectEp(u) {
  const segs = u.pathname.split('/').filter(Boolean);
  for (let i = segs.length - 1; i >= 0; i--) {
    const s = segs[i];
    if (!/^\d{1,4}$/.test(s)) continue;
    const n = parseInt(s, 10);
    if (n >= 1 && n <= MAX_EP) return { n, where: 'path', index: i };
  }
  const keys = ['ep', 'episode', 'epis', 'eps', 'ji', 'index', 'idx', 'num', 'no', 'n'];
  const search = u.search || '';
  for (const k of keys) {
    const re = new RegExp('[?&]' + k + '=(\\d{1,4})(?=&|$)');
    const m = search.match(re);
    if (!m) continue;
    const n = parseInt(m[1], 10);
    if (n >= 1 && n <= MAX_EP) return { n, where: 'query', key: k };
  }
  return null;
}

// 把集号位置换成 {ep}，其余原样保留（含 query 里的 token）
function makeTemplate(u, hit) {
  if (hit.where === 'path') {
    const segs = u.pathname.split('/').filter(Boolean);
    segs[hit.index] = '{ep}';
    const tail = /\/$/.test(u.pathname) ? '/' : '';
    return u.origin + '/' + segs.join('/') + tail + (u.search || '');
  }
  const re = new RegExp('([?&]' + hit.key + '=)(\\d{1,4})(?=&|$)');
  return u.origin + u.pathname + (u.search || '').replace(re, '$1{ep}');
}

// 当前地址像不像「某一集」—— 用来在页面没有选集链接时兜底
function isLikelyEpisodeUrl(u, hit, total) {
  if (!hit) return false;
  if (hit.where === 'query') return ['ep', 'episode', 'ji', 'index', 'idx', 'num'].includes(hit.key);
  const segs = u.pathname.split('/').filter(Boolean);
  if (segs.length < 2) return false;                       // /123 单独一段更像详情页 id
  if (hit.index !== segs.length - 1) return false;         // 集号总在最后一段
  const prev = segs[hit.index - 1] || '';
  // drama/detail 这类段名通常是详情页（/drama/123 的 123 是剧 id），不算播放页关键字
  if (/^(play|watch|video|vod|ep|episode|eps|v|p|mv)$/i.test(prev)) return true;
  // slug 形式的播放页（/play/abc/5）识别不出关键字，用「集号不超过总集数」兜住；
  // 详情页 id（/drama/123 + 共 30 集）会因 123 > 30 被排除
  return total >= 2 && hit.n <= total;
}

function cleanTitleText(s, pageUrl) {
  let t = String(s || '').replace(/\s+/g, ' ').trim();
  if (t) {
    t = t
      .replace(/\s*[-_|·—]\s*(?:在线观看|免费观看|在线播放|高清完整版|完整版|HD)\s*$/i, '')
      .replace(/\s*第\s*\d+\s*集\s*$/i, '')
      .replace(/\s*[-_|·—]\s*[^-_|·—]{1,18}$/, '');
  }
  if (!t) {
    try { t = new URL(pageUrl).hostname.replace(/^www\./, ''); } catch (_) { t = ''; }
  }
  return t.replace(/[<>:"/\\|?*\x00-\x1F]/g, ' ').replace(/\s+/g, ' ').trim().slice(0, 80);
}

// 正文里的总集数：「共 42 集」「全 42 集」「更新至 42 集」「42 集全」
function totalFromText(text) {
  const s = String(text || '');
  let best = 0;
  const grab = re => {
    const g = new RegExp(re.source, re.flags.includes('g') ? re.flags : re.flags + 'g');
    let m;
    while ((m = g.exec(s))) best = Math.max(best, parseInt(m[1], 10) || 0);
  };
  grab(/(?:共|全|更新至|更新到|合计)\s*(\d{1,4})\s*集/);
  grab(/(\d{1,4})\s*集\s*全/);
  // 「第 42 集」这种选集按钮文字，取最大值
  grab(/第\s*(\d{1,4})\s*集/);
  return best >= 1 && best <= MAX_EP ? best : 0;
}

function inferEpisodePlan(raw) {
  const pageUrl = String((raw && raw.url) || '');
  const hrefs = Array.isArray(raw && raw.hrefs) ? raw.hrefs.slice(0, MAX_HREF) : [];
  const text = String((raw && raw.text) || '').slice(0, 30000);
  const pageOrigin = pageUrl ? safeUrl(pageUrl)?.origin || '' : '';

  const plan = {
    ok: false,
    total: 0,
    template: '',
    found: 0,
    missing: [],
    source: '',
    title: cleanTitleText((raw && (raw.h1 || raw.title)) || '', pageUrl),
    note: '',
    numbers: [],
  };

  // ---- 1) 按「模板」给同源链接分组，看哪一组里的集号最多 ----
  const groups = new Map();   // template -> Set(n)
  for (const h of hrefs) {
    const u = safeUrl(h, pageUrl);
    if (!u) continue;
    if (pageOrigin && u.origin !== pageOrigin) continue;   // 选集链接都是同源
    const hit = detectEp(u);
    if (!hit) continue;
    const tpl = makeTemplate(u, hit);
    let set = groups.get(tpl);
    if (!set) { set = new Set(); groups.set(tpl, set); }
    set.add(hit.n);
  }

  let best = null;   // { tpl, nums, max, span }
  for (const [tpl, set] of groups) {
    if (set.size < 2) continue;
    const nums = [...set].sort((a, b) => a - b);
    const max = nums[nums.length - 1];
    const span = max - nums[0] + 1;
    // 集号必须基本连续：3 条以上时填充率不低于 60%，只有 2 条时必须相邻
    if (set.size >= 3 && span / nums.length > 1.7) continue;
    if (set.size === 2 && span > 2) continue;
    if (!best || nums.length > best.nums.length || (nums.length === best.nums.length && max > best.max)) {
      best = { tpl, nums, max, span };
    }
  }

  const textTotal = totalFromText(text);
  const linksMax = best ? best.max : 0;
  const total = Math.max(textTotal, linksMax);

  if (total < 2) {
    plan.note = '这个页面看着只有一集（没找到选集列表，正文也没有「共 N 集」）';
    return plan;
  }

  // ---- 2) 定模板：选集链接可信度高；否则用当前地址兜底 ----
  let template = best ? best.tpl : '';
  let source = best ? 'links' : '';

  if (!template) {
    const cur = safeUrl(pageUrl);
    const hit = cur ? detectEp(cur) : null;
    if (cur && hit && isLikelyEpisodeUrl(cur, hit, total)) {
      template = makeTemplate(cur, hit);
      source = 'url';
    }
  }

  if (!template) {
    plan.note = '没识别出选集链接和地址规律，请展开「高级」手动填链接模板';
    plan.total = total;
    return plan;
  }

  // ---- 3) 缺失集号（多半是试看/会员集，仍会去试一遍）----
  const have = new Set(best ? best.nums : []);
  const missing = [];
  for (let i = 1; i <= total; i++) if (!have.has(i) && missing.length < 200) missing.push(i);

  plan.ok = true;
  plan.total = total;
  plan.template = template;
  plan.found = have.size;
  plan.missing = missing;
  plan.source = source;
  plan.numbers = best ? best.nums : [];
  if (textTotal && linksMax && textTotal > linksMax) {
    plan.note = `选集只列出 ${linksMax} 集，正文写共 ${textTotal} 集，按 ${total} 集抓`;
  }
  return plan;
}

if (typeof module !== 'undefined' && module.exports) {
  module.exports = { inferEpisodePlan, detectEp, makeTemplate, cleanTitleText, totalFromText, isLikelyEpisodeUrl };
}
