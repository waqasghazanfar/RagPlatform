namespace LocalRag.Shared;

/// <summary>
/// Classifies text as English (Latin script), Urdu or Arabic from its letters, for the
/// HTML <c>lang</c> attribute (font and line-height selection). Arabic-script text is
/// Urdu when it contains Urdu-specific letters. This is a display and diagnostics hint
/// only (ML-D3): it must never be used for authorization.
/// </summary>
public static class ScriptLanguageDetector
{
    // Letters only Urdu uses (ٹ ڈ ڑ ں ے ہ ھ and the Urdu full stop). ی ک گ پ چ are excluded: they also
    // occur in Persian and in model-written Arabic, so one of them must not turn Arabic text into Urdu.
    private static readonly HashSet<char> UrduLetters =
    [
        '\u0679', '\u0688', '\u0691', '\u06BA', '\u06D2', '\u06C1', '\u06BE', '\u06D4',
    ];

    /// <summary>Returns <c>en</c>, <c>ur</c> or <c>ar</c> for the majority script, or <c>null</c> when the text has no letters.</summary>
    public static string? Detect(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        var latin = 0;
        var arabicScript = 0;
        var urdu = false;
        foreach (var c in text)
        {
            if (IsArabicScript(c))
            {
                arabicScript++;
                urdu |= UrduLetters.Contains(c);
            }
            else if (c is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '\u00C0' and <= '\u024F')
            {
                latin++;
            }
        }

        if (latin == 0 && arabicScript == 0)
        {
            return null;
        }

        if (arabicScript <= latin)
        {
            return "en";
        }

        return urdu ? "ur" : "ar";
    }

    private static bool IsArabicScript(char c) =>
        c is >= '\u0600' and <= '\u06FF'
            or >= '\u0750' and <= '\u077F'
            or >= '\u08A0' and <= '\u08FF'
            or >= '\uFB50' and <= '\uFDFF'
            or >= '\uFE70' and <= '\uFEFF';
}
