// Minimal pure-JS ISO/IEC 18004 QR Code SVG renderer (Byte mode, ECC Level L, Versions 1-10).
// Supports UTF-8 payloads up to 271 bytes with zero external dependencies.

const VERSION_SPECS = [
  null,
  { size: 21, ecPerBlock: 7, g1Blocks: 1, g1Data: 19, g2Blocks: 0, g2Data: 0, align: [] },
  { size: 25, ecPerBlock: 10, g1Blocks: 1, g1Data: 34, g2Blocks: 0, g2Data: 0, align: [6, 18] },
  { size: 29, ecPerBlock: 15, g1Blocks: 1, g1Data: 55, g2Blocks: 0, g2Data: 0, align: [6, 22] },
  { size: 33, ecPerBlock: 20, g1Blocks: 1, g1Data: 80, g2Blocks: 0, g2Data: 0, align: [6, 26] },
  { size: 37, ecPerBlock: 26, g1Blocks: 1, g1Data: 108, g2Blocks: 0, g2Data: 0, align: [6, 30] },
  { size: 41, ecPerBlock: 18, g1Blocks: 2, g1Data: 68, g2Blocks: 0, g2Data: 0, align: [6, 34] },
  { size: 45, ecPerBlock: 20, g1Blocks: 2, g1Data: 78, g2Blocks: 0, g2Data: 0, align: [6, 22, 38] },
  { size: 49, ecPerBlock: 24, g1Blocks: 2, g1Data: 97, g2Blocks: 0, g2Data: 0, align: [6, 24, 42] },
  { size: 53, ecPerBlock: 30, g1Blocks: 2, g1Data: 116, g2Blocks: 0, g2Data: 0, align: [6, 26, 46] },
  { size: 57, ecPerBlock: 18, g1Blocks: 2, g1Data: 68, g2Blocks: 2, g2Data: 69, align: [6, 28, 50] }
];

const GF_EXP = new Uint8Array(512);
const GF_LOG = new Uint8Array(256);
(() => {
  let x = 1;
  for (let i = 0; i < 255; i++) {
    GF_EXP[i] = x;
    GF_LOG[x] = i;
    x <<= 1;
    if (x & 0x100) x ^= 0x11d;
  }
  for (let i = 255; i < 512; i++) GF_EXP[i] = GF_EXP[i - 255];
})();

const gfMul = (a, b) => (a === 0 || b === 0 ? 0 : GF_EXP[GF_LOG[a] + GF_LOG[b]]);

function rsGeneratorPoly(degree) {
  let poly = new Uint8Array([1]);
  for (let i = 0; i < degree; i++) {
    const next = new Uint8Array(poly.length + 1);
    const factor = GF_EXP[i];
    for (let j = 0; j < poly.length; j++) {
      next[j] ^= poly[j];
      next[j + 1] ^= gfMul(poly[j], factor);
    }
    poly = next;
  }
  return poly;
}

function rsComputeEc(data, ecLen) {
  const gen = rsGeneratorPoly(ecLen);
  const rem = new Uint8Array(ecLen);
  for (let i = 0; i < data.length; i++) {
    const factor = data[i] ^ rem[0];
    rem.copyWithin(0, 1);
    rem[ecLen - 1] = 0;
    if (factor !== 0) {
      for (let j = 0; j < ecLen; j++) {
        rem[j] ^= gfMul(gen[j + 1], factor);
      }
    }
  }
  return rem;
}

function chooseVersion(byteLen) {
  for (let v = 1; v < VERSION_SPECS.length; v++) {
    const s = VERSION_SPECS[v];
    const dataBytes = s.g1Blocks * s.g1Data + s.g2Blocks * s.g2Data;
    const countBits = v >= 10 ? 16 : 8;
    const maxBytes = Math.floor((dataBytes * 8 - 4 - countBits) / 8);
    if (byteLen <= maxBytes) return v;
  }
  return -1;
}

function encodeDataCodewords(bytes, version) {
  const s = VERSION_SPECS[version];
  const dataBytes = s.g1Blocks * s.g1Data + s.g2Blocks * s.g2Data;
  const bits = [];
  const pushBits = (val, count) => {
    for (let i = count - 1; i >= 0; i--) bits.push((val >>> i) & 1);
  };

  pushBits(0b0100, 4); // Byte mode
  pushBits(bytes.length, version >= 10 ? 16 : 8);
  for (let i = 0; i < bytes.length; i++) pushBits(bytes[i], 8);

  const totalBits = dataBytes * 8;
  const terminator = Math.min(4, totalBits - bits.length);
  pushBits(0, terminator);
  while (bits.length % 8 !== 0) bits.push(0);

  const codewords = new Uint8Array(dataBytes);
  let idx = 0;
  for (let i = 0; i < bits.length; i += 8) {
    let b = 0;
    for (let j = 0; j < 8; j++) b = (b << 1) | bits[i + j];
    codewords[idx++] = b;
  }
  const pads = [0xec, 0x11];
  let padIdx = 0;
  while (idx < dataBytes) codewords[idx++] = pads[padIdx++ & 1];
  return codewords;
}

