// M3U8DL 推送器 — 弹窗逻辑
//
// 列表用 DOM 拼装（不用 innerHTML）：页面标题和 URL 都来自外部网页，拼字符串等于给 XSS 开门。
//
// 这一版的流程：站点 → 脚本 → 运行 → 收行
//   · 站点与脚本的匹配在后台上做（config/ 里的文件名 + 脚本头部的 @match），弹窗只显示结论；
//   · 运行脚本 = 注入 / 复用页面上的油猴脚本 → 点它的「开始」→ 每 700ms 读一遍它画出来的行；
//   · 抓到的行只进弹窗列表，不自动推送 —— 用户核对完再点「推送到程序」。

const $ = sel => document.querySelector(sel);
let tabId = -1;
let items = [];
let seenUrls = new Set();   // 上一次渲染过的条目（用来判断「这条是新冒出来的」）
let lastRev = -1;
let scriptInfo = null;      // 后台匹配结果
let pickValue = 'auto';     // 'auto' | 脚本文件名
let panelShown = false;     // 页面上的脚本面板是不是显示状态（默认隐藏）
let autoOn = false;         // 「自动获取」开着没有（后台记账，刷新页面后回到关）
let running = false;
let hasCompleted = false;   // 本页已经跑完一轮：下一步该推送，而不是再跑一次
let pollTimer = null;
let listSig = '';           // 上一次渲染的列表指纹（内容没变就不重建 DOM）

// ---------------------------------------------------------------- 初始化

async function init() {
  const [tab] = await chrome.tabs.query({ active: true, currentWindow: true });
  tabId = tab ? tab.id : -1;

  await refreshStatus();
  await loadScripts();
  await refreshList();
  await refreshScript();
  await refreshPushStatus();
  // 后台推成功一条就即时亮起状态条：弹窗不用重开，也不用等下一轮轮询
  try {
    chrome.storage.onChanged.addListener((changes, area) => {
      if (area === 'local' && changes.lastPush) refreshPushStatus();
    });
  } catch (e) {}
  // 页面还在加载时列表会不断变长，弹窗开着就跟着刷新
  setInterval(refreshList, 2000);
}

function send(msg) {
  return chrome.runtime.sendMessage(msg).catch(() => null);
}

/** 把后台记下的最近一次成功推送画到状态条（自动 / 手动共用一条记录）。 */
async function refreshPushStatus() {
  const el = $('#pushStatus');
  if (!el) return;
  try {
    const got = await chrome.storage.local.get('lastPush');
    const p = got && got.lastPush;
    // 只显示本标签页的战绩：别的标签页推了多少，跟当前列表对不上
    // added=0 也可能是程序判重成功，照样要显示（否则用户以为没推）
    if (!p || (p.tabId && p.tabId !== tabId)) { el.hidden = true; return; }
    const bits = [`${p.mode || '推送'}成功 · ${p.added} 条`];
    if (p.skipped) bits.push(`跳过 ${p.skipped}`);
    if (p.merged) bits.push(`合并 ${p.merged}`);
    $('#pushStatusText').textContent = bits.join(' · ');
    const t = new Date(p.at || Date.now());
    $('#pushStatusTime').textContent = t.toLocaleTimeString('zh-CN', { hour12: false });
    el.title = `${p.title ? p.title + ' · ' : ''}端口 ${p.port || '—'} · ${t.toLocaleString('zh-CN', { hour12: false })}`;
    el.hidden = false;
  } catch (e) {
    el.hidden = true;
  }
}

// ---------------------------------------------------------------- 脚本

/**
 * 填「脚本」下拉。
 *
 * 选项由后台按 config/index.json 生成 —— 库里放几份脚本就列几项，弹窗里不写死文件名，
 * 以后加脚本只改 config/ 一处。
 */
async function loadScripts() {
  const sel = $('#scriptPick');
  const r = await send({ cmd: 'scripts', tabId });
  if (!r || !r.ok) {
    $('#scriptInfo').textContent = '读不到脚本库（config/index.json）';
    return;
  }
  scriptInfo = r;
  panelShown = !!r.panelShown;

  sel.textContent = '';
  const add = (v, label) => {
    const o = document.createElement('option');
    o.value = v;
    o.textContent = label;
    sel.appendChild(o);
  };
  add('auto', '自动匹配');
  for (const a of r.list || []) add(a.file, a.name);

  pickValue = r.picked || 'auto';
  sel.value = pickValue;
  if (sel.value !== pickValue) {      // 记住的脚本已经不在了：退回自动
    pickValue = 'auto';
    sel.value = 'auto';
  }
  renderScriptMeta();
}

