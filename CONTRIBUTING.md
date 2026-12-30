# Contributing

DocuMind is public to read but not open source (see [LICENSE](LICENSE)). Ideas and bug reports are welcome. Please ask Furkan Baykal before you write code, because changes can only be accepted with an agreement about the rights to them.

## Reporting a bug

Open an issue with:

1. The DocuMind version (About page) and your Windows version.
2. The steps that lead to the problem, what you expected and what happened.
3. The relevant part of the log. *Ayarlar → Günlük klasörünü aç* opens the folder.

Do not attach private documents or API keys. A small sample file that shows the same problem is best.

## If a change has been agreed

- Keep document logic in `DocuMind.Core`. It must not reference WPF, so it can be tested on any system.
- Interface text is Turkish; code, comments and documentation are English.
- User-facing failures throw `DocuMindException` with a Turkish message that says what the user can do.
- Never write to the user's original file. Use `SafePaths.Unique` and `SafePaths.WriteAtomically`.
- Add a test for each fix or feature and run `dotnet test`.
- Check the licence of a new dependency and add it to `THIRD-PARTY-NOTICES.md`.
