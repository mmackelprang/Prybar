using System.Text.RegularExpressions;

namespace Prybar.Specification.Facts;

/// <summary>
/// The pseudocode of one function of one program file, written twice. The machine code is the same, but a new version of the
/// engine script writes some of it in another way. This finds the lines that say the same as a quote, and accepts only what
/// the script changes: more arguments at the end of a call, other numbers of local variables, casts, comments, and
/// <c>FUN_</c> for <c>&amp;LAB_</c>. With any other difference, what an agent said about the lines does not have to be true any more.
/// </summary>
internal sealed partial class RewrittenCode
{
    /// <summary>So that no file can make the search slow. A real function needs a small part of it.</summary>
    private const int MaxSteps = 2_000_000;

    /// <param name="Text">The token.</param>
    /// <param name="Line">Its line.</param>
    /// <param name="Variable">The name of a local variable that the engine only counts, without its number; null for anything else.</param>
    private readonly record struct Piece(string Text, int Line, string? Variable);

    /// <summary>The code of a function without casts and comments.</summary>
    private sealed class Code
    {
        public Code(PseudocodeFile file)
        {
            File = file;
            var tokens = file.Tokens;
            var closing = Closing(tokens, t => t.Text, t => t.Kind == PseudoTokenKind.Sign);
            for (var i = 0; i < tokens.Count; i++)
            {
                var token = tokens[i];
                if (token.Text == "(" && closing.TryGetValue(i, out var close) && PseudocodeFile.IsCast(tokens, i, close))
                    i = close;
                else if (token.Text == "&" && i + 1 < tokens.Count && Label().IsMatch(tokens[i + 1].Text))
                    Pieces.Add(new Piece("FUN_" + tokens[++i].Text[4..], token.Line, null)); // Now it is known that this address is a function.
                else
                    Pieces.Add(new Piece(token.Text, token.Line, token.Kind == PseudoTokenKind.Word && Variable().Match(token.Text) is { Success: true } name ? name.Groups["type"].Value : null));
            }
            foreach (var (open, close) in Closing(Pieces, p => p.Text, _ => true))
                (Open[close], Close[open]) = (open, close);
            Body = Pieces.FindIndex(p => p.Text == "{");
        }

        public PseudocodeFile File { get; }
        public List<Piece> Pieces { get; } = [];

        /// <summary>For each closing bracket the opening one.</summary>
        public Dictionary<int, int> Open { get; } = [];
        public Dictionary<int, int> Close { get; } = [];

        /// <summary>Where the head of the function ends.</summary>
        private int Body { get; }

        /// <summary>Whether the arguments of a call end here.</summary>
        public bool EndsCall(int at) => Open.TryGetValue(at, out var open) && open > Body && Body >= 0
            && (Pieces[open - 1].Text == ")" || Name().IsMatch(Pieces[open - 1].Text) && !PseudocodeFile.IsKeyword(Pieces[open - 1].Text));

        /// <summary>Whether there is a text, a number or a call among these pieces, by which one line differs from another.</summary>
        public bool IsTelling(int start, int end) =>
            Enumerable.Range(start, end - start).Any(i => char.IsAsciiDigit(Pieces[i].Text[0]) || Pieces[i].Text[^1] is '"' or '\'' || EndsCall(i));

        /// <summary>The signs of a text have their quotes, so no text is taken for a bracket.</summary>
        private static Dictionary<int, int> Closing<T>(IReadOnlyList<T> all, Func<T, string> text, Func<T, bool> isSign)
        {
            var closing = new Dictionary<int, int>();
            var open = new Stack<int>();
            for (var i = 0; i < all.Count; i++)
            {
                if (!isSign(all[i]))
                    continue;
                if (text(all[i]) == "(")
                    open.Push(i);
                else if (text(all[i]) == ")" && open.TryPop(out var start))
                    closing[start] = i;
            }
            return closing;
        }
    }

    private readonly Code _before;
    private readonly Code _now;

    public RewrittenCode(PseudocodeFile before, PseudocodeFile now) => (_before, _now) = (new Code(before), new Code(now));