function renderScriptMeta() {
  const sel = $('#scriptPick');
  const info = $('#scriptInfo');
  const hint = $('#scriptHint');

  const picked = pickValue !== 'auto';
  sel.classList.toggle('forced', picked);
  updatePanelToggle();

  if (scriptInfo && scriptInfo.file) {
    const how = picked ? '手动选择' : (scriptInfo.auto ? scriptInfo.auto.why : '自动匹配');
    info.textContent = `${scriptInfo.name} · ${how}`;
    info.title = picked
      ? `手动指定：${scriptInfo.file}（换回「自动匹配」即恢复）`
      : `自动匹配依据：${(scriptInfo.auto && scriptInfo.auto.why) || '站名 / 域名'}`;
    hint.hidden = true;
  } else {
    info.textContent = scriptInfo && scriptInfo.host ? `未匹配到脚本（${scriptInfo.host}）` : '未匹配到脚本';
    info.title = '';
    hint.hidden = false;
    hint.textContent = '没匹配到脚本：把对应的 .js 放进 config/ 并在 index.json 里登记一行，或在下拉里手动选一套。';
  }
  // 按钮文字/启用状态/完成态的主次关系只有这一处出口
  setRunning(running);
}

/** 脚本面板显隐开关：默认隐藏（页面干净，进度看弹窗），想看脚本自己的界面时点它。 */
function updatePanelToggle() {
  const btn = $('#panelToggle');
  if (!btn) return;
  const has = !!(scriptInfo && scriptInfo.file);
  btn.hidden = !has;
  btn.textContent = panelShown ? '隐藏脚本面板' : '显示脚本面板';
  btn.title = '脚本面板在页面上默认隐藏：进度看这里就够。想看脚本自己的界面 / 手动操作时点这个。';
}

/** 手动换脚本：只记下选择，不自动开跑（跑不跑由「运行脚本抓取」决定）。 */
async function pickScript(v) {
  if (running) return;
  pickValue = v;
  const r = await send({ cmd: 'setScript', tabId, file: v });
  if (!r || !r.ok) {
    toast('没记住这个选择，请再试一次', true);
    return;
  }
  scriptInfo = r;
  pickValue = r.picked || 'auto';
  $('#scriptPick').value = pickValue;
  renderScriptMeta();
  renderSub();
}

async function runScript() {
  if (running) return;
  if (tabId < 0) { toast('这个页面不支持', true); return; }

  const btn = $('#scriptRun');
  btn.disabled = true;
  btn.textContent = '启动中…';
  const r = await send({ cmd: 'scriptRun', tabId });
  if (!r || !r.ok) {
    btn.disabled = false;
    btn.textContent = '运行脚本抓取';
    toast((r && r.error) || '运行失败', true);
    return;
  }
  panelShown = !!r.panelShown;
  updatePanelToggle();
  // 新一轮开始：把上一批的「完成态」收回去，避免同时出现两个主操作
  hasCompleted = false;
  $('#scriptPush').hidden = true;
  $('#scriptRun').classList.add('primary');
  $('#scriptRun').classList.remove('ghost');
  toast(`已运行「${r.name || r.file || '脚本'}」· 抓到的会进下方列表`);
  setRunning(true);
  $('#scriptProg').hidden = false;
  $('#scriptText').textContent = '脚本已启动，正在等它出结果…';
  const fill = $('#barFill');
  fill.classList.remove('indet');     // 上一批残留的流动条要摘掉，否则宽度设置不生效
  fill.style.width = '0%';
  poll();
}

async function stopScript() {
  $('#scriptStop').disabled = true;
  await send({ cmd: 'scriptStop', tabId });
  $('#scriptStop').disabled = false;
  toast('已请求脚本停止，已抓到的会留在列表里等你核对推送');
  refreshScript();
}

/** 轮询脚本面板：新出现的行由后台收走并推送，这里只负责显示进度。 */
function poll() {
  if (pollTimer) return;
  pollTimer = setInterval(async () => {
    const r = await send({ cmd: 'scriptStatus', tabId });
    if (!r) return;
    renderScript(r);
    if (!r.running && pollTimer) { clearInterval(pollTimer); pollTimer = null; }
  }, 700);
}

