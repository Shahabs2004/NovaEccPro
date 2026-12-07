namespace NovaCdr.Core.Data;

/// <summary>
/// Keyboards and old files mix the Arabic and Persian forms of the same letters. Text is stored and
/// searched in the Persian forms, so a name typed either way is found.
/// </summary>
public static class PersianText
{
    public static string Normalize(string? text)
    {
        if (string.IsNullOrEmpty(text)) return text ?? "";

        return text
            .Replace('\u064A', '\u06CC')   // ي Arabic yeh        -> ی Persian yeh
            .Replace('\u0649', '\u06CC')   // ى alef maksura      -> ی Persian yeh
            .Replace('\u0643', '\u06A9');  // ك Arabic kaf        -> ک Persian keheh
    }
}
