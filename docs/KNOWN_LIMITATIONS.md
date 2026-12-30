# Known limitations

## PDF
- Existing text cannot be rewritten. Text, notes, pictures and pages can be added.
- The signature is a picture. Certificate-based electronic signatures are not supported.
- Saving a PDF that already has a digital signature makes that signature invalid.
- PDF to DOCX transfers text without layout, tables or pictures. Scanned pages need OCR first.

## Word
- Charts, equations, text boxes and embedded objects stay in the file but appear as placeholders or plain text.
- Footnotes appear as `*`. Tracked changes show insertions and hide deletions.
- In a document with several sections, the built-in view uses the page settings of the last section.
- Page breaks can differ from Microsoft Word, because fonts and layout engines differ.
- DOC files are saved as DOCX. Macros are not transferred.

## Excel
- Merged cells look separate in the editor. They stay merged in the file, in print and in PDF.
- The editor shows up to 512 columns.
- There are no commands for charts, pivot tables or adding sheets. Existing charts and pictures are kept when saving.
- A formula that uses a function unknown to the calculation library keeps its last stored value.

## PowerPoint
- Existing slide text can be edited. New shapes, animations and transitions cannot be created.
- Charts and SmartArt appear as placeholders. PPT files are saved as PPTX.

## Converter
- The built-in Office to PDF engine handles text, tables and pictures. For charts and complex layouts, install Microsoft Office or LibreOffice.
- HTML pictures from the internet are not loaded.

## OCR
- Turkish and English are included. Handwriting and low-quality scans give poor results.

## AI
- AI summaries need internet and a key, or a local server. Free limits are set by the provider.
- Very long documents are split into at most 12 parts. Text after that is not summarised, and the result says so.
- AI can make mistakes. Check important information in the document.

## Archives
- RAR files can be opened, not created. Multi-part archives are not supported.

## Installation
- The installer is not code-signed, so Windows SmartScreen may warn.
- 64-bit Windows only. Windows on ARM has not been tested.
- There is no automatic update.

What has and has not been tested is listed in the [test report](TEST_REPORT.md).
