; DocuMind installer (NSIS 3, Unicode). Build it with build/build.ps1 or build/build.sh.
; Defines passed by the script: VERSION, SOURCE (published files), OUTPUT, FILES (generated lists)
Unicode true
ManifestDPIAware true
SetCompressor /SOLID lzma
SetCompressorDictSize 64

!include MUI2.nsh
!include LogicLib.nsh
!include x64.nsh
!include WinVer.nsh
!include FileFunc.nsh
!include "${FILES}/install-files.nsh"

!define APP "DocuMind"
!define PUBLISHER "Furkan Baykal"
!define EXE "DocuMind.exe"
!define UNINST "Software\Microsoft\Windows\CurrentVersion\Uninstall\${APP}"
!define PROGID "DocuMind.Document"

Name "${APP}"
OutFile "${OUTPUT}"
InstallDir "$LOCALAPPDATA\Programs\${APP}"
InstallDirRegKey HKCU "Software\${APP}" "InstallDir"
RequestExecutionLevel user
BrandingText "${APP} ${VERSION} – ${PUBLISHER}"

VIProductVersion "${VERSION}.0"
VIFileVersion "${VERSION}.0"
VIAddVersionKey /LANG=1055 "ProductName" "${APP}"
VIAddVersionKey /LANG=1055 "ProductVersion" "${VERSION}"
VIAddVersionKey /LANG=1055 "FileVersion" "${VERSION}"
VIAddVersionKey /LANG=1055 "FileDescription" "${APP} Kurulumu"
VIAddVersionKey /LANG=1055 "CompanyName" "${PUBLISHER}"
VIAddVersionKey /LANG=1055 "LegalCopyright" "© 2026 ${PUBLISHER}"

!define MUI_ICON "../src/DocuMind.App/Assets/documind.ico"
!define MUI_UNICON "../src/DocuMind.App/Assets/documind.ico"
!define MUI_WELCOMEFINISHPAGE_BITMAP "welcome.bmp"
!define MUI_UNWELCOMEFINISHPAGE_BITMAP "welcome.bmp"
!define MUI_HEADERIMAGE
!define MUI_HEADERIMAGE_RIGHT
!define MUI_HEADERIMAGE_BITMAP "header.bmp"
!define MUI_ABORTWARNING
!define MUI_WELCOMEPAGE_TITLE "DocuMind kurulumuna hoş geldiniz"
!define MUI_WELCOMEPAGE_TEXT "Bu sihirbaz DocuMind ${VERSION} uygulamasını bilgisayarınıza kurar.$\r$\n$\r$\nBelge yönetimi, PDF araçları, Office çalışma alanı, OCR ve yapay zekâ destekli özetleme tek uygulamada.$\r$\n$\r$\nYönetici izni ya da ek bir program gerekmez. Devam etmek için İleri'ye tıklayın."
!define MUI_COMPONENTSPAGE_SMALLDESC
!define MUI_FINISHPAGE_TITLE "DocuMind kuruldu"
!define MUI_FINISHPAGE_TEXT "DocuMind ${VERSION} bilgisayarınıza kuruldu.$\r$\n$\r$\nUygulamayı Başlat menüsünden ya da masaüstü kısayolundan açabilirsiniz. Kurulumu kapatmak için Bitir'e tıklayın."
!define MUI_FINISHPAGE_RUN "$INSTDIR\${EXE}"
!define MUI_FINISHPAGE_RUN_TEXT "DocuMind'ı şimdi aç"

!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_LICENSE "license-tr.txt"
!insertmacro MUI_PAGE_COMPONENTS
!define MUI_PAGE_CUSTOMFUNCTION_LEAVE CheckFolder
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH

!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_COMPONENTS
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "Turkish"

!macro AskToClose
  ; The running application holds this mutex.
  retry:
  System::Call 'kernel32::GetEnvironmentVariable(t "USERNAME", t .r1, i 256)'
  System::Call 'kernel32::OpenMutex(i 0x100000, i 0, t "Local\DocuMind-$1") p .r0'
  ${If} $0 P<> 0
    System::Call 'kernel32::CloseHandle(p r0)'
    MessageBox MB_RETRYCANCEL|MB_ICONEXCLAMATION "DocuMind şu anda açık. Lütfen belgelerinizi kaydedip uygulamayı kapatın, ardından Yeniden Dene'ye tıklayın." /SD IDCANCEL IDRETRY retry
    Abort
  ${EndIf}
!macroend

Function .onInit
  ${IfNot} ${RunningX64}
    MessageBox MB_ICONSTOP "DocuMind 64 bit Windows gerektirir." /SD IDOK
    Abort
  ${EndIf}
  ${IfNot} ${AtLeastWin10}
    MessageBox MB_ICONSTOP "DocuMind, Windows 10 ya da Windows 11 gerektirir." /SD IDOK
    Abort
  ${EndIf}
  !insertmacro AskToClose
FunctionEnd

; Never mix program files with the user's own files: a folder that already has content gets a DocuMind subfolder.
Function CheckFolder
  ${If} ${FileExists} "$INSTDIR\*.*"
  ${AndIfNot} ${FileExists} "$INSTDIR\${EXE}"
    ${DirState} "$INSTDIR" $0
    ${If} $0 == 1
      StrCpy $INSTDIR "$INSTDIR\${APP}"
    ${EndIf}
  ${EndIf}
FunctionEnd