function renderScript(r) {
  if (!r || r.idle) { resetScriptUI(); return; }
  if (typeof r.panelShown === 'boolean') {
    panelShown = r.panelShown;
    updatePanelToggle();
  }
  $('#scriptProg').hidden = false;

  const fill = $('#barFill');
  const got = Math.max(0, Number(r.rows) || 0);
  // 总集数只从面板的「共 N 集」来。拿不到就是 0 —— 绝不能拿「已出集数」当分母：
  // 那样第一行出来就是 100%，进度条一冒头就满了，看着像卡死（这正是原来的 BUG）。
  const known = Math.max(0, Number(r.total) || 0);

  if (!r.running) {
    // 收尾：抓到了就填满；一条都没有就留空，别拿 100% 骗人
    fill.classList.remove('indet');
    fill.style.width = got ? '100%' : '0%';
  } else if (known > 0) {
    fill.classList.remove('indet');
    // 3% 起步：第一条行出来时能看见条动了，空条看着像没启动
    fill.style.width = Math.max(3, Math.min(100, Math.round((got / known) * 100))) + '%';
  } else {
    // 不知道总集数：改成流动条，表示「在跑，但还剩多少不知道」，
    // 而不是编一个百分比出来
    fill.classList.add('indet');
    fill.style.width = '';
  }

  if (r.running) {
    hasCompleted = false;
    $('#scriptPush').hidden = true;
    const cnt = known > 0 ? `${Math.min(got, known)}/${known} 集` : `已出 ${got} 集`;
    // 抓取只入库不推送：这里报「已收 N 条」，别再写推送数字，免得用户以为已经推过了
    $('#scriptText').textContent = `脚本运行中 · ${cnt} · 已收 ${got} 条，待手动推送`;
    poll();
  } else {
    hasCompleted = true;
    $('#scriptText').textContent = r.summary || `已收 ${got} 条，请在列表核对后手动推送`;
    if (pollTimer) { clearInterval(pollTimer); pollTimer = null; }
    if (r.error) toast(r.error, true);
    refreshList();
  }
  setRunning(!!r.running);
}

/**
 * 把脚本运行区打回「没跑过」。
 *
 * 页面刷新 / 换集时由 refreshList 调用：后台已经把 drive 丢掉（见 resetDrive），
 * 这里清掉轮询定时器和残留的进度条、集数、摘要，免得新页面上还挂着上一页的战绩。
 */
function resetScriptUI() {
  if (pollTimer) { clearInterval(pollTimer); pollTimer = null; }
  hasCompleted = false;
  $('#scriptProg').hidden = true;
  $('#scriptText').textContent = '';
  $('#scriptPush').hidden = true;
  const fill = $('#barFill');
  if (fill) {
    fill.classList.remove('indet');
    fill.style.width = '0%';
  }
  // 新文档里脚本面板还没被注入，「显示/隐藏脚本面板」也得跟着回到默认
  panelShown = false;
  updatePanelToggle();
  setRunning(false);
}

async function refreshScript() {
  const r = await send({ cmd: 'scriptStatus', tabId });
  if (!r || r.idle) { resetScriptUI(); return; }
  renderScript(r);
}

function setRunning(on) {
  running = on;
  document.body.classList.toggle('batching', on);
  $('#scriptPick').disabled = on;
  $('#scriptRun').hidden = on;
  $('#scriptStop').hidden = !on;
  if (!on) {
    $('#scriptRun').hidden = false;
    $('#scriptRun').disabled = !(scriptInfo && scriptInfo.file);
    // 完成态：推送升成右侧主按钮，运行降成「重新抓取」；没跑过就维持原样
    const done = hasCompleted && !!(scriptInfo && scriptInfo.file);
    $('#scriptRun').textContent = done ? '重新抓取' : '运行脚本抓取';
    $('#scriptRun').classList.toggle('primary', !done);
    $('#scriptRun').classList.toggle('ghost', done);
    $('#scriptPush').hidden = !done;
  }
}

async function refreshStatus() {
  const el = $('#status');
  const text = $('#statusText');
  try {
    const r = await chrome.runtime.sendMessage({ cmd: 'ping' });
    if (r && r.ok) {
      el.className = 'status online';
      text.textContent = `已连接 :${r.port}`;
      return;
    }
  } catch (_) { }
  el.className = 'status offline';
  text.textContent = '程序未连接';
}

