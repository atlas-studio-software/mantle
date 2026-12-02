// test-appicon.js - the `app` a media get sends for a Win32 player whose app id is a bare exe name
// ("Spotify.exe"), through the passive-only "appicon" op of sidecar/Media.cs (lane exe-icon, 2026-12-01).
//   node sidecar/test-appicon.js --exe=<sidecar exe>        (or MANTLE_SIDECAR_EXE=<exe>)
// It starts its OWN hidden powershell.exe (stopped at the end) so a process with that exe name runs, and
// reads no media session at all. What it proves: such an app gets its icon (a PNG data URL from the
// running process's own exe) as well as its name; an exe that is not running gets none and no error;
// bad arguments are refused; no log line or stderr names a file path.
'use strict';
const { spawn } = require('child_process');
const T = require('./test-lib');

const PNG_URL = /^data:image\/png;base64,[A-Za-z0-9+/=]+$/;

(async () => {
  const t = T.checker('APPICON');
  const ps = spawn('powershell.exe', ['-NoProfile', '-Command', 'Start-Sleep -Seconds 60'], { windowsHide: true, stdio: 'ignore' });
  await T.sleep(1500);
  const s = await T.startPassive();
  try {
    const bad = async (label, extra, re) => {
      const r = await s.send('media', extra, 6000);
      t.check(`reject: ${label}`, r.ok === false && re.test(r.error || ''), JSON.stringify(r).slice(0, 200));
    };
    await bad('appicon without exe', { op: 'appicon' }, /appicon needs exe/);
    await bad('appicon with a path', { op: 'appicon', exe: 'C:\\Windows\\notepad.exe' }, /bare exe name/);
    await bad('appicon not an exe', { op: 'appicon', exe: 'notepad' }, /bare exe name/);

    const r = await s.call('media', { op: 'appicon', exe: 'powershell.exe' }, 15000);
    const icon = r && typeof r.icon === 'string' ? r.icon : null;
    t.check('a running bare-exe app has a name', !!(r && typeof r.name === 'string' && r.name.length > 0), `name via ${r && r.nameVia}`);
    t.check('a running bare-exe app has its icon (PNG data URL)', !!icon && PNG_URL.test(icon), icon ? `${icon.length} chars` : `icon ${JSON.stringify(r && r.icon)}`);

    const again = await s.call('media', { op: 'appicon', exe: 'powershell.exe' }, 15000);
    t.check('a second read answers the same icon', !!icon && again && again.icon === icon, again && again.icon ? 'same' : 'differs or null');

    const gone = await s.call('media', { op: 'appicon', exe: 'mantle-test-no-such-app.exe' }, 15000);
    t.check('an exe that is not running: no icon, no error', gone && gone.ok === true && gone.icon === null, JSON.stringify(gone).slice(0, 160));

    const logs = s.events.filter((e) => e.ev === 'log').map((e) => JSON.stringify(e)).join('\n') + '\n' + s.stderr;
    t.check('privacy: no file path in any log line or stderr', !/\\\\Users\\\\|\\Users\\|[A-Za-z]:\\\\|[A-Za-z]:\\[^"]/.test(logs), `${logs.length} chars of log`);
  } catch (e) {
    t.check('no exception', false, e && e.stack ? e.stack.split('\n').slice(0, 3).join(' | ') : String(e));
  }
  await s.stop();
  try { ps.kill(); } catch (e) { /* already gone */ }
  process.exit(t.summary());
})();
