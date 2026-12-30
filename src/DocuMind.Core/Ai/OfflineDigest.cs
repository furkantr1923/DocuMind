using System.Text;
using System.Text.RegularExpressions;
using DocuMind.Core.Common;

namespace DocuMind.Core.Ai;

/// <summary>
/// Works without internet or AI: picks the most representative sentences of the document as they are, and lists dates,
/// amounts and addresses found by pattern. It never writes a sentence of its own.
/// </summary>
public static partial class OfflineDigest
{
    private static readonly HashSet<string> StopWords = new(
        ("acaba ama ancak artık aslında az bazı belki ben beni benim bile bir biri birkaç birçok biz bize bizim bu buna bunda bundan bunlar bunu bunun burada çok çünkü da daha de defa değil diğer diye "
        + "dolayı eden ederek edilen eğer en fakat gibi göre hangi hatta hem hep her hiç için içinde ile ise işte kadar karşı kendi ki kim mi mu mü mı nasıl ne neden nedeniyle nerede niye o olan olarak "
        + "oldu olduğu olduğunu olması olur on ona ondan onlar onu onun oysa öyle pek sadece sanki siz son sonra şey şu tarafından tüm üzere üzerinde var ve veya ya yani yapılan yer yine yok zaten "
        + "the a an and or of to in on for is are was were be been by with as at from that this it its not but have has had will would can may their they we you he she his her which")
        .Split(' ').Select(TurkishText.Fold));

    public static string Create(string text, int sentenceCount = 6)
    {
        var sentences = SentencePattern().Matches(text.ReplaceLineEndings("\n").Replace('\t', ' ')).Select(m => WhiteSpace().Replace(m.Value, " ").Trim())
            .Where(s => s.Length is >= 30 and <= 500 && s.Count(char.IsLetter) > s.Length / 2).ToList();
        if (sentences.Count == 0) throw new DocuMindException("Belgede özetlenecek kadar metin yok.");

        var frequency = new Dictionary<string, int>();
        foreach (var w in sentences.SelectMany(Words)) frequency[w] = frequency.GetValueOrDefault(w) + 1;
        var top = Math.Max(1, frequency.Values.DefaultIfEmpty(1).Max());
        var chosen = sentences.Select((s, i) =>
            {
                var words = Words(s).ToList();
                var score = words.Count == 0 ? 0 : words.Sum(w => (double)frequency[w] / top) / Math.Pow(words.Count, 0.6);
                if (i == 0) score *= 1.4; // openings usually state the subject
                return (Sentence: s, Index: i, Score: score);
            })
            .DistinctBy(x => TurkishText.Fold(x.Sentence)).OrderByDescending(x => x.Score).Take(sentenceCount).OrderBy(x => x.Index);

        var sb = new StringBuilder("## Öne çıkan cümleler\n\n");
        foreach (var c in chosen) sb.Append("- ").AppendLine(Escape(c.Sentence));

        sb.AppendLine("\n## Sık geçen sözcükler\n");
        sb.AppendLine(string.Join(", ", frequency.Where(f => f.Value > 1).OrderByDescending(f => f.Value).ThenBy(f => f.Key).Take(12).Select(f => $"{Original(text, f.Key)} ({f.Value})").DefaultIfEmpty("Bulunamadı")));
        Section("Tarihler", DatePattern());
        Section("Tutarlar", MoneyPattern());
        Section("E-posta ve web adresleri", AddressPattern());
        return sb.ToString().TrimEnd();

        void Section(string title, Regex pattern)
        {
            var found = pattern.Matches(text).Select(m => m.Value.Trim().TrimEnd('.', ',')).Distinct().Take(15).ToList();
            if (found.Count == 0) return;
            sb.Append("\n## ").AppendLine(title).AppendLine();
            foreach (var f in found) sb.Append("- ").AppendLine(Escape(f));
        }
    }

    private static string Escape(string s) => s.Replace("*", "\\*").Replace("_", "\\_").Replace("<", "\\<");

    private static IEnumerable<string> Words(string s)
        => WordPattern().Matches(s).Select(m => TurkishText.Fold(m.Value)).Where(w => w.Length > 2 && !StopWords.Contains(w));

    /// <summary>Shows the word with its real Turkish spelling instead of the folded form.</summary>
    private static string Original(string text, string folded)
    {
        var at = TurkishText.Fold(text).IndexOf(folded, StringComparison.Ordinal);
        return at < 0 ? folded : text.Substring(at, folded.Length).ToLower(TurkishText.Culture);
    }

    [GeneratedRegex(@"[^.!?\n]+(?:\.(?=\d|\w)[^.!?\n]*)*[.!?]?")] private static partial Regex SentencePattern();
    [GeneratedRegex(@"\s+")] private static partial Regex WhiteSpace();
    [GeneratedRegex(@"\p{L}+")] private static partial Regex WordPattern();
    [GeneratedRegex(@"\b\d{1,2}[./]\d{1,2}[./]\d{4}\b|\b\d{4}-\d{2}-\d{2}\b|\b\d{1,2}\s+(?:Ocak|Şubat|Mart|Nisan|Mayıs|Haziran|Temmuz|Ağustos|Eylül|Ekim|Kasım|Aralık)(?:\s+\d{4})?\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DatePattern();
    [GeneratedRegex(@"(?:[₺$€]\s?\d[\d.,]*|\b\d[\d.,]*\s?(?:TL|₺|USD|EUR|dolar|avro|euro|milyon TL|bin TL)(?!\w))", RegexOptions.IgnoreCase)] private static partial Regex MoneyPattern();
    [GeneratedRegex(@"\b[\w.+-]+@[\w-]+\.[\w.]+\b|\bhttps?://[^\s)>\]]+", RegexOptions.IgnoreCase)] private static partial Regex AddressPattern();
}