/**
 * 直接把标题栏状态灯打回「未连接」。
 *
 * 用在有确凿证据的时候：手动推送推不进去，就说明程序确实没在跑 —— 这时再打一次 /ping 是多余往返，
 * 而且旧实现这里是空的，用户会看到标题栏「已连接 :18981」和提示条「程序未启动」同时出现，自相矛盾。
 */
function markOffline() {
  const el = $('#status');
  if (el) el.className = 'status offline';
  const text = $('#statusText');
  if (text) text.textContent = '程序未连接';
}

// ---------------------------------------------------------------- 列表

async function refreshList() {
  if (tabId < 0) return;
  let r;
  try {
    r = await chrome.runtime.sendMessage({ cmd: 'get', tabId });
  } catch (_) { return; }
  if (!r || !r.ok) return;

  // 页面换过了（刷新 / 换集）：运行时状态属于上一个文档，必须先清再挂新的。
  // 以前只在 !running 时补一次 refreshScript —— 刷新那一刻 running 还是 true，
  // 于是进度条、集数、摘要全都留在屏幕上，看着就是「状态不跟着刷新」。
  const changed = r.rev !== lastRev;
  if (changed) {
    const first = lastRev < 0;
    lastRev = r.rev;
    if (!first) {
      resetScriptUI();
      // 换了站 / 换了集，匹配结果也要重新算：不然标题下面还挂着上一个站匹配到的脚本名
      loadScripts();
    }
    refreshScript();
  }

  items = r.items || [];
  $('#pageTitle').textContent = r.title || '当前标签页';
  autoOn = !!r.armed;
  renderAuto();
  renderSub();
  renderList();
}

/**
 * 「自动获取」按钮。
 *
 * 只在状态变了才动 DOM：refreshList 每 2 秒跑一次，每次都重设文字会把按钮的
 * hover / 焦点打断，看着像在闪。开着的时候标题也换掉，用户一眼知道「现在在抓」。
 */
function renderAuto() {
  const btn = $('#autoGet');
  if (!btn) return;
  const want = autoOn ? '停止获取' : '自动获取';
  if (btn.textContent !== want) btn.textContent = want;
  btn.classList.toggle('on', autoOn);
  btn.title = autoOn
    ? '正在抓取这一页的 m3u8：换集 / 播放新视频会自动进列表，再点一次停止（列表保留）'
    : '点击后开始抓取当前页面发出的 m3u8（换到别的站自动关闭）';
}

/** 开 / 关「自动获取」。开的时候后台会把「没开期间已经播过」的流一并补进来。 */
async function toggleAuto() {
  const btn = $('#autoGet');
  if (!btn || btn.disabled) return;
  btn.disabled = true;
  const r = await send({ cmd: 'sniff', tabId, on: !autoOn });
  btn.disabled = false;
  if (!r || !r.ok) {
    toast(`获取失败：${(r && r.error) || '后台没有响应'}`, true);
    return;
  }
  autoOn = !!r.armed;
  renderAuto();
  await refreshList();
  if (!autoOn) { toast('已停止获取（列表保留）'); return; }
  toast(r.added
    ? `开始获取 · 已补进 ${r.added} 条，之后播放的会自动进来`
    : '开始获取 · 这一页还没发出 m3u8，去点播放');
}

function renderSub() {
  const el = $('#pageSub');
  // 脚本名与匹配依据已经在「脚本」区那一行显示，这里只留列表规模，不再重复一遍
  if (!items.length) { el.hidden = true; return; }
  el.hidden = false;
  el.textContent = `已获取 ${items.length} 条`;
  el.title = scriptInfo && scriptInfo.auto ? `匹配依据：${scriptInfo.auto.why}` : '';
}

