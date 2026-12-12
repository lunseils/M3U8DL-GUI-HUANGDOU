const assert = require('assert');
const {
  extractM3u8, collectEpisodeUrls, episodeNumberNear,
  signature, analyzeDuplicates, pickHit, pickPlayable, trimTabItems,
} = require('../browser-extension/sniff.js');

let pass = 0, fail = 0;
function t(name, fn) {
  try { fn(); pass++; console.log('  ✓ ' + name); }
  catch (e) { fail++; console.log('  ✗ ' + name + '\n      ' + e.message); }
}

console.log('\n[1] payload 里的转义斜杠（脚本们踩过的最多的坑）');
const j1 = '{"data":{"src":"https:\\/\\/v.cdn.com\\/hls\\/ep1\\/index.m3u8?sign=abc&t=99"}}';
t('\\/ 还原后能提取', () => assert.deepEqual(extractM3u8(j1, 'https://site.com/play/1'),
  ['https://v.cdn.com/hls/ep1/index.m3u8?sign=abc&t=99']));

const j2 = 'window.__DATA__ = {"url":"https:\\u002F\\u002Fv.cdn.com\\u002Fhls\\u002F2.m3u8"}';
t('\\u002F 还原后能提取', () => assert.deepEqual(extractM3u8(j2, 'https://site.com/play/2'),
  ['https://v.cdn.com/hls/2.m3u8']));

console.log('\n[2] 相对地址与 JSON 标点');
t('根相对地址按页面对齐', () => assert.deepEqual(extractM3u8('"src":"/hls/3.m3u8"', 'https://site.com/play/3'),
  ['https://site.com/hls/3.m3u8']));
t('末尾引号/逗号被剪掉', () => assert.deepEqual(extractM3u8('"a":"https://v.cdn.com/x.m3u8",  "b":1', 'https://s.com/'),
  ['https://v.cdn.com/x.m3u8']));
t('空文本返回空数组', () => assert.deepEqual(extractM3u8('', 'https://s.com/'), []));
t('mp4 / ts 不算 m3u8', () => assert.deepEqual(
  extractM3u8('https://v.cdn.com/a.mp4 https://v.cdn.com/a/1.ts', 'https://s.com/'), []));
t('同一地址只出一次', () => assert.equal(
  extractM3u8('https://v.cdn.com/a.m3u8 https://v.cdn.com/a.m3u8', 'https://s.com/').length, 1));

console.log('\n[3] 判重指纹：token 会变，集号不能变');
t('token/t 变化视为同一条', () => assert.equal(
  signature('https://v.cdn.com/hls/1/index.m3u8?token=aaa&t=1'),
  signature('https://v.cdn.com/hls/1/index.m3u8?token=bbb&t=2')));
t('参数顺序无关', () => assert.equal(
  signature('https://v.cdn.com/a.m3u8?q=720&lang=cn'),
  signature('https://v.cdn.com/a.m3u8?lang=cn&q=720')));
t('码率参数算不同流', () => assert.notEqual(
  signature('https://v.cdn.com/a.m3u8?q=720'),
  signature('https://v.cdn.com/a.m3u8?q=1080')));
t('不同集算不同流', () => assert.notEqual(
  signature('https://v.cdn.com/hls/1/index.m3u8'),
  signature('https://v.cdn.com/hls/2/index.m3u8')));
t('域名大小写归一', () => assert.equal(
  signature('https://V.CDN.com/a.m3u8'), signature('https://v.cdn.com/a.m3u8')));

console.log('\n[4] 重复分析');
const dup = analyzeDuplicates([
  { url: 'https://v.cdn.com/1.m3u8?token=a' },
  { url: 'https://v.cdn.com/1.m3u8?token=b' },
  { url: 'https://v.cdn.com/2.m3u8' },
]);
t('两条同流只留一条', () => assert.equal(dup.dupCount, 1));
t('重复项指向第一条', () => assert.equal(dup.items[1].dupOf, 0));
t('不重复项 dupOf=-1', () => assert.equal(dup.items[2].dupOf, -1));
t('跨集同流也能判出来', () => {
  const r = analyzeDuplicates([
    { url: 'https://v.cdn.com/same.m3u8' },
    { url: 'https://v.cdn.com/other.m3u8' },
    { url: 'https://v.cdn.com/same.m3u8?t=9' },
  ]);
  assert.equal(r.items[2].dupOf, 0);
});

console.log('\n[5] 同一集多条时怎么挑');
t('广告域名排后面', () => assert.equal(
  pickPlayable(['https://ad.cdn.com/preroll.m3u8', 'https://v.cdn.com/index.m3u8']),
  'https://v.cdn.com/index.m3u8'));
t('全是广告时退化为第一条', () => assert.equal(
  pickPlayable(['https://x.com/ad/1.m3u8']), 'https://x.com/ad/1.m3u8'));
