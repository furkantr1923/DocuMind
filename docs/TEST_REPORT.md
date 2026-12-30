# Test report – version 1.0.0

Date: 30 December 2026. This report lists only checks that were really run, and where they were run.

The application was built, installed and tested on **Windows Server** by GitHub Actions (`windows-latest`), and on Linux with Wine 11. It has not been tried on a Windows 10 or Windows 11 desktop yet.

## Automated tests

`dotnet test tests/DocuMind.Tests -c Release`, .NET 10:

| System | Passed | Failed | Skipped | Total |
|---|---|---|---|---|
| Linux | 119 | 0 | 1 | 120 |
| Windows Server | 118 | 0 | 2 | 120 |

Skipped on both: `Browser_prints_html_when_installed`. On the GitHub server Edge and Chrome start but never finish printing, with every option that was tried. DocuMind then uses its built-in engine. Skipped on Windows: `LibreOffice_is_used_when_installed`, because LibreOffice is not installed there.

The first Windows runs found three defects that Linux does not show. All are fixed: saving a PDF over a file that is still open, large PDFs with fonts from collections such as Cambria, and a path in the installer script.

Covered: PDF tools and passwords, DOCX, DOC, XLSX, XLS, CSV, PPTX and PPT reading and saving, every conversion in the table, LibreOffice engine, Turkish OCR, archives and unsafe paths, database migrations and damaged databases, file operations, AI requests against a simulated server, offline digest, damaged and missing files.

## Self-test of the installed application (Windows Server and Wine 11)

`DocuMind-Setup.exe /S`, then `DocuMind.exe --self-test` with the installed copy: exit code 0, all 41 steps passed.

- All 9 pages and 7 PDF tool forms open without an unexpected message
- PDF: open, page, search, select, highlight, note, undo, save
- Word, Excel and PowerPoint: open, edit, save, open again
- DOC, XLS, PPT, CSV, MD, HTML, PNG, WEBP, ZIP and RAR open
- Turkish OCR, offline digest, all dialogs
- 10 damaged files are reported without closing the app
- The original sample files did not change
- Managed memory stays level when documents are opened and closed repeatedly (Wine: 31.4 MB after round 3, 30.6 MB after round 11)

## Installer (Wine 11)

| Check | Result |
|---|---|
| Wizard pages: welcome, terms, components, folder, progress, finish with "start now" | passed |
| Silent installation to the default folder and to a folder with Turkish letters | passed |
| Desktop and Start Menu shortcuts | passed |
| Uninstall removes files, shortcuts and registry entries | passed |
| A user's own file in the installation folder survives the uninstall | passed |

## Checked by hand with mouse and keyboard (Wine 11)

Opening a file by command line, second start hands the file to the open window, highlighting by dragging, typing in a cell and recalculation, bold text and list items in Word, unsaved-changes question, settings after a restart, starting maximised.

## Not tested

| Item | Reason |
|---|---|
| Windows 10 and Windows 11 desktop | Only Windows Server was available |
| Microsoft Office as conversion engine | Office not available |
| HTML to PDF with Edge or Chrome | Does not finish on the GitHub server |
| Real request to Gemini, Groq, OpenRouter or Ollama | No API key used; only simulated answers were tested |
| Printing on a real printer | No printer; the PDF used for printing was tested |
| High-DPI and several monitors | Not available |
| Speed and memory on real hardware | Values under Wine are not representative |
| SmartScreen behaviour | Not available; a warning is expected because the installer is not signed |