function renderList() {
  const list = $('#list');
  if (items.length === 0) {
    // 列表清空后「见过」的集合必须一起清：否则页面刷新 / 换集后重新冒出来的同一批地址
    // 会被当成老条目，去沿用一份已经不在 DOM 里的勾选快照 —— 结果整列都是未勾选。
    if (list.childElementCount !== 1 || seenUrls.size !== 0) {
      list.replaceChildren(makeEmpty());
      seenUrls = new Set();
      listSig = '';
    }
    $('#push').disabled = true;
    syncSelectAll();
    return;
  }

  // 内容没变就完全不碰 DOM：refreshList 每 2 秒跑一次，30 行整表重建会把 hover、
  // 焦点和鼠标按住拖选全部打断（用户正在勾选时最明显）。
  // 指纹必须覆盖每一处画出来的东西（含 Cookie ✓ / 已推送 / 画质），只比 url 会让
  // 这些标记冻在第一次渲染时的状态上。
  const sig = items.map(x =>
    `${x.url}|${Number(x.ep) || 0}|${x.name || ''}|${x.kind || ''}|${x.quality || ''}` +
    `|${x.hasCookie ? 1 : 0}|${x.hasCdnAuth ? 1 : 0}|${x.referer || ''}|${x.pushedBefore ? 1 : 0}`
  ).join('\n');
  if (sig === listSig && list.childElementCount) { syncSelectAll(); return; }
  listSig = sig;

  const checked = new Set([...list.querySelectorAll('input[data-url]:checked')].map(i => i.dataset.url));
  // 已经在屏上的条目沿用用户自己的勾选；新冒出来的一律默认选中。
  // 不再拿 pushedBefore 参与判断：脚本抓到的行只进列表，推没推过由「推送到程序」决定
  // 「已推送」标记，旧逻辑据此把它们留成未勾选 —— 用户看到的就是「新出的链接不自动选中」。
  // 重复推送不吃亏：程序侧按流指纹判重，只会回一句「已在队列里」。
  const prevSeen = seenUrls;
  const nextSeen = new Set();

  const frag = document.createDocumentFragment();
  for (const it of sortItems(items)) {
    nextSeen.add(it.url);
    const on = prevSeen.has(it.url) ? checked.has(it.url) : true;
    frag.appendChild(makeItem(it, on));
  }
  seenUrls = nextSeen;
  list.replaceChildren(frag);
  $('#push').disabled = false;
  syncSelectAll();
}

/**
 * 列表排序：有集号的按集号升序（1、2、3…），没集号的按时间倒序排在后面。
 *
 * 库房里的条目是「谁先进谁在后面」，脚本跑出来的行是逐条追加的，
 * 直接照原序渲染就是抓取顺序 —— 列表要像播出顺序那样读。
 */
function sortItems(list) {
  const hasEp = list.some(x => Number(x.ep) > 0);
  // 一集都判不出集号时（集页地址是 `/events/<id>` 这种），按「捕获先后」正序排 ——
  // 用户就是一集一集点过来的，点第 1、2、3 集就该看到 1、2、3，而不是倒着来。
  if (!hasEp) return list.slice().sort((a, b) => (a.ts || 0) - (b.ts || 0));
  return list.slice().sort((a, b) => {
    const ae = Number(a.ep) || 0;
    const be = Number(b.ep) || 0;
    if (ae && be) return ae - be;
    if (ae) return -1;
    if (be) return 1;
    return (b.ts || 0) - (a.ts || 0);
  });
}

function makeEmpty() {
  const d = document.createElement('div');
  d.className = 'empty';
  d.textContent = autoOn ? '正在等待这一页发出 m3u8' : '还没有获取链接';
  const s = document.createElement('span');
  s.textContent = autoOn
    ? '点一下页面上的播放（或换集）就会进来，也可以直接用下面的「运行脚本抓取」'
    : '点右上角「自动获取」才开始抓这一页，或用下面的「运行脚本抓取」一次抓全集';
  d.appendChild(document.createElement('br'));
  d.appendChild(s);
  return d;
}

