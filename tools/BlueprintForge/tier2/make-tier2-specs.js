// Writes the tier 2 specs (0.27.0) into tools/BlueprintForge/specs/. Run from the repo root:
//   node tools/BlueprintForge/tier2/make-tier2-specs.js
// then `dotnet run --project tools/BlueprintForge -- build`.
//
// Tier 2 is the timber tier: resources.json unlocks planks at tier 2. Every house sleeps two
// (Corey, December 2026: "2 beds, a family"), has a firepit, and is the culture's tier 1
// shape rebuilt in sawn timber. The specs it writes are ordinary specs: read them, edit
// them by hand if a building wants it, and stop running this script for that file.
//
// Drawing rules, the same as every spec: north is the top row and the front, oak and
// granite only, layer 0 sits on the ground.

const fs = require('fs');
const path = require('path');
const { weather } = require('../weather.js');

const OUT = path.join(__dirname, '..', 'specs');

// --- palette -------------------------------------------------------------------------

const P = {
  L: 'log-placed-oak-ud',
  X: 'planks-oak-we',
  Z: 'planks-oak-ns',
  U: 'planks-oak-ud',
  h: 'log-placed-oak-we',
  v: 'log-placed-oak-ns',
  m: 'rammed-light-plain',
  // Rammed earth laid in lifts: the game's own banded faces, the heavy band at the foot.
  a: 'rammed-light-thickheavy',
  b: 'rammed-light-thinlight',
  p: 'rammed-light-thinheavy',
  // Debarked oak: the same log at the same price, pale where bark is dark.
  k: 'debarkedlog-oak-we',
  n: 'debarkedlog-oak-ns',
  c: 'cob-none',
  F: 'firepit-extinct',
  C: 'crate',
  A: 'anvil-copper',
  G: 'forge',
  H: 'bed-wood-head-south',
  f: 'bed-wood-feet-south',
  D: { door: 'door-solid-oak', facing: 'north' },
  B: { door: 'door-solid-oak', facing: 'south' },
  s: 'plankstairs-oak-up-south-free',
  r: 'plankslab-oak-down-free'
};

const ROOFS = {
  // West slope climbs east, east slope climbs west; the ridge runs north to south.
  shingle: { w: 'plankstairs-oak-up-east-free', e: 'plankstairs-oak-up-west-free', ridge: 'plankslab-oak-down-free' },
  thatch: { w: 'slantedroofing-thatch-east-free', e: 'slantedroofing-thatch-west-free', ridge: 'slantedroofingridge-thatch-ns-free' },
  sod: { w: 'slantedroofing-sod-east-free', e: 'slantedroofing-sod-west-free', ridge: 'slantedroofingridge-sod-ns-free' }
};

// --- the drawing -------------------------------------------------------------------------

/**
 * A rectangular building W wide (west to east) and D deep (north to south), both odd.
 *   wallH   wall courses
 *   front   rows in front of the north wall (a porch or the steps up to a raised door)
 *   stilts  raised a block on log stilts with a plank deck: walls start at layer 2
 *   roof    shingle | thatch | sod | flat | none
 *   wall(r, c)   the wall block at a perimeter cell, by default logs at the corners and
 *                planks between
 *   posts   extra [row, col] cells (inside the building's own frame) that are logs full height,
 *           and under a pitched roof on up until they meet it
 *   open    perimeter cells with no wall at all (an open-sided pavilion), as [row, col]
 *   doorCol column of the north door
 *   windows [layer, row, col] wall cells shuttered (see below)
 *   items   [layer, row, col, char] inside, layer counted from the first wall course
 *   frontItems [layer, row, col, char] in the front rows, layer counted from the ground
 *   gable   the block filling the gable ends, vertical boards by default
 *   bands   rammed earth by course, bottom up, e.g. ['a', 'm', 'b']: every 'm' on that course of
 *           the walls (partitions too) becomes the given block, and a parapet becomes 'p'
 *   infill  the block for the panels between the frame, in place of planks (Norman cob)
 *   palePlate the wall plate in debarked logs rather than bark
 *   barge   true by default on a pitched roof: the roof runs on one row past each gable end, a
 *           hood over a gable door; it takes a front row if there is one, else adds a row
 *   weather true by default: cob and rammed earth weathered into patches (../weather.js)
 *   truss   true by default: each gable has a log collar two courses above the plate and a king post
 *   parapet block for a flat roof's parapet
 *
 * Dressing (0.27.1), the way a framed wall is built rather than a box of one block:
 *   dress   true by default: the top wall course is a horizontal log wall plate, corners
 *           upright. sill: true adds a log sole plate as the bottom course too. A log is
 *           priced at four planks (resources.json), so no spec asks for the sole plate yet.
 *           Doors and shutters break through the plates as they would.
 *   beamTop an open-sided building still gets its wall plate, carried round on the posts
 *   eaves   true by default on a pitched roof: the roof runs on one block past each long
 *           wall, its first course beside the wall plate, so the building is two wider and
 *           the ridge is no higher
 *   vigas   on a flat roof: every other row of the deck has a log end standing out past the east and
 *           west walls, one block, so the building is two wider. Only the ends
 *           are logs; the deck between them stays plank, which nobody sees and costs a quarter.
 * Windows are board shutters (vertical planks), not holes: an opening in the wall lets the
 * engine's room check flood out, and a house with a hole in it is never a warm room
 * (RoomRegistry: a room is a closed flood under 14 across). Glass is not a tier 2 material.
 */
