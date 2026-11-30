# Lane: autopause-serve (branch native/autopause-serve, from native/r19-switch d47df403; EM t_37e3da)

Quartz's Home music island said "Can't see what's playing. The Spotify bridge is not running." on the owner's PC (live
native r19 c0000dcc), and nothing listened on 127.0.0.1:8787-8790. His log had `autopause: installed` and
`autopause: in charge: the standalone helper is off`, and no line about the bridge-compatible API.

## The cause

The bridge-compatible API (and so `/now`, which the island reads) is served only by the auto-pause link's HOST. The
link takes part only while `!_stopped && !_standby && _ctx.Enabled`: CanHost at
Core Features/AutoPause/AutoPauseFeature.cs:116, SyncLink at :184-193. With the switch off, SyncLink calls
`_link.Stop`. On a link that never started, Stop returns at once and logs nothing (AutoPauseLink.cs:302). So with
the switch off, the whole log is "installed" plus "in charge", which is exactly the owner's log. With the switch on, the
only ways out of the election log a line: `off -> client` (:178/:199), `electing threw` (:140), or
AutoPauseHost.Start's serving / not served / could not start (AutoPauseHost.cs:311-322). So the cause is (a): the
native auto-pause switch is off (features.json `"autopause": false`; the feature's default is on).

Electron parity (master 6f5735bb, lib/features/autopause.js): the same rule. `canHost: () => !stopped && !standby &&
ctx.enabled()` (:151); `syncLink`: `const want = !stopped && !standby && ctx.enabled(); ... want ? link.start()... :
link.stop(why)` (:168-172); the compat API starts only from the link's `host.start` (:152). Electron did not serve
the API with the switch off either, so this lane changes no behaviour. The fix is the switch.

## 1. Tests that pin when the API is served (no behaviour change)

Core.Tests Features/AutoPause/AutoPauseServeTests.cs, three facts over the feature rig with ONE made-up port
(`PortsFor(true, "48787")`, what MANTLE_AUTOPAUSE_PORT gives in --test) and a socket-free bind. No real port, no
Spotify (--test dry runs).
- Switch saved off: no bind, no `auto-pause link:` / `bridge-compatible API` / `threw` line, through two more
  coexistence checks (the owner's log signature).
- Default (on): binds 48787, logs `serving the bridge-compatible API on 127.0.0.1:48787` and `auto-pause link: this
  app is the host on 48787`, and answers `/ping` (ok, app spotify-autopause, server mantle, protocol 2, port) and
  `/now` with every key of the island's shape.
- Saved off, then `autopause.switch {on:true}`: it serves at once (no restart needed); `{on:false}` closes the API
  (`bridge-compatible API closed (auto-pause was turned off)`).

These pass on d47df403 by design (they pin behaviour; nothing was broken in code). Not compiled locally (no SDK).

| Reference | Declared at |
|---|---|
| `AutoPauseFeature(Host)`, `Host(Clock, Check, Get, Bind, Ports, ..., NowPlaying)`, `Media(Read, OnChange)` | Core Features/AutoPause/AutoPauseFeature.cs:68, :52, :57 |
| `AutoPauseFeature.PortsFor`, `Options`, `CoexistMsDefault`, `TurnedOff` | AutoPauseFeature.cs:91, :38, :33, :35 |
| `AutoPauseHost.Handle(AutoPauseRequest, CancellationToken = default)`, `AutoPauseAnswer(Code, Json, Headers)` | AutoPauseHost.cs:173, :19 |
| `AutoPauseCoexist.Verdict(InCharge, TaskState, BridgePort, BridgeVersion, Words)` | AutoPauseCoexist.cs:35 |
| `LinkReply.Failed(string)` | AutoPauseLink.cs:14 |
| `FeatureAttribute`, `FeatureDescriptor.Of(a, create, options)` | Core Features/IFeature.cs:29, :82 |
| `HostClock(TimeProvider?, SynchronizationContext?)` | Core Features/HostClock.cs:16 |
| `Rig(ManualTime)`, `.Platform`, `.Bus`, `.Stores`, `.Lines`, `.Host` | Core.Tests Features/HostTestKit.cs:254-280 |
| `ManualTime.AdvanceMs`, `HostLoop.Run` | HostTestKit.cs:61, :102 |
| `MemoryStores.Get`, `MemoryStore.Put(string, JsonNode?)` | HostTestKit.cs:238, :231 |
| `TestBus.CallAsync(name, JsonObject?, ...)` returns `CommandResult` (`Ok`, `Error`, `Result`) | HostTestKit.cs:139 |
| `FakePlatform.Start`, `Answer(verb, json)` | Core.Tests Platform/FakePlatform.cs:65, :44 |
| `Ap.Req(target, port, ...)` | Core.Tests Features/AutoPause/AutoPauseKit.cs:152 |
| usings: System, System.Collections.Generic, System.Linq, System.Reflection (GetCustomAttribute), System.Text.Json (JsonElement), System.Text.Json.Nodes, System.Threading.Tasks, Mantle.Core.Features, Mantle.Core.Features.AutoPause, Xunit | BCL / Core / xunit |
| `Rig`, `ManualTime`, `HostLoop` resolve from the parent namespace `Mantle.Core.Tests.Features` | HostTestKit.cs:16 |
| XAML resource keys | none |