function makeItem(it, checked) {
  const row = document.createElement('div');
  row.className = 'item' + (it.pushedBefore ? ' is-pushed' : '');

  const box = document.createElement('input');
  box.type = 'checkbox';
  box.checked = checked;
  box.dataset.url = it.url;
  box.addEventListener('change', syncSelectAll);

  const body = document.createElement('div');
  body.className = 'body';

  const row1 = document.createElement('div');
  row1.className = 'row1';
  const nm = document.createElement('span');
  nm.className = 'nm';
  nm.textContent = it.name || 'video';
  nm.title = it.name || '';
  row1.appendChild(nm);

  const tag = document.createElement('span');
  tag.className = 'tag' + (it.kind === 'm3u8' ? '' : ' mp4');
  tag.textContent = it.kind || 'm3u8';
  row1.appendChild(tag);

  // 集号常显：不管这条是脚本抓回来的，还是页面自己嗅到的，
  // 用户都得一眼看出这是第几集 —— 否则 5 条地址长得一模一样，根本没法核对。
  if (Number(it.ep) > 0) {
    const ep = document.createElement('span');
    ep.className = 'tag ep';
    ep.textContent = `第 ${it.ep} 集`;
    row1.appendChild(ep);
  }

  if (it.quality) {
    const q = document.createElement('span');
    q.className = 'tag';
    q.textContent = it.quality;
    row1.appendChild(q);
  }

  const url = document.createElement('div');
  url.className = 'url';
  url.textContent = it.url;
  url.title = it.url;
  body.append(row1, url);

  // 只显示真正带上的请求信息：Cookie — / x-cdn-auth — 这种占位符占半行，
  // 用户核对的是「有哪几项」，不是看一串横杠。
  const flags = document.createElement('div');
  flags.className = 'flags';
  if (it.hasCookie) flags.appendChild(flag('Cookie'));
  if (it.hasCdnAuth) flags.appendChild(flag('x-cdn-auth'));
  if (it.referer) flags.appendChild(flag('Referer'));
  if (flags.childElementCount) body.append(flags);

  // 手动删链接：广告、花絮、预告这些东西脚本也会混进来，得让人能自己摘掉。
  // 删掉的指纹会记在本页的「hidden」里，同一集再被嗅到也不会复活。
  const del = document.createElement('button');
  del.className = 'del';
  del.type = 'button';
  del.title = '从列表里删除这条';
  del.setAttribute('aria-label', '删除这条');
  del.textContent = '×';
  del.addEventListener('click', e => {
    e.preventDefault();
    e.stopPropagation();
    removeItems([it.url]);
  });

  row.append(box, body, del);
  row.addEventListener('click', e => {
    if (e.target.closest('button') || e.target === box) return;
    box.checked = !box.checked;
    syncSelectAll();
  });
  return row;
}

function flag(text) {
  const s = document.createElement('span');
  s.textContent = `${text} ✓`;
  s.className = 'on';
  return s;
}

async function removeItems(urls) {
  if (!urls || !urls.length) return;
  const r = await chrome.runtime.sendMessage({ cmd: 'remove', tabId, urls });
  if (r && r.ok) {
    toast(r.removed ? `已删除 ${r.removed} 条` : '这条已经不在了');
    await refreshList();
  } else {
    toast((r && r.error) || '删除失败', true);
  }
}

function syncSelectAll() {
  const all = [...document.querySelectorAll('#list input[data-url]')];
  const on = all.filter(i => i.checked).length;
  const box = $('#selectAll');
  box.checked = all.length > 0 && on === all.length;
  box.indeterminate = on > 0 && on < all.length;
  $('#push').textContent = on > 1 ? `推送 ${on} 条` : '推送到程序';
  // 完成态的快捷推送跟底部主按钮共用同一份勾选，文案跟着走；没勾就不让人点空
  const quick = $('#scriptPush');
  quick.textContent = on > 1 ? `推送 ${on} 条` : '推送到程序';
  quick.disabled = on === 0;
  const del = $('#delSel');
  del.hidden = on === 0;
  del.textContent = on > 1 ? `删除选中 ${on} 条` : '删除选中';
}

// ---------------------------------------------------------------- 动作

function toast(msg, isError) {
  const el = $('#toast');
  el.textContent = msg;
  el.className = 'toast' + (isError ? ' err' : '');
  el.hidden = false;
  clearTimeout(toast._t);
  toast._t = setTimeout(() => { el.hidden = true; }, 4000);
}

