# Features

## File types

| Type | Open | Edit | Save as |
|---|---|---|---|
| PDF | yes | annotations, added content, pages | PDF |
| DOCX | yes | yes | DOCX |
| DOC | yes | yes | DOCX |
| XLSX, XLS | yes | yes | same format |
| CSV | yes | yes | CSV, XLSX |
| PPTX | yes | slide text, order, deletion | PPTX |
| PPT | yes | slide text, order, deletion | PPTX |
| TXT, MD, XML | yes | yes | same format |
| HTML | formatted view and source | source | HTML |
| PNG, JPG, JPEG, WEBP | yes | – | see conversions |
| ZIP, RAR | list, preview, extract | – | – |

## Conversions

The same table drives the converter page, so the app never offers a conversion that does not exist.

| From | To | Notes |
|---|---|---|
| DOCX | PDF, TXT | |
| DOC | PDF, DOCX, TXT | Macros are not transferred |
| XLSX, XLS | PDF, CSV, TXT | One CSV per visible sheet |
| PPTX | PDF, PNG, TXT | One image per slide |
| PPT | PDF, PPTX, TXT | Macros are not transferred |
| PDF | PNG, JPEG, TXT, DOCX | DOCX contains text only |
| TXT, MD | PDF, DOCX | |
| HTML | PDF, TXT | Uses Edge or Chrome for the layout if found; otherwise text and structure only |
| XML | PDF, TXT | Prints the source |
| CSV | XLSX, PDF | Codes such as `00123` stay text |
| PNG, JPG, WEBP | PDF, PNG, JPEG | |

For Office to PDF, DocuMind uses Microsoft Office or LibreOffice when one is installed, and its own engine otherwise. *Ayarlar → Dönüştürme motoru* can force the built-in engine.

## PDF

- Highlight, comment, note, typed text and signature, all with undo. Notes are standard PDF annotations.
- The signature is an image, not a certificate-based electronic signature.
- Passwords use AES-256. Removing protection needs the correct password.
- Compression makes large pictures smaller and keeps text sharp and selectable.

## AI assistant

| Provider | Default model | Key |
|---|---|---|
| Google Gemini | `gemini-3.5-flash` | needed |
| Groq | `openai/gpt-oss-120b` | needed |
| OpenRouter | `openrouter/free` | needed |
| Own server (Ollama, LM Studio, other OpenAI-compatible) | your choice | optional |

Providers change their models and free limits. *Modelleri getir* loads the current list. Long documents are summarised in parts and then combined. If the provider reports a rate limit, DocuMind waits and tries again.

## Keyboard

| Key | Action |
|---|---|
| Ctrl+O | Open |
| Ctrl+S / Ctrl+Shift+S | Save / save as |
| Ctrl+P | Print |
| Ctrl+E | Search for files |
| Ctrl+F | Find in the open PDF or text |
| Ctrl+W / Ctrl+Tab | Close tab / next tab |
| Ctrl+Z | Undo |
| F5 | Slide show, or refresh in the file list |
