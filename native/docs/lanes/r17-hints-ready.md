# Lane r17-hints-ready

On the owner's trial the top bar painted its own dark tint over Quartz's top row. In the log, Quartz's first hint
arrived about 1 s before the sidecar was ready. Its window check could not run, it was counted as "window check
failed", the held message was thrown away, and the window was ignored for 30 s. Quartz sends only on connect and on
change, so the bar stayed wrong until Quartz's next top-row change.

The rule is now look-sync CONTRACT.md "Process check" (69b65e9): only a real answer can fail a check.

- HintProc.Asked: false means the check could not run (HintProc.CouldNotAsk). TopBarFeature.ProcFromReply makes the
  split explicitly. Any failed winproc call (refused, not started, timed out, cancelled, an error) or an answer that is
  not an object counts as could-not-ask. The sidecar's own answer counts as real: `ok:false` (no such window, no process,
  its process or path could not be read) or a path that AppOwns checks.
- Could not ask: the window stays pending and keeps its latest message (a newer one replaces it). The check runs again
  when the helper is ready (HintsSidecarReady -> TopRowHints.RecheckWaiting, then ResendAll), and by one shared timer
  at most every 2 s for the first 60 s of waiting. After that, the next sidecar start or a newer message from the window
  tries again, so nothing runs at rest. A passed check applies the held message.
- A background re-verify of an ok window that could not ask keeps the hint, and waits another 30 s.
- A real failure keeps the 30 s rule, with no timer.
- Logged once: "waiting for the Mantle helper to check window <hwnd> of <app> (...)". Then once per window: "window
  <hwnd> of <app> was checked once the Mantle helper answered: its held message is applied". No URL or title is logged
  (hints carry none).

Tests: TopRowHintsTests (6 new): held and applied on ready; the newer message wins through the timer; a real failure
still waits 30 s; an ok re-verify that cannot ask keeps the hint; a disconnect while waiting forgets it; the winproc
reply split.

Not covered: no UI test sends hints (no fake hint client in Mantle.UiTests), so no --test run shows the start order
(a message before the sidecar is ready, applied after it) in a log.
