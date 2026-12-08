// Cell editor for BlueprintForge specs, keeping the comment header and the one-row-a-line layout.
//   node ed.js <file> show
//   node ed.js <file> 'y,r,c=ch' ... 'pal:K=block' 'pal:K={"door":"door-solid-oak","facing":"south"}' 'note:text' 'addlayer'
// y is the layer (0 = ground), r the row (0 = north), c the column (0 = west).
const fs = require('fs');
const file = process.argv[2], ops = process.argv.slice(3);
const txt = fs.readFileSync(file, 'utf8').split('\n');
let head = txt.filter(l => l.trim().startsWith('//'));
const j = JSON.parse(txt.filter(l => !l.trim().startsWith('//')).join('\n'));
j.layers = j.layers.flatMap(L => Array.isArray(L) ? [L] : Array.from({ length: L.repeat || 1 }, () => [...L.rows]));
const W = j.layers[0][0].length, D = j.layers[0].length;
if (ops[0] === 'show') {
  console.log(Object.entries(j.palette).map(([k, v]) => k + '=' + (typeof v === 'string' ? v : JSON.stringify(v))).join('  '));
  console.log('     ' + [...Array(W).keys()].map(i => i % 10).join(''));
  j.layers.forEach((L, y) => { console.log('y' + y); L.forEach((row, r) => console.log(String(r).padStart(4) + ' ' + row)); });
  process.exit(0);
}
for (const op of ops) {
  if (op.startsWith('pal:')) { const i = op.indexOf('='); const k = op.slice(4, i), v = op.slice(i + 1); j.palette[k] = v.startsWith('{') ? JSON.parse(v) : v; continue; }
  if (op.startsWith('note:')) { head.push('// ' + op.slice(5)); continue; }
  if (op === 'addlayer') { j.layers.push(Array(D).fill('.'.repeat(W))); continue; }
  const m = op.match(/^(\d+),(\d+),(\d+)(?:-(\d+))?=(.)$/);
  if (!m) throw new Error('bad op ' + op);
  const y = +m[1], r = +m[2], c0 = +m[3], c1 = m[4] != null ? +m[4] : c0, ch = m[5];
  if (y >= j.layers.length || r >= D || c1 >= W) throw new Error('out of range ' + op);
  if (ch !== '.' && !j.palette[ch]) throw new Error('no palette entry for ' + ch);
  const row = [...j.layers[y][r]]; for (let c = c0; c <= c1; c++) row[c] = ch; j.layers[y][r] = row.join('');
}
// Drop palette entries no longer used.
const used = new Set(j.layers.flat().join(''));
for (const k of Object.keys(j.palette)) if (!used.has(k)) delete j.palette[k];
const fmt = v => Array.isArray(v) ? '[' + v.map(fmt).join(', ') + ']'
  : (v && typeof v === 'object') ? '{ ' + Object.entries(v).map(([k, x]) => JSON.stringify(k) + ': ' + fmt(x)).join(', ') + ' }'
  : JSON.stringify(v);
const parts = ['{'];
for (const [k, v] of Object.entries(j)) {
  if (k === 'palette') parts.push('  "palette": {\n' + Object.entries(v).map(([pk, pv]) => '    ' + JSON.stringify(pk) + ': ' + fmt(pv)).join(',\n') + '\n  },');
  else if (k === 'layers') parts.push('  "layers": [\n' + v.map(L => '    [ ' + L.map(r => JSON.stringify(r)).join(',\n      ') + ' ]').join(',\n') + '\n  ],');
  else parts.push('  ' + JSON.stringify(k) + ': ' + fmt(v) + ',');
}
parts[parts.length - 1] = parts[parts.length - 1].replace(/,$/, '');
parts.push('}');
fs.writeFileSync(file, head.join('\n') + '\n' + parts.join('\n') + '\n');
console.log('edited', file.split(/[\/]/).pop());