function building(o) {
  const W = o.W, D = o.D, base = o.stilts ? 2 : 0;
  const wallH = o.wallH || 3;
  const pitched = o.roof && o.roof !== 'flat' && o.roof !== 'none';
  // The barge: the roof runs on one row past each gable end. In front it takes the row nearest
  // the wall if there are front rows already (the porch rows), and a new one if not.
  const barge = pitched && o.barge !== false;
  // A building with a porch keeps its odd depth: the barge goes over the porch end only, since
  // a row at the back alone would make the depth even and leave no middle to turn on.
  const bn = barge && !o.front ? 1 : 0, front = (o.front || 0) + bn;
  const bargeBack = barge && !o.front;
  const eaves = pitched && o.eaves !== false;
  const vigas = o.roof === 'flat' && !!o.vigas;
  const ox = (eaves || vigas) ? 1 : 0, Wo = W + 2 * ox;
  const dress = o.dress !== false;
  const half = (W - 1) / 2;
  // "none" keeps one layer above the walls for a partial roof drawn as items.
  const roofLayers = o.roof === 'flat' ? 2 : o.roof === 'none' ? 1 : half + 1;
  let H = base + wallH + roofLayers;
  for (const [y] of o.roofItems || []) H = Math.max(H, base + wallH + y + 1);
  const rows = front + D + (bargeBack ? 1 : 0);
  const g = [];
  for (let y = 0; y < H; y++) g.push(Array.from({ length: rows }, () => Array(Wo).fill('.')));
  // Throws on a cell outside the drawing: dropping it quietly is how a trunk meant to rise
  // through the roof came out a block short.
  const set = (y, r, c, ch) => {
    if (y < 0 || y >= H || r < 0 || r >= rows || c < 0 || c >= Wo) throw new Error(o.code + ': cell ' + [y, r, c] + ' is outside ' + [H, rows, Wo]);
    g[y][r][c] = ch;
  };
  // Everything but the roof is drawn in the building's own columns; the eaves or vigas add
  // one column each side.
  const setI = (y, r, c, ch) => {
    if (c < 0 || c >= W) throw new Error(o.code + ': column ' + c + ' is outside the walls 0..' + (W - 1));
    set(y, r, c + ox, ch);
  };

  const isCorner = (r, c) => (r === 0 || r === D - 1) && (c === 0 || c === W - 1);
  const onEdge = (r, c) => r === 0 || r === D - 1 || c === 0 || c === W - 1;
  const openSet = new Set((o.open || []).map(([r, c]) => r + ',' + c));
  const postSet = new Set((o.posts || []).map(([r, c]) => r + ',' + c));
  const fill0 = o.wall || ((r, c) => isCorner(r, c) ? 'L' : (r === 0 || r === D - 1) ? 'X' : 'Z');
  const fill = o.infill ? (r, c) => { const ch = fill0(r, c); return ch === 'X' || ch === 'Z' ? o.infill : ch; } : fill0;
  // A plate runs along its wall: west to east on the north and south walls, north to south on
  // the east and west ones.
  const plate = (r, c) => isCorner(r, c) ? 'L' : (r === 0 || r === D - 1) ? (o.palePlate ? 'k' : 'h') : (o.palePlate ? 'n' : 'v');
  const wallAt = (r, c, y) => (dress && (y === wallH - 1 || (o.sill && y === 0))) ? plate(r, c) : fill(r, c);

  // Stilts and deck.
  if (o.stilts) {
    for (const [r, c] of o.stilts) setI(0, front + r, c, 'L');
    for (let r = 0; r < D; r++) for (let c = 0; c < W; c++) setI(1, front + r, c, 'X');
  }

  // Walls.
  for (let y = 0; y < wallH; y++) {
    for (let r = 0; r < D; r++) for (let c = 0; c < W; c++) {
      const key = r + ',' + c;
      if (postSet.has(key)) { setI(base + y, front + r, c, 'L'); continue; }
      if (!onEdge(r, c)) continue;
      if (openSet.has(key)) { if (o.beamTop && y === wallH - 1) setI(base + y, front + r, c, plate(r, c)); continue; }
      setI(base + y, front + r, c, wallAt(r, c, y));
    }
  }
  // Door, two courses.
  if (o.doorCol != null) { setI(base, front, o.doorCol, 'D'); setI(base + 1, front, o.doorCol, 'D'); }
  // A shutter has to read against its wall. In a plank wall it is a log, bark out; in cob or
  // earth it is boards, on a log sill when there is a course below it that is not the foot (a
  // sill on the ground course reads as a blocked doorway). Either way it seals (RoomRegistry floods through holes).
  for (const [y, r, c] of o.windows || []) {
    const planked = fill(r, c) === 'X' || fill(r, c) === 'Z';
    setI(base + y, front + r, c, planked ? (r === 0 || r === D - 1 ? 'h' : 'v') : 'U');
    if (!planked && y > 1) setI(base + y - 1, front + r, c, r === 0 || r === D - 1 ? 'h' : 'v');
  }
  for (const [y, r, c, ch] of o.items || []) setI(base + y, front + r, c, ch);
  for (const [y, r, c, ch] of o.frontItems || []) setI(y, r + bn, c, ch);

  // Roof.
  const top = base + wallH;
  if (o.roof === 'flat') {
    // The deck sits inside the walls, which run on up through it: laid over them it showed as a
    // stripe of boards round the outside between the earth and the parapet.
    for (let r = 0; r < D; r++) for (let c = 0; c < W; c++) setI(top, front + r, c, onEdge(r, c) ? fill(r, c) : 'X');
    // Vigas: every other row from the north wall, a log through the deck and one block out.
    if (vigas) for (let r = 0; r < D; r += 2) for (const c of [0, Wo - 1]) set(top, front + r, c, 'h');
    for (let r = 0; r < D; r++) for (let c = 0; c < W; c++) if (onEdge(r, c)) setI(top + 1, front + r, c, o.parapet || 'm');
  } else if (pitched) {
    const gable = o.gable || 'U';
    // In outer columns. Without eaves course k sits on layer top + k at column k; with them
    // the first course is a block lower and a column further out, beside the wall plate, and
    // every course after it is where it was. The ridge is at the same height either way.
    const k0 = eaves ? -1 : 0;
    const r0 = barge ? -1 : 0, r1 = bargeBack ? D : D - 1;
    // The barge rows are outside the walls; anything already there (a porch) is a clash.
    const roofSet = (y, r, c, ch) => {
      if ((r < 0 || r >= D) && g[y][front + r][c] !== '.') throw new Error(o.code + ': the barge at ' + [y, front + r, c] + ' runs into ' + g[y][front + r][c]);
      set(y, front + r, c, ch);
    };
    for (let k = 0; k <= half - 1 - k0; k++) {
      const y = top + k0 + k;
      for (let r = r0; r <= r1; r++) { roofSet(y, r, k, 'w'); roofSet(y, r, Wo - 1 - k, 'e'); }
      if (!o.openGables && y >= top) {
        // A framed gable: a log collar across it two courses above the plate, over a course of
        // boards, and a king post
        // from the collar to the ridge, the boards between. truss: false leaves bare boards.
        const mid = (Wo - 1) / 2, truss = o.truss !== false;
        for (let c = k + 1; c <= Wo - 2 - k; c++) {
          const ch = truss && y === top + 1 ? 'h' : truss && y > top + 1 && c === mid ? 'L' : gable;
          set(y, front, c, ch); set(y, front + D - 1, c, ch);
        }
      }
    }
    for (let r = r0; r <= r1; r++) roofSet(top + half, r, (Wo - 1) / 2, 'R');
    for (const [y, r, c, ch] of o.roofItems || []) setI(top + y, front + r, c, ch);
  }

  // An inside post carries the roof: it goes on up until it meets it, rather than stopping at
  // the top of the walls with air above it.
  if (pitched) for (const [r, c] of o.posts || []) {
    for (let y = base + wallH; y < H && g[y][front + r][c + ox] === '.'; y++) g[y][front + r][c + ox] = 'L';
  }

  // The layers come out of the ground in lifts.
  if (o.bands) for (let i = 0; i < o.bands.length; i++) for (const row of g[base + i]) for (let c = 0; c < Wo; c++) if (row[c] === 'm') row[c] = o.bands[i];
  if (o.bands && o.roof === 'flat') for (const row of g[top + 1]) for (let c = 0; c < Wo; c++) if (row[c] === 'm') row[c] = 'p';

  const palette = Object.assign({}, P);
  if (ROOFS[o.roof]) { palette.w = ROOFS[o.roof].w; palette.e = ROOFS[o.roof].e; palette.R = ROOFS[o.roof].ridge; }
  if (o.gable && !palette[o.gable]) throw new Error(o.code + ': gable ' + o.gable + ' not in palette');

  // Keep only the characters used.
  const used = new Set();
  for (const layer of g) for (const row of layer) for (const ch of row) if (ch !== '.') used.add(ch);
  const pal = {};
  for (const ch of Object.keys(palette)) if (used.has(ch)) pal[ch] = palette[ch];
  for (const ch of used) if (!pal[ch]) throw new Error(o.code + ': character ' + ch + ' has no palette entry');

  // Weathering (weather.js): cob and rammed earth broken into patches of their neighbours.
  const wz = o.weather === false ? { layers: g.map(layer => layer.map(row => row.join(''))), palette: pal }
    : weather(o.code, g.map(layer => layer.map(row => row.join(''))), pal);
  return { layers: wz.layers, palette: wz.palette, size: Wo + ' x ' + rows + ' x ' + H };
}

