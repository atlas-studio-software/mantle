# Lane settings-pages-3: Network & internet, Bluetooth & devices (SETW-303 to 486)
All 18 pages are built in Core and tested with made-up answers. Nobody has seen them drawn yet, so most rows say `ported`.

## What is where
- `Sections/Network/`: status, Wi-Fi, Ethernet, VPN and dial-up (one file), hotspot and airplane mode (`RadioPages.cs`), proxy, advanced.
  `NetworkParts.cs` holds what they share: the hashed keys, byte and speed words, the properties rows, the DNS box.
  `WifiJoin.cs` is what Electron's main half did for a join: the checks and their words.
- `Sections/Devices/`: Bluetooth, printers, mouse, touchpad, keyboard, pen, cameras, AutoPlay, USB. `DeviceParts.cs` holds the shared input row.
- Tests: `NetworkPagesTests`, `WifiPageTests`, `DevicePagesTests`, `BluetoothPageTests`, `PrintersPageTests`.

## Added to the kit (own files, nothing changed in the kit's)
- `Kit/Secrets.cs`: a password or PIN waits here between its box and the button, not in `Write.Keep` (that would put it in a readable value).
  Taking it empties it; the box shows only that something was typed. Use it for every secret.
- `Kit/WriteMore.cs`: `VerbOrAdmin` sends the change, and asks Windows' administrator question once if the sidecar says it needs to
  (never in a test run). `Take` turns an answer into the row's.

## Surprises
- Network and device names never become row ids: the key is Electron's own hash ("k" + base36), so old links keep working.
- The kit drops an item's note when the item itself changes. "Pairing…" goes back to "Pair" when pairing fails, so the page keeps the
  reason with the device (`State.Failed`). A new list whose button text changes while it works needs the same.
- A press calls the list's `Act` first and redraws before the write runs; what must show at once is set in `Act`.
- A timeout push comes before the pairing's own answer, so the pairing must not clear it (`State.OldLate`).
- The found list is the sidecar's own (`devpair.list`), read again on each push. "Stop" therefore shows while the search really runs.
- `wlan` and `btdevices` have no dry run: a test run says what it would do and never calls them.
- A list that waits shows the kit's one "Reading…", not Electron's own words for each list.
- A page's failed read is said once, on its lead row; the other rows hide.

## Better than Electron
- A printer by its address: Electron always ended in "pick a driver" with no way to pick. The page lists the drivers and adds it with one question.
- Bluetooth discovery reads "Default" and "Advanced", not the raw stored words.

## Left
- SETW-486: no test reads the time limits.
- Never tried on a real network, printer, camera or Bluetooth device.
