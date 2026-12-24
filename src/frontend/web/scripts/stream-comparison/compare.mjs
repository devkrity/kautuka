// Loopback-only browser half of the explicit Android comparison fixture.
import { spawn } from 'node:child_process';
import { randomUUID } from 'node:crypto';
import { createServer } from 'node:http';
import { fileURLToPath } from 'node:url';
import { chromium } from '@playwright/test';
import { createRequire } from 'node:module';

const { build } = createRequire(import.meta.resolve('vite'))('esbuild');

const dir = fileURLToPath(new URL('.', import.meta.url));
const fixture = process.argv[2];
if (!/^\/tmp\/kautuka-emulator\.[a-zA-Z0-9]+$/.test(fixture)) throw Error('Expected a private fixture path');
const { outputFiles } = await build({
  absWorkingDir: dir, entryPoints: ['browser.jsx'], bundle: true, write: false,
});
const nonce = randomUUID();
const browser = await chromium.launch({ headless: true });
const page = await browser.newPage();
let child;
const server = createServer((req, res) => {
  if (req.headers.host !== '127.0.0.1:' + server.address().port || req.method !== 'GET')
    return res.writeHead(403).end();
  if (req.url === '/' + nonce)
    return res.end('<div id="root"></div><script src="/bundle"></script>');
  if (req.url === '/bundle') return res.end(outputFiles[0].contents);
  if (child || req.headers.referer !== 'http://' + req.headers.host + '/' + nonce ||
      req.url !== '/api/narad/v1/sessions/session-1/stream?afterSessionSequence=0&agentId=agent-1&hydrate=true&includeWatch=true')
    return res.writeHead(404).end();
  const command = process.platform === 'win32'
    ? ['wsl.exe', '-d', process.env.KAUTUKA_TEST_DISTRO || 'Ubuntu-26.04', '--exec', 'python3']
    : ['python3'];
  child = spawn(command[0], [...command.slice(1), 'relay.py', fixture], {
    cwd: dir, stdio: ['ignore', 'pipe', 'inherit'],
  });
  res.writeHead(200, {'Content-Type':'text/event-stream'});
  child.stdout.pipe(res);
});
try {
  await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));
  let complete = false;
  page.on('console', msg => {
    const line = msg.text();
    if (/^(recv|draw|done) \d+ \d+$/.test(line)) console.log(line);
    if (/^done \d+ \d+$/.test(line)) complete = true;
  });
  page.on('pageerror', () => console.error('Browser reducer failed'));
  await page.goto('http://127.0.0.1:' + server.address().port + '/' + nonce);
  const deadline = Date.now() + 210000;
  while (!complete && Date.now() < deadline) await new Promise(resolve => setTimeout(resolve, 250));
  if (!complete) throw Error('Timed out waiting for final run event');
  await page.waitForTimeout(400);
} finally {
  child?.kill();
  await browser.close();
  server.close();
}
