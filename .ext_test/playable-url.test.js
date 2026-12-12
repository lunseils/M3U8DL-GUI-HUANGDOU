// 2048 脚本的播放地址改写规则验证：直接从脚本源码里取函数体执行，避免在测试里复制一份。
const fs = require('fs');
const path = require('path');

const src = fs.readFileSync(path.join(__dirname, '..', 'browser-extension', 'config', '2048短剧.js'), 'utf8');
const start = src.indexOf('function toPlayableUrl(');
if (start < 0) { console.error('找不到 toPlayableUrl'); process.exit(1); }

// 按花括号配平截取完整函数（包含内部的对象字面量、模板串）
let depth = 0, i = src.indexOf('{', start), end = -1;
for (let j = i; j < src.length; j++) {
  const c = src[j];
  if (c === '{') depth++;
  else if (c === '}') { depth--; if (depth === 0) { end = j + 1; break; } }
}
const fnSrc = src.slice(start, end);

const CONFIG = {
  REWRITE_PROXY: true,
  M3U8_PROXY: 'https://gwbe.jw5cqzrc.work/api/resource-pool/m3u8/decode/by/path',
  M3U8_PREVIEW_PROXY: 'https://mdaiapi.2346dv1m.work/api/v1/m3u8/proxy',
};
const location = { href: 'https://2048ai.vip/media/short-dramas/355/episodes/1' };
const toPlayableUrl = new Function('CONFIG', 'location', `${fnSrc}; return toPlayableUrl;`)(CONFIG, location);

let pass = 0, fail = 0;
const eq = (name, got, want) => {
  const ok = got === want;
  ok ? pass++ : fail++;
  console.log(`${ok ? '✅' : '❌'} ${name}${ok ? '' : `\n   got  ${got}\n   want ${want}`}`);
};

const base = 'https://madou.ymkizv84.work/jpd/20261204/jj/rj/gy/j5/2ef02407604940fdb0b69f0deb8de53d.m3u8';
eq('CDN 裸地址 → 解码代理',
  toPlayableUrl(base),
  CONFIG.M3U8_PROXY + '?path=' + encodeURIComponent('jpd/20261204/jj/rj/gy/j5/2ef02407604940fdb0b69f0deb8de53d.m3u8'));

eq('相对地址 → 解码代理',
  toPlayableUrl('jpe/20261204/de/nd/yz/gy/93500fec83ad41129343562238cd763f.m3u8'),
  CONFIG.M3U8_PROXY + '?path=' + encodeURIComponent('jpe/20261204/de/nd/yz/gy/93500fec83ad41129343562238cd763f.m3u8'));

const signed = 'https://acfan.ymkizv84.work/jpd/x/abc.m3u8?auth_key=1-2-3-4';
eq('已带 auth_key → 原样保留', toPlayableUrl(signed), signed);

eq('预览地址 → 预览代理',
  toPlayableUrl('https://madou.ymkizv84.work/short-drama-preview/1/355.m3u8'),
  CONFIG.M3U8_PREVIEW_PROXY + '?path=' + encodeURIComponent('short-drama-preview/1/355.m3u8'));

const already = CONFIG.M3U8_PROXY + '?path=' + encodeURIComponent('jpd/2026/x.m3u8');
eq('已是解码代理 → 不再套一层', toPlayableUrl(already), already);

eq('其他站点地址 → 不改写', toPlayableUrl('https://cdn.other.work/a/b.m3u8'), 'https://cdn.other.work/a/b.m3u8');
eq('空值 → 原样返回', toPlayableUrl(''), '');
eq('非 m3u8 → 不改写', toPlayableUrl('https://cdn.other.work/a/b.mp4'), 'https://cdn.other.work/a/b.mp4');

console.log(`\n==== 通过 ${pass} / 失败 ${fail} ====`);
process.exit(fail ? 1 : 0);
