; native/installer/mantle.nsi - Mantle-Setup.exe and "Uninstall Mantle.exe" for native Mantle. Lane n-install.
;
; THE RULE ABOVE ALL OTHERS: Mantle changes Windows' shell. Its files are never replaced or removed while Windows is not
; confirmed back, and Mantle is never killed first: it is asked to quit, then the restore script runs, then its answer
; must start with "verified". If that fails nothing is changed, the reason is shown, and a silent run exits 3.
; (put-windows-back-native.ps1 does those steps; the function mantleBack below runs it and stops on anything but "yes".)
;
; One click, for this user only, no administrator prompt. Built by build-installer.ps1, which passes:
;   /DVERSION=1.2.3 (native/VERSION)  /DAPPDIR=<published folder>  /DICON=<.ico>  /DOUTFILE=<Mantle-Setup.exe>
;
; An installed Electron Mantle is in the same folder, under the same key in Settings > Apps (the doc says how that is
; known: docs/lanes/install.md). Native takes its place: it is put away by its own road, then its files go.
; The settings folder, %APPDATA%\mantle, is never touched here, not by an install and not by the uninstaller.
;
; The new files are unpacked beside the old ones and the folders are renamed, so a full disk or a file in use leaves
; the old copy whole. Exit codes of a silent run: 0 done, 2 stopped by NSIS itself, 3 refused and nothing changed.
;
; MANTLE UPDATES ITSELF with  /S /UPDATE=<id>  (id: 16 of 0-9a-f; anything else, or no /S, and this is a plain setup).
; Mantle starts it from UPDATE_DIR and is closed by it, the same way as always. On top of what /S does:
;   - the old copy stays in Mantle.old until the new one has written UPDATE_DIR\up-<id>. It is started here and has
;     UPDATE_WAIT seconds for that, counted in looks and not by the clock, so a PC that sleeps meanwhile loses nothing.
;   - it came: the old copy goes, then the Start menu and Settings > Apps are written. Exit 0, "ok".
;   - it did not: Windows is put back once more, the old folder gets its place again and is started. The Start menu and
;     Settings > Apps were not written yet, so they are still the old copy's. Exit 4, "rolled-back".
;   - refused before the folders were swapped: the old copy is started again. Exit 3, "refused: <why>".
;   - the old copy could not be put back: the one box a silent run shows. Exit 5, "broken: <why>".
; The word goes to UPDATE_DIR\result-<id>.txt, always BEFORE a copy is started, because that copy reads it as it starts.
;
; THE POWER GOES, or the person signs out, at any point (Windows itself is back the way it was through all of it, until
; the new copy is started, and what that one changes is undone by its own next start or by the restore entry):
;   - before the first rename: the old copy is whole. Mantle.new is left, and the next setup deletes it.
;   - between the two renames (a moment; up to 20 s while a virus scanner holds the new files): there is no Mantle folder,
;     so nothing starts at sign-in and Windows has its own taskbar. The next setup puts Mantle.old back first.
;   - after the swap, before the sign of life: the new copy is in place and starts at sign-in, the old one stays in
;     Mantle.old, and Settings > Apps still says the old number. Nobody waits for the sign any more: if the new copy does
;     not start, running any Mantle setup puts it right.
;   - while the old folder is put back: as between the two renames, with the bad copy in Mantle.new.
;   - after the sign of life: only leftovers of Mantle.old, and Settings > Apps may still say the old number.
; A whole Mantle.old beside a standing Mantle at the start of an update is that third case. It is deleted all the same:
; only a Mantle that has been up for a while asks for an update, so the copy in place has proven itself since, and
; the older one would be the worse one to go back to.

Unicode true
!include LogicLib.nsh
!include FileFunc.nsh

!ifndef VERSION
  !error "no version: build with native/installer/build-installer.ps1"
!endif

; electron-builder's key for the appId in installer/electron-builder.yml: UUID v5 of the id in electron-builder's own namespace.
!define APP_KEY "6b253e02-56ab-5d06-b1b5-edd7544af494"
!define APPS_ENTRY "Software\Microsoft\Windows\CurrentVersion\Uninstall\${APP_KEY}"
!define INSTALL_ENTRY "Software\${APP_KEY}"
!define EXE "MantleNative.exe"
!define UNINSTALLER "Uninstall Mantle.exe"
!define MENU "$SMPROGRAMS\Mantle"
!define UPDATE_DIR "$LOCALAPPDATA\Mantle Update"
; How long a new copy has to show that it is up. Only the install test's own setup is built with a shorter one, and that
; one says so in its properties: the build and the install test both read them.
!ifndef UPDATE_WAIT
  !define UPDATE_WAIT 180
  !define SETUP_IS "Mantle Setup"
