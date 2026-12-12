// 真机 e2e：加载扩展 → 打开 56 集的柚子镜像页 → 走 scriptRun → 检查弹窗列表拿到 56 条（旧实现停在 40）
const { chromium } = require('playwright');
const fs = require('fs'), os = require('os'), path = require('path');
const EXT = path.resolve(__dirname, '..', 'browser-extension');
const URL = process.env.URL || 'https://yzdju.cc/dramas/classmate-s-mom/season-1/episode-1/';
const WANT = Number(process.env.WANT || 56);

(async () => {
  const profile = fs.mkdtempSync(path.join(os.tmpdir(), 'm3u8dl-cap-'));
  const ctx = await chromium.launchPersistentContext(profile, {
    channel: 'msedge', headless: false, viewport: { width: 1280, height: 860 },
    args: [`--disable-extensions-except=${EXT}`, `--load-extension=${EXT}`, '--no-first-run', '--no-default-browser-check'],
  });
  const sw = ctx.serviceWorkers()[0] || await ctx.waitForEvent('serviceworker', { timeout: 20000 });
  const page = await ctx.newPage();
  await page.goto(URL, { waitUntil: 'domcontentloaded', timeout: 90000 });
  await page.waitForTimeout(2500);
  await page.evaluate(() => {
    const d = document.getElementById('youzi-browser-age-confirmation');
    if (d) { const b = d.querySelector('button'); if (b) b.click(); d.remove(); }
  });

  const tab = await sw.evaluate(u => chrome.tabs.query({}).then(ts => ts.find(t => t.url === u) || null), URL);
  if (!tab) throw new Error('没找到目标标签页');
  const started = await sw.evaluate(id => scriptRun(id), tab.id);
  console.log('scriptRun:', JSON.stringify(started));

  let prev = -1, same = 0;
  for (let i = 0; i < 150; i++) {
    await page.waitForTimeout(2000);
    const st = await sw.evaluate(id => {
      const e = book.get(id);
      const items = (e && e.items) || [];
      return {
        n: items.length,
        script: items.filter(x => x.fromScript).length,
        first: (items[0] && items[0].name) || '',
        last: (items[items.length - 1] && items[items.length - 1].name) || '',
        running: !!(typeof drive !== 'undefined' && drive && drive.running),
        rows: (typeof drive !== 'undefined' && drive && drive.rows) || 0,
      };
    }, tab.id);
    if (i % 5 === 0 || st.n !== prev) console.log(`  ${i * 2}s ${JSON.stringify(st)}`);
    if (!st.running && st.n > 0) break;
    prev = st.n;
  }
  const final = await sw.evaluate(id => {
    const e = book.get(id);
    return { list: ((e && e.items) || []).map(x => x.name) };
  }, tab.id);
  const uniq = new Set(final.list);
  const eps = final.list.map(n => (String(n).match(/第\s*(\d+)\s*集/) || [0, 0])[1]).map(Number).sort((a, b) => a - b);
  console.log(`\n最终 ${final.list.length} 条（去重 ${uniq.size}）· 集号 ${eps[0]}–${eps[eps.length - 1]}`);
  console.log('是否被 40 截断:', final.list.length === 40 ? '是（未修复）' : '否');
  await ctx.close();
  const ok = final.list.length >= WANT && uniq.size === final.list.length;
  console.log(ok ? '✅ 通过：脚本行没有被 40 条配额砍掉' : '❌ 失败：条数仍不足或含重复');
  process.exit(ok ? 0 : 1);
})().catch(e => { console.error('e2e 异常:', e.message); process.exit(1); });
