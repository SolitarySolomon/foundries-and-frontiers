// Weathering: breaks a wall of one block into patches of near neighbours in colour, so a
// cob wall is not one flat brown and a rammed earth wall shows its lifts.
//
// The rules follow the usual practice for block buildings: patches, not speckle (a cell is
// swapped where a smooth noise field is high, so swaps come in clusters), more of it toward
// the eaves and the corners than in the middle of a wall, and nothing that turns a wall into
// horizontal stripes. Every swap is between full solid cubes from the same pool, so a house
// still seals as a room and costs about the same.
//
// It is deterministic: the noise is seeded from the building's code, so the same spec comes
// out the same every time and running it twice changes nothing more.

// A hash of a lattice point to [0, 1).
function hash(x, y, z, seed) {
  let h = (seed | 0) ^ Math.imul(x | 0, 374761393) ^ Math.imul(y | 0, 668265263) ^ Math.imul(z | 0, 1274126177);
  h = Math.imul(h ^ (h >>> 13), 1274126177);
  h ^= h >>> 16;
  return (h >>> 0) / 4294967296;
}

// Smooth value noise, scaled separately on each axis (sx, sy, sz in blocks).
function noise(x, y, z, seed, sx, sy, sz) {
  const fx = x / sx, fy = y / sy, fz = z / sz;
  const x0 = Math.floor(fx), y0 = Math.floor(fy), z0 = Math.floor(fz);
  const tx = fx - x0, ty = fy - y0, tz = fz - z0;
  const s = t => t * t * (3 - 2 * t);
  const lerp = (a, b, t) => a + (b - a) * s(t);
  const c = (i, j, k) => hash(x0 + i, y0 + j, z0 + k, seed);
  return lerp(
    lerp(lerp(c(0, 0, 0), c(1, 0, 0), tx), lerp(c(0, 1, 0), c(1, 1, 0), tx), ty),
    lerp(lerp(c(0, 0, 1), c(1, 0, 1), tx), lerp(c(0, 1, 1), c(1, 1, 1), tx), ty), tz);
}

function seedOf(code) {
  let h = 2166136261;
  for (const ch of code) h = Math.imul(h ^ ch.charCodeAt(0), 16777619);
  return h | 0;
}

// The rules, by the block being weathered. Each alternative has its own noise field and a
// share of the wall it may take, by course: share(course, courses) where course 0 is the
// lowest course that block appears in.
const RULES = {
  // Cob is the darkest of the earth blocks. The foot stays cob; packed dirt (a lighter, smoother
  // render) comes in as patches higher up, where a wall is mended and weathers most, and dry
  // packed dirt (paler again, with sand in it) as smaller, rarer patches of its own.
  'cob-none': [
    { to: 'drypackeddirt', scale: [1.4, 1.2, 1.4], share: (y, n) => y === 0 ? 0 : 0.06 + 0.08 * y / Math.max(1, n - 1) },
    { to: 'packeddirt', scale: [2, 1.5, 2], share: (y, n) => y === 0 ? 0 : 0.2 + 0.2 * y / Math.max(1, n - 1) }
  ],
  // Rammed earth is laid in lifts. A run of a lift here and there shows its band, long along
  // the wall and one course high; never a whole course, so the wall is not striped. The foot
  // course is left plain: on a wall five blocks long one noise patch can take a whole course.
  'rammed-light-plain': [
    { to: 'rammed-light-thicklight', scale: [3.5, 0.9, 3.5], share: (y, n) => y === 0 ? 0 : 0.22 },
    { to: 'rammed-light-thinlight', scale: [3, 0.9, 3], share: (y, n) => y === 0 ? 0 : 0.16 },
    { to: 'rammed-light-thinheavy', scale: [2.5, 0.9, 2.5], share: (y, n) => y === 0 ? 0 : 0.16 }
  ]
};