!else
  !define SETUP_IS "Mantle Setup for the install test only (waits ${UPDATE_WAIT} s)"
!endif

Name "Mantle"
Caption "Mantle Setup"
UninstallCaption "Remove Mantle"
BrandingText "Mantle ${VERSION}"
OutFile "${OUTFILE}"
Icon "${ICON}"
UninstallIcon "${ICON}"
InstallDir "$LOCALAPPDATA\Programs\Mantle"
RequestExecutionLevel user
ManifestDPIAware true
SetCompressor /SOLID lzma
AllowSkipFiles off
AutoCloseWindow true
ShowInstDetails nevershow
ShowUninstDetails nevershow

Page instfiles
UninstPage instfiles

LoadLanguageFile "${NSISDIR}\Contrib\Language files\English.nlf"
VIProductVersion "${VERSION}.0"
VIAddVersionKey /LANG=1033 "ProductName" "Mantle"
VIAddVersionKey /LANG=1033 "FileDescription" "${SETUP_IS}"
VIAddVersionKey /LANG=1033 "CompanyName" "Atlas Studio"
VIAddVersionKey /LANG=1033 "LegalCopyright" "Copyright (C) 2026 Atlas Studio"
VIAddVersionKey /LANG=1033 "FileVersion" "${VERSION}"
VIAddVersionKey /LANG=1033 "ProductVersion" "${VERSION}"

Var PowerShell
Var Renamed
Var WasElectron
Var AlsoDone
Var UpdateId   ; "" = a plain setup
Var Swapped    ; 1 = the new copy is in place and the old one is in Mantle.old
Var Proven     ; 1 = the new copy has written its sign of life
Var Reason     ; why an update was refused or broke, in plain words, one line, never a path
Var Result
Var Tries

; ---------------------------------------------------------------- the same functions for the setup and the uninstaller
!macro sharedFunctions UN

; Windows' own PowerShell, the 64-bit one (this program is 32-bit), and never two of these programs at once.
Function ${UN}begin
  StrCpy $PowerShell "$WINDIR\Sysnative\WindowsPowerShell\v1.0\powershell.exe"
  ${IfNot} ${FileExists} "$PowerShell"
    StrCpy $PowerShell "$SYSDIR\WindowsPowerShell\v1.0\powershell.exe"
  ${EndIf}
  System::Call 'kernel32::CreateMutex(p 0, i 1, t "MantleSetup") p .r0 ?e'
  Pop $1
  ${If} $1 = 183
    !if "${UN}" == ""
      ${If} $UpdateId != ""
        ; Said, and nothing is started: a Mantle would stand in the way of the setup or the removal that is at work.
        StrCpy $Result "refused: another setup or removal of Mantle was at work"
        Call writeResult
      ${EndIf}
    !endif
    MessageBox MB_OK|MB_ICONEXCLAMATION "Mantle is already being installed or removed. Nothing was changed. Let the other window finish first." /SD IDOK
    SetErrorLevel 3
    Quit
  ${EndIf}
FunctionEnd

; In: the word for the log (install | uninstall) on the stack. Returns ONLY when Windows is confirmed back.
Function ${UN}mantleBack
  Pop $R7
  InitPluginsDir
  ; Once: going back after a swap must not depend on room for one more file.
  ${IfNot} ${FileExists} "$PLUGINSDIR\put-windows-back-native.ps1"
    File "/oname=$PLUGINSDIR\put-windows-back-native.ps1" "put-windows-back-native.ps1"
  ${EndIf}
  ${Do}
    DetailPrint "Putting Windows back before Mantle's files are touched"
    nsExec::ExecToStack /OEM /TIMEOUT=240000 '"$PowerShell" -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "$PLUGINSDIR\put-windows-back-native.ps1" -InstallDir "$INSTDIR" -Why $R7 -Brief'
    Pop $R8
    Pop $R9
    ${If} $R8 == "0"
      ${ExitDo}
    ${EndIf}
    ${If} $R9 == ""
      StrCpy $R9 "The check could not be run ($R8)."
    ${EndIf}
    !if "${UN}" == ""
      ${If} $UpdateId != ""
        ${If} $Swapped = 1
          Return   ; to putOldBack, which reads $R8
        ${EndIf}
        StrCpy $Reason "Mantle could not confirm that Windows is back the way it was"
        Call refuse
      ${EndIf}
    !endif
    MessageBox MB_RETRYCANCEL|MB_ICONEXCLAMATION "Mantle could not confirm that Windows is back the way it was, so none of Mantle's files were touched.$AlsoDone$\r$\n$\r$\n$R9$\r$\n$\r$\nRetry checks again. Cancel stops here. To put the taskbar back by hand: Start menu > Mantle > Restore Windows taskbar. If it is still missing: Ctrl+Shift+Esc, select Windows Explorer, then Restart." /SD IDCANCEL IDRETRY again
    RMDir /r "$LOCALAPPDATA\Programs\Mantle.new"
    SetErrorLevel 3
    Quit
    again:
  ${Loop}