function buildFinalCodewords(rawData, version) {
  const s = VERSION_SPECS[version];
  const dataBlocks = [];
  const ecBlocks = [];
  let offset = 0;

  for (let i = 0; i < s.g1Blocks; i++) {
    const block = rawData.subarray(offset, offset + s.g1Data);
    dataBlocks.push(block);
    ecBlocks.push(rsComputeEc(block, s.ecPerBlock));
    offset += s.g1Data;
  }
  for (let i = 0; i < s.g2Blocks; i++) {
    const block = rawData.subarray(offset, offset + s.g2Data);
    dataBlocks.push(block);
    ecBlocks.push(rsComputeEc(block, s.ecPerBlock));
    offset += s.g2Data;
  }

  const out = [];
  const maxData = Math.max(s.g1Data, s.g2Data);
  for (let i = 0; i < maxData; i++) {
    for (let b = 0; b < dataBlocks.length; b++) {
      if (i < dataBlocks[b].length) out.push(dataBlocks[b][i]);
    }
  }
  for (let i = 0; i < s.ecPerBlock; i++) {
    for (let b = 0; b < ecBlocks.length; b++) out.push(ecBlocks[b][i]);
  }
  return out;
}

function createMatrix(size) {
  return {
    size,
    modules: Array.from({ length: size }, () => new Uint8Array(size)),
    reserved: Array.from({ length: size }, () => new Uint8Array(size))
  };
}

function setReserved(mat, r, c, dark) {
  mat.modules[r][c] = dark ? 1 : 0;
  mat.reserved[r][c] = 1;
}

function placeFinder(mat, row, col) {
  for (let dr = -1; dr <= 7; dr++) {
    for (let dc = -1; dc <= 7; dc++) {
      const r = row + dr;
      const c = col + dc;
      if (r < 0 || r >= mat.size || c < 0 || c >= mat.size) continue;
      const inOuter = dr >= 0 && dr <= 6 && dc >= 0 && dc <= 6;
      const dark =
        inOuter &&
        (dr === 0 || dr === 6 || dc === 0 || dc === 6 || (dr >= 2 && dr <= 4 && dc >= 2 && dc <= 4));
      setReserved(mat, r, c, dark);
    }
  }
}

function placeAlignment(mat, centerR, centerC) {
  for (let dr = -2; dr <= 2; dr++) {
    for (let dc = -2; dc <= 2; dc++) {
      const dark = Math.max(Math.abs(dr), Math.abs(dc)) !== 1;
      setReserved(mat, centerR + dr, centerC + dc, dark);
    }
  }
}

function computeFormatBits(mask) {
  // EC Level L = 01
  const data = (0b01 << 3) | mask;
  let rem = data << 10;
  const gen = 0x537;
  for (let i = 14; i >= 10; i--) {
    if ((rem >>> i) & 1) rem ^= gen << (i - 10);
  }
  return ((data << 10) | rem) ^ 0x5412;
}

function computeVersionBits(version) {
  let rem = version << 12;
  const gen = 0x1f25;
  for (let i = 17; i >= 12; i--) {
    if ((rem >>> i) & 1) rem ^= gen << (i - 12);
  }
  return (version << 12) | rem;
}

function applyFormatAndVersion(mat, version, mask) {
  const n = mat.size;
  const fmt = computeFormatBits(mask);
  for (let i = 0; i <= 5; i++) setReserved(mat, 8, i, (fmt >>> (14 - i)) & 1);
  setReserved(mat, 8, 7, (fmt >>> 8) & 1);
  setReserved(mat, 8, 8, (fmt >>> 7) & 1);
  setReserved(mat, 7, 8, (fmt >>> 6) & 1);
  for (let i = 9; i <= 14; i++) setReserved(mat, 14 - i, 8, (fmt >>> (14 - i)) & 1);

  for (let i = 0; i <= 6; i++) setReserved(mat, n - 1 - i, 8, (fmt >>> (14 - i)) & 1);
  for (let i = 7; i <= 14; i++) setReserved(mat, 8, n - 15 + i, (fmt >>> (14 - i)) & 1);

  if (version >= 7) {
    const vBits = computeVersionBits(version);
    for (let i = 0; i < 18; i++) {
      const dark = (vBits >>> i) & 1;
      const a = n - 11 + (i % 3);
      const b = Math.floor(i / 3);
      setReserved(mat, b, a, dark);
      setReserved(mat, a, b, dark);
    }
  }
}

