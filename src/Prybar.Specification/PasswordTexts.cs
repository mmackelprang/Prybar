using System.Text;
using System.Text.RegularExpressions;
using Prybar.Core.Models;
using Prybar.Export.Generators;
using Prybar.Native.Zword;
using Prybar.Specification.Facts;

namespace Prybar.Specification;

/// <summary>
/// Finds the texts in pseudocode that only their place in a call shows to be passwords, as in
/// <c>InternetConnectA(h, "server", 21, "user", "password", 1, 0, 0)</c>. The redactor knows secrets by their form and by
/// the names around them, and here is neither.
/// </summary>
internal static partial class PasswordTexts
{
    /// <summary>Makes a function around the code, so that calls are found also where its own beginning is unusual.</summary>
    private const string Before = "\nf()\n{\n";

    /// <summary>Closes the calls in which the pseudocode was cut off.</summary>
    private static readonly string After = "\n" + new string(')', 64);

    /// <param name="Places">Where they are in the program.</param>
    /// <param name="Texts">What they say, each as <see cref="Key"/>.</param>
    /// <param name="NamesHere">The addresses, as they stand in the code, of texts that only help to make or choose a password. They are ordinary words, so they are hidden in this function alone.</param>
    public sealed record Found(IReadOnlyList<(ulong Address, ulong End)> Places, IReadOnlyList<string> Texts, IReadOnlySet<string> NamesHere);

    private static readonly Found None = new([], [], new HashSet<string>());

    /// <summary>For comparing. Where the program file is missing, only the name that Ghidra gave to a text is known, and it has no spaces.</summary>
    public static string Key(string text) => text.Replace(' ', '_');

    /// <param name="pseudocode">The pseudocode of one function.</param>
    /// <param name="texts">The texts behind the addresses in it.</param>
    /// <param name="printed">The texts that zword printed in it.</param>
    public static Found In(string pseudocode, IReadOnlyList<PseudocodeCopies.TextAt> texts, IReadOnlyList<ZwordText> printed)
    {
        if (!HasCall(pseudocode))
            return None;
        var file = Parse(pseudocode);
        var (byName, byAddress, printedAt) = (texts.ToLookup(t => t.Name, StringComparer.Ordinal), texts.ToLookup(t => t.Address), printed.Distinct().ToLookup(t => t.Address));
        var places = new List<(ulong, ulong)>();
        var found = new List<string>();
        var here = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (first, last, role) in PartsOf(file).Where(p => p.Role != Role.None))
        {
            var token = file.Tokens[first];
            if (!PseudocodeFile.IsLiteral(token))
            {
                if (role == Role.Beside)
                {
                    if (byName.Contains(token.Text))
                        here.Add(token.Text);
                    continue;
                }
                foreach (var text in byName[token.Text])
                    AddPlace(text.Address, text.End, text.Text);
                continue;
            }
            var end = file.Tokens[last].End;
            if (AddressBehind().Match(file.Text.Substring(end, Math.Min(40, file.Text.Length - end))) is { Success: true } match && ZwordSweepParser.TryParseAddress(match.Groups["address"].Value, out var address))
            {
                if (role == Role.Beside)
                {
                    here.UnionWith(byAddress[address].Select(t => t.Name));
                    continue;
                }
                foreach (var text in printedAt[address])
                    places.Add((text.Address, text.End));
                foreach (var text in byAddress[address]) // The whole one, when zword cut it.
                    found.Add(Key(text.Text));
            }
            if (role == Role.Password && TextOf(file, first, last) is var said && !string.IsNullOrWhiteSpace(said))
                found.Add(Key(said));
        }
        return new Found(places, found, here);