FunctionEnd

; Rename $R1 to $R2. A virus scanner reads new files for a moment, so it is tried for 20 s. $Renamed = 1 or 0.
Function ${UN}renameFolder
  StrCpy $Renamed 0
  StrCpy $R0 0
  ${Do}
    ClearErrors
    Rename "$R1" "$R2"
    ${IfNot} ${Errors}
      StrCpy $Renamed 1
      ${ExitDo}
    ${EndIf}
    IntOp $R0 $R0 + 1
    ${If} $R0 >= 40
      ${ExitDo}
    ${EndIf}
    Sleep 500
  ${Loop}
FunctionEnd

; Something is left to do, and the rest went on: shown, and kept in the log for a silent run. In: $R9.
Function ${UN}sayLeft
  ClearErrors
  FileOpen $R8 "$TEMP\mantle-setup-left.log" a
  ${IfNot} ${Errors}
    FileSeek $R8 0 END
    FileWrite $R8 "$R9$\r$\n"
    FileClose $R8
  ${EndIf}
  MessageBox MB_OK|MB_ICONEXCLAMATION "$R9" /SD IDOK
FunctionEnd
!macroend

!insertmacro sharedFunctions ""
!insertmacro sharedFunctions "un."

; ---------------------------------------------------------------- the setup
; /UPDATE=<id> of a silent run into $UpdateId, or "" when there is none or it is not exactly one.
Function readUpdate
  StrCpy $UpdateId ""
  StrCpy $Swapped 0
  ${IfNot} ${Silent}
    Return
  ${EndIf}
  ${GetParameters} $R0
  ClearErrors
  ${GetOptions} $R0 "/UPDATE=" $R1
  ${If} ${Errors}
    Return
  ${EndIf}
  StrLen $R2 $R1
  ; how many characters from the start are one of these; capital letters are not
  System::Call 'shlwapi::StrSpnW(w R1, w "0123456789abcdef") i .R3'
  ${If} $R2 = 16
  ${AndIf} $R3 = 16
    StrCpy $UpdateId $R1
  ${EndIf}
FunctionEnd

; $Result into result-<id>.txt, in one go: whoever reads it never sees half of it. Every end of an update comes here, and
; before any box that waits for a person, so the PC may sleep again from here.
Function writeResult
  System::Call 'kernel32::SetThreadExecutionState(i 0x80000000)'
  CreateDirectory "${UPDATE_DIR}"
  ClearErrors
  FileOpen $R0 "${UPDATE_DIR}\result-$UpdateId.part" w
  ${IfNot} ${Errors}
    FileWrite $R0 $Result
    FileClose $R0
    Delete "${UPDATE_DIR}\result-$UpdateId.txt"
    Rename "${UPDATE_DIR}\result-$UpdateId.part" "${UPDATE_DIR}\result-$UpdateId.txt"
  ${EndIf}
  ${If} ${Errors}
    StrCpy $R9 "The update ended with: $Result. That could not be written down for Mantle."
    Call sayLeft
  ${EndIf}
FunctionEnd

; Starts the installed Mantle of an update, unless one is live already (Mantle holds this lock while it is: LiveLock.cs).
; Never from UPDATE_DIR as its current folder: Mantle empties that one.
Function startMantle
  SetOutPath "$TEMP"
  System::Call 'kernel32::OpenMutexW(i 0x100000, i 0, w "Local\Mantle.LiveShell") p .R0'
  ${If} $R0 <> 0
    System::Call 'kernel32::CloseHandle(p R0)'
    Return
  ${EndIf}
  ${If} ${FileExists} "$INSTDIR\${EXE}"
    Exec '"$INSTDIR\${EXE}"'
  ${EndIf}