function setupBaseMatrix(version) {
  const s = VERSION_SPECS[version];
  const mat = createMatrix(s.size);
  const n = s.size;

  placeFinder(mat, 0, 0);
  placeFinder(mat, 0, n - 7);
  placeFinder(mat, n - 7, 0);

  for (let i = 8; i < n - 8; i++) {
    setReserved(mat, 6, i, (i & 1) === 0);
    setReserved(mat, i, 6, (i & 1) === 0);
  }
  setReserved(mat, n - 8, 8, true);

  for (const r of s.align) {
    for (const c of s.align) {
      if (mat.reserved[r][c]) continue;
      placeAlignment(mat, r, c);
    }
  }

  // Reserve format/version positions so data placement skips them.
  applyFormatAndVersion(mat, version, 0);
  return mat;
}

const maskFn = (mask, r, c) => {
  switch (mask) {
    case 0: return (r + c) % 2 === 0;
    case 1: return r % 2 === 0;
    case 2: return c % 3 === 0;
    case 3: return (r + c) % 3 === 0;
    case 4: return (Math.floor(r / 2) + Math.floor(c / 3)) % 2 === 0;
    case 5: return ((r * c) % 2) + ((r * c) % 3) === 0;
    case 6: return (((r * c) % 2) + ((r * c) % 3)) % 2 === 0;
    default: return (((r + c) % 2) + ((r * c) % 3)) % 2 === 0;
  }
};

function placeData(base, codewords, mask) {
  const n = base.size;
  const mat = {
    size: n,
    modules: base.modules.map((row) => new Uint8Array(row)),
    reserved: base.reserved
  };

  const bitLen = codewords.length * 8;
  let bitIdx = 0;
  let upward = true;

  for (let col = n - 1; col >= 1; col -= 2) {
    if (col === 6) col--;
    for (let step = 0; step < n; step++) {
      const r = upward ? n - 1 - step : step;
      for (let dc = 0; dc < 2; dc++) {
        const c = col - dc;
        if (mat.reserved[r][c]) continue;
        let bit = 0;
        if (bitIdx < bitLen) {
          bit = (codewords[bitIdx >>> 3] >>> (7 - (bitIdx & 7))) & 1;
          bitIdx++;
        }
        if (maskFn(mask, r, c)) bit ^= 1;
        mat.modules[r][c] = bit;
      }
    }
    upward = !upward;
  }
  return mat;
}

function penaltyScore(mat) {
  const n = mat.size;
  let score = 0;

  // Rule 1: runs of 5+
  for (let i = 0; i < n; i++) {
    let runR = 1;
    let runC = 1;
    for (let j = 1; j < n; j++) {
      if (mat.modules[i][j] === mat.modules[i][j - 1]) runR++;
      else { if (runR >= 5) score += 3 + (runR - 5); runR = 1; }
      if (mat.modules[j][i] === mat.modules[j - 1][i]) runC++;
      else { if (runC >= 5) score += 3 + (runC - 5); runC = 1; }
    }
    if (runR >= 5) score += 3 + (runR - 5);
    if (runC >= 5) score += 3 + (runC - 5);
  }

  // Rule 2: 2x2 blocks
  for (let r = 0; r < n - 1; r++) {
    for (let c = 0; c < n - 1; c++) {
      const v = mat.modules[r][c];
      if (v === mat.modules[r][c + 1] && v === mat.modules[r + 1][c] && v === mat.modules[r + 1][c + 1]) {
        score += 3;
      }
    }
  }

  // Rule 4: dark ratio
  let dark = 0;
  for (let r = 0; r < n; r++) {
    for (let c = 0; c < n; c++) dark += mat.modules[r][c];
  }
  const pct = (dark * 100) / (n * n);
  score += Math.floor(Math.abs(pct - 50) / 5) * 10;
  return score;
}

export function renderQrSvg(text, { pixelSize = 180, quietZone = 4 } = {}) {
  const bytes = new TextEncoder().encode(String(text || ""));
  const version = chooseVersion(bytes.length);
  if (version < 1) return "";

  const rawData = encodeDataCodewords(bytes, version);
  const codewords = buildFinalCodewords(rawData, version);
  const base = setupBaseMatrix(version);

  let bestMat = null;
  let bestMask = 0;
  let bestScore = Infinity;

  for (let mask = 0; mask < 8; mask++) {
    const candidate = placeData(base, codewords, mask);
    applyFormatAndVersion(candidate, version, mask);
    const sc = penaltyScore(candidate);
    if (sc < bestScore) {
      bestScore = sc;
      bestMask = mask;
      bestMat = candidate;
    }
  }

  const n = bestMat.size;
  const view = n + quietZone * 2;
  const rects = [];
  for (let r = 0; r < n; r++) {
    for (let c = 0; c < n; c++) {
      if (bestMat.modules[r][c]) {
        rects.push(`M${c + quietZone},${r + quietZone}h1v1h-1z`);
      }
    }
  }

  return `<svg xmlns="http://www.w3.org/2000/svg" width="${pixelSize}" height="${pixelSize}" viewBox="0 0 ${view} ${view}" role="img" aria-label="QR pairing code (mask ${bestMask})" shape-rendering="crispEdges"><rect width="${view}" height="${view}" fill="#ffffff"/><path d="${rects.join("")}" fill="#111827"/></svg>`;
}
