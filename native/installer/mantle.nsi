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

Unicode true
!include LogicLib.nsh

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
VIAddVersionKey /LANG=1033 "FileDescription" "Mantle Setup"
VIAddVersionKey /LANG=1033 "CompanyName" "Atlas Studio"
VIAddVersionKey /LANG=1033 "LegalCopyright" "Copyright (C) 2026 Atlas Studio"
VIAddVersionKey /LANG=1033 "FileVersion" "${VERSION}"
VIAddVersionKey /LANG=1033 "ProductVersion" "${VERSION}"

Var PowerShell
Var Renamed
Var WasElectron
Var AlsoDone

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
    MessageBox MB_OK|MB_ICONEXCLAMATION "Mantle is already being installed or removed. Nothing was changed. Let the other window finish first." /SD IDOK
    SetErrorLevel 3
    Quit
  ${EndIf}
FunctionEnd

; In: the word for the log (install | uninstall) on the stack. Returns ONLY when Windows is confirmed back.
Function ${UN}mantleBack
  Pop $R7
  InitPluginsDir
  File "/oname=$PLUGINSDIR\put-windows-back-native.ps1" "put-windows-back-native.ps1"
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
; Nothing was changed. In: $R9, the reason.
Function refuse
  RMDir /r "$INSTDIR.new"
  MessageBox MB_OK|MB_ICONSTOP "$R9$\r$\n$\r$\nNothing was replaced. If Mantle was running it was closed: start it again from the Start menu." /SD IDOK
  SetErrorLevel 3
  Quit
FunctionEnd

Function .onInit
  ; One place only: the uninstaller removes this folder whole, so it is never one somebody typed (/D=).
  StrCpy $INSTDIR "$LOCALAPPDATA\Programs\Mantle"
  Call begin
  ReadRegStr $0 HKCU "${INSTALL_ENTRY}" "InstallLocation"
  ${If} $0 != ""
  ${AndIf} ${FileExists} "$0\Mantle.exe"
    GetFullPathName /SHORT $1 "$0"
    GetFullPathName /SHORT $2 "$INSTDIR"
    ${If} $1 != $2
      MessageBox MB_OK|MB_ICONSTOP "Another Mantle is installed in $0. Remove it first (Settings > Apps > Mantle), then run this again.$\r$\n$\r$\nNothing was changed." /SD IDOK
      SetErrorLevel 3
      Quit
    ${EndIf}
  ${EndIf}
FunctionEnd

; NSIS itself stopped, which it can only do while unpacking: both places that unpack come before the folders are swapped.
Function .onInstFailed
  RMDir /r "$INSTDIR.new"
FunctionEnd

Section "Mantle" SEC_MANTLE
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
      StrCpy $R9 "An earlier Mantle is still in $INSTDIR.old and could not be moved back. Restart the PC, then run this again."
      Call refuse
    ${EndIf}
  ${EndIf}
  RMDir /r "$INSTDIR.old"
  RMDir /r "$INSTDIR.new"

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
        MessageBox MB_OK|MB_ICONSTOP "The new Mantle could not be put in place, and the old one could not be moved back: it is in $INSTDIR.old. Windows itself is back the way it was. Restart the PC, then run this again." /SD IDOK
        SetErrorLevel 3
        Quit
      ${EndIf}
    ${EndIf}
    StrCpy $R9 "The new Mantle's files are in use (a virus scanner may be reading them), so they could not be put in place. Run this again in a minute."
    Call refuse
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