FunctionEnd

; An update that stops before the swap: said, and the old copy runs again. In: $Reason.
Function refuseUpdate
  StrCpy $Result "refused: $Reason"
  Call writeResult
  Call startMantle
FunctionEnd

; Starts the new copy and waits for its sign of life. $Proven = 1 or 0.
; It can come only from a copy that went live. One that asks its first-start question instead (the answer was deleted
; since: Mantle asks for an update only when live, so it was given once) writes nothing, unless somebody answers it in time. Then the
; old copy is put back, which closes the question, and asks it too.
; Mantle opened from the Start menu meanwhile is this same new copy: beside a live one it ends by itself, and after a
; crash it is one more chance.
Function prove
  StrCpy $Proven 0
  Delete "${UPDATE_DIR}\up-$UpdateId"
  Call startMantle
  StrCpy $Tries 0
  ${DoWhile} $Tries < ${UPDATE_WAIT}
    Sleep 1000
    ${If} ${FileExists} "${UPDATE_DIR}\up-$UpdateId"
      StrCpy $Proven 1
      ${ExitDo}
    ${EndIf}
    IntOp $Tries $Tries + 1
  ${Loop}
FunctionEnd

; The old copy could not be put back. In: $Reason. The box waits for a person, silent or not: without it the PC would
; just have no Mantle. The result is written first.
Function broken
  StrCpy $Result "broken: $Reason"
  Call writeResult
  SetErrorLevel 5
  MessageBox MB_OK|MB_ICONSTOP|MB_TOPMOST|MB_SETFOREGROUND "Mantle ${VERSION} did not start, and the Mantle you had could not be put back: $Reason.$\r$\n$\r$\nRestart the PC, then download Mantle's setup and run it. Your settings are kept.$\r$\n$\r$\nIf the Windows taskbar is missing: Start menu > Mantle > Restore Windows taskbar. If it is still missing: Ctrl+Shift+Esc, select Windows Explorer, then Restart."
FunctionEnd

; The new copy gave no sign of life: Windows back first (the rule at the top), then the folders, then the old copy runs.
; Three rounds, because Mantle can be opened again between the check and the rename.
Function putOldBack
  StrCpy $Tries 0
  ${Do}
    IntOp $Tries $Tries + 1
    StrCpy $Renamed 0
    Push "rollback"
    Call mantleBack
    ${If} $R8 == "0"
      RMDir /r "$INSTDIR.new"
      StrCpy $R1 "$INSTDIR"
      StrCpy $R2 "$INSTDIR.new"
      Call renameFolder
    ${EndIf}
    ${If} $Renamed = 1
    ${OrIf} $Tries >= 3
      ${ExitDo}
    ${EndIf}
  ${Loop}
  ${If} $Renamed = 0
    StrCpy $Reason "a file or window of the new one is in use"
    ${If} $R8 != "0"
      StrCpy $Reason "Mantle could not confirm that Windows is back the way it was"
    ${EndIf}
    Call broken
    Return
  ${EndIf}
  StrCpy $R1 "$INSTDIR.old"
  StrCpy $R2 "$INSTDIR"
  Call renameFolder
  ${If} $Renamed = 0
    ; The new copy gets its place again: the Start menu's way back is a file in it.
    StrCpy $R1 "$INSTDIR.new"
    StrCpy $R2 "$INSTDIR"
    Call renameFolder
    StrCpy $Reason "a file of the old one is in use"
    Call broken
    Return
  ${EndIf}
  StrCpy $Result "rolled-back"
  Call writeResult
  SetErrorLevel 4
  Call startMantle
  RMDir /r "$INSTDIR.new"   ; what is still in use is deleted by the next setup
FunctionEnd

; Nothing was changed. In: $R9, the reason for the box, and $Reason, the one for an update's result.
Function refuse
  RMDir /r "$INSTDIR.new"
  ${If} $UpdateId != ""
    Call refuseUpdate
  ${EndIf}
  MessageBox MB_OK|MB_ICONSTOP "$R9$\r$\n$\r$\nNothing was replaced. If Mantle was running it was closed: start it again from the Start menu." /SD IDOK
  SetErrorLevel 3
  Quit
FunctionEnd