// layers: array of layers, each an array of row strings. palette: char -> code (or object).
// Returns new layers and palette with weathering applied. 'corner' cells (two horizontal
// neighbours outside) weather a little more.
function weather(code, layers, palette, opts = {}) {
  const seed = seedOf(code);
  const pal = Object.assign({}, palette);
  const used = new Set(Object.keys(pal));
  const free = 'gloyzijtxuqkdnAGIJKMOPQTVY'.split('').filter(ch => !used.has(ch));
  const charFor = {};
  const want = to => {
    const have = Object.keys(pal).find(k => pal[k] === to);
    if (have) return have;
    if (!charFor[to]) { charFor[to] = free.shift(); if (!charFor[to]) throw new Error(code + ': no free palette character'); pal[charFor[to]] = to; }
    return charFor[to];
  };
  const H = layers.length, D = layers[0].length, W = layers[0][0].length;
  const g = layers.map(L => L.map(r => [...r]));
  const at = (y, r, c) => (y < 0 || y >= H || r < 0 || r >= D || c < 0 || c >= W) ? '.' : g[y][r][c];
  // Outside air: flooded through the drawing's air from a margin round it, so a room, an attic
  // or a court shut in by walls and roof is not outside. Only a face onto this weathers.
  const out = new Set(), key = (y, r, c) => y + ',' + r + ',' + c, todo = [];
  for (let y = -1; y <= H; y++) for (let r = -1; r <= D; r++) for (let c = -1; c <= W; c++)
    if (y < 0 || y >= H || r < 0 || r >= D || c < 0 || c >= W) { out.add(key(y, r, c)); todo.push([y, r, c]); }
  while (todo.length) {
    const [y, r, c] = todo.pop();
    for (const [dy, dr, dc] of [[1,0,0],[-1,0,0],[0,1,0],[0,-1,0],[0,0,1],[0,0,-1]]) {
      const ny = y + dy, nr = r + dr, nc = c + dc;
      if (ny < -1 || ny > H || nr < -1 || nr > D || nc < -1 || nc > W) continue;
      const k = key(ny, nr, nc);
      if (out.has(k) || at(ny, nr, nc) !== '.') continue;
      out.add(k); todo.push([ny, nr, nc]);
    }
  }
  const outside = (y, r, c) => out.has(key(y, r, c));
  for (const [from, alts] of Object.entries(RULES)) {
    const chars = Object.keys(palette).filter(k => palette[k] === from);
    if (!chars.length) continue;
    // Courses this block appears in, so share() can count from its own foot. The foot is the
    // lowest course of the block itself: every rule leaves the foot alone, so it is never
    // swapped away, and a floor of the patch block (packed dirt under cob walls) cannot pass
    // for it. The top is counted over the block and what it weathers into, so a course
    // already swapped does not move it and a second run decides exactly as the first did.
    const family = Object.keys(pal).filter(k => pal[k] === from || alts.some(a => a.to === pal[k]));
    const ys = [];
    for (let y = 0; y < H; y++) if (g[y].some(row => row.some(ch => family.includes(ch)))) ys.push(y);
    let y0 = -1;
    for (let y = 0; y < H && y0 < 0; y++) if (g[y].some(row => row.some(ch => chars.includes(ch)))) y0 = y;
    const n = ys.length ? ys[ys.length - 1] - y0 + 1 : 0;
    for (let y = 0; y < H; y++) for (let r = 0; r < D; r++) for (let c = 0; c < W; c++) {
      if (!chars.includes(g[y][r][c])) continue;
      // Only what shows: a face onto the outside air, not into a room.
      const airSides = [[0, 1], [0, -1], [1, 0], [-1, 0]].filter(([dr, dc]) => outside(y, r + dr, c + dc)).length;
      if (airSides === 0) continue;
      const bonus = airSides >= 2 ? 0.06 : 0;
      let k = 0;
      for (const alt of alts) {
        k++;
        // A course the rule leaves alone (the foot) stays alone at a corner too.
        const base = alt.share(y - y0, n);
        if (base <= 0) continue;
        const share = base + bonus;
        const v = noise(c, y, r, seed + k * 7919, alt.scale[0], alt.scale[1], alt.scale[2]);
        // The noise is roughly uniform in the middle; a threshold at 1 - share gives about that share.
        if (v > 1 - share) { g[y][r][c] = want(alt.to); break; }
      }
    }
  }
  return { layers: g.map(L => L.map(r => r.join(''))), palette: pal };
}

module.exports = { weather, noise, seedOf, RULES };
