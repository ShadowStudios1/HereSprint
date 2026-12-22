Unicode true
!include "MUI2.nsh"
!include "LogicLib.nsh"
!include "FileFunc.nsh"
!include "x64.nsh"
!include "WinVer.nsh"

Name "HereSprint"
OutFile "${SETUP}"
InstallDir "$LOCALAPPDATA\Programs\HereSprint"
InstallDirRegKey HKCU "Software\HereSprint" "InstallPath"
RequestExecutionLevel user
SetCompressor /SOLID lzma
SetCompressorDictSize 16
ShowInstDetails show
ShowUninstDetails show
VIProductVersion "${NUMVERSION}.0"
VIAddVersionKey "ProductName" "HereSprint"
VIAddVersionKey "FileDescription" "HereSprint Windows Setup"
VIAddVersionKey "FileVersion" "${NUMVERSION}"
VIAddVersionKey "LegalCopyright" "HereSprint contributors"

!define MUI_ICON "${APPICON}"
!define MUI_UNICON "${APPICON}"
!define MUI_ABORTWARNING
!define MUI_FINISHPAGE_RUN "$INSTDIR\HereSprint.exe"
!define MUI_FINISHPAGE_RUN_TEXT "Open HereSprint"
!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "English"

Var Verification

Function .onInit
  ${IfNot} ${RunningX64}
    MessageBox MB_OK|MB_ICONSTOP "HereSprint requires 64-bit Windows."
    Abort
  ${EndIf}
  ${IfNot} ${AtLeastWin10}
    MessageBox MB_OK|MB_ICONSTOP "HereSprint requires Windows 10 or Windows 11."
    Abort
  ${EndIf}
  ${GetParameters} $0
  ClearErrors
  ${GetOptions} $0 "/VERIFY" $1
  ${If} ${Errors}
    StrCpy $Verification "no"
  ${Else}
    StrCpy $Verification "yes"
  ${EndIf}
FunctionEnd

Function un.onInit
  IfSilent done
  IfFileExists "$INSTDIR\.verify" done 0
  ExecWait '"$INSTDIR\HereSprint.exe" --uninstall-options' $0
  StrCmp $0 "0" done
  Abort
  done:
FunctionEnd

Section "HereSprint"
  SetOutPath "$INSTDIR"
  File /r "${PAYLOAD}\*"
  WriteUninstaller "$INSTDIR\Uninstall.exe"

  ${If} $Verification == "yes"
    FileOpen $0 "$INSTDIR\.verify" w
    FileClose $0
  ${Else}
    SetRegView 32
    ReadRegStr $0 HKCU "Software\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}" "pv"
    ReadRegStr $1 HKLM "Software\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}" "pv"
    ${If} $0 == ""
    ${AndIf} $1 == ""
      InitPluginsDir
      File "/oname=$PLUGINSDIR\WebView2Setup.exe" "${WEBVIEW}"
      DetailPrint "Preparing Microsoft Edge WebView2..."
      ExecWait '"$PLUGINSDIR\WebView2Setup.exe" /silent /install' $2
      ${If} $2 != 0
        DetailPrint "WebView2 setup returned $2. Repair or install Microsoft Edge WebView2 if the app cannot open."
      ${EndIf}
    ${EndIf}

    !ifdef VCREDIST
      SetRegView 64
      ReadRegDWORD $0 HKLM "Software\Microsoft\VisualStudio\14.0\VC\Runtimes\x64" "Installed"
      ${If} $0 != 1
        InitPluginsDir
        File "/oname=$PLUGINSDIR\VCSetup.exe" "${VCREDIST}"
        DetailPrint "Installing Microsoft Visual C++ runtime..."
        ExecWait '"$PLUGINSDIR\VCSetup.exe" /install /quiet /norestart' $2
        ${If} $2 != 0
        ${AndIf} $2 != 3010
          DetailPrint "The Visual C++ runtime installer returned $2."
        ${EndIf}
      ${EndIf}
    !endif

    SetRegView 64
    WriteRegStr HKCU "Software\HereSprint" "InstallPath" "$INSTDIR"
    WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\HereSprint" "DisplayName" "HereSprint"
    WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\HereSprint" "DisplayVersion" "${VERSION}"
    WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\HereSprint" "Publisher" "HereSprint"
    WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\HereSprint" "InstallLocation" "$INSTDIR"
    WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\HereSprint" "UninstallString" '$\"$INSTDIR\Uninstall.exe$\"'
    WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\HereSprint" "DisplayIcon" "$INSTDIR\HereSprint.exe"
    WriteRegDWORD HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\HereSprint" "NoModify" 1
    WriteRegDWORD HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\HereSprint" "NoRepair" 1
    SetShellVarContext current
    CreateShortcut "$SMPROGRAMS\HereSprint.lnk" "$INSTDIR\HereSprint.exe"
  ${EndIf}
SectionEnd

Section "Uninstall"
  SetShellVarContext current
  IfFileExists "$INSTDIR\.verify" skip_registry 0
    SetRegView 64
    DeleteRegKey HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\HereSprint"
    DeleteRegKey HKCU "Software\HereSprint"
    Delete "$SMPROGRAMS\HereSprint.lnk"
  skip_registry:
  !include "${UNINSTALL_FILES}"
  Delete "$INSTDIR\.verify"
  Delete "$INSTDIR\Uninstall.exe"
  RMDir "$INSTDIR"
SectionEnd
