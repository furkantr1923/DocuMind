# Third-party notices / Üçüncü taraf lisansları

DocuMind is © 2026 Furkan Baykal. It uses the components below. Each one stays under its own licence, and nothing in the DocuMind licence limits the rights those licences give you. The full texts are in the `third-party-licenses` folder (in this repository and next to `DocuMind.exe` after installation).

*DocuMind aşağıdaki bileşenleri kullanır. Her bileşen kendi lisansına tabidir; tam metinler `third-party-licenses` klasöründedir.*

## Libraries shipped with the application

| Component | Version | Used for | Licence | Copyright |
|---|---|---|---|---|
| .NET runtime and WPF | 10.0.16 | Runtime, user interface | MIT | .NET Foundation and Contributors |
| PDFium | 162.0.8244 | PDF rendering, text, search, page editing | BSD-3-Clause / Apache-2.0 | The PDFium Authors |
| pdfium-binaries (bblanchon.PDFium.Win32) | 162.0.8244 | PDFium build | MIT, package marked Apache-2.0 | Benoît Blanchon |
| PDFsharp | 6.2.4 | Encryption, compression, font embedding | MIT | empira Software GmbH |
| SkiaSharp and Skia | 4.159.0 | Drawing, images, PDF output | MIT / BSD-3-Clause | Microsoft, Google |
| Open XML SDK | 3.5.1 | DOCX, PPTX | MIT | Microsoft |
| NPOI | 2.7.6 | XLS, XLSX, formulas | Apache-2.0 | Nissl LLC, NPOI contributors |
| b2xtranslator | 1.0.2 | Old DOC files | BSD-3-Clause | DIaLOGIKa, Evolution Recruitment Solutions, Aleksandr Simakhin |
| Markdig | 1.8.0 | Markdown | BSD-2-Clause | Alexandre Mutel |
| HtmlAgilityPack | 1.13.2 | HTML | MIT | ZZZ Projects |
| SharpCompress | 0.50.12 | ZIP, RAR reading | MIT | Adam Hathcock |
| Microsoft.Data.Sqlite | 10.0.16 | Database access | MIT | Microsoft |
| SQLitePCLRaw | 2.1.14 | SQLite binding | Apache-2.0 | SourceGear |
| SQLite | bundled | Database | Public domain | – |
| Tesseract OCR | 5.5.1 | Text recognition (`documind_ocr.dll`) | Apache-2.0 | Google and contributors |
| Leptonica | 1.85.0 | Image handling for Tesseract (`documind_ocr.dll`) | BSD-2-Clause | Leptonica |
| GCC runtime, MinGW-w64 runtime | – | Linked into `documind_ocr.dll` | GPL-3.0 with GCC Runtime Library Exception; permissive MinGW-w64 licences | FSF, MinGW-w64 project |

### Dependencies of the libraries above

| Component | Version | Licence |
|---|---|---|
| BouncyCastle.Cryptography | 2.6.2 | MIT |
| SharpZipLib | 1.4.2 | MIT |
| SixLabors.ImageSharp | 2.1.13 | Apache-2.0 |
| SixLabors.Fonts | 1.0.1 | Apache-2.0 |
| Enums.NET | 5.0.0 | MIT |
| ExtendedNumerics.BigDecimal | 2025.1001.2.129 | MIT |
| MathNet.Numerics.Signed | 5.0.0 | MIT |
| Microsoft.IO.RecyclableMemoryStream | 3.0.1 | MIT |
| ZString | 2.6.0 | MIT |
| Microsoft.Extensions.* , System.IO.Packaging, System.Security.Cryptography.* | 8.0 / 10.0 | MIT |
| **NSax** | 1.0.2 | **LGPL-3.0-only** |

**NSax (LGPL-3.0).** NPOI depends on this library. DocuMind ships it as the original, unmodified `NSax.dll` from NuGet and loads it dynamically. You may replace that file with your own compatible build, and you may reverse engineer DocuMind as far as needed to debug such a change. Package and source reference: <https://www.nuget.org/packages/NSax/1.0.2>.

## Data, fonts and icons

| Component | Used for | Licence |
|---|---|---|
| tessdata_fast (`tur`, `eng`) | OCR language data | Apache-2.0 |
| Inter | Interface font | SIL OFL 1.1 |
| Liberation Sans, Serif, Mono | Document font substitutes | SIL OFL 1.1 |
| Carlito | Document font substitute | SIL OFL 1.1 |
| Lucide | Interface icons | ISC, parts MIT (Feather) |

## Development only (not shipped)

xUnit (Apache-2.0), Microsoft.NET.Test.Sdk (MIT), PDFium and SkiaSharp Linux binaries (see above), NSIS (zlib/libpng; its installer stub is part of `DocuMind-Setup.exe`).

Microsoft Word, Excel, PowerPoint, Edge, Windows, LibreOffice, Google Gemini, Groq, OpenRouter and Ollama are names of their owners. DocuMind is not affiliated with or endorsed by them.
