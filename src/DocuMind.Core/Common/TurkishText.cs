using System.Globalization;

namespace DocuMind.Core.Common;

public static class TurkishText
{
    public static readonly CultureInfo Culture = CultureInfo.GetCultureInfo("tr-TR");

    /// <summary>
    /// One-to-one folding for searching: İ, I, ı and i all match each other, everything else is lower-cased.
    /// The length never changes, so match positions stay valid in the original text.
    /// </summary>
    public static string Fold(string s) => string.Create(s.Length, s, (span, src) =>
    {
        for (var i = 0; i < span.Length; i++)
            span[i] = src[i] switch
            {
                'İ' or 'I' or 'ı' => 'i',
                '\u00A0' or '\t' => ' ',
                var c => char.ToLowerInvariant(c)
            };
    });

    public static bool Contains(string text, string query) => Fold(text).Contains(Fold(query), StringComparison.Ordinal);
}
