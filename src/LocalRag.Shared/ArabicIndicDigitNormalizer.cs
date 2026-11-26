namespace LocalRag.Shared;

public static class ArabicIndicDigitNormalizer
{
    public static string ToAscii(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var characters = value.ToCharArray();
        var changed = false;
        for (var index = 0; index < characters.Length; index++)
        {
            if (characters[index] is >= '\u0660' and <= '\u0669')
            {
                characters[index] = (char)('0' + characters[index] - '\u0660');
                changed = true;
            }
            else if (characters[index] is >= '\u06F0' and <= '\u06F9')
            {
                characters[index] = (char)('0' + characters[index] - '\u06F0');
                changed = true;
            }
        }

        return changed ? new string(characters) : value;
    }
}
