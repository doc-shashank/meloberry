import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import esbuild from 'esbuild';

const __filename = fileURLToPath(import.meta.url);
const __dirname = path.dirname(__filename);
const repoRoot = path.resolve(__dirname, '..', '..');

const args = process.argv.slice(2);
let outDirArg = null;
for (let i = 0; i < args.length; i++) {
  if (args[i] === '--out' && i + 1 < args.length) {
    outDirArg = args[++i];
  } else if (args[i].startsWith('--out=')) {
    outDirArg = args[i].slice('--out='.length);
  }
}

if (!outDirArg) {
  console.error('Usage: node build-assets.mjs --out <output-directory>');
  process.exit(2);
}

const outRoot = path.resolve(outDirArg);
const runtimeSrcRoot = path.join(repoRoot, 'src', 'core', 'Meloberry.Infrastructure', 'WebApp', 'RuntimeAssets');
const editorSrcRoot = path.join(repoRoot, 'src', 'core', 'Meloberry.Infrastructure', 'Layouts', 'Assets', 'LayoutEditor');

/** @type {Record<string, string[]>} */
const requiredMarkers = {
  'RuntimeAssets/core/player.js': [
    '__PAYLOAD_JSON__',
    '/*!__BASE_CORE_JS__*/',
    '/*!__RENDER_MATH_BLOCK__*/',
    '/*!__THEME_BRIDGE_JS__*/',
  ],
  'RuntimeAssets/auxiliary/create-zoomable-image-node.js': [
    '__MAGNIFIER_ICON_SVG_JSON__',
  ],
  'RuntimeAssets/auxiliary/media-zoom.js': [
    '/*!__CREATE_ZOOMABLE_IMAGE_NODE_JS__*/',
  ],
  'RuntimeAssets/auxiliary/graded-core.js': [
    '/*!__EDITOR_GRADED_FEEDBACK_JS__*/',
  ],
  'RuntimeAssets/questions/flashcard.js': [
    '/*!__FLASHCARD_FLIP_JS__*/',
  ],
};

function collectFiles(dir, prefix) {
  const results = [];
  for (const entry of fs.readdirSync(dir, { withFileTypes: true })) {
    const fullPath = path.join(dir, entry.name);
    const relKey = `${prefix}/${entry.name}`;
    if (entry.isDirectory()) {
      results.push(...collectFiles(fullPath, relKey));
    } else if (entry.isFile() && (entry.name.endsWith('.js') || entry.name.endsWith('.css'))) {
      results.push({ fullPath, relKey });
    }
  }
  return results;
}

const allAssets = [
  ...collectFiles(runtimeSrcRoot, 'RuntimeAssets'),
  ...collectFiles(editorSrcRoot, 'LayoutEditor'),
].sort((a, b) => a.relKey.localeCompare(b.relKey));

if (allAssets.length === 0) {
  console.error('No JS/CSS assets found to minify.');
  process.exit(1);
}

let totalInBytes = 0;
let totalOutBytes = 0;
const seenMarkerFiles = new Set();

for (const asset of allAssets) {
  const source = fs.readFileSync(asset.fullPath, 'utf8');
  const loader = asset.relKey.endsWith('.css') ? 'css' : 'js';

  const result = await esbuild.transform(source, {
    loader,
    minify: true,
    legalComments: 'inline',
    target: ['es2020', 'chrome100', 'safari15'],
    sourcefile: asset.relKey,
    charset: 'utf8',
  });

  const expected = requiredMarkers[asset.relKey];
  if (expected) {
    seenMarkerFiles.add(asset.relKey);
    for (const marker of expected) {
      if (!result.code.includes(marker)) {
        console.error(`ERROR: Required marker '${marker}' was stripped or altered during minification of '${asset.relKey}'.`);
        process.exit(1);
      }
    }
  }

  const outPath = path.join(outRoot, ...asset.relKey.split('/'));
  fs.mkdirSync(path.dirname(outPath), { recursive: true });
  fs.writeFileSync(outPath, result.code, 'utf8');

  totalInBytes += Buffer.byteLength(source, 'utf8');
  totalOutBytes += Buffer.byteLength(result.code, 'utf8');
}

for (const key of Object.keys(requiredMarkers)) {
  if (!seenMarkerFiles.has(key)) {
    console.error(`ERROR: Expected asset with required markers was not found: '${key}'.`);
    process.exit(1);
  }
}

const pct = totalInBytes > 0 ? ((1 - totalOutBytes / totalInBytes) * 100).toFixed(1) : '0.0';
console.log(`Minified ${allAssets.length} web assets (${totalInBytes} -> ${totalOutBytes} bytes, -${pct}%) -> ${outRoot}`);
