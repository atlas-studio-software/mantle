# Lane settings-pages-1: System's small pages
Notifications, Multitasking, Nearby sharing, Projecting to this PC, Remote Desktop, Clipboard, About, Activation,
Troubleshoot and Recovery, as page data over the settings kit (`settings-kit.md`). Ported from `ui/settings/sections/system.js`.
Rows: SETW-034 to 145, SWI-124, SWI-125, SNAP-103, SNAP-112 to 117, SETM-158.

## Where
- Pages: `src/Mantle.Core/Features/Settings/Sections/System/<Name>Page.cs`; what several share is `SystemRows.cs`.
- Tests: `NotificationsPageTests.cs`, `MultitaskingPageTests.cs`, `SystemSmallPagesTests.cs`. `SystemWorld.cs` is a made-up PC that
  remembers what was changed; no test reaches the sidecar or a real setting.
- Nothing was added to the kit, the app or the sidecar.

## For the window lane
- A group has no aside, so the apps group's aside is a note row at the top of that group.
- `system.notifications.appsWhy` is a row Electron does not have: it says why the list of senders is empty, because a list's
  "empty" words are fixed text. If the kit's list learns to say a reason, that row goes away.

## Meant to differ from Electron
- "Show notifications in Mantle's style" stays usable when the banners do not answer: it is the feature's own switch, and the
  line under it says what failed. Electron greyed it, so it could not be turned off then.
- Mantle's panels switch gives its reason only while it is on and the keys are not held.
- Search also finds "alt tab switcher" and "win+tab task view" (SETW-075).
- A test run says "Test run: nothing was changed" and not what it would have written (the kit's words, every page).
- A plain change is not written to the log. An administrator step is.
- `Replaces` is only on Notifications. The other nine never were a section of their own, and the map refuses a made-up one.

## Left
- Every drawn row is `ported:uncommitted`: the rule is tested here; the window draws it, and its UI tests cover row kinds, not each page.
- Not tried on a real PC: Remote Desktop, renaming, the product key, network reset and the boot menu. All five change Windows.

## Traps
- The kit reads again after a write, so a fake that does not remember the change makes the row spring back in the test.
- An administrator row always shows "Windows will ask for administrator permission to ..." while it can be used, so a test
  must not expect an empty line there.
- `Read.Verb` waits 8 s. `sysnotify.get` and `sysabout.activation` need 20 s; `Every_read_waits_as_long_as_it_needs` holds that.