function write(o) {
  const b = building(o);
  const manifest = { name: o.name, need: o.need, cultures: o.cultures, tier: 2, quality: 2, maxPerVillage: o.max };
  if (o.houses) manifest.houses = o.houses;
  if (o.upgradesTo) manifest.upgradesTo = o.upgradesTo;
  const head = [
    '// Tier 2, written by tools/BlueprintForge/tier2/make-tier2-specs.js. Build ' + b.size + '. ' + o.need + (o.beds ? ', ' + o.beds + ' beds' : '') + '.',
    ...o.note.map(l => '// ' + l),
    '// North at the top.'
  ].join('\n');
  const body = {
    code: o.code,
    manifest,
    palette: b.palette,
    layers: b.layers
  };
  // The layer arrays one row a line, the way the hand-written specs are laid out.
  let json = JSON.stringify(body, null, 2);
  json = json.replace(/\[\n\s+("[^"\n]*",?\n\s+)+"[^"\n]*"\n\s+\]/g, m => {
    const rowsIn = m.match(/"[^"\n]*"/g);
    return '[ ' + rowsIn.join(',\n      ') + ' ]';
  });
  fs.writeFileSync(path.join(OUT, o.code + '.json'), head + '\n' + json + '\n');
  console.log('wrote', o.code, b.size);
}

// --- norman: timber frame, plank panels, thatch --------------------------------------


function frame(colsList, rowsList, D, W) {
  // Logs on the frame lines, planks between: half-timbering in sawn wood.
  return (r, c) => {
    const lineC = colsList.includes(c), lineR = rowsList.includes(r);
    if ((r === 0 || r === D - 1) && lineC) return 'L';
    if ((c === 0 || c === W - 1) && lineR) return 'L';
    return (r === 0 || r === D - 1) ? 'X' : 'Z';
  };
}

const HOVELS = c => ['hovel-' + c + '-a', 'hovel-' + c + '-b', 'hovel-' + c + '-c'];

write({
  code: 'house-norman-a', name: 'Timber House', need: 'Housing', cultures: ['norman'], max: 4, beds: 2,
  note: ['Two bays of timber frame with cob panels under thatch, the door in the middle of the',
         'north wall with a board shutter each side, the fire between the beds.'],
  W: 7, D: 9, wallH: 3, roof: 'thatch', infill: 'c', doorCol: 3,
  wall: frame([0, 2, 4, 6], [0, 4, 8], 9, 7),
  windows: [[1, 0, 1], [1, 0, 5], [1, 2, 0], [1, 2, 6]],
  items: [[0, 5, 3, 'F'], [0, 6, 1, 'H'], [0, 7, 1, 'f'], [0, 6, 5, 'H'], [0, 7, 5, 'f']]
});
write({
  code: 'house-norman-b', name: 'Wide House', need: 'Housing', cultures: ['norman'], max: 4, beds: 2,
  note: ['Three bays of timber frame and cob across, the door off centre to the west between two',
         'posts, the fire toward the east wall and the beds along the south wall.'],
  W: 9, D: 7, wallH: 3, roof: 'thatch', infill: 'c', doorCol: 2,
  wall: frame([0, 1, 3, 5, 8], [0, 3, 6], 7, 9),
  windows: [[1, 0, 6], [1, 2, 0], [1, 4, 8]],
  items: [[0, 2, 6, 'F'], [0, 4, 2, 'H'], [0, 5, 2, 'f'], [0, 4, 5, 'H'], [0, 5, 5, 'f']]
});
write({
  code: 'house-norman-c', name: 'Hall House', need: 'Housing', cultures: ['norman'], max: 4, beds: 2,
  note: ['Long and narrow: an open hall with the fire at the north end and a chamber at the south',
         'end behind a plank partition under a log beam, both beds in it. Timber frame and cob.'],
  W: 7, D: 11, wallH: 3, roof: 'thatch', infill: 'c', doorCol: 2,
  wall: frame([0, 1, 3, 6], [0, 5, 10], 11, 7),
  windows: [[1, 0, 5], [1, 3, 0], [1, 3, 6], [1, 8, 0], [1, 8, 6]],
  items: [[0, 3, 3, 'F'],
          [0, 6, 1, 'X'], [0, 6, 2, 'X'], [0, 6, 4, 'X'], [0, 6, 5, 'X'],
          [1, 6, 1, 'X'], [1, 6, 2, 'X'], [1, 6, 4, 'X'], [1, 6, 5, 'X'],
          [2, 6, 1, 'h'], [2, 6, 2, 'h'], [2, 6, 3, 'h'], [2, 6, 4, 'h'], [2, 6, 5, 'h'],
          [0, 8, 1, 'H'], [0, 9, 1, 'f'], [0, 8, 5, 'H'], [0, 9, 5, 'f']]
});
write({
  code: 'hall-norman', name: 'Manor Hall', need: 'Housing', cultures: ['norman'], max: 1, beds: 2,
  note: ['The headman\'s hall: four bays of timber frame under thatch, a hearth at each end of the',
         'hall and the family\'s chamber behind a partition to the south, with its own back door.',
         'Timber frame and cob.'],
  W: 11, D: 13, wallH: 3, roof: 'thatch', infill: 'c', doorCol: 5,
  wall: frame([0, 4, 6, 10], [0, 4, 8, 12], 13, 11),
  windows: [[1, 0, 2], [1, 0, 8], [1, 2, 0], [1, 2, 10], [1, 6, 0], [1, 6, 10], [1, 10, 0], [1, 10, 10]],
  items: [[0, 2, 2, 'F'], [0, 2, 8, 'F'],
          [0, 8, 1, 'X'], [0, 8, 2, 'X'], [0, 8, 3, 'X'], [0, 8, 4, 'X'], [0, 8, 6, 'X'], [0, 8, 7, 'X'], [0, 8, 8, 'X'], [0, 8, 9, 'X'],
          [1, 8, 1, 'X'], [1, 8, 2, 'X'], [1, 8, 3, 'X'], [1, 8, 4, 'X'], [1, 8, 6, 'X'], [1, 8, 7, 'X'], [1, 8, 8, 'X'], [1, 8, 9, 'X'],
          [2, 8, 1, 'X'], [2, 8, 2, 'X'], [2, 8, 3, 'X'], [2, 8, 4, 'X'], [2, 8, 5, 'X'], [2, 8, 6, 'X'], [2, 8, 7, 'X'], [2, 8, 8, 'X'], [2, 8, 9, 'X'],
          [0, 12, 5, 'B'], [1, 12, 5, 'B'], [0, 10, 2, 'H'], [0, 11, 2, 'f'], [0, 10, 8, 'H'], [0, 11, 8, 'f']]
});

// --- norse: plank stave walls, shingle (or sod) roofs ---------------------------------

write({
  code: 'house-norse-a', name: 'Plank Longhouse', need: 'Housing', cultures: ['norse'], max: 4, beds: 2,
  note: ['Plank staves on log corner posts, a shingle roof, two fires down the aisle, a slab',
         'bench either side between them, the beds at the south end. A porch on two log posts.'],
  W: 7, D: 13, front: 2, wallH: 3, roof: 'shingle', palePlate: true, doorCol: 3,
  windows: [[1, 4, 0], [1, 4, 6]],
  posts: [[4, 2], [4, 4], [8, 2], [8, 4]],
  frontItems: [[0, 0, 2, 'L'], [1, 0, 2, 'L'], [0, 0, 4, 'L'], [1, 0, 4, 'L'], [2, 0, 2, 'r'], [2, 0, 3, 'r'], [2, 0, 4, 'r'], [2, 1, 2, 'r'], [2, 1, 3, 'r'], [2, 1, 4, 'r']],
  items: [[0, 5, 3, 'F'], [0, 7, 3, 'F'],
          [0, 6, 1, 'r'], [0, 6, 5, 'r'],
          [0, 10, 1, 'H'], [0, 11, 1, 'f'], [0, 10, 5, 'H'], [0, 11, 5, 'f']]
});
write({
  code: 'house-norse-b', name: 'Byre Longhouse', need: 'Housing', cultures: ['norse'], max: 4, beds: 2,
  note: ['A wider plank longhouse under sod: the family at the north end round the fire, a',
         'plank partition, and a byre at the south end with its own door in the south gable.'],
  W: 9, D: 13, wallH: 3, roof: 'sod', palePlate: true, doorCol: 4,
  posts: [[3, 2], [3, 6], [6, 2], [6, 6]],
  windows: [[1, 2, 0], [1, 2, 8]],
  items: [[0, 4, 4, 'F'], [0, 1, 1, 'H'], [0, 2, 1, 'f'], [0, 1, 7, 'H'], [0, 2, 7, 'f'],
          [0, 8, 1, 'X'], [0, 8, 2, 'X'], [0, 8, 3, 'X'], [0, 8, 5, 'X'], [0, 8, 6, 'X'], [0, 8, 7, 'X'],
          [1, 8, 1, 'X'], [1, 8, 2, 'X'], [1, 8, 3, 'X'], [1, 8, 5, 'X'], [1, 8, 6, 'X'], [1, 8, 7, 'X'],
          [2, 8, 1, 'X'], [2, 8, 2, 'X'], [2, 8, 3, 'X'], [2, 8, 4, 'X'], [2, 8, 5, 'X'], [2, 8, 6, 'X'], [2, 8, 7, 'X'],
          [0, 12, 4, 'B'], [1, 12, 4, 'B'], [0, 8, 4, 'B'], [1, 8, 4, 'B']]
});
write({
  code: 'house-norse-c', name: 'Shingle House', need: 'Housing', cultures: ['norse'], max: 4, beds: 2,
  note: ['Short and tall: plank walls four courses high under a shingle roof, the fire',
         'in the middle and a bed in each south corner.'],
  W: 7, D: 9, wallH: 4, roof: 'shingle', palePlate: true, doorCol: 3,
  windows: [[2, 0, 1], [2, 0, 5], [2, 4, 0], [2, 4, 6]],
  items: [[0, 4, 3, 'F'], [0, 6, 1, 'H'], [0, 7, 1, 'f'], [0, 6, 5, 'H'], [0, 7, 5, 'f']]
});
write({
  code: 'hall-norse', name: 'Longhall', need: 'Housing', cultures: ['norse'], max: 1, beds: 2,
  note: ['The headman\'s longhall: plank staves under shingles, two rows of log posts, three',
         'fires down the aisle, benches along both walls, the family at the south end.'],
  W: 9, D: 15, wallH: 3, roof: 'shingle', barge: false, palePlate: true, doorCol: 4,
  posts: [[3, 2], [3, 6], [6, 2], [6, 6], [9, 2], [9, 6]],
  windows: [[1, 4, 0], [1, 4, 8], [1, 8, 0], [1, 8, 8]],
  items: [[0, 3, 4, 'F'], [0, 6, 4, 'F'], [0, 9, 4, 'F'],
          [0, 2, 1, 'r'], [0, 4, 1, 'r'], [0, 5, 1, 'r'], [0, 7, 1, 'r'], [0, 8, 1, 'r'],
          [0, 2, 7, 'r'], [0, 4, 7, 'r'], [0, 5, 7, 'r'], [0, 7, 7, 'r'], [0, 8, 7, 'r'],
          [0, 12, 1, 'H'], [0, 13, 1, 'f'], [0, 12, 7, 'H'], [0, 13, 7, 'f']]
});

// --- woodfolk: plank houses under sod, the first raised on stilts ---------------------

write({
  code: 'house-woodfolk-a', name: 'Stilt House', need: 'Housing', cultures: ['woodfolk'], max: 4, beds: 2,
  note: ['Raised a block on log stilts with a plank deck, plank walls under a sod roof, up two',
         'plank stairs to the north door.'],
  W: 7, D: 9, front: 2, wallH: 3, roof: 'sod', doorCol: 3,
  stilts: [[0, 0], [0, 6], [4, 0], [4, 6], [8, 0], [8, 6], [4, 3]],
  frontItems: [[0, 0, 3, 's'], [0, 1, 3, 'X'], [1, 1, 3, 's']],
  windows: [[1, 4, 0], [1, 4, 6]],
  items: [[0, 4, 3, 'F'], [0, 6, 1, 'H'], [0, 7, 1, 'f'], [0, 6, 5, 'H'], [0, 7, 5, 'f']]
});
write({
  code: 'house-woodfolk-b', name: 'Lodge', need: 'Housing', cultures: ['woodfolk'], max: 4, beds: 2,
  note: ['On the ground: log posts at every corner and mid wall with plank between, a sod roof',
         'and a porch on two posts. The fire at the back, the beds either side of the door.'],
  W: 9, D: 9, front: 2, wallH: 3, roof: 'sod', doorCol: 4,
  wall: frame([0, 3, 5, 8], [0, 4, 8], 9, 9),
  frontItems: [[0, 0, 3, 'L'], [1, 0, 3, 'L'], [0, 0, 5, 'L'], [1, 0, 5, 'L'], [2, 0, 3, 'r'], [2, 0, 4, 'r'], [2, 0, 5, 'r'], [2, 1, 3, 'r'], [2, 1, 4, 'r'], [2, 1, 5, 'r']],
  windows: [[1, 2, 0], [1, 6, 8]],
  items: [[0, 6, 4, 'F'], [0, 1, 1, 'H'], [0, 2, 1, 'f'], [0, 1, 7, 'H'], [0, 2, 7, 'f']]
});
write({
  code: 'house-woodfolk-c', name: 'Trunk House', need: 'Housing', cultures: ['woodfolk'], max: 4, beds: 2,
  note: ['Built round a standing trunk: an upright oak log in the middle rises from the floor to',
         'carry the ridge. Plank walls, the fire south of the trunk.'],
  W: 9, D: 9, wallH: 3, roof: 'sod', doorCol: 4,
  windows: [[1, 4, 0], [1, 4, 8]],
  posts: [[4, 4]],
  items: [[0, 6, 4, 'F'], [0, 6, 1, 'H'], [0, 7, 1, 'f'], [0, 6, 7, 'H'], [0, 7, 7, 'f']]
});
write({
  code: 'hall-woodfolk', name: 'Council Lodge', need: 'Housing', cultures: ['woodfolk'], max: 1, beds: 2,
  note: ['The headman\'s lodge: raised on log stilts, plank walls framed in logs, a sod roof, a',
         'council fire in the middle and the family\'s beds at the south end, up stairs to the door.'],
  W: 11, D: 11, front: 2, wallH: 3, roof: 'sod', doorCol: 5,
  stilts: [[0, 0], [0, 5], [0, 10], [5, 0], [5, 5], [5, 10], [10, 0], [10, 5], [10, 10]],
  wall: frame([0, 4, 6, 10], [0, 5, 10], 11, 11),
  frontItems: [[0, 0, 4, 's'], [0, 0, 5, 's'], [0, 0, 6, 's'], [0, 1, 4, 'X'], [0, 1, 5, 'X'], [0, 1, 6, 'X'], [1, 1, 4, 's'], [1, 1, 5, 's'], [1, 1, 6, 's']],
  windows: [[1, 3, 0], [1, 3, 10], [1, 7, 0], [1, 7, 10]],
  items: [[0, 4, 5, 'F'], [0, 8, 2, 'H'], [0, 9, 2, 'f'], [0, 8, 8, 'H'], [0, 9, 8, 'f']]
});

// --- emberkin: rammed earth, plank floors and flat plank roofs ------------------------

const earth = () => 'm';

write({
  code: 'house-emberkin-a', name: 'Earth House', need: 'Housing', cultures: ['emberkin'], max: 4, beds: 2,
  note: ['Two rammed earth rooms under one flat plank roof with a parapet: the hearth room at the',
         'front, the sleeping room behind a doorway.'],
  W: 9, D: 9, wallH: 3, roof: 'flat', wall: earth, bands: ['a'], doorCol: 4, dress: false, vigas: true,
  windows: [[2, 0, 2], [2, 0, 6]],
  items: [[0, 2, 1, 'F'],
          [0, 4, 1, 'm'], [0, 4, 2, 'm'], [0, 4, 3, 'm'], [0, 4, 5, 'm'], [0, 4, 6, 'm'], [0, 4, 7, 'm'],
          [1, 4, 1, 'm'], [1, 4, 2, 'm'], [1, 4, 3, 'm'], [1, 4, 5, 'm'], [1, 4, 6, 'm'], [1, 4, 7, 'm'],
          [2, 4, 1, 'm'], [2, 4, 2, 'm'], [2, 4, 3, 'm'], [2, 4, 4, 'm'], [2, 4, 5, 'm'], [2, 4, 6, 'm'], [2, 4, 7, 'm'],
          [0, 6, 2, 'H'], [0, 7, 2, 'f'], [0, 6, 6, 'H'], [0, 7, 6, 'f']]
});
write({
  code: 'house-emberkin-b', name: 'Courtyard House', need: 'Housing', cultures: ['emberkin'], max: 4, beds: 2,
  note: ['Rammed earth round an open courtyard: the north range under a flat plank roof sleeps',
         'two round the fire, behind a door onto the court (an open doorway would let the room',
         'flood out into the court and the range would never be a room). The gateway into',
         'the court is in the south wall. The north wall is blank, so it can back onto a street;',
         'the shutters look onto the court.'],
  W: 9, D: 9, wallH: 3, roof: 'none', wall: earth, bands: ['a'], dress: false,
  items: [[0, 8, 4, 'B'], [1, 8, 4, 'B'], [0, 3, 4, 'B'], [1, 3, 4, 'B'], [0, 1, 4, 'F'],
          [0, 3, 1, 'm'], [0, 3, 2, 'm'], [0, 3, 3, 'm'], [0, 3, 5, 'm'], [0, 3, 6, 'm'], [0, 3, 7, 'm'],
          [1, 3, 1, 'm'], [1, 3, 2, 'm'], [1, 3, 3, 'm'], [1, 3, 5, 'm'], [1, 3, 6, 'm'], [1, 3, 7, 'm'],
          [2, 3, 1, 'm'], [2, 3, 2, 'U'], [2, 3, 3, 'm'], [2, 3, 4, 'm'], [2, 3, 5, 'm'], [2, 3, 6, 'U'], [2, 3, 7, 'm'],
          [0, 1, 1, 'H'], [0, 2, 1, 'f'], [0, 1, 7, 'H'], [0, 2, 7, 'f'],
          [3, 0, 0, 'm'], [3, 0, 1, 'm'], [3, 0, 2, 'm'], [3, 0, 3, 'm'], [3, 0, 4, 'm'], [3, 0, 5, 'm'], [3, 0, 6, 'm'], [3, 0, 7, 'm'], [3, 0, 8, 'm'],
          [3, 1, 0, 'm'], [3, 1, 1, 'X'], [3, 1, 2, 'X'], [3, 1, 3, 'X'], [3, 1, 4, 'X'], [3, 1, 5, 'X'], [3, 1, 6, 'X'], [3, 1, 7, 'X'], [3, 1, 8, 'm'],
          [3, 2, 0, 'm'], [3, 2, 1, 'X'], [3, 2, 2, 'X'], [3, 2, 3, 'X'], [3, 2, 4, 'X'], [3, 2, 5, 'X'], [3, 2, 6, 'X'], [3, 2, 7, 'X'], [3, 2, 8, 'm'],
          [3, 3, 0, 'm'], [3, 3, 1, 'm'], [3, 3, 2, 'm'], [3, 3, 3, 'm'], [3, 3, 4, 'm'], [3, 3, 5, 'm'], [3, 3, 6, 'm'], [3, 3, 7, 'm'], [3, 3, 8, 'm']]
});
write({
  code: 'house-emberkin-c', name: 'Shaded House', need: 'Housing', cultures: ['emberkin'], max: 4, beds: 2,
  note: ['One deep rammed earth room under a flat plank roof, with a plank awning on log posts',
         'shading the north door.'],
  W: 7, D: 9, front: 2, wallH: 3, roof: 'flat', wall: earth, bands: ['a'], doorCol: 3, dress: false, vigas: true,
  frontItems: [[0, 0, 1, 'L'], [1, 0, 1, 'L'], [2, 0, 1, 'L'], [0, 0, 5, 'L'], [1, 0, 5, 'L'], [2, 0, 5, 'L'],
               [3, 0, 1, 'r'], [3, 0, 2, 'r'], [3, 0, 3, 'r'], [3, 0, 4, 'r'], [3, 0, 5, 'r'],
               [3, 1, 1, 'r'], [3, 1, 2, 'r'], [3, 1, 3, 'r'], [3, 1, 4, 'r'], [3, 1, 5, 'r']],
  windows: [[2, 4, 0], [2, 4, 6]],
  items: [[0, 3, 1, 'F'], [0, 6, 1, 'H'], [0, 7, 1, 'f'], [0, 6, 5, 'H'], [0, 7, 5, 'f']]
});
write({
  code: 'hall-emberkin', name: 'Headman\'s Court', need: 'Housing', cultures: ['emberkin'], max: 1, beds: 2,
  note: ['Rammed earth round a court: a roofed hall range across the north with the fire, the',
         'family\'s room in the south range with a fire of its own, a door from each onto the open',
         'court between them, and the street door into the hall range in the north wall.'],
  W: 13, D: 11, wallH: 3, roof: 'none', wall: earth, bands: ['a'], doorCol: 6, dress: false,
  windows: [[2, 0, 3], [2, 0, 9], [2, 10, 3], [2, 10, 9]],
  items: (() => {
    const it = [[0, 4, 6, 'B'], [1, 4, 6, 'B'], [0, 7, 6, 'D'], [1, 7, 6, 'D'], [0, 2, 3, 'F'], [0, 9, 6, 'F'], [0, 8, 3, 'H'], [0, 9, 3, 'f'], [0, 8, 9, 'H'], [0, 9, 9, 'f']];
    for (const row of [4, 7]) for (let y = 0; y < 3; y++) for (let c = 1; c <= 11; c++) if (!(y < 2 && c === 6)) it.push([y, row, c, 'm']);
    for (const [r0, r1] of [[0, 4], [7, 10]]) for (let r = r0; r <= r1; r++) for (let c = 0; c < 13; c++) it.push([3, r, c, r === r0 || r === r1 || c === 0 || c === 12 ? 'm' : 'X']);
    return it;
  })()
});

// --- shared: the storehouse and the village hearth -------------------------------------

write({
  code: 'storeshed', name: 'Store Shed', need: 'Storage', cultures: [], max: 1,
  note: ['Every culture. A plank shed under shingles with crates along both walls. The crates are',
         'the vanilla ones, not the mod\'s storehouse block, which a village places for itself.'],
  W: 7, D: 7, wallH: 3, roof: 'shingle', doorCol: 3,
  windows: [[1, 3, 0], [1, 3, 6]],
  items: [[0, 2, 1, 'C'], [0, 3, 1, 'C'], [0, 4, 1, 'C'], [0, 2, 5, 'C'], [0, 3, 5, 'C'], [0, 4, 5, 'C']]
});
// --- shared: the smithy (E6), with the smith's job ------------------------------------

write({
  code: 'smithy', name: 'Smithy', need: 'Workshop', houses: 'Smith', cultures: [], max: 1,
  note: ['Every culture. A plank shed under shingles with a forge against the back wall and a copper',
         'anvil in the middle of the floor, room to stand round it. The anvil is the station.'],
  W: 7, D: 7, wallH: 3, roof: 'shingle', doorCol: 3,
  windows: [[1, 3, 0], [1, 3, 6]],
  items: [[0, 5, 3, 'G'], [0, 3, 3, 'A']]
});
write({
  code: 'villagehearth', name: 'Village Hearth', need: 'Amenity', cultures: [], max: 1,
  note: ['Every culture. An open sided shingle roof on eight log posts over a fire, with plank',
         'slab benches round it, a gap in the middle of each side. The gables are boarded and framed.'],
  W: 9, D: 9, wallH: 3, roof: 'shingle', dress: false, beamTop: true,
  wall: () => 'L',
  open: (() => {
    const o = [];
    for (let r = 0; r < 9; r++) for (let c = 0; c < 9; c++) {
      const edge = r === 0 || r === 8 || c === 0 || c === 8;
      const post = [0, 4, 8].includes(r) && [0, 4, 8].includes(c);
      if (edge && !post) o.push([r, c]);
    }
    return o;
  })(),
  items: [[0, 4, 4, 'F'],
          [0, 2, 3, 'r'], [0, 2, 5, 'r'], [0, 6, 3, 'r'], [0, 6, 5, 'r'],
          [0, 3, 2, 'r'], [0, 5, 2, 'r'], [0, 3, 6, 'r'], [0, 5, 6, 'r'],
          [0, 2, 2, 'r'], [0, 2, 6, 'r'], [0, 6, 2, 'r'], [0, 6, 6, 'r']]
});