Function .onInit
  ; One place only: the uninstaller removes this folder whole, so it is never one somebody typed (/D=).
  StrCpy $INSTDIR "$LOCALAPPDATA\Programs\Mantle"
  Call readUpdate
  ${If} $UpdateId != ""
    ; The very same update twice: the first one writes the result, so this one says nothing.
    System::Call 'kernel32::CreateMutex(p 0, i 1, t "MantleSetup-$UpdateId") p .r0 ?e'
    Pop $1
    ${If} $1 = 183
      SetErrorLevel 3
      Quit
    ${EndIf}
  ${EndIf}
  Call begin
  ReadRegStr $0 HKCU "${INSTALL_ENTRY}" "InstallLocation"
  ${If} $0 != ""
  ${AndIf} ${FileExists} "$0\Mantle.exe"
    GetFullPathName /SHORT $1 "$0"
    GetFullPathName /SHORT $2 "$INSTDIR"
    ${If} $1 != $2
      ${If} $UpdateId != ""
        StrCpy $Reason "another Mantle is installed in a different folder"
        Call refuseUpdate
      ${EndIf}
      MessageBox MB_OK|MB_ICONSTOP "Another Mantle is installed in $0. Remove it first (Settings > Apps > Mantle), then run this again.$\r$\n$\r$\nNothing was changed." /SD IDOK
      SetErrorLevel 3
      Quit
    ${EndIf}
  ${EndIf}
  ; An update needs an old copy to go back to (Mantle.old: an earlier run was cut off between its two renames).
  ${If} $UpdateId != ""
  ${AndIfNot} ${FileExists} "$INSTDIR\${EXE}"
  ${AndIfNot} ${FileExists} "$INSTDIR.old\${EXE}"
    StrCpy $Reason "there is no installed Mantle to update"
    Call refuseUpdate
    SetErrorLevel 3
    Quit
  ${EndIf}
FunctionEnd

; NSIS itself stopped, which it can only do while unpacking: both places that unpack come before the folders are swapped.
Function .onInstFailed
  RMDir /r "$INSTDIR.new"
  ${If} $UpdateId != ""
    StrCpy $Reason "the new files could not be unpacked: the disk may be full, or a virus scanner took one of them"
    Call refuseUpdate
    SetErrorLevel 3
  ${EndIf}
FunctionEnd

