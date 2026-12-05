# mantle-public-setup.ps1 - cloudtest setupFile for the mantle-core-public and mantle-ui-public recipes
# (cloudtest --committed on the PUBLIC Mantle repo). Runs on a GitHub windows-latest runner (admin), from
# the checkout root, BEFORE the test command.
# cloudtest pushes this file into the snapshot commit, so it is PUBLIC: it holds no machine paths and no
# names of private repos. Mantle's tests find machine-specific things through tools/dev-env.js
# (environment variables, else defaults), so nothing here imitates a laptop path; what dev-env.js needs
# is exported to the later steps through $GITHUB_ENV.
# MANTLE_CLOUD_SETUP (recipe env) picks the parts: "ui" = playwright-core + Chromium (MANTLE_PLAYWRIGHT_CORE;
# browsers in PLAYWRIGHT_BROWSERS_PATH, else the default %LOCALAPPDATA%\ms-playwright), "sidecar" = build
# sidecar\bin\Mantle.Sidecar.exe with the .NET Framework csc.exe (run-suite passes it to the tests).
# MANTLE_CLOUD_RES=1920x1080 (recipe env) resizes the runner desktop (it starts at 1024x768).
# Always writes ~/look-sync/fake-writer.js (an embedded copy, see 1).
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$ws = (Get-Location).Path
$parts = @(([string]$env:MANTLE_CLOUD_SETUP).Split(',') | ForEach-Object { $_.Trim().ToLower() } | Where-Object { $_ })
function Say($m) { Write-Host "mantle-setup: $m" }
function Need($what) { if ($LASTEXITCODE -ne 0) { throw "$what failed (exit $LASTEXITCODE)" } }
Say "checkout $ws; parts: $($parts -join ', ')"

# 1. ~/look-sync/fake-writer.js (lib/look-host.test.js, lib/look*.e2e.test.js play Helm/Quartz with it;
#    they look for it under os.homedir()). The runner cannot fetch its source repo, so a copy is embedded
#    below (the same file is public in Quartz as looksync/fake-writer.js); its require('./look-sync') is
#    Mantle's vendored lib/look-sync.js.
$lsDir = Join-Path $env:USERPROFILE 'look-sync'
New-Item -ItemType Directory -Force -Path $lsDir | Out-Null
Copy-Item -Force (Join-Path $ws 'lib\look-sync.js') (Join-Path $lsDir 'look-sync.js')
$fakeWriter = @'
#!/usr/bin/env node
'use strict';
/*
 * fake-writer.js - drive the shared look file from outside an app, for
 * integration checks. Always pass --dir unless you mean the live store.
 *
 *   node fake-writer.js --dir D [--app quartz] set theme light
 *   node fake-writer.js --dir D set accent 200          (or: set accent null)
 *   node fake-writer.js --dir D set glass.dark.dim 0.6  (any glass leaf; render picture|seeThrough)
 *   node fake-writer.js --dir D --app mantle desktop builtin:snow-peak [file] [still]
 *   node fake-writer.js --dir D race N                  (N publishes as fast as possible; prints a JSON summary)
 *   node fake-writer.js --dir D torn | corrupt | newer  (damage the file on purpose)
 *   node fake-writer.js --dir D show                    (read + validate, print state)
 *   node fake-writer.js --dir D watch [seconds]         (print status / apply / desktop events)
 */
const fs = require('fs');
const path = require('path');
const LS = require('./look-sync');

function args(argv) {
  const o = { app: 'quartz', dir: null, rest: [] };
  for (let i = 0; i < argv.length; i++) {
    if (argv[i] === '--dir') o.dir = argv[++i];
    else if (argv[i] === '--app') o.app = argv[++i];
    else o.rest.push(argv[i]);
  }
  return o;
}

function die(msg) { process.stderr.write(msg + '\n'); process.exit(2); }

