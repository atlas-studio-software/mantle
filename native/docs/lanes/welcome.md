# Lane n-welcome: the first-start window, and the Settings and Files rows that waited for a command

Rows WEL-001..053 (docs/parity/launch.md), SETM-153/162/163/186 (settings-mantle.md), SETW-233/523 (settings-windows.md), FILES-196 (files-taskmgr.md).

## What is built

- `Mantle.Core/Features/Welcome/`: `FirstRun` (is it due, the flag file), `WelcomeCards` (every word), `WelcomeFlow` (keys, steps, answers), `WelcomeHost` (one window, one record), `WelcomeCommands` (`welcome.show`, `.state`, `.done`, and when it may come).
- `Mantle.App/Surfaces/Welcome/WelcomeSurface`: the window; `.View` draws the cards, `.Keys` has the keyboard and the focus ring.
- Settings, Background: Mantle's wallpaper, "Open Wallpapers", and the built-in photos with chips, Shuffle and credit, all through the wallpaper library's commands.
- Settings, Display: Mantle's Win+P pop-up. Settings, Typing: the emoji panel and "Close after picking". They are the same switches as on the Mantle page.
- Settings, Sound: Properties goes to that device's card. Language & region: a test run shows the picked format.
- Settings, Default apps: what "Set up" would add for Mantle Player. It adds nothing.
- Files, Open with: app pictures, and Mantle Player first for a song or a video.

## Rules that must stay

- `Program.cs` judges the profile before anything is written to it, and records only when it holds the lock. Judging later would find Mantle's own new files and take a new profile for a used one.
- The window is made 1.2 s after `Host.SayBarReady()`. Nothing of it is made at start, so the bar does not wait for it.
- While a game, a lock or a pause is on, it waits for that to end by an event, without a timer. Taken away by one of those, it is not answered and comes back.
- Closing it by hand is Skip. Mantle quitting is no answer.
- A fact on a card is checked against the code in `WelcomeTruthTests`. Change the card with the feature.
- The line about looking for updates appears by itself once a feature named `updates` exists.
- "Set up" for Mantle Player stays refused until the owner of the PC allows writing to Windows' list of apps.

## Left out, and why

- **FILES-017/018, a spare Files window.** The brief allows it only if opening is slow without one, and no slow opening has been measured. A spare would hold a whole hidden window in memory all day; how much is not measured either. Measure the opening time and that memory first. Files is therefore not offered under "Keep ready" (`KeepReadyWindowTests`).
- **FILES-202/203, other apps' right-click entries.** Those entries are other people's code and may hang or crash. The sidecar has `files.verbs` and `files.verb`, but it runs that code inside itself, so a crash would take the sidecar along. A helper would need:
  1. a process of its own, started when "More" is opened and gone soon after, with one single-threaded apartment that pumps messages;
  2. the same questions and answers as `sidecar/FilesShell.cs`: a list with tokens good for 60 s, at most 16 menus and 1,000 items of one folder;
  3. a time limit after which it is killed and the menu says so;
  4. an owner window, so that an app's own box comes to the front and not behind Files;
  5. a way to outlive the click, because some entries keep working after they return.

## Tests

Core: `Mantle.Core.Tests/Welcome`, and the page tests in `Features/Settings`. UI (cloud only): `Mantle.UiTests/Welcome`.
Ids: `welcome.panel`, `welcome.next`, `welcome.back`, `welcome.skip`, `welcome.step.N`, `welcome.key.N`.

| Switch (`--test` only) | What it does |
|---|---|
| `--first-run` | the test profile is judged like a real one |
| `MANTLE_TEST_WELCOME_KEYS=1` | the window takes the keyboard |
