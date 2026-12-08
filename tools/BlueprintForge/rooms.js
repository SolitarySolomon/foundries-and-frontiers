// Checks every spec for roof and enclosure defects the generator cannot see:
// a ridge drawn beside its slopes instead of on them, a slope that climbs into open air, and
// whether each house seals as a room by the engine's rule (RoomRegistry.FindRoomForPosition:
// a flood through faces that are not SideSolid, which is no room once it leaks out).
// Run from the repo root: node tools/BlueprintForge/rooms.js tools/BlueprintForge/specs [code-prefix]
const fs = require('fs'), path = require('path');
const dir = process.argv[2], only = process.argv[3] || '';
const DIRS = { north: [0, -1], south: [0, 1], east: [1, 0], west: [-1, 0] };
const FACES = { up: [0, 1, 0], down: [0, -1, 0], north: [0, 0, -1], south: [0, 0, 1], east: [1, 0, 0], west: [-1, 0, 0] };
const OPP = { up: 'down', down: 'up', north: 'south', south: 'north', east: 'west', west: 'east' };

function kind(v) {
  if (typeof v === 'object') { if (v.door) return { s: 'door', d: v.facing }; v = v.block; }
  const p = v.split('-'); const d = p.find(x => DIRS[x]);
  if (v.startsWith('slantedroofingridge')) return { s: 'ridge', ax: v.includes('-ns-') ? 'ns' : 'we' };
  if (v.startsWith('slantedroofingcorner')) return { s: 'corner', d };
  if (v.startsWith('slantedroofingtip')) return { s: 'corner' };
  if (v.startsWith('slantedroofing')) return { s: 'slope', d };
  if (v.startsWith('plankstairs')) return { s: 'stair', d };
  if (v.startsWith('plankslab')) return { s: v.includes('-up-') ? 'slabup' : 'slab' };
  if (/^(bed|firepit|crate|woodenfence|loose)/.test(v)) return { s: 'item', v };
  return { s: 'cube', v };
}
// Is face f of this block solid (for heat retention, as SideSolid)?
function solid(k, f) {
  switch (k.s) {
    case 'cube': case 'door': return true;
    case 'slope': case 'stair': return f === 'down' || f === k.d;
    case 'ridge': case 'corner': return f === 'down';
    case 'slab': return f === 'down';
    case 'slabup': return f === 'up';
    default: return false;
  }
}

function load(f) {
  const raw = fs.readFileSync(f, 'utf8').split('\n').filter(l => !l.trim().startsWith('//')).join('\n');
  const j = JSON.parse(raw);
  const layers = j.layers.flatMap(L => Array.isArray(L) ? [L] : Array(L.repeat || 1).fill(L.rows));
  const H = layers.length, D = layers[0].length, W = layers[0][0].length;
  const at = (x, y, z) => { if (y < 0 || y >= H || z < 0 || z >= D || x < 0 || x >= W) return null; const ch = layers[y][z][x]; const v = j.palette[ch]; return v ? kind(v) : null; };
  return { j, layers, H, D, W, at };
}

const out = [];
for (const f of fs.readdirSync(dir).filter(f => f.endsWith('.json') && f.startsWith(only)).sort()) {
  const s = load(path.join(dir, f)); const { j, H, D, W, at } = s; const probs = [];
  for (let y = 0; y < H; y++) for (let z = 0; z < D; z++) for (let x = 0; x < W; x++) {
    const k = at(x, y, z); if (!k) continue;
    if (k.s === 'ridge') {
      const side = k.ax === 'ns' ? [[-1, 0], [1, 0]] : [[0, -1], [0, 1]];
      for (const [dx, dz] of side) {
        const b = at(x + dx, y, z + dz);
        if (b && (b.s === 'slope' || b.s === 'stair')) probs.push(`ridge at ${x},${y},${z} has a slope beside it on its own layer: the ridge sits a layer too low`);
        const below = at(x + dx, y - 1, z + dz);
        if (!below) probs.push(`ridge at ${x},${y},${z}: nothing under its flap at ${x + dx},${y - 1},${z + dz}`);
      }
    }
    if (k.s === 'slope' || k.s === 'stair') {
      const [dx, dz] = DIRS[k.d];
      const up = at(x + dx, y + 1, z + dz), beside = at(x + dx, y, z + dz);
      // The block up-slope must carry the roof on: another slope going the same way, a ridge, or a wall.
      if (!up && !beside) probs.push(`${k.s} at ${x},${y},${z} climbs ${k.d} into open air`);
    }
  }
  // Enclosure: flood from every bed head / firepit, through faces that are not solid on either side.
  const need = j.manifest.need;
  const seeds = [];
  for (let y = 0; y < H; y++) for (let z = 0; z < D; z++) for (let x = 0; x < W; x++) { const k = at(x, y, z); if (k && k.s === 'item' && /^bed-.*-head|^firepit/.test(k.v)) seeds.push([x, y, z]); }
  const room = [];
  if (need === 'Housing' && seeds.length) {
    const seen = new Set(); const groups = [];
    for (const sd of seeds) {
      const key0 = sd.join(); if (seen.has(key0)) continue;
      const q = [sd]; seen.add(key0); let leak = null; let mn = [...sd], mx = [...sd], n = 0;
      while (q.length) {
        const [x, y, z] = q.shift(); n++;
        for (let i = 0; i < 3; i++) { mn[i] = Math.min(mn[i], [x, y, z][i]); mx[i] = Math.max(mx[i], [x, y, z][i]); }
        const k = at(x, y, z);
        for (const [fn, [dx, dy, dz]] of Object.entries(FACES)) {
          if (k && solid(k, fn)) continue;
          const nx = x + dx, ny = y + dy, nz = z + dz;
          if (ny < 0) continue; // the ground
          const nk = at(nx, ny, nz);
          if (nk && solid(nk, OPP[fn])) continue;
          if (nx < 0 || nx >= W || nz < 0 || nz >= D || ny >= H) { if (!leak) leak = `${x},${y},${z} ${fn}`; continue; }
          const key = [nx, ny, nz].join(); if (seen.has(key)) continue; seen.add(key); q.push([nx, ny, nz]);
        }
      }
      groups.push({ from: sd.join(), leak, span: mx.map((v, i) => v - mn[i] + 1) });
    }
    for (const g of groups) room.push(g.leak ? `NOT a room: leaks out at ${g.leak} (from ${g.from})` : `room, span ${g.span.join('x')}`);
  }
  out.push({ code: j.manifest && j.code, tier: j.manifest.tier, size: `${W}x${D}x${H}`, probs: [...new Set(probs)], room });
}
for (const o of out) {
  if (!o.probs.length && !o.room.some(r => r.startsWith('NOT'))) { console.log(`ok   ${o.code} ${o.size} ${o.room.join('; ')}`); continue; }
  console.log(`BAD  ${o.code} t${o.tier} ${o.size}`);
  for (const p of o.probs.slice(0, 6)) console.log('     ' + p);
  if (o.probs.length > 6) console.log(`     ... ${o.probs.length - 6} more`);
  for (const r of o.room) console.log('     ' + r);
}