async function main() {
  const o = args(process.argv.slice(2));
  const dir = o.dir || LS.defaultDir();
  const [cmd, a, b, c] = o.rest;
  const file = path.join(dir, LS.FILE);
  const sync = LS.create({ app: o.app, dir, enabled: true });
  // Base the write on the current file, like an app that has been running.
  const cur = LS.read(dir);
  if (cur.state === 'ok') { sync.doc = cur.doc; sync.lastDocRev = cur.doc.rev; sync.lastHash = cur.hash; }

  switch (cmd) {
    case 'set': {
      if (!a) die('set needs a field');
      const [field, ...leaf] = a.split('.');
      let value;
      if (field === 'theme') value = b;
      else if (field === 'accent') value = { hue: b === 'null' ? null : Number(b) };
      else if (field === 'glass') {
        const base = cur.state === 'ok' && cur.doc.look.glass ? cur.doc.look.glass.v : JSON.parse(JSON.stringify(LS.SEED.glass));
        if (leaf[0] === 'render') base.render = b;
        else if (leaf.length === 2 && base[leaf[0]]) base[leaf[0]][leaf[1]] = Number(b);
        else die('glass leaf must be dark.X, light.X or render');
        value = base;
      } else die('unknown field ' + field);
      const r = await sync.publish(field, value);
      console.log(JSON.stringify(r));
      process.exit(r.ok ? 0 : 1);
      break;
    }
    case 'desktop': {
      const r = await sync.publishDesktop({ ok: true, reason: null, id: a || 'builtin:snow-peak',
        type: (a || '').startsWith('builtin:') ? 'builtin' : 'picture', title: a || 'Snow peak',
        file: b || null, still: c || null, stillSize: null });
      console.log(JSON.stringify(r));
      process.exit(r.ok ? 0 : 1);
      break;
    }
    case 'race': {
      const n = Number(a) || 50;
      let ok = 0, fail = 0; const codes = {};
      for (let i = 0; i < n; i++) {
        const r = await sync.publish('accent', { hue: (i * 7 + process.pid) % 361 });
        if (r.ok) ok++; else { fail++; codes[r.code || r.reason] = (codes[r.code || r.reason] || 0) + 1; }
      }
      console.log(JSON.stringify({ pid: process.pid, ok, fail, codes }));
      process.exit(0);
      break;
    }
    case 'torn': {
      fs.mkdirSync(dir, { recursive: true });
      fs.writeFileSync(file, '{"schema":1,"rev":3,"look":{"theme":{"v":"li');
      break;
    }
    case 'corrupt': {
      fs.mkdirSync(dir, { recursive: true });
      fs.writeFileSync(file, 'not json at all');
      break;
    }
    case 'newer': {
      fs.mkdirSync(dir, { recursive: true });
      fs.writeFileSync(file, JSON.stringify({ schema: LS.SCHEMA + 1, rev: 1, look: {} }));
      break;
    }
    case 'show': {
      const r = LS.read(dir);
      console.log(JSON.stringify({ state: r.state, reason: r.reason, skipped: r.skipped, doc: r.doc }, null, 2));
      break;
    }
    case 'watch': {
      sync.close();
      const w = LS.create({ app: o.app, dir, enabled: true });
      for (const ev of ['status', 'apply', 'desktop']) w.on(ev, e => console.log(ev, JSON.stringify(e)));
      w.start();
      setTimeout(() => { w.close(); process.exit(0); }, (Number(a) || 30) * 1000);
      return;
    }
    default:
      die('usage: node fake-writer.js --dir D [--app A] set|desktop|race|torn|corrupt|newer|show|watch ...');
  }
  sync.close();
}

main().catch(e => die(String(e && e.stack || e)));
'@
Set-Content -Path (Join-Path $lsDir 'fake-writer.js') -Value $fakeWriter -Encoding utf8
Say "look-sync fake writer at $lsDir"

# 2. playwright-core + Chromium (ui). dev-env.js takes playwright-core from MANTLE_PLAYWRIGHT_CORE and the
#    browsers from PLAYWRIGHT_BROWSERS_PATH, else %LOCALAPPDATA%\ms-playwright (where this install puts them).
if ($parts -contains 'ui') {
  $pwVer = if ($env:MANTLE_PW_VERSION) { $env:MANTLE_PW_VERSION } else { '1.63.0' }
  $pwHome = Join-Path $env:RUNNER_TEMP 'mantle-playwright'
  New-Item -ItemType Directory -Force -Path $pwHome | Out-Null
  Push-Location $pwHome
  try {
    if (-not (Test-Path package.json)) { Set-Content -Path package.json -Value '{ "name": "mantle-cloudtest-playwright", "private": true }' -Encoding ascii }
    npm install --no-audit --no-fund --loglevel=error "playwright-core@$pwVer"; Need 'npm install playwright-core'
    node node_modules/playwright-core/cli.js install chromium; Need 'playwright install chromium'
  } finally { Pop-Location }
  $pwCore = Join-Path $pwHome 'node_modules\playwright-core'
  if (-not (Test-Path (Join-Path $pwCore 'package.json'))) { throw "playwright-core is missing at $pwCore after the install" }
  Add-Content -Path $env:GITHUB_ENV -Value "MANTLE_PLAYWRIGHT_CORE=$pwCore" -Encoding utf8
  Say ("playwright-core " + (node -p "require(process.argv[1] + '/package.json').version" $pwCore) + " at $pwCore (MANTLE_PLAYWRIGHT_CORE for the test step)")
  $browsers = if ($env:PLAYWRIGHT_BROWSERS_PATH) { $env:PLAYWRIGHT_BROWSERS_PATH } else { Join-Path $env:LOCALAPPDATA 'ms-playwright' }
  Get-ChildItem $browsers | ForEach-Object { Say "browser: $($_.Name)" }
}