Section "Mantle" SEC_MANTLE
  ; Before anything is closed or changed: with Smart App Control on, Windows may start neither the new Mantle nor the old one that is
  ; put back. 1 = on; 2 only watches and stops nothing; no value = a Windows without it. An update is refused here and not only in
  ; Mantle, because 0.2.0 starts this setup and does not know of it. The running Mantle is not closed, so none is started either.
  ReadRegDWORD $R0 HKLM "SYSTEM\CurrentControlSet\Control\CI\Policy" "VerifiedAndReputablePolicyState"
  ${If} $R0 = 1
    ${If} $UpdateId != ""
      StrCpy $Result "refused: Smart App Control is on in Windows, and it could stop the new Mantle from starting"
      Call writeResult
      SetErrorLevel 3
      Quit
    ${EndIf}
    MessageBox MB_YESNO|MB_ICONEXCLAMATION|MB_DEFBUTTON2 "Smart App Control is on in Windows. Mantle is not signed, so Windows can stop it from starting, also when an older Mantle works now.$\r$\n$\r$\nInstall Mantle ${VERSION} anyway? If you choose No, nothing is changed." /SD IDYES IDYES smartGoesOn
    SetErrorLevel 3
    Quit
    smartGoesOn:
  ${EndIf}

  ; An update runs with nobody at the PC, and a PC asleep in the middle has no Mantle: it stays awake, with the screen on,
  ; until writeResult (ES_CONTINUOUS, ES_SYSTEM_REQUIRED and ES_DISPLAY_REQUIRED; Windows drops it too when this program ends).
  ${If} $UpdateId != ""
    System::Call 'kernel32::SetThreadExecutionState(i 0x80000003)'
  ${EndIf}
  ; This program's own current folder must not be one it renames.
  SetOutPath "$TEMP"
  InitPluginsDir
  File "/oname=$PLUGINSDIR\take-over-autostart.ps1" "take-over-autostart.ps1"

  Push "install"
  Call mantleBack

  ; An earlier run that was cut off between the two renames left the old copy beside its place: put it back first.
  ${IfNot} ${FileExists} "$INSTDIR\*.*"
  ${AndIf} ${FileExists} "$INSTDIR.old\*.*"
    StrCpy $R1 "$INSTDIR.old"
    StrCpy $R2 "$INSTDIR"
    Call renameFolder
    ${If} $Renamed = 0
      StrCpy $Reason "a file of an earlier Mantle is in use, and a restart of the PC frees it"
      StrCpy $R9 "An earlier Mantle is still in $INSTDIR.old and could not be moved back. Restart the PC, then run this again."
      Call refuse
    ${EndIf}
  ${EndIf}
  RMDir /r "$INSTDIR.old"
  RMDir /r "$INSTDIR.new"
  ; What cannot be deleted there would only stop the swap below, after all the unpacking, with the wrong reason.
  ${If} $UpdateId != ""
  ${AndIf} ${FileExists} "$INSTDIR.old\*.*"
    StrCpy $Reason "a file of an earlier Mantle is in use, and a restart of the PC frees it"
    Call refuse
  ${EndIf}

  ; The new copy, beside the old one.
  DetailPrint "Unpacking Mantle"
  ClearErrors
  SetOutPath "$INSTDIR.new"
  File /r "${APPDIR}\*.*"
  WriteUninstaller "$INSTDIR.new\${UNINSTALLER}"
  SetOutPath "$TEMP"
  ${If} ${Errors}
  ${OrIfNot} ${FileExists} "$INSTDIR.new\${EXE}"
  ${OrIfNot} ${FileExists} "$INSTDIR.new\${UNINSTALLER}"
  ${OrIfNot} ${FileExists} "$INSTDIR.new\tools\restore-windows-native.ps1"
    StrCpy $Reason "the new files could not be unpacked: the disk may be full, or a virus scanner took one of them"
    StrCpy $R9 "Mantle's files could not be unpacked into $INSTDIR.new. The disk may be full, or a virus scanner took one of them."
    Call refuse
  ${EndIf}

  ; Mantle can have been started again while the files were unpacked.
  Push "install"
  Call mantleBack

  StrCpy $WasElectron 0
  ${If} ${FileExists} "$INSTDIR\Mantle.exe"
    StrCpy $WasElectron 1
  ${EndIf}
  ${If} ${FileExists} "$INSTDIR\*.*"
    StrCpy $R1 "$INSTDIR"
    StrCpy $R2 "$INSTDIR.old"
    Call renameFolder
    ${If} $Renamed = 0
      StrCpy $Reason "a file or window of Mantle's folder is in use"
      StrCpy $R9 "A file or window of $INSTDIR is in use, so Mantle could not be replaced. Close it, then run this again."
      Call refuse
    ${EndIf}
  ${EndIf}
  StrCpy $R1 "$INSTDIR.new"
  StrCpy $R2 "$INSTDIR"
  Call renameFolder
  ${If} $Renamed = 0
    StrCpy $R1 "$INSTDIR.old"
    StrCpy $R2 "$INSTDIR"
    ${If} ${FileExists} "$INSTDIR.old\*.*"
      Call renameFolder
      ${If} $Renamed = 0
        ${If} $UpdateId != ""
          StrCpy $Reason "its files are in use"
          Call broken
          Return
        ${EndIf}
        MessageBox MB_OK|MB_ICONSTOP "The new Mantle could not be put in place, and the old one could not be moved back: it is in $INSTDIR.old. Windows itself is back the way it was. Restart the PC, then run this again." /SD IDOK
        SetErrorLevel 3
        Quit
      ${EndIf}
    ${EndIf}
    StrCpy $Reason "the new files are in use: a virus scanner may be reading them"
    StrCpy $R9 "The new Mantle's files are in use (a virus scanner may be reading them), so they could not be put in place. Run this again in a minute."
    Call refuse
  ${EndIf}
  ; An update: from here the old copy is one rename away until the new one is proven, and nothing else is written yet.
  ${If} $UpdateId != ""
    StrCpy $Swapped 1
    Call prove
    ${If} $Proven = 0
      Call putOldBack
      Return
    ${EndIf}
  ${EndIf}
  RMDir /r "$INSTDIR.old"
  ${If} ${FileExists} "$INSTDIR.old\*.*"
    StrCpy $R9 "Mantle is installed. Some files of the old one could not be deleted: $INSTDIR.old can be deleted by hand."
    Call sayLeft
  ${EndIf}

  ; The Start menu: Mantle, and the way back that needs no Mantle (a .cmd, so no policy on .ps1 files can stop it).
  ClearErrors
  CreateDirectory "${MENU}"
  SetOutPath "$INSTDIR"
  CreateShortCut "${MENU}\Mantle.lnk" "$INSTDIR\${EXE}" "" "$INSTDIR\${EXE}" 0
  CreateShortCut "${MENU}\Restore Windows taskbar.lnk" "$INSTDIR\tools\restore-windows-native.cmd" "" "$INSTDIR\${EXE}" 0 SW_SHOWNORMAL "" "Puts the Windows taskbar back the way it was before Mantle, with no Mantle running"
  SetOutPath "$TEMP"
  ${If} ${Errors}
    StrCpy $R9 "Mantle is installed, but its Start menu entries could not be made. Start it from $INSTDIR\${EXE}. The way back is $INSTDIR\tools\restore-windows-native.cmd."
    Call sayLeft
  ${EndIf}
  ; The Electron Mantle's third entry; its script went with that copy.
  Delete "${MENU}\Put back the previous Mantle version.lnk"

  ; Settings > Apps. Written new, so nothing the Electron one wrote there stays behind.
  SectionGetSize ${SEC_MANTLE} $0
  DeleteRegKey HKCU "${APPS_ENTRY}"
  DeleteRegKey HKCU "${INSTALL_ENTRY}"
  ClearErrors
  WriteRegStr HKCU "${INSTALL_ENTRY}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "${APPS_ENTRY}" "DisplayName" "Mantle"
  WriteRegStr HKCU "${APPS_ENTRY}" "DisplayVersion" "${VERSION}"
  WriteRegStr HKCU "${APPS_ENTRY}" "Publisher" "Atlas Studio"
  WriteRegStr HKCU "${APPS_ENTRY}" "DisplayIcon" "$INSTDIR\${EXE},0"
  WriteRegStr HKCU "${APPS_ENTRY}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "${APPS_ENTRY}" "UninstallString" '"$INSTDIR\${UNINSTALLER}"'
  WriteRegStr HKCU "${APPS_ENTRY}" "QuietUninstallString" '"$INSTDIR\${UNINSTALLER}" /S'
  WriteRegDWORD HKCU "${APPS_ENTRY}" "EstimatedSize" $0
  WriteRegDWORD HKCU "${APPS_ENTRY}" "NoModify" 1
  WriteRegDWORD HKCU "${APPS_ENTRY}" "NoRepair" 1
  ${If} ${Errors}
    StrCpy $R9 "Mantle is installed, but its entry in Settings > Apps could not be written. To remove it later, run $INSTDIR\${UNINSTALLER}."
    Call sayLeft
  ${EndIf}

  ; The Electron Mantle's start at sign-in goes; if it was on, native keeps the choice.
  ${If} $WasElectron = 1
    nsExec::ExecToStack /OEM /TIMEOUT=120000 '"$PowerShell" -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "$PLUGINSDIR\take-over-autostart.ps1" -InstallDir "$INSTDIR"'
    Pop $R8
    Pop $R9
    ${If} $R8 != "0"
      StrCpy $R9 "Mantle is installed. One thing is left: $R9"
      Call sayLeft
    ${EndIf}
    ; electron-builder keeps a copy of its installer here (the doc says how that is known). That one file, no more.
    Delete "$LOCALAPPDATA\mantle-updater\installer.exe"
    RMDir "$LOCALAPPDATA\mantle-updater"
  ${EndIf}

  ; No flags: Mantle asks its first-start question, or goes on if it was answered before. A silent install starts nothing.
  ${IfNot} ${Silent}
    Exec '"$INSTDIR\${EXE}"'
  ${EndIf}
  ; An update has it running already. Last of all: Mantle empties UPDATE_DIR when it has read this.
  ${If} $UpdateId != ""
    StrCpy $Result "ok"
    Call writeResult
  ${EndIf}
