# Lane settings-pages-5: Personalization, Apps, Gaming, Accounts, Google Calendar
SETM-161 to 189 and 197 to 208. SETM-163 (the built-in photos) is the wallpaper lane's, SETM-190 to 196 are lane 6's.
Everything is Core only; no App code was touched.

## Where things are (`Mantle.Core/Features/Settings/Sections/`)
- `Personalization/`: `PersonalizationSection.cs` (the section, and `Perso`: list keys, shared reads), `BackgroundPage.cs`,
  `ColorsPage.cs` (Mantle appearance, look sync, glass, accent, Windows' own colours), `PersoPages.cs` (the other eight).
- `Apps/`: section id is still `applist` (links use it). `InstalledPage.cs` alone, the rest in `AppsPages.cs`.
- `Gaming/`: `GamingSection.cs` has `Game`, which builds any `gaming.get` switch or choice from its key.
- `Accounts/AccountsPages.cs`: all seven pages. Only two switches write anything.
- `Time/CalendarGroup.cs`: not a page. Date & time takes it in: add `CalendarGroup.Status` to its `Reads` and
  `.. CalendarGroup.Groups` after its last group. Until then its rows are on no screen.
- Tests: `PersonalizationPagesTests`, `AppsPagesTests`, `GamingPagesTests`, `AccountsPagesTests`, `CalendarGroupTests`.

## Added to the kit
- `Steps.Take` / `Steps.Took`: a write made of several calls that stops at the first refusal.
- `Answer.Same`: a press that changed nothing (a question asked first, "Keep"), so nothing is read again.
- `Look.Empty`: what an empty list says now ("No app matches ..."), instead of the row's fixed text.

## What surprised us
- A push only makes a page read again; what the push carries is not used (except in `Read.Push`). In a test, change the
  answer first, then push.
- A `NoteRow`'s words are its `Label`. `RowView.Text` is a button's text, and a note's when `Show` gives one.
- An app's uninstall is asked twice: first with `dryRun`, which only says what would run. The second call carries the key
  alone. The list then looks again every 3 s for 2 minutes, because an uninstaller goes on after its answer.
- Accounts, users, calendars and startup apps are keyed by a hash, so no address or name gets into a row id.
- Startup apps need no `settings.startup` command: the page asks the sidecar's `startup.list` and `startup.set` itself.
- The accent hue keeps its last value while "Mantle's own" is chosen; it is only sent when "Custom hue" is.

## Left
- SETM-162 and 163: native has no command to list, set or open Mantle's wallpapers. The rows say so.
- SETM-186: nothing adds Mantle Player to Windows' list of apps yet. Set up and Undo are greyed with the reason.
- Needs eyes: the picture previews (165, 177), the swatches (173, 175), fonts in their own face (182), the account
  picture (200).
- Never tried against a real PC: every test uses made-up answers.