# 3. Sidecar exe (core)
if ($parts -contains 'sidecar') {
  # The runner image has the Windows SDK; the laptop does not. With the SDK present, build.ps1 takes the
  # "union winmd" route and picks UnionMetadata\Facade\Windows.WinMD (type forwards only), so csc fails
  # with CS1069 in Bluetooth.cs. Hide UnionMetadata during the build so it takes the laptop's route
  # (the split winmds in System32\WinMetadata, MANTLE_WINMD), then put it back.
  $hidden = @()
  foreach ($d in @('C:\Program Files (x86)\Windows Kits\10\UnionMetadata', 'C:\Program Files\Windows Kits\10\UnionMetadata')) {
    if (Test-Path $d) { Rename-Item -Path $d -NewName 'UnionMetadata.cloudtest-hidden'; $hidden += $d; Say "hid $d for the build" }
  }
  try {
    powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $ws 'sidecar\build.ps1'); Need 'sidecar\build.ps1'
  } finally {
    foreach ($d in $hidden) { Rename-Item -Path (Join-Path (Split-Path -Parent $d) 'UnionMetadata.cloudtest-hidden') -NewName 'UnionMetadata' }
  }
  $exe = Join-Path $ws 'sidecar\bin\Mantle.Sidecar.exe'
  if (-not (Test-Path $exe)) { throw "sidecar build reported success but $exe is missing" }
  Say ("sidecar built: " + (Get-Item $exe).Length + ' bytes')
}

# 4. Screen size (MANTLE_CLOUD_RES=1920x1080): the runner desktop starts at 1024x768; the laptop is 1920 wide.
if ($env:MANTLE_CLOUD_RES -match '^(\d+)x(\d+)$') {
  $rw = [int]$Matches[1]; $rh = [int]$Matches[2]
  Add-Type -TypeDefinition @'
using System; using System.Runtime.InteropServices;
public static class CloudtestRes {
  [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
  public struct DEVMODE {
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
    public short dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra; public int dmFields;
    public int dmPositionX, dmPositionY, dmDisplayOrientation, dmDisplayFixedOutput;
    public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
    public short dmLogPixels; public int dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency,
      dmICMMethod, dmICMIntent, dmMediaType, dmDitherType, dmReserved1, dmReserved2, dmPanningWidth, dmPanningHeight;
  }
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool EnumDisplaySettings(string dev, int mode, ref DEVMODE dm);
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int ChangeDisplaySettings(ref DEVMODE dm, int flags);
  public static int Set(int w, int h) {
    var dm = new DEVMODE(); dm.dmSize = (short)Marshal.SizeOf(typeof(DEVMODE));
    if (!EnumDisplaySettings(null, -1, ref dm)) return -100;
    dm.dmPelsWidth = w; dm.dmPelsHeight = h; dm.dmFields = 0x80000 | 0x100000;
    return ChangeDisplaySettings(ref dm, 1);
  }
}
'@
  $res = [CloudtestRes]::Set($rw, $rh)
  Add-Type -AssemblyName System.Windows.Forms
  Say ("display: ChangeDisplaySettings($rw x $rh) -> $res (0 = ok); primary screen now " + [System.Windows.Forms.Screen]::PrimaryScreen.Bounds)
}

# 5. Electron binary. Electron 44 has no install script that npm ci runs (lane mantle-lanes, 2026-10-14:
#     every Electron selftest failed to start until node_modules/electron/install.js ran by hand).
$electronExe = Join-Path $PWD 'node_modules\electron\dist\electron.exe'
if (-not (Test-Path $electronExe) -and (Test-Path 'node_modules\electron\install.js')) {
  Say 'electron: running node_modules/electron/install.js'
  & node node_modules/electron/install.js
}
if (Test-Path $electronExe) { Say 'electron: binary present' } else { Say 'electron: binary MISSING (selftests will not start)' }

# 6. What the runner is (for reading failures later)
$osInfo = Get-CimInstance Win32_OperatingSystem
Say ("os: " + $osInfo.Caption + ' ' + $osInfo.Version + '; session ' + [System.Diagnostics.Process]::GetCurrentProcess().SessionId + '; user ' + $env:USERNAME + '; cpus ' + [Environment]::ProcessorCount)
Say 'done'
