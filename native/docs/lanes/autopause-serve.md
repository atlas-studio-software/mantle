# Lane: autopause-serve (branch native/autopause-serve, from native/r19-switch d47df403; EM t_37e3da, then t_255e02)

Quartz's Home music island said "Can't see what's playing. The Spotify bridge is not running." on the owner's PC (live
native r19 c0000dcc), and nothing listened on 127.0.0.1:8787-8790. The owner's log (read by the CEO) has `autopause: installed`
and `autopause: in charge: the standalone helper is off` on 8 starts since 11-26, and no `auto-pause link:` line.

## The cause: (a), the native auto-pause switch is off

The bridge-compatible API (and so `/now`, which the island reads) was served only by the auto-pause link's HOST. The
link took part only while `!_stopped && !_standby && _ctx.Enabled` (d47df403: CanHost AutoPauseFeature.cs:116,
SyncLink :184-193). With the switch off, SyncLink called `_link.Stop`, and Stop on a link that never started returns at
once and logs nothing (AutoPauseLink.cs:302). So the whole log is "installed" plus "in charge": the owner's log.

Electron master 6f5735bb is the same: lib/features/autopause.js:151 `canHost: () => !stopped && !standby &&
ctx.enabled()`, :169 `const want = !stopped && !standby && ctx.enabled();`. Electron did not serve with the switch off.

## The change (the CEO's decision, EM t_255e02): off still serves, read-only. A DIFFERENCE from Electron.

- Switch OFF, helper not in charge: Mantle joins the election (CanServe) and, when nobody hosts, binds 8787-8790 as a
  host Quartz can find. /ping, /status, /now, /sessions, /config and /watch are served; /ping says `"readOnly": true`.
- It makes no auto-pause decision: `/pause` is refused (`{"ok":false,"reason":"off","words":...,"stepDown":bool}`),
  `/resume` is ignored (ok, action `none`). Nothing ticks (Wanted is false while off) and a pause is never inherited
  (OnHost). `/control` (play, pause, toggle, next, prev) is passed to Spotify as when on (lane now-control, EM
  t_61f216: Quartz's Home island Previous/Pause/Next did nothing while it was refused with `"reason":"off"`).
- A `/pause` with `can=host` (Quartz with auto-pause on): refused, and Mantle steps down 50 ms later. Quartz's link
  sees a non-host answer and elects again 150 ms later (lib/features/_autopause-link.js:162-163, shared byte-identical:
  "the host did not take our hold; looking again"), and its /watch closes too (:189-190), so it binds the free port and
  becomes the host (docs/autopause-protocol.md Roles 1 and 4). Mantle binds nothing for 1.5 s, then elects again and
  becomes Quartz's client.
- Switch ON: unchanged (CanServe equals CanHost then).
- Standby (the standalone helper in charge): unchanged, Mantle stays out.
- Switching at run time keeps the port: the host's mode is `Decides` (the switch) read per request, and the link's
  CanServe does not depend on the switch, so Sync keeps the host role. On to off: every hold is handed back (what Mantle
  paused plays again) and the port stays, read-only. One exception, as before: a can=host client watching at switch-off
  gets the port (StepDown, the hand-off: it inherits the pause).

Not covered: Quartz's island transport buttons are refused while the switch is off (`reason: "off"`). Quartz may
read `readOnly` to grey them out (Quartz's job). Not compiled locally (no SDK); cloud only.

## 1. AutoPauseLink: CanServe, StepDown, the quiet after a step-down

| Reference | Declared at |
|---|---|
| new: `Options(..., Action? OnChange = null, Func<bool>? CanServe = null)` (null = CanHost) | Core Features/AutoPause/AutoPauseLink.cs:81 |
| new: `CanServe()` (logged, a throw = no) | AutoPauseLink.cs:104 |
| changed to CanServe: the host's stay check, `Next(...)`, `ArmLegacyPoll`, `Sync` (SendHold's `&can=host` stays CanHost) | AutoPauseLink.cs:158, :169, :273, :350 |
| new: `StepDownMs = 1500`, `_quietUntil`, the quiet guard in ElectOnce | AutoPauseLink.cs:72, :90, :163 |
| new: `StepDown(string)` (RetireRole, quiet, Later -> Elect) | AutoPauseLink.cs:316 |
| used: `HostClock.NowMs`, `Later`, `Fire`, `Elect`, `RetireRole`, `_gen` | AutoPauseLink.cs (existing) |
| usings / XAML keys | none new |

## 2. AutoPauseHost: the read-only mode

| Reference | Declared at |
|---|---|
| new: `Deps(..., Func<bool>? Decides = null, Action<string>? StepDown = null)` | Core Features/AutoPause/AutoPauseHost.cs:47 |
| new: `OffReason`, `OffWords`, `StepDownAfterMs`, `_stepping`, `Decides()` | AutoPauseHost.cs:50, :51, :53, :70, :79 |
| new: `readOnly` in StatusJson; read-only `/pause`, `/resume`, `/control`; `_stepping` reset in Start | AutoPauseHost.cs:99, :232, :246, :282, :344 |
| used: `Fail`, `LogRefusal`, `StatusJson`, `HostClock.Later(TimeSpan, Action)`, `AutoPauseQuery.Get` | AutoPauseHost.cs (existing) |
| usings / XAML keys | none new |

## 3. AutoPauseFeature wiring + tests

| Reference | Declared at |
|---|---|
| summary: OFF STILL SERVES | Core Features/AutoPause/AutoPauseFeature.cs:27 |
| `Decides: () => _ctx.Enabled`, `StepDown: ... _link.StepDown(why)` | AutoPauseFeature.cs:124 |
| `CanServe: () => !_stopped && !_standby` | AutoPauseFeature.cs:129 |
| OnEnabled(false): StepDown only when a successor watches, then SyncLink, then ReleaseAll | AutoPauseFeature.cs:147 |
| OnHost: Inherit only while on | AutoPauseFeature.cs:183 |
| SyncLink `want = !_stopped && !_standby` | AutoPauseFeature.cs:203 |
| tests: `LinkApp(..., Func<bool>? decides = null)` (null = unchanged) | Core.Tests Features/AutoPause/AutoPauseKit.cs |
| tests: AutoPauseServeTests rewritten, 6 facts (a: off serves /ping + /now; b: off refuses holds and transport, 0 media calls; b: can=host step-down and re-bind; c: on unchanged; run-time switch keeps the port; FakeNet: read-only Mantle hands the port to Quartz) | Core.Tests Features/AutoPause/AutoPauseServeTests.cs |
| test kit used: `Rig`, `ManualTime.AdvanceMs`, `HostLoop.Run`, `MemoryStores.Get`, `MemoryStore.Put`, `TestBus.CallAsync`, `FakePlatform.Start/Answer/Calls`, `Ap.Req/Clock/Ports`, `FakeNet`, `FakeSpotify` | HostTestKit.cs:23-280; Platform/FakePlatform.cs; AutoPauseKit.cs |
| usings (tests): System, System.Collections.Generic, System.Linq, System.Reflection, System.Text.Json, System.Text.Json.Nodes, System.Threading.Tasks, Mantle.Core.Features, Mantle.Core.Features.AutoPause, Xunit | |
| XAML keys | none |
