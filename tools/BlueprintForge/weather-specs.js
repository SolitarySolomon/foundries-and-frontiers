// Weathers the hand-drawn specs with the same rules the tier 2 generator uses (weather.js),
// writing the changes through edit-spec.js so each file keeps its layout and comments.
//   node tools/BlueprintForge/weather-specs.js [specs-dir] [code-prefix]
// The tier 2 specs are skipped: the generator weathers those itself. Running it again changes
// nothing, because the noise is seeded from each building's code.
const fs = require('fs'), path = require('path'), { execFileSync } = require('child_process');
const { weather } = require('./weather.js');
const dir = process.argv[2] || path.join(__dirname, 'specs'), only = process.argv[3] || '';
for (const f of fs.readdirSync(dir).filter(f => f.endsWith('.json') && f.startsWith(only)).sort()) {
  const file = path.join(dir, f);
  const txt = fs.readFileSync(file, 'utf8');
  if (txt.includes('written by tools/BlueprintForge/tier2')) continue;
  const j = JSON.parse(txt.split('\n').filter(l => !l.trim().startsWith('//')).join('\n'));
  const layers = j.layers.flatMap(L => Array.isArray(L) ? [L] : Array.from({ length: L.repeat || 1 }, () => [...L.rows]));
  const out = weather(j.code, layers, j.palette);
  const ops = [];
  for (const [k, v] of Object.entries(out.palette)) if (!(k in j.palette)) ops.push('pal:' + k + '=' + v);
  out.layers.forEach((L, y) => L.forEach((row, r) => [...row].forEach((ch, c) => { if (ch !== layers[y][r][c]) ops.push(y + ',' + r + ',' + c + '=' + ch); })));
  if (ops.length <= Object.keys(out.palette).length - Object.keys(j.palette).length) continue;
  execFileSync(process.execPath, [path.join(__dirname, 'edit-spec.js'), file, ...ops]);
  console.log(f, ops.filter(o => !o.startsWith('pal:')).length, 'cells weathered');
}
