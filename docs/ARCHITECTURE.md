# Architecture

```
DocuMind.App (WPF, Turkish interface)
  Pages     dashboard, files, PDF tools, office, converter, OCR, AI, settings, about
  Viewers   one tab per document: PDF, Word, sheet, slides, text, image, archive
  Services  shared services, notifications, printing
        |
        v
DocuMind.Core (net10.0, no interface code)
  Pdf         PDFium bindings, tools, compression, font subsetting
  Documents   DOCX reader and writer, PDF layout, text files, images
  Sheets      XLS, XLSX, CSV            Slides   PPTX, PPT, slide drawing
  Conversion  conversion table, external engines
  Ocr         Tesseract                 Ai       providers, summaries, offline digest
  Archives    ZIP, RAR                  Files    file manager, search
  Data        SQLite settings, recents, favourites
  Common      errors, log, safe paths, temporary files
```

## Main decisions

**Core without interface code.** All document logic can be tested on any operating system. Only the WPF project needs Windows.

**One page model, several outputs.** `RichDocument` describes paragraphs, tables and images. DOCX, Markdown, HTML and TXT are read into it; `FlowPdfWriter` draws it as PDF. Printing uses the same PDF, so paper and export match.

**Edits touch only what changed.** For DOCX the editor compares each paragraph with the original and rewrites changed ones. Charts, headers, footnotes and styles stay in the file even when the editor cannot show them.

**Originals are protected.** A PDF is edited in a working copy in the session folder. Output is written to a temporary file and then moved into place, so a crash or a full disk cannot leave a half-written document. `TempFiles.DeleteWorkingCopy` refuses paths outside that folder.

**External engines are optional.** Microsoft Office is used through late-bound COM, LibreOffice and Edge/Chrome through their command line. If one is missing or fails, the built-in engine is used and the result names the engine.

**AI is a replaceable part.** `IAiProvider` has two implementations: Gemini, and any OpenAI-compatible server. Addresses outside the computer must use HTTPS.

**No fake results.** Errors become Turkish messages through `ErrorText`, details go to the log. Document contents and API keys are not logged.

## Database

SQLite file `documind.db` with three tables: `settings`, `recents`, `favorites`. The schema version is stored in the file and migrations run at start. A damaged database is set aside and a new one is created.

## Security

- ZIP and RAR entries that point outside the target folder are blocked, as are suspicious compression ratios.
- HTML is shown without running scripts or loading content from the internet.
- The app starts once per user. A second start hands its file to the open window through a named pipe.
