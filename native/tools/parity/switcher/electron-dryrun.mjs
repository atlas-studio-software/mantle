// Electron Mantle's own Alt+Tab timing, to compare with the native switcher's "painted N" (SwitcherSurfaceTests,
// SWITCHER-SPEED). It runs lib/switcher.js's dry run (MANTLE_SWITCHER_DRYRUN) in a --test instance: the window stays parked
// off every screen and nothing is switched. Prints every "dry run" line; the last one holds the first and median times.
//   node native/tools/parity/switcher/electron-dryrun.mjs [rounds, 1-20]
import { spawn, spawnSync } from 'node:child_process';
import { createRequire } from 'node:module';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

if (!process.env.CI && !process.env.GITHUB_ACTIONS) { console.log('SWITCHER-ELECTRON: refused: not on a CI runner'); process.exit(2); }
const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..', '..', '..', '..');
const rounds = String(Math.max(1, Math.min(20, Number(process.argv[2]) || 16)));
let exe;
try { exe = createRequire(path.join(root, 'package.json'))('electron'); }
catch (e) { console.log(`SWITCHER-ELECTRON: FAILED (electron is not installed: ${e.message.split('\n')[0]})`); process.exit(3); }

const who = ['--test', '--profile-name=switcher-dryrun'];
const child = spawn(exe, ['.', ...who, '--no-desktop'], { cwd: root, env: { ...process.env, MANTLE_SWITCHER_DRYRUN: rounds }, stdio: ['ignore', 'pipe', 'pipe'] });
let rest = '', over = false;
const last = [];
function end(line, code) {
  if (over) return;
  over = true;
  console.log(`SWITCHER-ELECTRON: ${line}`);
  spawnSync(exe, ['.', '--quit', ...who], { cwd: root, timeout: 20000 });
  setTimeout(() => { try { child.kill(); } catch { /* it left by itself */ } process.exit(code); }, 3000);
}
function read(chunk) {
  rest += chunk;
  const lines = rest.split(/\r?\n/);
  rest = lines.pop();
  for (const l of lines) {
    last.push(l); if (last.length > 15) last.shift();
    if (!l.includes('dry run')) continue;
    console.log(l);
    if (l.includes('dry run done')) end('ok', 0);
    else if (l.includes('dry run skipped') || l.includes('dry run threw')) end('FAILED (see the line above)', 1);
  }
}
child.stdout.setEncoding('utf8').on('data', read);
child.stderr.setEncoding('utf8').on('data', read);
child.on('exit', (code) => end(`FAILED (Electron exited with ${code}; its last lines: ${last.join(' | ')})`, 1));
setTimeout(() => end(`FAILED (no result in 150 s; the last lines: ${last.join(' | ')})`, 1), 150000);