SectionEnd

; ---------------------------------------------------------------- the uninstaller
Function un.onInit
  Call un.begin
  ; It removes a whole folder, so only ever the one the setup made (a copy of the folder is not an installed Mantle).
  GetFullPathName /SHORT $1 "$INSTDIR"
  GetFullPathName /SHORT $2 "$LOCALAPPDATA\Programs\Mantle"
  ${If} $1 != $2
    MessageBox MB_OK|MB_ICONSTOP "This copy of Mantle was not installed here, so there is nothing to remove. Its folder, $INSTDIR, can be deleted by hand once Mantle is quit." /SD IDOK
    SetErrorLevel 3
    Quit
  ${EndIf}
  MessageBox MB_OKCANCEL|MB_ICONQUESTION "Remove Mantle? Windows gets its own taskbar back first. Your settings are kept." /SD IDOK IDOK +2
  Quit
FunctionEnd

Section "Uninstall"
  SetOutPath "$TEMP"
  Push "uninstall"
  Call un.mantleBack

  ; Its start at sign-in, only if it starts THIS copy, so nothing starts Mantle again while its files go.
  nsExec::ExecToStack /OEM /TIMEOUT=60000 '"$PowerShell" -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "$INSTDIR\tools\install-autostart.ps1" -Uninstall -OnlyIfExe "$INSTDIR\${EXE}"'
  Pop $R8
  Pop $R9
  ${If} $R8 != "0"
    StrCpy $R9 "Mantle's start at sign-in could not be taken away ($R9). Mantle is still being removed: delete the task named Mantle Native in Task Scheduler."
    Call un.sayLeft
  ${Else}
    StrCpy $AlsoDone " (Its start at sign-in is already off.)"
  ${EndIf}

  ; Once more: the task can have started a Mantle in between.
  Push "uninstall"
  Call un.mantleBack

  StrCpy $R1 "$INSTDIR"
  StrCpy $R2 "$INSTDIR.old"
  RMDir /r "$INSTDIR.old"
  Call un.renameFolder
  ${If} $Renamed = 0
    MessageBox MB_OK|MB_ICONSTOP "A file or window of $INSTDIR is in use, so Mantle was not removed. Close it, then remove Mantle again.$AlsoDone" /SD IDOK
    SetErrorLevel 3
    Quit
  ${EndIf}
  RMDir /r "$INSTDIR.old"
  ; What updates left: Mantle's own files by name. Anything else in there is not Mantle's, and then the folder stays too.
  Delete "${UPDATE_DIR}\Mantle-Setup.exe"
  Delete "${UPDATE_DIR}\Mantle-Setup.exe.part"
  Delete "${UPDATE_DIR}\pending.json"
  Delete "${UPDATE_DIR}\result-*.txt"
  Delete "${UPDATE_DIR}\result-*.part"
  Delete "${UPDATE_DIR}\up-*"
  RMDir "${UPDATE_DIR}"
  Delete "${MENU}\Mantle.lnk"
  Delete "${MENU}\Restore Windows taskbar.lnk"
  RMDir "${MENU}"
  DeleteRegKey HKCU "${APPS_ENTRY}"
  DeleteRegKey HKCU "${INSTALL_ENTRY}"
  ; Mantle Player's entries in Windows' lists of apps, only those that start THIS copy: they would open nothing now. Here
  ; and not earlier: a removal that is refused changes nothing. The setup never does this, so an update keeps them.
  File "/oname=$PLUGINSDIR\take-out-player.ps1" "take-out-player.ps1"
  nsExec::ExecToStack /OEM /TIMEOUT=60000 '"$PowerShell" -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "$PLUGINSDIR\take-out-player.ps1" -InstallDir "$INSTDIR"'
  Pop $R8
  Pop $R9
  ${If} $R8 != "0"
    ${If} $R8 != "1"
    ${OrIf} $R9 == ""
      StrCpy $R9 "Mantle was removed. Whether Mantle Player is still in Windows' Open with list could not be checked ($R8). If it is there, it opens nothing."
    ${EndIf}
    Call un.sayLeft
  ${EndIf}
  ${If} ${FileExists} "$INSTDIR.old\*.*"
    StrCpy $R9 "Mantle was removed. Some of its files could not be deleted: $INSTDIR.old can be deleted by hand."
    Call un.sayLeft
  ${EndIf}
  ; The administrator helper was put there with an administrator's yes, and this program never asks for one.
  ${If} ${FileExists} "$PROGRAMFILES64\Mantle\Elevated\mantle.elevated.exe"
    StrCpy $R9 "Mantle was removed. The administrator helper you added for its Task Manager is still there, because only an administrator can remove it: the folder $PROGRAMFILES64\Mantle\Elevated and the task Mantle Elevated Helper in Task Scheduler."
    Call un.sayLeft
  ${EndIf}
SectionEnd
