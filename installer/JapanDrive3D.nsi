; 日本一周ドライブ3D のインストーラー（NSIS）
; 作り方は tools/build-release.ps1 を使う（このファイルを直接 makensis に渡してもよい）
;   直接ビルドする場合は /DTAILSCALE_SETUP=<公式セットアップ exe の絶対パス> も指定する
;
; ゲームの自動更新は「JapanDrive3D-Setup-x.y.z.exe /S /UPDATE /D=<今のフォルダ>」で実行する。
;   /UPDATE のとき：デスクトップのショートカットは新しく作らず、終わったらゲームを起動する
;
; ・管理者権限なしでユーザーのフォルダ（%LOCALAPPDATA%\Programs\JapanDrive3D）に入れる
;   → ゲームの自動更新が exe を入れ替えられるように
; ・スタートメニューとデスクトップにショートカット、Windows の「アプリ」からアンインストールできる

Unicode true
!include "MUI2.nsh"
!include "FileFunc.nsh"
!include "Sections.nsh"

Var IsUpdate

!ifndef VERSION
  !define VERSION "1.0.0"
!endif
!ifndef SRCDIR
  !define SRCDIR "..\配布\日本一周ドライブ3D"
!endif
!ifndef OUTFILE
  !define OUTFILE "..\配布\JapanDrive3D-Setup-${VERSION}.exe"
!endif
!ifndef TAILSCALE_SETUP
  !error "TAILSCALE_SETUP を指定してください（通常は tools/build-release.ps1 を使います）"
!endif

!define APPNAME "日本一周ドライブ3D"
!define EXENAME "JapanDrive3D.exe"
!define PUBLISHER "Hayato-Akiduki"
!define URL "https://github.com/Hayato-Akiduki/japan-drive-3d"
!define UNINSTKEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\JapanDrive3D"

Name "${APPNAME}"
OutFile "${OUTFILE}"
InstallDir "$LOCALAPPDATA\Programs\JapanDrive3D"
InstallDirRegKey HKCU "Software\JapanDrive3D" "InstallDir"
RequestExecutionLevel user
SetCompressor lzma
BrandingText "${APPNAME} ${VERSION}"

VIProductVersion "${VERSION}.0"
VIAddVersionKey /LANG=1041 "ProductName" "${APPNAME}"
VIAddVersionKey /LANG=1041 "ProductVersion" "${VERSION}"
VIAddVersionKey /LANG=1041 "FileVersion" "${VERSION}"
VIAddVersionKey /LANG=1041 "FileDescription" "${APPNAME} インストーラー"
VIAddVersionKey /LANG=1041 "CompanyName" "${PUBLISHER}"
VIAddVersionKey /LANG=1041 "LegalCopyright" "${PUBLISHER}"

; ---- 画面 ----
!define MUI_ICON "..\JapanDrive3D\icon.ico"
!define MUI_UNICON "..\JapanDrive3D\icon.ico"
!define MUI_ABORTWARNING
!define MUI_WELCOMEFINISHPAGE_BITMAP "welcome.bmp"
!define MUI_UNWELCOMEFINISHPAGE_BITMAP "welcome.bmp"
!define MUI_WELCOMEPAGE_TITLE "${APPNAME} のセットアップへようこそ"
!define MUI_WELCOMEPAGE_TEXT "日本の高速道路を走って日本一周する3Dドライブゲームをインストールします。$\r$\n$\r$\nマルチプレイ用の Tailscale も一緒にインストールできます。Tailscale の追加には管理者の許可が必要です。$\r$\n$\r$\n「次へ」を押して続けてください。"
!define MUI_FINISHPAGE_RUN "$INSTDIR\${EXENAME}"
!define MUI_FINISHPAGE_RUN_TEXT "${APPNAME} を起動する"
!define MUI_FINISHPAGE_SHOWREADME "$INSTDIR\遊び方.txt"
!define MUI_FINISHPAGE_SHOWREADME_TEXT "遊び方を読む"
!define MUI_FINISHPAGE_SHOWREADME_NOTCHECKED

!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_COMPONENTS
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH

!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES

!insertmacro MUI_LANGUAGE "Japanese"