Section "DocuMind (gerekli)" SecMain
  SectionIn RO
  Call CheckFolder
  ClearErrors
  CreateDirectory "$INSTDIR"
  FileOpen $0 "$INSTDIR\.yazma-denemesi" w
  ${If} ${Errors}
    MessageBox MB_ICONSTOP "Seçilen klasöre yazılamıyor:$\r$\n$INSTDIR$\r$\n$\r$\nLütfen başka bir klasör seçin." /SD IDOK
    Abort "Klasöre yazılamıyor."
  ${EndIf}
  FileClose $0
  Delete "$INSTDIR\.yazma-denemesi"

  !insertmacro InstallFiles
  SetOutPath "$INSTDIR"
  WriteUninstaller "$INSTDIR\Kaldir.exe"

  WriteRegStr HKCU "Software\${APP}" "InstallDir" "$INSTDIR"
  WriteRegStr HKCU "${UNINST}" "DisplayName" "${APP}"
  WriteRegStr HKCU "${UNINST}" "DisplayVersion" "${VERSION}"
  WriteRegStr HKCU "${UNINST}" "Publisher" "${PUBLISHER}"
  WriteRegStr HKCU "${UNINST}" "DisplayIcon" "$INSTDIR\${EXE}"
  WriteRegStr HKCU "${UNINST}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "${UNINST}" "UninstallString" '"$INSTDIR\Kaldir.exe"'
  WriteRegStr HKCU "${UNINST}" "QuietUninstallString" '"$INSTDIR\Kaldir.exe" /S'
  WriteRegDWORD HKCU "${UNINST}" "NoModify" 1
  WriteRegDWORD HKCU "${UNINST}" "NoRepair" 1
  ${GetSize} "$INSTDIR" "/S=0K" $0 $1 $2
  IntFmt $0 "0x%08X" $0
  WriteRegDWORD HKCU "${UNINST}" "EstimatedSize" "$0"
  CreateShortcut "$SMPROGRAMS\${APP}.lnk" "$INSTDIR\${EXE}" "" "$INSTDIR\${EXE}" 0
SectionEnd

Section "Masaüstü kısayolu" SecDesktop
  CreateShortcut "$DESKTOP\${APP}.lnk" "$INSTDIR\${EXE}" "" "$INSTDIR\${EXE}" 0
SectionEnd

!macro OpenWith EXT
  WriteRegStr HKCU "Software\Classes\${EXT}\OpenWithProgids" "${PROGID}" ""
  WriteRegStr HKCU "Software\Classes\Applications\${EXE}\SupportedTypes" "${EXT}" ""
!macroend
!macro un.OpenWith EXT
  DeleteRegValue HKCU "Software\Classes\${EXT}\OpenWithProgids" "${PROGID}"
!macroend
!macro EachType MACRO
  !insertmacro ${MACRO} ".pdf"
  !insertmacro ${MACRO} ".docx"
  !insertmacro ${MACRO} ".doc"
  !insertmacro ${MACRO} ".xlsx"
  !insertmacro ${MACRO} ".xls"
  !insertmacro ${MACRO} ".csv"
  !insertmacro ${MACRO} ".pptx"
  !insertmacro ${MACRO} ".ppt"
  !insertmacro ${MACRO} ".md"
!macroend

Section "Sağ tık “Birlikte aç” menüsüne ekle" SecOpenWith
  ; Adds DocuMind as a choice only; the user's default programs are not changed.
  WriteRegStr HKCU "Software\Classes\${PROGID}" "" "DocuMind belgesi"
  WriteRegStr HKCU "Software\Classes\${PROGID}\DefaultIcon" "" "$INSTDIR\${EXE},0"
  WriteRegStr HKCU "Software\Classes\${PROGID}\shell\open\command" "" '"$INSTDIR\${EXE}" "%1"'
  WriteRegStr HKCU "Software\Classes\Applications\${EXE}" "FriendlyAppName" "DocuMind"
  WriteRegStr HKCU "Software\Classes\Applications\${EXE}\shell\open\command" "" '"$INSTDIR\${EXE}" "%1"'
  !insertmacro EachType OpenWith
  System::Call 'shell32::SHChangeNotify(i 0x08000000, i 0, p 0, p 0)'
SectionEnd

!insertmacro MUI_FUNCTION_DESCRIPTION_BEGIN
  !insertmacro MUI_DESCRIPTION_TEXT ${SecMain} "Uygulama, OCR dilleri (Türkçe, İngilizce) ve gerekli tüm bileşenler."
  !insertmacro MUI_DESCRIPTION_TEXT ${SecDesktop} "Masaüstüne DocuMind kısayolu koyar."
  !insertmacro MUI_DESCRIPTION_TEXT ${SecOpenWith} "Belgelere sağ tıkladığınızda DocuMind seçenek olarak görünür. Varsayılan programlarınız değişmez."
!insertmacro MUI_FUNCTION_DESCRIPTION_END

Function un.onInit
  !insertmacro AskToClose
FunctionEnd

Section "un.DocuMind uygulaması" UnMain
  SectionIn RO
  ; Only files that were installed are deleted; anything the user put into the folder stays.
  !insertmacro UninstallFiles
  Delete "$INSTDIR\Kaldir.exe"
  SetOutPath "$TEMP"
  RMDir "$INSTDIR"
  Delete "$SMPROGRAMS\${APP}.lnk"
  Delete "$DESKTOP\${APP}.lnk"
  !insertmacro EachType un.OpenWith
  DeleteRegKey HKCU "Software\Classes\${PROGID}"
  DeleteRegKey HKCU "Software\Classes\Applications\${EXE}"
  DeleteRegKey HKCU "${UNINST}"
  DeleteRegKey HKCU "Software\${APP}"
  System::Call 'shell32::SHChangeNotify(i 0x08000000, i 0, p 0, p 0)'
SectionEnd

Section /o "un.Ayarlar, geçmiş ve günlükler" UnData
  ; Settings folder of this user. Documents are never stored here.
  RMDir /r "$LOCALAPPDATA\DocuMind"
SectionEnd
