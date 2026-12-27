using System.Buffers;
using System.Text;
using Prybar.Export.Generators;

namespace Prybar.Specification;

/// <summary>
/// Finds known passwords as whole words inside longer texts, as in <c>"/user:panel /password:swordfish"</c>. Passwords that
/// could be a part of an ordinary text are left out: they are only hidden where a text is the password and nothing else.
/// </summary>
internal sealed class PasswordWords
{
    private const int MinLength = 6;

    /// <summary>With letters and digits, a word is seldom an ordinary one.</summary>
    private const int MinMixed = 4;

    /// <summary>A word of small letters only can be the name of something in the program.</summary>
    private const int MinLetters = 8;
    private const int MaxLength = 100;

    private readonly HashSet<string> _words;
    private readonly int[] _lengths;
    private readonly SearchValues<string>? _search;

    /// <param name="passwords">Each as <see cref="PasswordTexts.Key"/>.</param>
    public PasswordWords(IEnumerable<string> passwords)
    {
        _words = passwords.Select(p => p.Trim('_')).Where(IsUnusual).ToHashSet(StringComparer.Ordinal);
        _lengths = [.. _words.Select(w => w.Length).Distinct().OrderDescending()];
        _search = _words.Count == 0 ? null : SearchValues.Create([.. _words], StringComparison.Ordinal);
    }

    private static bool IsUnusual(string word)
    {
        // "password" is a word of many texts, "password2" is not.
        if (word.Length is < MinMixed or > MaxLength || (word.Any(char.IsAsciiDigit) ? SecretRedactor.IsPlaceholder(word) : SecretRedactor.IsNoPassword(word)))
            return false;
        var (letters, digits) = (word.Count(char.IsLetter), word.Count(char.IsDigit));
        if (letters + digits == 0)
            return false;
        // "valve", "Valve" and "VALVE" are ordinary, "vALve" is not.
        var isOrdinary = letters == word.Length && (!word.AsSpan(1).ContainsAnyExceptInRange('a', 'z') || !word.AsSpan().ContainsAnyExceptInRange('A', 'Z'));
        return word.Length >= (letters > 0 && digits > 0 ? MinMixed : isOrdinary ? MinLetters : MinLength);
    }

    /// <summary>Where they are in the text, in order.</summary>
    public IReadOnlyList<(int Start, int End)> In(string text)
    {
        if (_search is null)
            return [];
        var key = PasswordTexts.Key(text);
        var found = new List<(int, int)>();
        var at = 0;
        while (at < key.Length && key.AsSpan(at).IndexOfAny(_search) is >= 0 and var next)
        {
            var start = at + next;
            at = start + 1;
            if (start > 0 && char.IsLetterOrDigit(key[start - 1]) && char.IsLetterOrDigit(key[start]))
                continue;
            foreach (var length in _lengths)
            {
                var end = start + length;
                if (end > key.Length || end < key.Length && char.IsLetterOrDigit(key[end]) && char.IsLetterOrDigit(key[end - 1]) || !_words.Contains(key[start..end]))
                    continue;
                found.Add((start, end));
                at = end;
                break;
            }
        }
        return found;
    }

    /// <summary>The text with the mark in place of each.</summary>
    public string Hide(string text, string mark)
    {
        var found = In(text);
        if (found.Count == 0)
            return text;
        var result = new StringBuilder(text.Length);
        var done = 0;
        foreach (var (start, end) in found)
        {
            result.Append(text, done, start - done).Append(mark);
            done = end;
        }
        return result.Append(text, done, text.Length - done).ToString();
    }
}
