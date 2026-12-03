const assert = require('assert');
const { inferEpisodePlan, totalFromText, detectEp, cleanTitleText } = require('../browser-extension/episodes.js');

let pass = 0, fail = 0;
function t(name, fn) {
  try { fn(); pass++; console.log('  ✓ ' + name); }
  catch (e) { fail++; console.log('  ✗ ' + name + '\n      ' + e.message); }
}

console.log('\n[1] 典型选集链接（/play/slug/N，1..42）');
const links42 = Array.from({ length: 42 }, (_, i) => `https://v.example.com/play/mydrama/${i + 1}`);
const p1 = inferEpisodePlan({ url: 'https://v.example.com/play/mydrama/7', hrefs: links42, text: '', h1: '霸道总裁的替身新娘' });
t('total=42', () => assert.equal(p1.total, 42));
t('template 正确', () => assert.equal(p1.template, 'https://v.example.com/play/mydrama/{ep}'));
t('source=links', () => assert.equal(p1.source, 'links'));
t('found=42', () => assert.equal(p1.found, 42));
t('missing 为空', () => assert.deepEqual(p1.missing, []));
t('标题被清理', () => assert.equal(p1.title, '霸道总裁的替身新娘'));

console.log('\n[2] 选集只出 10 条，正文「共 42 集」');
const p2 = inferEpisodePlan({ url: 'https://v.example.com/play/abc/3', hrefs: links42.slice(0, 10), text: '更新至 42 集 · 高清' });
t('total 用正文的 42', () => assert.equal(p2.total, 42));
t('found=10', () => assert.equal(p2.found, 10));
t('missing 含 11..42', () => {
  assert.equal(p2.missing[0], 11);
  assert.equal(p2.missing[p2.missing.length - 1], 42);
  assert.equal(p2.missing.length, 32);
});
t('note 说明补全', () => assert.ok(/按 42 集抓/.test(p2.note), p2.note));

console.log('\n[3] 页面没有选集链接，靠当前地址兜底');
const p3 = inferEpisodePlan({ url: 'https://v.example.com/play/abc/5', hrefs: [], text: '全 30 集' });
t('ok', () => assert.equal(p3.ok, true));
t('total=30', () => assert.equal(p3.total, 30));
t('template 从地址推', () => assert.equal(p3.template, 'https://v.example.com/play/abc/{ep}'));
t('source=url', () => assert.equal(p3.source, 'url'));

console.log('\n[4] 干扰链接不能污染结果');
const noisy = [
  'https://v.example.com/user/12345',
  'https://v.example.com/tag/2',
  'https://v.example.com/play/mydrama/1',
  'https://v.example.com/play/mydrama/2',
  'https://v.example.com/play/mydrama/3',
  'https://v.example.com/play/mydrama/4',
  'mailto:a@b.com',
  'javascript:void(0)',
  'https://other.com/play/x/9',
];
const p4 = inferEpisodePlan({ url: 'https://v.example.com/play/mydrama/1', hrefs: noisy, text: '' });
t('选中正确的组', () => assert.equal(p4.template, 'https://v.example.com/play/mydrama/{ep}'));
t('total=4', () => assert.equal(p4.total, 4));
t('跨域链接被排除', () => assert.ok(!p4.template.includes('other.com')));

console.log('\n[5] query 式集号（?ep=N）');
const q = Array.from({ length: 12 }, (_, i) => `https://v.example.com/watch?id=88&ep=${i + 1}`);
const p5 = inferEpisodePlan({ url: 'https://v.example.com/watch?id=88&ep=2', hrefs: q, text: '' });
t('template 换 ep 值', () => assert.equal(p5.template, 'https://v.example.com/watch?id=88&ep={ep}'));
t('total=12', () => assert.equal(p5.total, 12));

console.log('\n[6] 详情页（/drama/123）不该被当成某集');
const p6 = inferEpisodePlan({ url: 'https://v.example.com/drama/123', hrefs: [], text: '' });
t('ok=false', () => assert.equal(p6.ok, false));
t('total=0', () => assert.equal(p6.total, 0));
t('有提示', () => assert.ok(p6.note.length > 0));

console.log('\n[7] 正文「第 N 集」按钮文字');
t('totalFromText 取最大集号', () => assert.equal(totalFromText('第1集 第2集 第3集 第42集'), 42));
t('「全 30 集」', () => assert.equal(totalFromText('选集 全 30 集'), 30));
t('「共 8 集」', () => assert.equal(totalFromText('共 8 集，已完结'), 8));

console.log('\n[8] 相对链接');
const rel = Array.from({ length: 6 }, (_, i) => `/play/xyz/${i + 1}`);
const p8 = inferEpisodePlan({ url: 'https://v.example.com/play/xyz/1', hrefs: rel, text: '' });
t('相对路径能解析', () => assert.equal(p8.template, 'https://v.example.com/play/xyz/{ep}'));
t('total=6', () => assert.equal(p8.total, 6));

console.log('\n[9] 稀疏组被排除（只有 2 条且不相邻）');
const sparse = ['https://v.example.com/p/2', 'https://v.example.com/p/50', 'https://v.example.com/p/999'];
const p9 = inferEpisodePlan({ url: 'https://v.example.com/p/2', hrefs: sparse, text: '' });
t('不把稀疏组当选集', () => assert.notEqual(p9.template, 'https://v.example.com/p/{ep}'));

console.log('\n[10] 标题清洗');
// 批量抓取要的是「剧名」，集号由插件自己补，所以集号尾巴必须去掉
t('去掉站点尾巴与集号', () => assert.equal(cleanTitleText('某剧 第3集 - 在线观看', 'https://a.com'), '某剧'));
t('去掉集号尾巴', () => assert.equal(cleanTitleText('某剧 第3集', 'https://a.com'), '某剧'));

console.log('\n[11] detectEp 边界');
t('/a/0 不算集', () => assert.equal(detectEp(new URL('https://x.com/a/0')), null));
t('/a/99999 不算集', () => assert.equal(detectEp(new URL('https://x.com/a/99999')), null));
t('/a/12 是集', () => assert.equal(detectEp(new URL('https://x.com/a/12')).n, 12));
t('详情页 id 大于总集数时不认成集', () => {
  const p = inferEpisodePlan({ url: 'https://v.example.com/drama/123', hrefs: [], text: '共 30 集' });
  assert.equal(p.ok, false);
});

console.log(`\n==== 通过 ${pass} / 失败 ${fail} ====`);
process.exit(fail ? 1 : 0);
