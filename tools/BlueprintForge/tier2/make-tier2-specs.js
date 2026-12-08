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

const OUT = path.join(__dirname, '..', 'specs');

// --- palette -------------------------------------------------------------------------

const P = {
  L: 'log-placed-oak-ud',
  X: 'planks-oak-we',
  Z: 'planks-oak-ns',
  U: 'planks-oak-ud',
  m: 'rammed-light-plain',
  c: 'cob-none',
  F: 'firepit-extinct',
  C: 'crate',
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
 *   posts   extra [row, col] cells (inside the building's own frame) that are logs full height
 *   open    perimeter cells with no wall at all (an open-sided pavilion), as [row, col]
 *   doorCol column of the north door
 *   windows [layer, row, col] wall cells left open
 *   items   [layer, row, col, char] inside, layer counted from the first wall course
 *   frontItems [layer, row, col, char] in the front rows, layer counted from the ground
 *   gable   the block filling the gable ends
 *   parapet block for a flat roof's parapet
 */
function building(o) {
  const W = o.W, D = o.D, front = o.front || 0, base = o.stilts ? 2 : 0;
  const wallH = o.wallH || 3;
  const half = (W - 1) / 2;
  // "none" keeps one layer above the walls for a partial roof drawn as items.
  const roofLayers = o.roof === 'flat' ? 2 : o.roof === 'none' ? 1 : half + 1;
  let H = base + wallH + roofLayers;
  for (const [y] of o.roofItems || []) H = Math.max(H, base + wallH + y + 1);
  const rows = front + D;
  const g = [];
  for (let y = 0; y < H; y++) g.push(Array.from({ length: rows }, () => Array(W).fill('.')));
  // Throws on a cell outside the drawing: dropping it quietly is how a trunk meant to rise
  // through the roof came out a block short.
  const set = (y, r, c, ch) => {
    if (y < 0 || y >= H || r < 0 || r >= rows || c < 0 || c >= W) throw new Error(o.code + ': cell ' + [y, r, c] + ' is outside ' + [H, rows, W]);
    g[y][r][c] = ch;
  };

  const isCorner = (r, c) => (r === 0 || r === D - 1) && (c === 0 || c === W - 1);
  const onEdge = (r, c) => r === 0 || r === D - 1 || c === 0 || c === W - 1;
  const openSet = new Set((o.open || []).map(([r, c]) => r + ',' + c));
  const postSet = new Set((o.posts || []).map(([r, c]) => r + ',' + c));
  const wallAt = o.wall || ((r, c) => isCorner(r, c) ? 'L' : (r === 0 || r === D - 1) ? 'X' : 'Z');

  // Stilts and deck.
  if (o.stilts) {
    for (const [r, c] of o.stilts) set(0, front + r, c, 'L');
    for (let r = 0; r < D; r++) for (let c = 0; c < W; c++) set(1, front + r, c, 'X');
  }

  // Walls.
  for (let y = 0; y < wallH; y++) {
    for (let r = 0; r < D; r++) for (let c = 0; c < W; c++) {
      const key = r + ',' + c;
      if (postSet.has(key)) { set(base + y, front + r, c, 'L'); continue; }
      if (!onEdge(r, c) || openSet.has(key)) continue;
      set(base + y, front + r, c, wallAt(r, c));
    }
  }
  // Door, two courses.
  if (o.doorCol != null) { set(base, front, o.doorCol, 'D'); set(base + 1, front, o.doorCol, 'D'); }
  for (const [y, r, c] of o.windows || []) set(base + y, front + r, c, '.');
  for (const [y, r, c, ch] of o.items || []) set(base + y, front + r, c, ch);
  for (const [y, r, c, ch] of o.frontItems || []) set(y, r, c, ch);

  // Roof.
  const top = base + wallH;
  if (o.roof === 'flat') {
    for (let r = 0; r < D; r++) for (let c = 0; c < W; c++) set(top, front + r, c, 'X');
    for (let r = 0; r < D; r++) for (let c = 0; c < W; c++) if (onEdge(r, c)) set(top + 1, front + r, c, o.parapet || 'm');
  } else if (o.roof && o.roof !== 'none') {
    const gable = o.gable || 'X';
    for (let k = 0; k < half; k++) {
      for (let r = 0; r < D; r++) {
        set(top + k, front + r, k, 'w');
        set(top + k, front + r, W - 1 - k, 'e');
      }
      if (!o.openGables) {
        for (let c = k + 1; c <= W - 2 - k; c++) { set(top + k, front, c, gable); set(top + k, front + D - 1, c, gable); }
      }
    }
    for (let r = 0; r < D; r++) set(top + half, front + r, half, 'R');
    for (const [y, r, c, ch] of o.roofItems || []) set(top + y, front + r, c, ch);
  }

  const palette = Object.assign({}, P);
  if (ROOFS[o.roof]) { palette.w = ROOFS[o.roof].w; palette.e = ROOFS[o.roof].e; palette.R = ROOFS[o.roof].ridge; }
  if (o.gable && !palette[o.gable]) throw new Error(o.code + ': gable ' + o.gable + ' not in palette');

  // Keep only the characters used.
  const used = new Set();
  for (const layer of g) for (const row of layer) for (const ch of row) if (ch !== '.') used.add(ch);
  const pal = {};
  for (const ch of Object.keys(palette)) if (used.has(ch)) pal[ch] = palette[ch];
  for (const ch of used) if (!pal[ch]) throw new Error(o.code + ': character ' + ch + ' has no palette entry');

  return { layers: g.map(layer => layer.map(row => row.join(''))), palette: pal, size: W + ' x ' + rows + ' x ' + H };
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
  note: ['Two bays of timber frame with plank panels under thatch, the door in the middle of the',
         'north wall with a shutter opening each side, the fire between the beds.'],
  W: 7, D: 9, wallH: 3, roof: 'thatch', doorCol: 3,
  wall: frame([0, 2, 4, 6], [0, 4, 8], 9, 7),
  windows: [[1, 0, 1], [1, 0, 5], [1, 2, 0], [1, 2, 6]],
  items: [[0, 5, 3, 'F'], [0, 6, 1, 'H'], [0, 7, 1, 'f'], [0, 6, 5, 'H'], [0, 7, 5, 'f']]
});
write({
  code: 'house-norman-b', name: 'Wide House', need: 'Housing', cultures: ['norman'], max: 4, beds: 2,
  note: ['Three bays across, the door off centre to the west, the fire against the east wall and',
         'the beds along the south wall.'],
  W: 9, D: 7, wallH: 3, roof: 'thatch', doorCol: 2,
  wall: frame([0, 4, 8], [0, 3, 6], 7, 9),
  windows: [[1, 0, 6], [1, 2, 0], [1, 4, 8]],
  items: [[0, 2, 7, 'F'], [0, 4, 2, 'H'], [0, 5, 2, 'f'], [0, 4, 5, 'H'], [0, 5, 5, 'f']]
});
write({
  code: 'house-norman-c', name: 'Hall House', need: 'Housing', cultures: ['norman'], max: 4, beds: 2,
  note: ['Long and narrow: an open hall with the fire at the north end and a chamber at the south',
         'end behind a plank partition, both beds in it.'],
  W: 7, D: 11, wallH: 3, roof: 'thatch', doorCol: 2,
  wall: frame([0, 3, 6], [0, 5, 10], 11, 7),
  windows: [[1, 0, 5], [1, 3, 0], [1, 3, 6]],
  items: [[0, 3, 3, 'F'],
          [0, 6, 1, 'X'], [0, 6, 2, 'X'], [0, 6, 4, 'X'], [0, 6, 5, 'X'],
          [1, 6, 1, 'X'], [1, 6, 2, 'X'], [1, 6, 4, 'X'], [1, 6, 5, 'X'],
          [2, 6, 1, 'X'], [2, 6, 2, 'X'], [2, 6, 3, 'X'], [2, 6, 4, 'X'], [2, 6, 5, 'X'],
          [0, 8, 1, 'H'], [0, 9, 1, 'f'], [0, 8, 5, 'H'], [0, 9, 5, 'f']]
});
write({
  code: 'hall-norman', name: 'Manor Hall', need: 'Housing', cultures: ['norman'], max: 1, beds: 2,
  note: ['The headman\'s hall: four bays of timber frame under thatch, a hearth at each end of the',
         'hall and the family\'s chamber behind a partition to the south.'],
  W: 11, D: 13, wallH: 3, roof: 'thatch', doorCol: 5,
  wall: frame([0, 4, 6, 10], [0, 4, 8, 12], 13, 11),
  windows: [[1, 0, 2], [1, 0, 8], [1, 2, 0], [1, 2, 10], [1, 6, 0], [1, 6, 10]],
  items: [[0, 2, 2, 'F'], [0, 2, 8, 'F'],
          [0, 8, 1, 'X'], [0, 8, 2, 'X'], [0, 8, 3, 'X'], [0, 8, 4, 'X'], [0, 8, 6, 'X'], [0, 8, 7, 'X'], [0, 8, 8, 'X'], [0, 8, 9, 'X'],
          [1, 8, 1, 'X'], [1, 8, 2, 'X'], [1, 8, 3, 'X'], [1, 8, 4, 'X'], [1, 8, 6, 'X'], [1, 8, 7, 'X'], [1, 8, 8, 'X'], [1, 8, 9, 'X'],
          [2, 8, 1, 'X'], [2, 8, 2, 'X'], [2, 8, 3, 'X'], [2, 8, 4, 'X'], [2, 8, 5, 'X'], [2, 8, 6, 'X'], [2, 8, 7, 'X'], [2, 8, 8, 'X'], [2, 8, 9, 'X'],
          [0, 10, 2, 'H'], [0, 11, 2, 'f'], [0, 10, 8, 'H'], [0, 11, 8, 'f']]
});

// --- norse: plank stave walls, shingle (or sod) roofs ---------------------------------

write({
  code: 'house-norse-a', name: 'Plank Longhouse', need: 'Housing', cultures: ['norse'], max: 4, beds: 2,
  note: ['Plank staves on log corner posts, a shingle roof, two fires down the aisle, a plank',
         'bench either side between them, the beds at the south end. A porch on two log posts.'],
  W: 7, D: 13, front: 2, wallH: 3, roof: 'shingle', doorCol: 3,
  posts: [[4, 2], [4, 4], [8, 2], [8, 4]],
  frontItems: [[0, 0, 2, 'L'], [1, 0, 2, 'L'], [0, 0, 4, 'L'], [1, 0, 4, 'L'], [2, 0, 2, 'r'], [2, 0, 3, 'r'], [2, 0, 4, 'r'], [2, 1, 2, 'r'], [2, 1, 3, 'r'], [2, 1, 4, 'r']],
  items: [[0, 5, 3, 'F'], [0, 7, 3, 'F'],
          [0, 6, 1, 'Z'], [0, 6, 5, 'Z'],
          [0, 10, 1, 'H'], [0, 11, 1, 'f'], [0, 10, 5, 'H'], [0, 11, 5, 'f']]
});
write({
  code: 'house-norse-b', name: 'Byre Longhouse', need: 'Housing', cultures: ['norse'], max: 4, beds: 2,
  note: ['A wider plank longhouse under sod: the family at the north end round the fire, a',
         'plank partition, and a byre at the south end with its own door in the south gable.'],
  W: 9, D: 13, wallH: 3, roof: 'sod', doorCol: 4,
  posts: [[3, 2], [3, 6], [6, 2], [6, 6]],
  windows: [[1, 2, 0], [1, 2, 8]],
  items: [[0, 4, 4, 'F'], [0, 1, 1, 'H'], [0, 2, 1, 'f'], [0, 1, 7, 'H'], [0, 2, 7, 'f'],
          [0, 8, 1, 'X'], [0, 8, 2, 'X'], [0, 8, 3, 'X'], [0, 8, 5, 'X'], [0, 8, 6, 'X'], [0, 8, 7, 'X'],
          [1, 8, 1, 'X'], [1, 8, 2, 'X'], [1, 8, 3, 'X'], [1, 8, 5, 'X'], [1, 8, 6, 'X'], [1, 8, 7, 'X'],
          [2, 8, 1, 'X'], [2, 8, 2, 'X'], [2, 8, 3, 'X'], [2, 8, 4, 'X'], [2, 8, 5, 'X'], [2, 8, 6, 'X'], [2, 8, 7, 'X'],
          [0, 12, 4, 'B'], [1, 12, 4, 'B']]
});
write({
  code: 'house-norse-c', name: 'Shingle House', need: 'Housing', cultures: ['norse'], max: 4, beds: 2,
  note: ['Short and tall: plank walls four courses high under a steep shingle roof, the fire',
         'in the middle and a bed in each south corner.'],
  W: 7, D: 9, wallH: 4, roof: 'shingle', doorCol: 3,
  windows: [[2, 0, 1], [2, 0, 5], [2, 4, 0], [2, 4, 6]],
  items: [[0, 4, 3, 'F'], [0, 6, 1, 'H'], [0, 7, 1, 'f'], [0, 6, 5, 'H'], [0, 7, 5, 'f']]
});
write({
  code: 'hall-norse', name: 'Longhall', need: 'Housing', cultures: ['norse'], max: 1, beds: 2,
  note: ['The headman\'s longhall: plank staves under shingles, two rows of log posts, three',
         'fires down the aisle, benches along both walls, the family at the south end.'],
  W: 9, D: 15, wallH: 3, roof: 'shingle', doorCol: 4,
  posts: [[3, 2], [3, 6], [6, 2], [6, 6], [9, 2], [9, 6]],
  windows: [[1, 4, 0], [1, 4, 8], [1, 8, 0], [1, 8, 8]],
  items: [[0, 3, 4, 'F'], [0, 6, 4, 'F'], [0, 9, 4, 'F'],
          [0, 2, 1, 'Z'], [0, 4, 1, 'Z'], [0, 5, 1, 'Z'], [0, 7, 1, 'Z'], [0, 8, 1, 'Z'],
          [0, 2, 7, 'Z'], [0, 4, 7, 'Z'], [0, 5, 7, 'Z'], [0, 7, 7, 'Z'], [0, 8, 7, 'Z'],
          [0, 12, 2, 'H'], [0, 13, 2, 'f'], [0, 12, 6, 'H'], [0, 13, 6, 'f']]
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
  note: ['Built round a standing trunk: an upright oak log in the middle rises through the sod',
         'roof and stands as its peak. Plank walls, the fire south of the trunk.'],
  W: 9, D: 9, wallH: 3, roof: 'sod', doorCol: 4,
  windows: [[1, 4, 0], [1, 4, 8]],
  posts: [[4, 4]],
  roofItems: [[0, 4, 4, 'L'], [1, 4, 4, 'L'], [2, 4, 4, 'L'], [3, 4, 4, 'L'], [4, 4, 4, 'L'], [5, 4, 4, 'L']],
  items: [[0, 6, 4, 'F'], [0, 6, 1, 'H'], [0, 7, 1, 'f'], [0, 6, 7, 'H'], [0, 7, 7, 'f']]
});
write({
  code: 'hall-woodfolk', name: 'Council Lodge', need: 'Housing', cultures: ['woodfolk'], max: 1, beds: 2,
  note: ['The headman\'s lodge: raised on log stilts, plank walls framed in logs, a sod roof, a',
         'council fire in the middle and the family\'s beds at the south end, up stairs to the door.'],
  W: 11, D: 11, front: 2, wallH: 3, roof: 'sod', doorCol: 5,
  stilts: [[0, 0], [0, 5], [0, 10], [5, 0], [5, 5], [5, 10], [10, 0], [10, 5], [10, 10]],
  wall: frame([0, 4, 6, 10], [0, 5, 10], 11, 11),
  frontItems: [[0, 0, 5, 's'], [0, 1, 5, 'X'], [1, 1, 5, 's']],
  windows: [[1, 3, 0], [1, 3, 10], [1, 7, 0], [1, 7, 10]],
  items: [[0, 4, 5, 'F'], [0, 8, 2, 'H'], [0, 9, 2, 'f'], [0, 8, 8, 'H'], [0, 9, 8, 'f']]
});

// --- emberkin: rammed earth, plank floors and flat plank roofs ------------------------

const earth = () => 'm';

write({
  code: 'house-emberkin-a', name: 'Earth House', need: 'Housing', cultures: ['emberkin'], max: 4, beds: 2,
  note: ['Two rammed earth rooms under one flat plank roof with a parapet: the hearth room at the',
         'front, the sleeping room behind a doorway.'],
  W: 9, D: 9, wallH: 3, roof: 'flat', wall: earth, doorCol: 4,
  windows: [[2, 0, 2], [2, 0, 6]],
  items: [[0, 2, 4, 'F'],
          [0, 4, 1, 'm'], [0, 4, 2, 'm'], [0, 4, 3, 'm'], [0, 4, 5, 'm'], [0, 4, 6, 'm'], [0, 4, 7, 'm'],
          [1, 4, 1, 'm'], [1, 4, 2, 'm'], [1, 4, 3, 'm'], [1, 4, 5, 'm'], [1, 4, 6, 'm'], [1, 4, 7, 'm'],
          [2, 4, 1, 'm'], [2, 4, 2, 'm'], [2, 4, 3, 'm'], [2, 4, 4, 'm'], [2, 4, 5, 'm'], [2, 4, 6, 'm'], [2, 4, 7, 'm'],
          [0, 6, 2, 'H'], [0, 7, 2, 'f'], [0, 6, 6, 'H'], [0, 7, 6, 'f']]
});
write({
  code: 'house-emberkin-b', name: 'Courtyard House', need: 'Housing', cultures: ['emberkin'], max: 4, beds: 2,
  note: ['Rammed earth round an open courtyard: the north range under a flat plank roof sleeps',
         'two and opens onto the court, the court keeps the fire in the open, the gateway into',
         'the court is in the south wall. The blank north wall can back onto a street.'],
  W: 9, D: 9, wallH: 3, roof: 'none', wall: earth,
  windows: [[2, 0, 2], [2, 0, 6]],
  items: [[0, 8, 4, 'B'], [1, 8, 4, 'B'], [0, 6, 2, 'F'],
          [0, 3, 1, 'm'], [0, 3, 2, 'm'], [0, 3, 3, 'm'], [0, 3, 5, 'm'], [0, 3, 6, 'm'], [0, 3, 7, 'm'],
          [1, 3, 1, 'm'], [1, 3, 2, 'm'], [1, 3, 3, 'm'], [1, 3, 5, 'm'], [1, 3, 6, 'm'], [1, 3, 7, 'm'],
          [2, 3, 1, 'm'], [2, 3, 2, 'm'], [2, 3, 3, 'm'], [2, 3, 4, 'm'], [2, 3, 5, 'm'], [2, 3, 6, 'm'], [2, 3, 7, 'm'],
          [0, 1, 1, 'H'], [0, 2, 1, 'f'], [0, 1, 7, 'H'], [0, 2, 7, 'f'],
          [3, 0, 0, 'X'], [3, 0, 1, 'X'], [3, 0, 2, 'X'], [3, 0, 3, 'X'], [3, 0, 4, 'X'], [3, 0, 5, 'X'], [3, 0, 6, 'X'], [3, 0, 7, 'X'], [3, 0, 8, 'X'],
          [3, 1, 0, 'X'], [3, 1, 1, 'X'], [3, 1, 2, 'X'], [3, 1, 3, 'X'], [3, 1, 4, 'X'], [3, 1, 5, 'X'], [3, 1, 6, 'X'], [3, 1, 7, 'X'], [3, 1, 8, 'X'],
          [3, 2, 0, 'X'], [3, 2, 1, 'X'], [3, 2, 2, 'X'], [3, 2, 3, 'X'], [3, 2, 4, 'X'], [3, 2, 5, 'X'], [3, 2, 6, 'X'], [3, 2, 7, 'X'], [3, 2, 8, 'X'],
          [3, 3, 0, 'X'], [3, 3, 1, 'X'], [3, 3, 2, 'X'], [3, 3, 3, 'X'], [3, 3, 4, 'X'], [3, 3, 5, 'X'], [3, 3, 6, 'X'], [3, 3, 7, 'X'], [3, 3, 8, 'X']]
});
write({
  code: 'house-emberkin-c', name: 'Shaded House', need: 'Housing', cultures: ['emberkin'], max: 4, beds: 2,
  note: ['One deep rammed earth room under a flat plank roof, with a plank awning on log posts',
         'shading the north door.'],
  W: 7, D: 9, front: 2, wallH: 3, roof: 'flat', wall: earth, doorCol: 3,
  frontItems: [[0, 0, 1, 'L'], [1, 0, 1, 'L'], [2, 0, 1, 'L'], [0, 0, 5, 'L'], [1, 0, 5, 'L'], [2, 0, 5, 'L'],
               [3, 0, 1, 'X'], [3, 0, 2, 'X'], [3, 0, 3, 'X'], [3, 0, 4, 'X'], [3, 0, 5, 'X'],
               [3, 1, 1, 'X'], [3, 1, 2, 'X'], [3, 1, 3, 'X'], [3, 1, 4, 'X'], [3, 1, 5, 'X']],
  windows: [[2, 4, 0], [2, 4, 6]],
  items: [[0, 3, 3, 'F'], [0, 6, 1, 'H'], [0, 7, 1, 'f'], [0, 6, 5, 'H'], [0, 7, 5, 'f']]
});
write({
  code: 'hall-emberkin', name: 'Headman\'s Court', need: 'Housing', cultures: ['emberkin'], max: 1, beds: 2,
  note: ['Rammed earth round a court: a roofed hall range across the north with the fire, the',
         'family\'s room in the south range, the court open between them, the gate in the north wall.'],
  W: 13, D: 11, wallH: 3, roof: 'none', wall: earth, doorCol: 6,
  items: (() => {
    const it = [[0, 2, 3, 'F'], [0, 2, 9, 'F'], [0, 8, 3, 'H'], [0, 9, 3, 'f'], [0, 8, 9, 'H'], [0, 9, 9, 'f']];
    for (const row of [4, 7]) for (let y = 0; y < 3; y++) for (let c = 1; c <= 11; c++) if (!(y < 2 && c === 6)) it.push([y, row, c, 'm']);
    for (const [r0, r1] of [[0, 4], [7, 10]]) for (let r = r0; r <= r1; r++) for (let c = 0; c < 13; c++) it.push([3, r, c, 'X']);
    return it;
  })()
});

// --- shared: the storehouse and the village hearth -------------------------------------

write({
  code: 'storeshed', name: 'Store Shed', need: 'Storage', cultures: [], max: 1,
  note: ['Every culture. A plank shed under shingles with crates along both walls. The crates are',
         'the vanilla ones, not the mod\'s storehouse block, which a village places for itself.'],
  W: 7, D: 7, wallH: 3, roof: 'shingle', doorCol: 3,
  items: [[0, 2, 1, 'C'], [0, 3, 1, 'C'], [0, 4, 1, 'C'], [0, 2, 5, 'C'], [0, 3, 5, 'C'], [0, 4, 5, 'C']]
});
write({
  code: 'villagehearth', name: 'Village Hearth', need: 'Amenity', cultures: [], max: 1,
  note: ['Every culture. An open sided shingle roof on eight log posts over a fire, with plank',
         'benches round it, a gap in the middle of each side. Open gables let the smoke out.'],
  W: 9, D: 9, wallH: 3, roof: 'shingle', openGables: true,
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
          [0, 2, 3, 'U'], [0, 2, 5, 'U'], [0, 6, 3, 'U'], [0, 6, 5, 'U'],
          [0, 3, 2, 'U'], [0, 5, 2, 'U'], [0, 3, 6, 'U'], [0, 5, 6, 'U']]
});