; ---- インストール ----
Section "${APPNAME}（本体）" SecMain
  SectionIn RO
  SetOutPath "$INSTDIR"
  ; 動いているゲームの exe でも名前は変えられるので、先によけておく（ゲームが閉じるのを待たなくてよい）
  Delete "$INSTDIR\JapanDrive3D.old.exe"
  IfFileExists "$INSTDIR\${EXENAME}" 0 +2
    Rename "$INSTDIR\${EXENAME}" "$INSTDIR\JapanDrive3D.old.exe"
  File "${SRCDIR}\${EXENAME}"
  File "${SRCDIR}\遊び方.txt"
  Delete "$INSTDIR\JapanDrive3D.old.exe"   ; ゲームがもう閉じていれば消える（使用中ならゲームが次の起動で消す）
  WriteUninstaller "$INSTDIR\uninstall.exe"

  CreateShortcut "$SMPROGRAMS\${APPNAME}.lnk" "$INSTDIR\${EXENAME}" "" "$INSTDIR\${EXENAME}" 0

  ; Windows の「アプリ」一覧に出す
  WriteRegStr HKCU "Software\JapanDrive3D" "InstallDir" "$INSTDIR"
  WriteRegStr HKCU "${UNINSTKEY}" "DisplayName" "${APPNAME}"
  WriteRegStr HKCU "${UNINSTKEY}" "DisplayVersion" "${VERSION}"
  WriteRegStr HKCU "${UNINSTKEY}" "Publisher" "${PUBLISHER}"
  WriteRegStr HKCU "${UNINSTKEY}" "DisplayIcon" "$INSTDIR\${EXENAME}"
  WriteRegStr HKCU "${UNINSTKEY}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "${UNINSTKEY}" "URLInfoAbout" "${URL}"
  WriteRegStr HKCU "${UNINSTKEY}" "UninstallString" '"$INSTDIR\uninstall.exe"'
  WriteRegStr HKCU "${UNINSTKEY}" "QuietUninstallString" '"$INSTDIR\uninstall.exe" /S'
  WriteRegDWORD HKCU "${UNINSTKEY}" "NoModify" 1
  WriteRegDWORD HKCU "${UNINSTKEY}" "NoRepair" 1
  WriteRegDWORD HKCU "${UNINSTKEY}" "EstimatedSize" 75000
SectionEnd

Section "デスクトップにショートカットを作る" SecDesktop
  SetOutPath "$INSTDIR"
  CreateShortcut "$DESKTOP\${APPNAME}.lnk" "$INSTDIR\${EXENAME}" "" "$INSTDIR\${EXENAME}" 0
SectionEnd

Section "Tailscale をインストール（マルチプレイ用）" SecTailscale
  InitPluginsDir
  SetOutPath "$PLUGINSDIR"
  File /oname=Tailscale-Setup.exe "${TAILSCALE_SETUP}"
  ClearErrors
  ExecWait '"$PLUGINSDIR\Tailscale-Setup.exe" /norestart' $0
  IfErrors tsFailed
  StrCmp $0 0 tsDone
  StrCmp $0 3010 tsDone
  tsFailed:
    MessageBox MB_OK|MB_ICONINFORMATION "Tailscale のインストールが完了しませんでした。ゲームは使用できます。Tailscale を追加するには、このセットアップをもう一度実行してください。"
  tsDone:
  SetOutPath "$INSTDIR"
  Delete "$PLUGINSDIR\Tailscale-Setup.exe"
SectionEnd

Function .onInit
  StrCpy $IsUpdate 0
  ${GetParameters} $0
  ClearErrors
  ${GetOptions} $0 "/UPDATE" $1
  IfErrors notUpdate
    StrCpy $IsUpdate 1
    !insertmacro UnselectSection ${SecDesktop}
  notUpdate:
  IfSilent skipTailscale
  StrCmp $IsUpdate 1 skipTailscale
  ReadRegStr $0 HKLM "SYSTEM\CurrentControlSet\Services\Tailscale" "ImagePath"
  StrCmp $0 "" initDone
  skipTailscale:
    !insertmacro UnselectSection ${SecTailscale}
    SectionSetText ${SecTailscale} ""
  initDone:
FunctionEnd

Function .onInstSuccess
  StrCmp $IsUpdate 1 0 done
    Exec '"$INSTDIR\${EXENAME}"'
  done:
FunctionEnd

!insertmacro MUI_FUNCTION_DESCRIPTION_BEGIN
  !insertmacro MUI_DESCRIPTION_TEXT ${SecMain} "ゲーム本体と遊び方メモ（約72MB）。スタートメニューにも登録します。"
  !insertmacro MUI_DESCRIPTION_TEXT ${SecDesktop} "デスクトップから起動できるようにします。"
  !insertmacro MUI_DESCRIPTION_TEXT ${SecTailscale} "友達と別のネットワークから遊ぶためのアプリです。インストール後、Tailscale にログインしてください。"
!insertmacro MUI_FUNCTION_DESCRIPTION_END

; ---- アンインストール ----
Section "Uninstall"
  Delete "$INSTDIR\${EXENAME}"
  Delete "$INSTDIR\JapanDrive3D.old.exe"
  Delete "$INSTDIR\遊び方.txt"
  Delete "$INSTDIR\uninstall.exe"
  RMDir "$INSTDIR"
  Delete "$SMPROGRAMS\${APPNAME}.lnk"
  Delete "$DESKTOP\${APPNAME}.lnk"
  DeleteRegKey HKCU "${UNINSTKEY}"
  DeleteRegKey HKCU "Software\JapanDrive3D"

  ; セーブデータ（スタンプや記録）は、聞いてから消す。何も聞かない /S のときは残す
  MessageBox MB_YESNO|MB_ICONQUESTION "セーブデータ（名所スタンプや記録）も削除しますか？$\r$\n「いいえ」を選ぶと残るので、もう一度インストールしたときに続きから遊べます。" /SD IDNO IDNO keep
    RMDir /r "$LOCALAPPDATA\JapanDrive3D"
  keep:
SectionEnd