    /// <summary>The lines that say what these lines of the earlier code said; null when that is not certain.</summary>
    /// <param name="first">The first line.</param>
    /// <param name="count">The number of lines.</param>
    public (int First, int Last)? PlaceOf(int first, int count)
    {
        var start = _before.Pieces.FindIndex(p => p.Line >= first);
        var end = start < 0 ? -1 : _before.Pieces.FindIndex(start, p => p.Line >= first + count);
        end = end < 0 ? _before.Pieces.Count : end;
        if (start < 0 || start >= end)
            return null;
        // When the same lines stand in several places, their order tells which ones are meant, as long as none is missing.
        var steps = 0;
        if (PlacesIn(_before, start, end, ref steps) is not { } old || PlacesIn(_now, start, end, ref steps) is not { } later || old.Count != later.Count)
            return null;
        // A line such as "return;" says nothing about its place, so the same number of them proves nothing either.
        if (old.Count > 1 && count == 1 && !_before.IsTelling(start, end))
            return null;
        var place = old.FindIndex(p => p.First == first);
        return place < 0 || !_now.File.Says(later[place].First, later[place].Last) ? null : later[place];
    }

    /// <summary>All places that say the same as these pieces of the earlier code and are whole lines; null when the search takes too long.</summary>
    private List<(int First, int Last)>? PlacesIn(Code code, int start, int end, ref int steps)
    {
        var places = new List<(int, int)>();
        for (var at = 0; at < code.Pieces.Count; at++)
        {
            if (at > 0 && code.Pieces[at - 1].Line == code.Pieces[at].Line)
                continue;
            if (EndOf(code, at, start, end, ref steps) is { } last && (last + 1 == code.Pieces.Count || code.Pieces[last + 1].Line > code.Pieces[last].Line))
                places.Add((code.Pieces[at].Line, code.Pieces[last].Line));
            if (steps > MaxSteps)
                return null;
        }
        return places;
    }

    /// <summary>The last piece when the code from here says the same; null when it does not.</summary>
    private int? EndOf(Code code, int at, int start, int end, ref int steps)
    {
        // Each variable has to stay one variable, and two have to stay two.
        var (names, earlier) = (new Dictionary<string, string>(StringComparer.Ordinal), new Dictionary<string, string>(StringComparer.Ordinal));
        for (var i = start; i < end; i++, at++)
        {
            if (++steps > MaxSteps || at >= code.Pieces.Count)
                return null;
            var wanted = _before.Pieces[i];
            // The values of a text that the engine did not show before. All arguments that were there have to stand before them.
            if (wanted.Text == ")" && code.Pieces[at].Text != ")" && _before.EndsCall(i) && (code.Pieces[at].Text == "," || _before.Pieces[i - 1].Text == "("))
            {
                if (EndOfCallAround(code, at) is not { } close)
                    return null;
                at = close;
                continue;
            }
            var here = code.Pieces[at];
            if (wanted.Variable is null ? here.Text != wanted.Text : here.Variable != wanted.Variable || !IsSame(names, wanted.Text, here.Text) || !IsSame(earlier, here.Text, wanted.Text))
                return null;
        }
        return at - 1;

        static bool IsSame(Dictionary<string, string> known, string name, string other) => known.TryAdd(name, other) || known[name] == other;

        // The bracket that ends the arguments among which this piece stands.
        int? EndOfCallAround(Code code, int from)
        {
            for (var to = from; to < code.Pieces.Count; to++)
            {
                if (code.Close.TryGetValue(to, out var inner))
                    to = inner;
                else if (code.Pieces[to].Text == ")")
                    return code.EndsCall(to) ? to : null;
                else if (code.Pieces[to].Text is ";" or "{" or "}")
                    return null;
            }
            return null;
        }
    }

    [GeneratedRegex("^LAB_[0-9a-fA-F]+$", RegexOptions.CultureInvariant)]
    private static partial Regex Label();

    [GeneratedRegex(@"^[\w:~$@<]", RegexOptions.CultureInvariant)]
    private static partial Regex Name();

    /// <summary>Variables that the engine only counts. The letters before the number say the type, as in <c>iVar1</c>, <c>pCVar6</c> or <c>p_Var4</c>, so they have to stay. Those with a place on the stack keep their names.</summary>
    [GeneratedRegex("^(?<type>[pa]{0,12}[A-Za-z_]?Var)[0-9]+$", RegexOptions.CultureInvariant)]
    private static partial Regex Variable();
}
