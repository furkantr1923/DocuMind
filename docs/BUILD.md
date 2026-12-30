# Build

## Windows

Install the .NET 10 SDK and NSIS 3 (`winget install NSIS.NSIS`), then run:

```powershell
powershell -ExecutionPolicy Bypass -File build\build.ps1
```

## Linux

Needs the .NET 10 SDK, `python3`, `zip` and `nsis`:

```bash
build/build.sh
```

Both scripts run the tests (`-SkipTests` / `--skip-tests` leaves them out), publish a self-contained `win-x64` build and create in `artifacts/`:

- `DocuMind-Setup.exe`
- `DocuMind-<version>-portable-win-x64.zip`
- `SHA256SUMS.txt`
- `DocuMind/`, the unpacked application

## Development

```powershell
dotnet test tests/DocuMind.Tests
dotnet run --project src/DocuMind.App
```

The version number is in `Directory.Build.props`.

## Self-test of the application

```powershell
Start-Process DocuMind.exe '--self-test C:\out C:\samples' -Wait -PassThru
```

`C:\samples` is a copy of `tests/DocuMind.Tests/Fixtures`. The app visits every page, opens, edits and saves the samples, and writes a report and screenshots to `C:\out`. Exit code 0 means every step passed. Set the environment variable `DOCUMIND_HOME` to keep your own settings out of the test.

## Other generated files

| File | Script |
|---|---|
| `native/win-x64/documind_ocr.dll` (Tesseract 5.5.1, Leptonica 1.85.0) | `native/build-tesseract.sh` |
| Icons, logo and installer pictures | `build/make-icons.py` |
| Test samples | `tests/DocuMind.Tests/make-fixtures.py` |
