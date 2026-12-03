// 假程序端：代替 M3U8DL.exe 的 BridgeServer，把插件推来的行原样记账。
// 用它才能断言「推了几条、顺序对不对」——真程序会把行吞进队列，不适合做顺序取证。
const http = require('http');

const DEFAULT_PORT = Number(process.env.BRIDGE_PORT || 18933);

function createBridge(port) {
  const lines = [];      // 收到的所有行，按到达顺序
  const posts = [];      // 每次 POST 的批次（行数）
  const askedPorts = [];

  const server = http.createServer((req, res) => {
    askedPorts.push({ method: req.method, url: req.url, origin: req.headers.origin || '' });
    const cors = {
      'Access-Control-Allow-Origin': '*',
      'Access-Control-Allow-Methods': 'GET,POST,OPTIONS',
      'Access-Control-Allow-Headers': 'Content-Type',
      'Access-Control-Allow-Private-Network': 'true',
    };

    if (req.method === 'OPTIONS') {
      res.writeHead(204, cors).end();
      return;
    }
    if (req.method === 'GET' && req.url.startsWith('/ping')) {
      const body = JSON.stringify({ ok: true, app: 'M3U8DL', port: server.address().port, version: 'fake' });
      res.writeHead(200, { ...cors, 'Content-Type': 'application/json' }).end(body);
      return;
    }
    if (req.method === 'POST' && req.url.startsWith('/tasks')) {
      let raw = '';
      req.on('data', c => { if (raw.length < 1 << 20) raw += c; });
      req.on('end', () => {
        let got = [];
        const text = raw.trim();
        if (text) {
          if (text.startsWith('{')) {
            try {
              const j = JSON.parse(text);
              got = Array.isArray(j.lines) ? j.lines : [];
            } catch (_) { got = []; }
          } else {
            got = text.split('\n').filter(Boolean);
          }
        }
        for (const l of got) lines.push(l);
        posts.push(got.length);
        const body = JSON.stringify({ ok: true, added: got.length, skipped: [] });
        res.writeHead(200, { ...cors, 'Content-Type': 'application/json' }).end(body);
      });
      return;
    }
    if (req.method === 'GET' && req.url.startsWith('/__dump')) {
      const body = JSON.stringify({ lines, posts, askedPorts });
      res.writeHead(200, { ...cors, 'Content-Type': 'application/json' }).end(body);
      return;
    }
    res.writeHead(404, cors).end('not found');
  });

  return {
    port,
    start() {
      return new Promise((resolve, reject) => {
        server.once('error', reject);
        server.listen(port, '127.0.0.1', () => resolve(server.address().port));
      });
    },
    stop() { return new Promise(r => server.close(r)); },
    lines, posts,
  };
}

module.exports = { createBridge, DEFAULT_PORT };

if (require.main === module) {
  const b = createBridge(DEFAULT_PORT);
  b.start().then(p => console.log(`fake bridge on http://127.0.0.1:${p}`));
}