t('按域名出现次数取正片', () => {
  const hit = pickHit([
    { url: 'https://ad.cdn.com/x.m3u8' },
    { url: 'https://v.cdn.com/index.m3u8' },
    { url: 'https://v.cdn.com/index-720.m3u8' },
  ]);
  assert.equal(hit.url, 'https://v.cdn.com/index.m3u8');
});
t('空数组返回 null', () => assert.equal(pickHit([]), null));

console.log('\n[6] 整剧清单：从 payload 里认出「集号 → 流」');

t('地址自带的集号优先', () => assert.equal(
  episodeNumberNear('', 0, 'https://v.cdn.com/hls/12/index.m3u8'), 12));

t('黄豆式 ninePlayData（eps[].n + src）能全收', () => {
  const html = `<script id="ninePlayData" type="application/json">${JSON.stringify({
    title: '演示短剧', epTotal: 3,
    current: { n: 2, src: '/hls/2.m3u8' },
    eps: [{ n: 1, src: '/hls/1.m3u8' }, { n: 2, src: '/hls/2.m3u8' }, { n: 3, src: '/hls/3.m3u8' }],
  })}</script>`;
  const list = collectEpisodeUrls(html, 'https://site.com/play/demo/2');
  assert.deepEqual(list.map(x => x.n), [1, 2, 3]);
  assert.deepEqual(list.map(x => x.url), [
    'https://site.com/hls/1.m3u8', 'https://site.com/hls/2.m3u8', 'https://site.com/hls/3.m3u8']);
});

t('转义的 \\/ 也能认（真实站多是这种）', () => {
  const html = '{"list":[{"ep":1,"url":"https://////v.cdn.com///1.m3u8"},{"ep":2,"url":"https://////v.cdn.com///2.m3u8"}]}';
  assert.deepEqual(collectEpisodeUrls(html, 'https://s.com/').map(x => x.n), [1, 2]);
});

t('「第 N 集」文案也能带出集号', () => {
  const html = '<li>第1集 <a href="/v/1.m3u8">播放</a></li><li>第2集 <a href="/v/2.m3u8">播放</a></li>';
  assert.deepEqual(collectEpisodeUrls(html, 'https://s.com/x').map(x => x.n), [1, 2]);
});

t('只有一条流、周围没编号 → 不当清单', () => {
  assert.deepEqual(collectEpisodeUrls('<video src="/live/only.m3u8"></video>', 'https://s.com/'), []);
});

t('同一集号重复出现只留第一条', () => {
  const html = '{"current":{"n":1,"src":"/a.m3u8"},"list":[{"n":1,"src":"/b.m3u8"}]}';
  assert.deepEqual(collectEpisodeUrls(html, 'https://s.com/').map(x => x.url), ['https://s.com/a.m3u8']);
});

t('集号乱序也按升序返回', () => {
  const html = '[{"n":3,"src":"/3.m3u8"},{"n":1,"src":"/1.m3u8"},{"n":2,"src":"/2.m3u8"}]';
  assert.deepEqual(collectEpisodeUrls(html, 'https://s.com/').map(x => x.n), [1, 2, 3]);
});


console.log('\n[裁剪] 脚本行不能被嗅探行的 40 条配额砍掉');
const mkScript = (n, ep) => ({ url: 'https://cdn/' + ep + '/master.m3u8', name: '剧名 第' + ep + '集', ep, fromScript: true });
const mkSniff = (n) => ({ url: 'https://cdn/sniff/' + n + '.m3u8', name: 'sniff' + n });

t('56 集脚本行全保留（旧逻辑只留 40 条）', () => {
  const items = Array.from({ length: 56 }, (_, i) => mkScript(i, 56 - i));   // 新→旧
  const out = trimTabItems(items, 40, 600);
  assert.equal(out.length, 56);
  assert.equal(out[0].ep, 56);        // 顺序不变
  assert.equal(out[55].ep, 1);
});

t('嗅探行仍按 40 条裁，脚本行不受影响', () => {
  const items = [
    ...Array.from({ length: 50 }, (_, i) => mkSniff(i)),                    // 50 条嗅探
    ...Array.from({ length: 56 }, (_, i) => mkScript(i, 56 - i)),            // 56 条脚本
  ];
  const out = trimTabItems(items, 40, 600);
  assert.equal(out.filter(x => x.fromScript).length, 56);
  assert.equal(out.filter(x => !x.fromScript).length, 40);
  assert.equal(out[0].url, 'https://cdn/sniff/0.m3u8');                     // 保序：新的在前
});

t('脚本行超出配额时丢最旧的', () => {
  const items = Array.from({ length: 10 }, (_, i) => mkScript(i, 10 - i));
  const out = trimTabItems(items, 40, 4);
  assert.deepEqual(out.map(x => x.ep), [10, 9, 8, 7]);
});

t('不到配额时原样返回（同一份数组）', () => {
  const items = [mkSniff(1), mkScript(1, 1)];
  assert.equal(trimTabItems(items, 40, 600), items);
});

console.log(`\n==== 通过 ${pass} / 失败 ${fail} ====`);
process.exit(fail ? 1 : 0);
