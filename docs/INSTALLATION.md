# Installation

## Requirements

- Windows 10 or 11, 64-bit
- About 250 MB of free disk space
- No administrator rights, .NET or Microsoft Office needed

## Installer

1. Run `DocuMind-Setup.exe`.
2. If Windows SmartScreen appears, the reason is that the file is not code-signed. Compare its SHA-256 value with `SHA256SUMS.txt`, then choose *Ek bilgi → Yine de çalıştır*.
3. Accept the terms, choose the components (desktop shortcut, "Birlikte aç" entry) and the folder. The default is `%LocalAppData%\Programs\DocuMind`.

Installing a newer version over the old one keeps settings. For an unattended installation use `DocuMind-Setup.exe /S`, optionally with `/D=C:\Folder` as the last argument.

```powershell
Get-FileHash .\DocuMind-Setup.exe -Algorithm SHA256
```

## Portable version

Extract the ZIP and start `DocuMind.exe`. Settings are still stored in your user folder.

## Uninstall

Use *Windows Ayarları → Uygulamalar* or `Kaldir.exe` in the installation folder. Settings are kept unless you select their removal. Documents are never deleted.

## Where data is stored

| Content | Folder |
|---|---|
| Settings, recent files, favourites | `%LocalAppData%\DocuMind\documind.db` |
| Logs | `%LocalAppData%\DocuMind\logs` |
| Working copies | `%LocalAppData%\DocuMind\temp` |
| Extra OCR languages | `%LocalAppData%\DocuMind\tessdata` |

## Free AI key

1. Open *Ayarlar → Yapay zekâ sağlayıcısı* and choose a provider.
2. *Ücretsiz anahtar al* opens the provider's page. Create a key there.
3. Paste the key, click *Kaydet* and then *Bağlantıyı dene*.

For Ollama choose *Özel sunucu* and enter `http://localhost:11434/v1`.