async function doPush() {
  const urls = [...document.querySelectorAll('#list input[data-url]:checked')].map(i => i.dataset.url);
  if (urls.length === 0) {
    toast('先勾选要推送的条目', true);
    return;
  }
  const btn = $('#push');
  btn.disabled = true;
  btn.textContent = '推送中…';
  try {
    const r = await chrome.runtime.sendMessage({ cmd: 'push', tabId, urls });
    if (r && r.ok) {
      const skip = (r.skipped || []).length;
      // merged：同一集的两条（主列表 + 码率变体 / 嗅探与脚本各一条）在后台并成一条了
      const merged = Number(r.merged) || 0;
      const tail = [skip ? `${skip} 条已在队列里` : '', merged ? `${merged} 条重复集已合并` : '']
        .filter(Boolean).join('，');
      toast(`已推送 ${r.added} 条到程序${tail ? `（${tail}）` : ''} · 端口 ${r.port}`);
      refreshStatus();
      refreshList();
      await refreshPushStatus();
    } else {
      // 手动推送也没连上：给同一条出口，别让用户自己去找程序
      if (r && r.offline) {
        markOffline();                 // 一条都推不进去 = 程序确实没在跑，标题栏别再写「已连接」
        showWakeBar(`${urls.length} 条还没推出去：程序未启动`);
      } else if (r && r.error) {
        toast(r.error, true);
      } else {
        toast('推送失败', true);
      }
    }
  } catch (e) {
    toast('推送失败：' + (e.message || e), true);
  } finally {
    btn.disabled = false;
    syncSelectAll();
  }
}

// ---------------------------------------------------------------- 程序没开时的收尾

function showWakeBar(text) {
  const bar = $('#wakeBar');
  bar.hidden = false;
  bar.classList.remove('busy');
  $('#wakeText').textContent = text;
  const btn = $('#wakeBtn');
  btn.disabled = false;
  btn.textContent = '打开主程序并推送';
}

function hideWakeBar() {
  $('#wakeBar').hidden = true;
  $('#wakeBar').classList.remove('busy');
  $('#wakeBtn').disabled = false;
}

/** 唤醒主程序 → 唤醒成功后把当前勾选推过去。 */
async function wakeAndPush() {
  const bar = $('#wakeBar');
  const btn = $('#wakeBtn');
  const text = $('#wakeText');
  bar.classList.add('busy');
  btn.disabled = true;

  text.textContent = '正在打开 M3U8DL…（若系统询问，请点「打开」）';
  const w = await send({ cmd: 'wake' });
  if (!w || !w.ok) {
    bar.classList.remove('busy');
    btn.disabled = false;
    btn.textContent = '再试一次';
    text.textContent = (w && w.error) || '打不开主程序，请手动启动';
    return;
  }
  refreshStatus();
  hideWakeBar();
  await doPush();
}

// ---------------------------------------------------------------- 事件

$('#autoGet').addEventListener('click', toggleAuto);
$('#scriptPick').addEventListener('change', e => pickScript(e.target.value));
$('#scriptRun').addEventListener('click', runScript);
$('#scriptPush').addEventListener('click', doPush);
$('#scriptStop').addEventListener('click', stopScript);

/**
 * 脚本面板显隐。
 *
 * 插件运行脚本时，页面上那块浮层默认藏起来 —— 进度、集数这里都有，页面上再顶一块
 * 720px 的面板只会挡住剧集列表。要手动点脚本自己的按钮（抓当前页、复制命令）时再放出来。
 */
$('#panelToggle').addEventListener('click', async () => {
  const want = !panelShown;
  const r = await send({ cmd: 'panelShow', tabId, show: want });
  if (!r || !r.ok) {
    toast('这一页还没有脚本面板：先点「运行脚本抓取」把脚本注进去', true);
    return;
  }
  panelShown = !!r.panelShown;
  updatePanelToggle();
  toast(panelShown ? '已显示脚本面板（脚本自己的界面）' : '已隐藏脚本面板');
});

$('#selectAll').addEventListener('change', e => {
  for (const i of document.querySelectorAll('#list input[data-url]')) i.checked = e.target.checked;
  syncSelectAll();
});

$('#push').addEventListener('click', doPush);
$('#wakeBtn').addEventListener('click', wakeAndPush);

$('#clear').addEventListener('click', async () => {
  await chrome.runtime.sendMessage({ cmd: 'clear', tabId });
  items = [];
  renderList();
  await refreshScript();   // 收尾摘要跟着作废，别留下「已清空 · 爬完 17 集」
  // 清空只清条目：开关还开着的话要说清楚，不然用户会以为「清空 = 停了」
  toast(autoOn ? '已清空本页记录 · 自动获取还在跑，新播放的会继续进来' : '已清空本页记录');
});

$('#delSel').addEventListener('click', () => {
  const urls = [...document.querySelectorAll('#list input[data-url]:checked')].map(i => i.dataset.url);
  removeItems(urls);
});

init();
