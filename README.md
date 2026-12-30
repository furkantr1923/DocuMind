<p align="center"><img src="src/DocuMind.App/Assets/logo.png" width="112" alt="DocuMind logo"></p>
<h1 align="center">DocuMind</h1>
<p align="center">A Turkish-language Windows desktop app that opens, edits, converts and summarises documents in one place.</p>

![Dashboard](screenshots/dashboard.png)

DocuMind combines a file manager, PDF tools, a Word/Excel/PowerPoint workspace, a file converter, Turkish OCR and optional AI summaries. Everything except AI summaries runs on your own computer without an internet connection. Microsoft Office is not required.

The interface is in Turkish. This documentation is in English.

## Features

| Area | What it does |
|---|---|
| **PDF viewer** | Thumbnails, zoom, search, text selection, highlights, comments, notes, typed text, hand-drawn or image signature, undo, print |
| **PDF tools** | Merge, split, delete, rotate, reorder, compress, watermark, add a password (AES-256), remove a known password, export to PNG, JPEG, TXT or DOCX |
| **Word** | Opens DOCX and DOC. Edits text, styles, lists, table cells and images. Untouched parts of a DOCX stay as they were |
| **Excel** | Opens XLSX, XLS and CSV. Edits cells, recalculates formulas, applies basic formatting, shows sum and average of the selection |
| **PowerPoint** | Opens PPTX and PPT. Edits slide text, reorders and deletes slides, full-screen show |
| **Converter** | Batch conversion between office, PDF, text, image, HTML and CSV formats ([full table](docs/FEATURES.md#conversions)) |
| **OCR** | Turkish and English text recognition for images and scanned PDFs, offline and free |
| **AI assistant** | Short, detailed or structured summaries, key points, dates and names. Google Gemini, Groq, OpenRouter or a local OpenAI-compatible server such as Ollama, with your own key |
| **Offline digest** | A non-AI alternative that quotes the most relevant sentences, dates and amounts |
| **Files** | Browse, search, filter, copy, move, rename, recycle bin, favourites, recent files, ZIP and RAR extraction |

Built-in safety rules:

- An original document is never overwritten without confirmation. PDF tools always write a new file.
- Document text is sent to an AI provider only after a consent dialog that names the provider and the amount of text.
- API keys are stored on the computer, encrypted for the current Windows account (DPAPI). No key is included in the code.
- A failed AI request shows an error. DocuMind never shows a made-up summary.

## Screenshots

| | |
|---|---|
| ![PDF viewer](screenshots/pdf-viewer.png) PDF viewer with search and highlights | ![PDF tools](screenshots/pdf-tools.png) PDF tools |
| ![Word](screenshots/word.png) Word editing | ![Excel](screenshots/excel.png) Excel editing |
| ![PowerPoint](screenshots/powerpoint.png) PowerPoint | ![OCR](screenshots/ocr.png) Turkish OCR |
| ![Offline digest](screenshots/offline-digest.png) Offline digest | ![Files](screenshots/files.png) File manager |

The screenshots come from the app's own self-test running under Wine. On Windows, fonts can look slightly different.

## Installation

1. Run `DocuMind-Setup.exe` on 64-bit Windows 10 or 11.
2. Follow the Turkish wizard. No administrator rights are needed and nothing else has to be installed.

There is also a portable ZIP: extract it and start `DocuMind.exe`. The installer is not code-signed, so Windows SmartScreen may show a warning. Details: [docs/INSTALLATION.md](docs/INSTALLATION.md).

## Tech stack

C# · .NET 10 · WPF · SQLite · PDFium · PDFsharp · SkiaSharp · Open XML SDK · NPOI · Tesseract 5 · NSIS · xUnit

## Build from source

Needs the [.NET 10 SDK](https://dotnet.microsoft.com/download) and [NSIS 3](https://nsis.sourceforge.io).

```powershell
powershell -ExecutionPolicy Bypass -File build\build.ps1
```

This runs the tests and creates `artifacts\DocuMind-Setup.exe` and the portable ZIP. On Linux use `build/build.sh`. Details: [docs/BUILD.md](docs/BUILD.md).

## Project structure

```
src/DocuMind.Core    Document logic, no user interface (PDF, Office, OCR, AI, archives, database)
src/DocuMind.App     WPF application
tests/DocuMind.Tests xUnit tests and sample files
native/              Tesseract build for Windows and its build script
assets/              Document fonts and OCR language data
installer/           NSIS installer
build/               Build scripts
docs/                Architecture, build, features, limitations, test report
```

## Documentation

[Features](docs/FEATURES.md) · [Architecture](docs/ARCHITECTURE.md) · [Installation](docs/INSTALLATION.md) · [Build](docs/BUILD.md) · [Known limitations](docs/KNOWN_LIMITATIONS.md) · [Test report](docs/TEST_REPORT.md) · [Changelog](CHANGELOG.md) · [Contributing](CONTRIBUTING.md)

## Known limitations

- Existing text inside a PDF cannot be rewritten; you can add content on top of it.
- Charts, SmartArt and equations are kept in Office files but shown as placeholders.
- PDF to Word transfers text only.
- DOC, XLS and PPT files open for editing, but DOC and PPT are saved in the new formats.

The full list is in [docs/KNOWN_LIMITATIONS.md](docs/KNOWN_LIMITATIONS.md).

## Licence

Copyright © 2026 **Furkan Baykal**. All rights reserved. The code is public for viewing; using, copying, changing or distributing it needs written permission. See [LICENSE](LICENSE). Third-party components keep their own licences, see [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
