// The viewer with the game's own textures, for looking at locally. Nothing here is ever
// published: the textures are read at view time from your own Vintage Story install and
// never copied into the page.
//
//   node tools/BlueprintForge/viewer/serve-local.js [path-to-Vintagestory]
//
// then open http://127.0.0.1:8765/. The install defaults to D:/Vintagestory.
const http = require('http'), fs = require('fs'), path = require('path');
const here = __dirname, repo = path.resolve(here, '..', '..', '..');
const game = process.argv[2] || 'D:/Vintagestory';
const TEXROOT = path.resolve(game, 'assets', 'survival', 'textures', 'block');
if (!fs.existsSync(TEXROOT)) { console.error('no textures at ' + TEXROOT); process.exit(1); }

// Build the page fresh from the specs each time it is opened, so an edited spec shows on reload.
function page() {
  require('child_process').execFileSync(process.execPath, [path.join(here, 'gen.js'), path.join(repo, 'tools', 'BlueprintForge', 'specs'), path.join(here, '.viewer-data.js')]);
  const html = fs.readFileSync(path.join(here, 'template.html'), 'utf8')
    .replace('/*DATA*/', () => fs.readFileSync(path.join(here, '.viewer-data.js'), 'utf8'));
  return html.replace('<script>const SPECS', '<script>window.TEXBASE="/tex/";</script><script>const SPECS');
}

http.createServer((q, r) => {
  if (q.url.startsWith('/tex/')) {
    const p = path.resolve(TEXROOT, decodeURIComponent(q.url.slice(5).split('?')[0]));
    if (!p.startsWith(TEXROOT + path.sep)) { r.writeHead(403); return r.end(); }
    try { const b = fs.readFileSync(p); r.writeHead(200, { 'content-type': 'image/png' }); return r.end(b); }
    catch (e) { r.writeHead(404); return r.end(); }
  }
  try { r.writeHead(200, { 'content-type': 'text/html' }); r.end(page()); }
  catch (e) { r.writeHead(500); r.end(String(e)); }
}).listen(8765, '127.0.0.1', () => console.log('http://127.0.0.1:8765/  (textures from ' + TEXROOT + ')'));