        void AddPlace(ulong start, ulong end, string text)
        {
            places.Add((start, end));
            if (!string.IsNullOrWhiteSpace(text))
                found.Add(Key(text));
        }
    }

    /// <summary>The pseudocode with the mark in place of each literal in the argument for a password, of each that says the same as a password, and of a password inside a longer one.</summary>
    /// <param name="pseudocode">The pseudocode of one function.</param>
    /// <param name="passwords">The texts found in all functions.</param>
    /// <param name="words">The same ones, for finding them inside longer texts.</param>
    /// <param name="mark">What stands there instead.</param>
    public static string Hide(string pseudocode, IReadOnlySet<string> passwords, PasswordWords words, string mark)
    {
        if (passwords.Count == 0 && !HasCall(pseudocode))
            return pseudocode;
        var file = Parse(pseudocode);
        var result = new StringBuilder(pseudocode.Length);
        var done = Before.Length;
        foreach (var (first, last, role) in PartsOf(file))
        {
            if (!PseudocodeFile.IsLiteral(file.Tokens[first]) || TextOf(file, first, last) is not { } text || string.IsNullOrWhiteSpace(text))
                continue;
            var isWhole = role != Role.None || passwords.Contains(Key(text));
            if (!isWhole && words.In(text) is var inside)
            {
                if (inside.Count == 0)
                    continue;
                // In a part of the code that holds as many of them, only they are hidden. One can also be written with escapes, or in two literals.
                var places = Enumerable.Range(first, last - first + 1).Select(i => PseudocodeFile.InsideOf(file.Tokens[i]))
                    .SelectMany(p => words.In(Escape().Replace(file.Text[p.Start..p.End], m => new string('\\', m.Length))).Select(w => (Start: p.Start + w.Start, End: p.Start + w.End))).ToList();
                if (places.Count == inside.Count)
                {
                    places.ForEach(p => HidePart(p.Start, p.End));
                    continue;
                }
            }
            for (var i = first; i <= last; i++)
            {
                var (start, end) = PseudocodeFile.InsideOf(file.Tokens[i]);
                HidePart(start, end);
            }
        }
        return result.Append(file.Text, done, file.Text.Length - After.Length - done).ToString();

        void HidePart(int start, int end)
        {
            result.Append(file.Text, done, start - done).Append(mark);
            done = end;
        }
    }

    [GeneratedRegex(@"\\(?:x[0-9A-Fa-f]{1,4}|[0-7]{1,3}|.)", RegexOptions.CultureInvariant | RegexOptions.Singleline)]
    private static partial Regex Escape();

    private static bool HasCall(string pseudocode) => WindowsCalls.TakePasswords.Any(n => pseudocode.Contains(n, StringComparison.Ordinal));

    private static PseudocodeFile Parse(string pseudocode) => PseudocodeFile.Parse(new EvidenceFile("", "", "", "", "", []), Before + pseudocode + After);

    private static string TextOf(PseudocodeFile file, int first, int last) => string.Concat(Enumerable.Range(first, last - first + 1).Select(i => PseudocodeFile.Decode(file.Tokens[i])));

    /// <summary>All tokens but casts, with literals that follow each other as one, and what they are to a password.</summary>
    private static IEnumerable<(int First, int Last, Role Role)> PartsOf(PseudocodeFile file)
    {
        var tokens = file.Tokens;
        // One call can be in the argument of another one, and then the outer part covers it.
        var arguments = file.Calls.SelectMany(c => WindowsCalls.PasswordsOf(c.Name, i => i < c.Arguments.Count ? string.Concat(c.Arguments[i].Select(t => t.Text)) : "").Where(i => i < c.Arguments.Count && c.Arguments[i].Count > 0)
            .Select(i => (c.Arguments[i][0].Start, c.Arguments[i][^1].End, CanBeOther: WindowsCalls.CanBeOther(c.Name)))).Order().ToList();
        var closing = arguments.Count > 0 ? ClosingOf(tokens) : [];
        var (next, upTo, canBeOther) = (0, 0, false);
        var (outer, level) = (new Stack<Level>(), new Level());
        for (var i = 0; i < tokens.Count; i++)
        {
            for (; next < arguments.Count && arguments[next].Start <= tokens[i].Start; next++)
            {
                if (tokens[i].Start >= upTo)
                {
                    outer.Clear();
                    canBeOther = false;
                }
                upTo = Math.Max(upTo, arguments[next].End);
                canBeOther |= arguments[next].CanBeOther;
                level = new Level(IsArgument: true, CanBeValue: true, IsAtStart: true);
            }
            var first = i;
            while (PseudocodeFile.IsLiteral(tokens[i]) && i + 1 < tokens.Count && PseudocodeFile.IsLiteral(tokens[i + 1]))
                i++;
            if (tokens[first].Start >= upTo)
            {
                yield return (first, i, Role.None);
                continue;
            }
            if (tokens[i].Kind != PseudoTokenKind.Sign)
            {
                yield return (first, i, IsValue(i + 1) && !canBeOther ? Role.Password : Role.Beside);
                level = level with { IsAtStart = false };
                continue;
            }
            switch (tokens[i].Text)
            {
                case "(" when level.IsAtStart && closing[i] > i && PseudocodeFile.IsCast(tokens, i, closing[i]):
                    i = closing[i];
                    break;
                case "(" or "[":
                    outer.Push(level);
                    level = new Level(IsArgument: false, CanBeValue: tokens[i].Text == "(" && closing[i] > i && IsValue(closing[i] + 1), IsAtStart: true);
                    break;
                case ")" or "]":
                    if (outer.TryPop(out var before))
                        level = before with { IsAtStart = false };
                    break;
                case "," when level.IsArgument:
                    level = new Level();
                    break;
                case "?" or ":" or "=" or ",":
                    level = level with { IsAtStart = true };
                    break;
                case "&": // The address of what follows, or an operator, and then no value began here.
                    break;
                default:
                    level = level with { IsAtStart = false };
                    break;
            }
        }

        // It is one when nothing but casts stands before it, and nothing behind it makes another value of it. A number that is added leaves the end of the text.
        bool IsValue(int behind) => level is { CanBeValue: true, IsAtStart: true }
            && (behind >= tokens.Count || tokens[behind] is { Kind: PseudoTokenKind.Sign, Text: ")" or ":" or "+" } || level.IsArgument && tokens[behind].Text == ",");
    }

    /// <summary>For each opening bracket the place of its closing one, and 0 where there is none.</summary>
    private static int[] ClosingOf(IReadOnlyList<PseudoToken> tokens)
    {
        var closing = new int[tokens.Count];
        var open = new Stack<int>();
        for (var i = 0; i < tokens.Count; i++)
        {
            if (tokens[i] is { Kind: PseudoTokenKind.Sign, Text: "(" or "[" })
                open.Push(i);
            else if (tokens[i] is { Kind: PseudoTokenKind.Sign, Text: ")" or "]" } && open.TryPop(out var start))
                closing[start] = i;
        }
        return closing;
    }

    /// <summary>What a part of the code is to a password.</summary>
    private enum Role
    {
        None,

        /// <summary>It is in the argument, but another value is made or chosen with it, as in <c>ReadSetting("Login")</c>.</summary>
        Beside,

        /// <summary>It is the whole argument, or a branch of <c>?:</c>.</summary>
        Password,
    }

    /// <summary>The part of an argument between two brackets.</summary>
    /// <param name="IsArgument">It is the argument itself, so a comma ends it.</param>
    /// <param name="CanBeValue">What it gives is what the argument gives.</param>
    /// <param name="IsAtStart">Only casts were read since a value can begin.</param>
    private readonly record struct Level(bool IsArgument, bool CanBeValue, bool IsAtStart);

    [GeneratedRegex(@"^ /\* (?<address>0x[0-9a-f]+)", RegexOptions.CultureInvariant)]
    private static partial Regex AddressBehind();
}
