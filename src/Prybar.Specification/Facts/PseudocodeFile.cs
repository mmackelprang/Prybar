using System.Text.RegularExpressions;
using Prybar.Core.Models;
using Prybar.Core.Utilities;
using Prybar.Native;

namespace Prybar.Specification.Facts;

internal enum PseudoTokenKind
{
    /// <summary>A keyword or a name with everything that belongs to it, such as <c>std::vector&lt;int&gt;::~vector</c>.</summary>
    Word,
    Number,

    /// <summary>A text or a character with its quotes and what stands before them, as in <c>L"ready\n"</c>. Its escapes are not decoded.</summary>
    Text,
    Sign,
}

/// <param name="Text">As it stands in the file, but a name that goes on in the next line is without the break.</param>
/// <param name="Kind">What it is.</param>
/// <param name="Line">Where it begins, counted from 1 in the whole file.</param>
/// <param name="Start">Its first character in the text of the file.</param>
/// <param name="End">The first character behind it.</param>
internal readonly record struct PseudoToken(string Text, PseudoTokenKind Kind, int Line, int Start, int End);

/// <param name="Name">The whole name as in the code. A call through a pointer has none and is not listed.</param>
/// <param name="Arguments">The tokens of each argument. They hold those of the calls inside it.</param>
/// <param name="Line">Of the name.</param>
internal sealed record PseudoCall(string Name, IReadOnlyList<IReadOnlyList<PseudoToken>> Arguments, int Line)
{
    /// <summary>The first character of the name in the text of the file.</summary>
    public int Start { get; init; }

    /// <summary>The first character behind the closing bracket. A comment about the arguments stands before it.</summary>
    public int End { get; init; }
}

/// <summary>
/// The pseudocode of one function, as <see cref="PseudocodeCopies"/> writes it. It is not C that a compiler would take, and the
/// program that it was made from can be hostile, so it is only split into words and signs. Nothing here goes back in the
/// text or calls itself, whatever the file holds.
/// </summary>
internal sealed partial class PseudocodeFile
{
    private const string HeadStart = "// ";
    private static readonly string[] Attributes = ["__attribute__", "__declspec", "__asm__", "__asm"];
    private static readonly HashSet<string> Keywords = new(["if", "else", "while", "do", "for", "switch", "case", "default", "return", "goto", "break", "continue", "sizeof", "try", "catch", "throw", .. Attributes], StringComparer.Ordinal);
    private static readonly HashSet<string> Assignments = new(["=", "+=", "-=", "*=", "/=", "%=", "&=", "|=", "^=", "<<=", ">>=", "++", "--"], StringComparer.Ordinal);

    private readonly Dictionary<string, string> _head = new(StringComparer.Ordinal);
    private readonly int _start;
    private QuotedText? _lines;
    private IReadOnlyList<PseudoToken>? _tokens;
    private Structure? _structure;
    private IReadOnlyDictionary<string, string>? _shortTexts;

    private PseudocodeFile(EvidenceFile file, string text)
    {
        (Evidence, Text) = (file, text);
        var (line, start) = (1, 0);
        while (text.AsSpan(start).StartsWith(HeadStart, StringComparison.Ordinal))
        {
            var end = EndOfLine(text, start);
            var value = text[(start + HeadStart.Length)..end];
            if (value.IndexOf(": ", StringComparison.Ordinal) is > 0 and var at)
                _head.TryAdd(value[..at], value[(at + 2)..]);
            (line, start) = (line + 1, Math.Min(end + 1, text.Length));
        }
        // Only the first empty line ends the head. Pseudocode can begin with one of its own.
        if (start > 0 && start < text.Length && text[start] == '\n')
            (line, start) = (line + 1, start + 1);
        (FirstCodeLine, _start) = (line, start);
    }

    public EvidenceFile Evidence { get; }
    public string Text { get; }

    /// <summary>The name in the head, with its class. It is the subject of every fact from here.</summary>
    public string Function => _head.GetValueOrDefault("function", "");

    /// <summary>With its parameters, so it tells functions with one name apart; null when it is not known.</summary>
    public string? Signature => _head.GetValueOrDefault("signature");

    /// <summary>
    /// The engine made the name from the address, so it is another one in the next build. Heads that an earlier Prybar wrote
    /// do not say so for every such name.
    /// </summary>
    public bool IsGeneratedName => _head.GetValueOrDefault("name") == PseudocodeCopies.MadeUpName || EngineNames.IsMadeUp(Function, _head.GetValueOrDefault("address"));

    public CodeOrigin Origin => _head.GetValueOrDefault("origin") switch { "own" => CodeOrigin.Own, PseudocodeCopies.LibraryOrigin => CodeOrigin.Library, PseudocodeCopies.StartOrigin when !IsGeneratedName => CodeOrigin.Library, _ => CodeOrigin.Unknown };

    /// <summary>Whether it is only here because the C library starts the program with it. An earlier Prybar did not copy it.</summary>
    public bool IsStart => _head.GetValueOrDefault("origin") == PseudocodeCopies.StartOrigin && !IsGeneratedName;

    /// <summary>
    /// Whether it starts the program like that, but the engine did not recognize it. An earlier Prybar copied it as one of
    /// unknown origin, and it still counts as one, so that its facts keep their ids.
    /// </summary>
    public bool IsUnnamedStart => _head.GetValueOrDefault("origin") == PseudocodeCopies.StartOrigin && IsGeneratedName;

    public bool HasNameFromDebugFile => _head.GetValueOrDefault("name") == PseudocodeCopies.NameFromDebugFile;

    /// <summary>The engine that wrote the pseudocode; null when it is not known.</summary>
    public string? Engine => _head.GetValueOrDefault("engine")?.Split(", ")[0];

    /// <summary>Where the function begins, as <c>0x00401A20</c>; null when it is not known.</summary>
    public string? Address => _head.GetValueOrDefault("address");

    /// <summary>The names of the functions that it calls, and of those that call it, from the head. A long list is cut there.</summary>
    public IEnumerable<string> HeadCalls => ListIn("calls");

    /// <inheritdoc cref="HeadCalls"/>
    public IEnumerable<string> HeadCallers => ListIn("called by").Select(c => c.StartsWith(PseudocodeCopies.HandedOverBy, StringComparison.Ordinal) ? c[PseudocodeCopies.HandedOverBy.Length..] : c).Distinct(StringComparer.Ordinal);

    /// <summary>Whether only an address that another function hands over leads to it. An earlier Prybar did not know that it is a function.</summary>
    public bool IsHandedOver => _head.ContainsKey(PseudocodeCopies.FoundThrough) || ListIn("called by").Any(c => c.StartsWith(PseudocodeCopies.HandedOverBy, StringComparison.Ordinal));

    private string[] ListIn(string label) => _head.GetValueOrDefault(label)?.Split(", ") ?? [];

    /// <summary>The engine says anything else than that this is all of the function.</summary>
    public bool IsPartial => _head.GetValueOrDefault("engine")?.EndsWith(", " + PseudocodeCopies.Complete, StringComparison.Ordinal) != true;

    /// <summary>
    /// The whole text behind an address, from the head. Null when nothing is known about it, or when it was cut.
    /// </summary>
    /// <param name="token">The address as it stands in the code, without <c>&amp;</c>.</param>
    public string? TextAt(string token) =>
        _head.GetValueOrDefault("text at " + token) is ['"', .. var inside, '"'] ? CStringEscapes.Decode(inside) : null;

    /// <summary>
    /// The texts of 1 to 3 characters that can lie behind addresses in the code, by their names. An earlier Prybar did not
    /// write them. They can be numbers, so only a comparison uses them.
    /// </summary>
    public IReadOnlyDictionary<string, string> ShortTexts => _shortTexts ??= PseudocodeCopies.ShortTextsOf(Gaps());

    /// <summary>The line below the empty one that ends the head.</summary>
    public int FirstCodeLine { get; }

    /// <summary>The code without the head and comments. A line that is hidden as a whole is one word.</summary>
    public IReadOnlyList<PseudoToken> Tokens => _tokens ??= new Reader(this).Read();

    /// <summary>The calls in the body of the function that have a name and an end, in the order of their names in the text.</summary>
    public IReadOnlyList<PseudoCall> Calls => (_structure ??= Structure.Of(Tokens)).Calls;

    /// <summary>Whether it is a text, and not a character.</summary>
    public static bool IsLiteral(PseudoToken token) => token.Kind == PseudoTokenKind.Text && token.Text[^1] != '\'' && token.Text[token.Text.AsSpan().IndexOfAny('"', '\'')] == '"';

    /// <summary>Where the text of a literal begins and ends in the file, without its quotes. The last one is missing when the code was cut off there.</summary>
    public static (int Start, int End) InsideOf(PseudoToken literal)
    {
        var open = literal.Text.IndexOf('"', StringComparison.Ordinal);
        return (literal.Start + open + 1, IsWhole(literal) ? literal.End - 1 : literal.End);
    }

    /// <summary>Whether the literal has its last quote.</summary>
    public static bool IsWhole(PseudoToken literal) => literal.Text[^1] == '"' && literal.Text.Length > literal.Text.IndexOf('"', StringComparison.Ordinal) + 1;

    /// <summary>The address of a literal of which zword only shows the beginning; null for any other one. Its whole text can be in the head.</summary>
    public string? CutAt(PseudoToken literal) =>
        CutByZword().Match(Text.Substring(literal.End, Math.Min(Text.Length - literal.End, 80))) is { Success: true } cut ? cut.Groups["address"].Value : null;

    [GeneratedRegex(@"^ /\* (?<address>0x[0-9a-f]+), truncated, ", RegexOptions.CultureInvariant)]
    private static partial Regex CutByZword();

    /// <summary>The text that a literal stands for.</summary>
    public static string Decode(PseudoToken literal)
    {
        var (start, end) = InsideOf(literal);
        var inside = literal.Text[(start - literal.Start)..(end - literal.Start)];
        return CStringEscapes.Decode(literal.Text[0] == 'L' ? WideEscape().Replace(inside, m => m.Groups["digits"].Success ? "\\u" + m.Groups["digits"].Value : m.Value) : inside);
    }

    /// <summary>In a wide text, Ghidra writes four digits. The other escapes are here so that a backslash before them is seen as one.</summary>
    [GeneratedRegex(@"\\(?:x(?<digits>[0-9A-Fa-f]{4})|.)", RegexOptions.CultureInvariant)]
    private static partial Regex WideEscape();

    public static bool IsKeyword(string word) => Keywords.Contains(word);

    /// <summary>Whether brackets hold the type for the value behind them, and not a value of their own.</summary>
    /// <param name="tokens">Tokens of the code.</param>
    /// <param name="open">The place of the opening bracket.</param>
    /// <param name="close">The place of the closing one.</param>
    public static bool IsCast(IReadOnlyList<PseudoToken> tokens, int open, int close)
    {
        var at = open + 1;
        var isType = false; // Two words side by side are no value, and neither is a sign without anything behind it.
        while (at < close && (tokens[at].Kind == PseudoTokenKind.Word || tokens[at].Text == "::"))
        {
            isType |= at > open + 1 && tokens[at].Kind == PseudoTokenKind.Word && tokens[at - 1].Kind == PseudoTokenKind.Word;
            at++;
        }
        if (at == open + 1 || close + 1 >= tokens.Count)
            return false;
        for (; at < close; at++)
        {
            if (tokens[at] is not { Kind: PseudoTokenKind.Sign, Text: "*" or "&" })
                return false;
            isType = true;
        }
        var next = tokens[close + 1];
        if (next.Kind != PseudoTokenKind.Sign)
            return true;
        // Behind a value, one of these signs would go on with it, and behind a pointer to a function a bracket calls it.
        // Both engines write a cast directly before its value.
        return next.Text is "(" or "&" or "*" or "-" && next.Start == tokens[close].End
            && (isType || close == open + 2 && TypeName().IsMatch(tokens[open + 1].Text) && !IsFromAddress().IsMatch(tokens[open + 1].Text));
    }

    /// <summary>The types that both engines write into casts. A variable has another form.</summary>
    [GeneratedRegex(@"^(?:[A-Z][A-Z0-9_]*|\w+_t|undefined[0-9]?|u?(?:int|long|short|char|longlong)[0-9]*|byte|bool|float|double|size_t)\z", RegexOptions.CultureInvariant)]
    private static partial Regex TypeName();

    /// <summary>A name made from an address, such as <c>DAT_00403000</c>.</summary>
    [GeneratedRegex(@"_[0-9A-Fa-f]{5,16}\z", RegexOptions.CultureInvariant)]
    private static partial Regex IsFromAddress();

    /// <summary>What stands between the tokens, comments among it.</summary>
    public IEnumerable<string> Gaps()
    {
        var at = _start;
        foreach (var token in Tokens)
        {
            if (token.Start > at + 1)
                yield return Text[at..token.Start];
            at = token.End;
        }
        yield return Text[at..];
    }

    public static PseudocodeFile Parse(EvidenceFile file, string text)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(text);
        return new PseudocodeFile(file, text);
    }

    /// <summary>Whether a file of the evidence is pseudocode. The list of functions beside it is not.</summary>
    public static bool IsOne(string file) => file.StartsWith(EvidenceCopies.PseudocodeFolder, StringComparison.Ordinal) && file.EndsWith(".c", StringComparison.Ordinal);

    /// <summary>The lines at which the quote begins and is whole lines.</summary>
    /// <param name="quote">Its lines, without the space around each.</param>
    public IEnumerable<int> LinesWith(string[] quote)
    {
        if (!Text.Contains(quote[0], StringComparison.Ordinal))
            return [];
        _lines ??= new QuotedText(Evidence, Text, null);
        return _lines.LinesWith(quote, 1, _lines.LineCount).Where(l => IsLine(l, quote[0]) && IsLine(l + quote.Length - 1, quote[^1]));

        bool IsLine(int line, string part) => _lines.LineText(line).AsSpan().Trim().SequenceEqual(part);
    }

    /// <summary>Whether these lines say something, and neither the first nor the last one is only a piece of a statement.</summary>
    public bool Says(int first, int last)
    {
        if (!HoldsStatement(first, last))
            return false;
        var all = _structure!.All;
        var (begin, end) = (FirstFrom(all, first), FirstFrom(all, last + 1));
        return !(begin > 0 && all[begin - 1].Last >= first) && !(end > 0 && all[end - 1].Last > last);
    }

    /// <summary>Whether these lines hold a whole statement, condition or case, or a signature with parameters, whatever stands beside it.</summary>
    public bool HoldsStatement(int first, int last)
    {
        // They follow each other, so the first one that begins here is also the first one that ends.
        var statements = (_structure ??= Structure.Of(Tokens)).Statements;
        var next = FirstFrom(statements, first);
        return next < statements.Count && statements[next].Last <= last;
    }

    /// <summary>The place of the first one that begins in this line or below it.</summary>
    private static int FirstFrom(IReadOnlyList<(int First, int Last)> places, int line)
    {
        var (low, high) = (0, places.Count);
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (places[middle].First < line)
                low = middle + 1;
            else
                high = middle;
        }
        return low;
    }

    private static int EndOfLine(string text, int at) => text.IndexOf('\n', at) is >= 0 and var end ? end : text.Length;

    private static bool IsWord(char c) => char.IsLetterOrDigit(c) || c is '_' or '$' or '@';

    // ── Tokens ───────────────────────────────────────────────────────────────

    /// <summary>Splits the text from its start to its end, once.</summary>
    private sealed class Reader(PseudocodeFile file)
    {
        // The longest first.
        private static readonly string[] Signs = ["<<=", ">>=", "...", "->*", "->", "++", "--", "<<", ">>", "<=", ">=", "==", "!=", "&&", "||", "+=", "-=", "*=", "/=", "%=", "&=", "|=", "^=", "::"];
        private static readonly string[] Operators = ["()", "[]", "<=>", .. Signs.Where(s => s is not ("..." or "::"))];

        /// <summary>Half of all tokens are one sign, and there is no need for a new text for each.</summary>
        private static readonly string[] OneSign = [.. Enumerable.Range(0, 128).Select(c => ((char)c).ToString())];

        /// <summary>What Ghidra writes for a namespace without a name.</summary>
        private const string Anonymous = "(anonymous_namespace)";

        /// <summary>The longest text that Ghidra puts into a name, with some room, and its address.</summary>
        private const int MaxLabel = 100;

        private readonly string _text = file.Text;
        private readonly HashSet<int> _changed = [.. file.Evidence.ChangedLines];
        private readonly Dictionary<int, int> _templates = TemplatesIn(file.Text, file._start);
        private Match? _address;
        private int _noQuoteUpTo;

        // Only for "~": the first word of the statement so far with the number of its tokens, and what stands before each open bracket.
        private readonly Stack<string> _open = new();
        private string _first = "";
        private int _count;
        private bool _isPlaceOfName = true;

        public List<PseudoToken> Read()
        {
            var tokens = new List<PseudoToken>();
            var (at, line, isLineStart) = (file._start, file.FirstCodeLine, true);
            while (at < _text.Length)
            {
                var c = _text[at];
                if (c == '\n')
                {
                    (at, line, isLineStart) = (at + 1, line + 1, true);
                    continue;
                }
                if (char.IsWhiteSpace(c))
                {
                    at++;
                    continue;
                }
                if (Has(at, "//"))
                {
                    at = EndOfLine(_text, at);
                    continue;
                }
                if (Has(at, "/*"))
                {
                    var close = _text.IndexOf("*/", at + 2, StringComparison.Ordinal);
                    var after = close < 0 ? _text.Length : close + 2;
                    line += _text.AsSpan(at, after - at).Count('\n');
                    at = after;
                    continue;
                }
                var (kind, end) = isLineStart && HiddenLineAt(at, line) is { } hidden ? (PseudoTokenKind.Word, hidden) : NextAt(at);
                var text = end - at == 1 && _text[at] < 128 ? OneSign[_text[at]] : _text[at..end];
                var breaks = kind == PseudoTokenKind.Word ? text.AsSpan().Count('\n') : 0;
                if (breaks > 0)
                    text = string.Concat(text.Where(t => !char.IsWhiteSpace(t)));
                tokens.Add(new PseudoToken(text, kind, line, at, end));
                (at, line, isLineStart) = (end, line + breaks, false);
                Follow(kind, text);
            }
            return tokens;
        }

        /// <summary>
        /// Finds the places where <c>~</c> is a part of a name: where a statement begins, and behind <c>-></c> and <c>.</c>.
        /// Everywhere else a value can stand, and then it is an operator.
        /// </summary>
        private void Follow(PseudoTokenKind kind, string text)
        {
            var isStart = false;
            if (kind == PseudoTokenKind.Word)
            {
                isStart = text[0] == '[' || _count == 0 && text is "else" or "do" or "try";
            }
            else if (kind == PseudoTokenKind.Sign)
            {
                switch (text)
                {
                    case "(":
                        _open.Push(_count == 1 && _first is "if" or "while" or "for" or "switch" or "catch" ? _first : "");
                        break;
                    case ")":
                        isStart = _open.TryPop(out var before) && before.Length > 0;
                        break;
                    case ";":
                        isStart = !(_open.TryPeek(out var inside) && inside == "for");
                        break;
                    case ":":
                        isStart = _open.Count == 0 && (_count == 1 || _first == "case");
                        break;
                    case "{" or "}":
                        isStart = true;
                        break;
                }
            }
            if (isStart)
            {
                (_first, _count) = ("", 0);
                _open.Clear();
            }
            else if (_count++ == 0)
            {
                _first = text;
            }
            _isPlaceOfName = isStart || kind == PseudoTokenKind.Sign && text is "->" or ".";
        }

        private (PseudoTokenKind Kind, int End) NextAt(int at)
        {
            var c = _text[at];
            if (c is '"' or '\'')
                return (PseudoTokenKind.Text, EndOfText(at));
            if (char.IsAsciiDigit(c))
                return (PseudoTokenKind.Number, EndOfNumber(at));
            if (IsWord(c) || c == '?' && at + 1 < _text.Length && (IsWord(_text[at + 1]) || _text[at + 1] == '?'))
            {
                var end = EndOfWord(at);
                if (end < _text.Length && _text[end] is '"' or '\'' && _text[at..end] is "L" or "u" or "U" or "u8")
                    return (PseudoTokenKind.Text, EndOfText(end));
                return (PseudoTokenKind.Word, EndOfName(at, end));
            }
            if (c is '`' or '(' or '<' && EndOfPart(at) is { } part && (c == '`' || Has(part, "::") && (c == '(' || Has(at, "<lambda"))))
                return (PseudoTokenKind.Word, EndOfName(at, part));
            if (c == '~' && _isPlaceOfName && EndOfWord(at + 1) is var word && word > at + 1)
                return (PseudoTokenKind.Word, EndOfName(at + 1, word));
            if (at + 1 < _text.Length && _text[at + 1] is '<' or '>' or '=' or '.' or '-' or '+' or '&' or '|' or ':' && Array.Find(Signs, s => Has(at, s)) is { } sign)
                return (PseudoTokenKind.Sign, at + sign.Length);
            return (PseudoTokenKind.Sign, at + (char.IsHighSurrogate(c) && at + 1 < _text.Length ? 2 : 1));
        }

        private bool Has(int at, string part) => string.CompareOrdinal(_text, at, part, 0, part.Length) == 0;

        /// <summary>The end of a line that was hidden as a whole, so that nobody knows what stood there.</summary>
        private int? HiddenLineAt(int at, int line)
        {
            if (!_changed.Contains(line) || !Has(at, "[" + FactList.Mark))
                return null;
            var end = at + _text.AsSpan(at, EndOfLine(_text, at) - at).TrimEnd().Length;
            return _text[end - 1] == ']' ? end : null;
        }

        /// <summary>A text without its last quote ends with its line, so that it does not take the rest of the code with it.</summary>
        private int EndOfText(int at)
        {
            for (var i = at + 1; i < _text.Length && _text[i] != '\n'; i++)
            {
                if (_text[i] == _text[at])
                    return i + 1;
                if (_text[i] == '\\' && i + 1 < _text.Length && _text[i + 1] != '\n')
                    i++;
            }
            return EndOfLine(_text, at);
        }

        private int EndOfNumber(int at)
        {
            var isHex = Has(at, "0x") || Has(at, "0X");
            var end = at + 1;
            while (end < _text.Length && (IsWord(_text[end]) || !isHex && end + 1 < _text.Length && char.IsAsciiDigit(_text[end + 1])
                && (_text[end] == '.' || _text[end] is '+' or '-' && _text[end - 1] is 'e' or 'E')))
                end++;
            return end;
        }

        private int EndOfWord(int at)
        {
            var isMangled = at < _text.Length && _text[at] == '?'; // As in ?Send@Panel@@QAEHXZ.
            while (at < _text.Length && (IsWord(_text[at]) || isMangled && _text[at] == '?'))
                at++;
            return at;
        }

        /// <summary>
        /// The end of a name in <c>`quotes'</c>, such as <c>`scalar_deleting_destructor'</c>; null when it has none. Another name
        /// can stand in it, as in <c>`dynamic_atexit_destructor_for_'count''</c>.
        /// </summary>
        private int? EndOfQuotedName(int at)
        {
            if (at < _noQuoteUpTo)
                return null;
            var (end, open) = (at + 1, 1);
            for (; end < _text.Length && !char.IsWhiteSpace(_text[end]); end++)
            {
                if (_text[end] == '\'')
                    open += end + 1 < _text.Length && IsWord(_text[end + 1]) ? 1 : -1;
                if (open == 0)
                    return end + 1;
            }
            _noQuoteUpTo = end;
            return null;
        }

        /// <summary>The end of one part of a name, without its template arguments; null when none begins here.</summary>
        private int? EndOfPart(int at) => at >= _text.Length ? null : _text[at] switch
        {
            '`' => EndOfQuotedName(at),
            '(' => Has(at, Anonymous) ? at + Anonymous.Length : null,
            '<' => _templates.TryGetValue(at, out var close) ? close + 1 : null, // As in Panel::<lambda_1>.
            _ => EndOfWord(at) is var end && end > at ? end : null,
        };

        /// <summary>
        /// Adds what belongs to a name behind its first part: template arguments, more names after <c>::</c>, also in the next
        /// line, and the signs of an operator.
        /// </summary>
        private int EndOfName(int at, int end)
        {
            if (EndOfLabel(at, end) is { } label)
                return label;
            var start = at;
            while (true)
            {
                if (Has(start, "operator"))
                    end = EndOfOperator(start, end);
                // A constructor can have those of its class and its own.
                while (_templates.TryGetValue(end, out var close))
                    end = EndOfWord(close + 1);
                if (!Has(end, "::"))
                    return end;
                start = BehindBreak(end + 2);
                if (Has(start, "~"))
                    start++;
                if (EndOfPart(start) is not { } next)
                    return end;
                end = next;
            }
        }

        /// <summary>Ghidra breaks a long line behind <c>::</c>.</summary>
        private int BehindBreak(int at)
        {
            var next = at;
            while (next < _text.Length && char.IsWhiteSpace(_text[next]))
                next++;
            return _text.AsSpan(at, next - at).Contains('\n') ? next : at;
        }

        /// <summary>Ghidra writes <c>_</c> for the spaces in <c>operator new[]</c> and <c>operator char *</c>.</summary>
        private int EndOfOperator(int start, int end)
        {
            var name = _text.AsSpan(start, end - start);
            if (name is "operator")
                return end + (OperatorAt(_text, end)?.Length ?? 0);
            if (name is "operator_new" or "operator_delete")
                return Has(end, "[]") ? end + 2 : end;
            while (name is ['o', .., '_'] && end < _text.Length && _text[end] is '*' or '&')
                end++;
            return end;
        }

        /// <summary>
        /// The end of a name that Ghidra made from a text and its address, such as <c>s_can't_open_%s_00403000</c>. It can hold every
        /// sign of the text, also a quote. Null when this is another name.
        /// </summary>
        private int? EndOfLabel(int at, int end)
        {
            if (_text[at] is not ('s' or 'u') || !Has(at + 1, "_"))
                return null;
            while (_address is null || _address.Success && _address.Index <= at)
                _address = _address is null ? AddressAtEnd().Match(_text, at + 1) : _address.NextMatch();
            var stop = _address.Index + _address.Length;
            return _address.Success && stop > end && stop - at <= MaxLabel && IsOneName(_text.AsSpan(at, stop - at)) ? stop : null;
        }

        /// <summary>Whether this can be one name, and not a variable <c>s_count</c> that stands before the name of an address.</summary>
        private static bool IsOneName(ReadOnlySpan<char> name)
        {
            if (name.ContainsAnyExceptInRange('!', '~') || name.Contains("DAT_", StringComparison.Ordinal) || name.Contains("UNK_", StringComparison.Ordinal))
                return false;
            var (open, called) = (0, 0);
            for (var i = 1; i < name.Length; i++)
            {
                switch (name[i])
                {
                    // Behind a comma or before a bracket, a text has a space, which is "_" in the name.
                    case ',' when name[i + 1] != '_':
                    case ')' when open == 0:
                        return false;
                    case '(':
                        open++;
                        if (called == 0 && char.IsAsciiLetterOrDigit(name[i - 1]))
                            called = open;
                        break;
                    case ')':
                        if (called == open)
                            called = 0;
                        open--;
                        break;
                }
            }
            return called == 0;
        }

        /// <summary>The sign of the operator with this name. In <c>operator&lt;&lt;char&gt;</c> the second one begins the template arguments.</summary>
        private static string? OperatorAt(string text, int at)
        {
            var sign = Array.Find(Operators, s => string.CompareOrdinal(text, at, s, 0, s.Length) == 0);
            if (sign == "<<" && at + 2 < text.Length && IsWord(text[at + 2]))
                return "<";
            return sign ?? (at < text.Length && "+-*/%^&|~!=<>,".Contains(text[at], StringComparison.Ordinal) ? text[at].ToString() : null);
        }

        /// <summary>
        /// The places of each <c>&lt;</c> with its <c>&gt;</c>. In a name nothing between them is a space, and both engines write
        /// spaces around the signs for "less" and "greater".
        /// </summary>
        private static Dictionary<int, int> TemplatesIn(string text, int start)
        {
            var pairs = new Dictionary<int, int>();
            var open = new Stack<int>();
            for (var at = start; at < text.Length; at++)
            {
                var c = text[at];
                if (c == '<')
                {
                    if (text.AsSpan(start, at - start).EndsWith("operator", StringComparison.Ordinal))
                        at += OperatorAt(text, at)!.Length - 1;
                    else
                        open.Push(at);
                }
                else if (c == '>' && text[at - (at > start ? 1 : 0)] != '-')
                {
                    if (open.TryPop(out var from))
                        pairs[from] = at;
                }
                else if (char.IsWhiteSpace(c) || c is ';' or '{' or '}' or '"')
                {
                    open.Clear();
                }
            }
            return pairs;
        }
    }

    [GeneratedRegex(@"_[0-9A-Fa-f]{6,16}(?!\w)", RegexOptions.CultureInvariant)]
    private static partial Regex AddressAtEnd();

    // ── Calls and statements ─────────────────────────────────────────────────

    /// <param name="Calls">The calls in the body.</param>
    /// <param name="Statements">The first and last line of everything that says something by itself. They do not overlap.</param>
    /// <param name="All">The same for these and everything else, such as a declaration or a brace.</param>
    private sealed record Structure(IReadOnlyList<PseudoCall> Calls, IReadOnlyList<(int First, int Last)> Statements, IReadOnlyList<(int First, int Last)> All)
    {
        /// <param name="At">The token of the bracket.</param>
        /// <param name="Call">The place in the list of calls; -1 when this is none.</param>
        /// <param name="IsHead">Of <c>if</c>, <c>while</c>, <c>for</c>, <c>switch</c> or <c>catch</c>.</param>
        /// <param name="IsDeclaration">Of a function that is only declared, or inside of one.</param>
        private sealed record Bracket(int At, int Call, bool IsHead, bool IsDeclaration)
        {
            public List<IReadOnlyList<PseudoToken>> Arguments { get; } = [];
            public int ArgumentStart { get; set; } = At + 1;
        }

        public static Structure Of(IReadOnlyList<PseudoToken> tokens)
        {
            var all = tokens.ToArray();
            var calls = new List<PseudoCall?>();
            var statements = new List<(int, int)>();
            var units = new List<(int, int)>();
            var hidden = 0; // The hidden line directly before this statement.
            var open = new Stack<Bracket>();
            var (first, isBody) = (0, false);
            // Whether the statement so far does something, and whether a part of it is missing.
            var (acts, isBroken) = (false, false);
            var closed = -1; // The opening bracket of the last pair.

            for (var i = 0; i < all.Length; i++)
            {
                var token = all[i];
                if (token.Kind == PseudoTokenKind.Word)
                {
                    if (token.Text[0] == '[') // A hidden line.
                    {
                        Next(i);
                        hidden = token.Line;
                    }
                    else if (i == first && token.Text is "else" or "do" or "try")
                        Next(i);
                    else if (i == first && token.Text is "return" or "goto" or "throw")
                        acts = true;
                    continue;
                }
                if (token.Kind != PseudoTokenKind.Sign)
                    continue;
                switch (token.Text)
                {
                    case "(":
                        var call = -1;
                        var isDeclaration = open.TryPeek(out var outer) ? outer.IsDeclaration : isBody && IsDeclared(i - 1);
                        if (isBody && !isDeclaration && IsCall(i))
                        {
                            call = calls.Count;
                            calls.Add(null);
                        }
                        // A declaration begins with a type, also that of a pointer to a function.
                        acts |= call >= 0 || isBody && i > first && Is(i - 1, ")") && all[first].Kind == PseudoTokenKind.Sign;
                        open.Push(new Bracket(i, call, open.Count == 0 && i - 1 == first && all[first].Text is "if" or "while" or "for" or "switch" or "catch", isDeclaration));
                        break;
                    case "," when open.TryPeek(out var around) && around.Call >= 0:
                        around.Arguments.Add(new ArraySegment<PseudoToken>(all, around.ArgumentStart, i - around.ArgumentStart));
                        around.ArgumentStart = i + 1;
                        break;
                    case ")":
                        if (!open.TryPop(out var bracket))
                        {
                            isBroken = true;
                            break;
                        }
                        closed = bracket.At;
                        if (bracket.Call >= 0)
                        {
                            if (i > bracket.At + 1)
                                bracket.Arguments.Add(new ArraySegment<PseudoToken>(all, bracket.ArgumentStart, i - bracket.ArgumentStart));
                            var name = all[bracket.At - 1];
                            calls[bracket.Call] = new PseudoCall(name.Text, bracket.Arguments, name.Line) { Start = name.Start, End = token.End };
                        }
                        if (bracket.IsHead)
                            End(i, true);
                        break;
                    case ";" when !(open.TryPeek(out var inside) && inside.IsHead && all[inside.At - 1].Text == "for"):
                        End(i, acts && !isBroken && open.Count == 0);
                        break;
                    case ":" when open.Count == 0 && i > first && all[first].Text == "case":
                        End(i, true);
                        break;
                    case ":" when open.Count == 0 && i == first + 1 && all[first].Kind == PseudoTokenKind.Word:
                        Next(i);
                        break;
                    case "{":
                        // A pseudocode file has one function. Before it there can be types.
                        if (!isBody && !isBroken && open.Count == 0 && i > first && Is(i - 1, ")") && !(closed > 0 && Attributes.Contains(all[closed - 1].Text, StringComparer.Ordinal)))
                        {
                            isBody = true;
                            if (i - 1 > closed + 1 && !(i - 1 == closed + 2 && all[closed + 1].Text == "void"))
                                End(i - 1, true);
                        }
                        Next(i);
                        break;
                    case "}":
                        Next(i);
                        break;
                    default:
                        acts |= Assignments.Contains(token.Text);
                        break;
                }
            }
            if (first < all.Length) // The code was cut off here.
                units.Add((LineOfFirst(), int.MaxValue));
            return new Structure([.. calls.OfType<PseudoCall>()], statements, units);

            bool Is(int at, string text) => at < all.Length && all[at].Kind == PseudoTokenKind.Sign && all[at].Text == text;

            void End(int last, bool says)
            {
                if (says)
                    statements.Add((all[first].Line, all[last].Line));
                Next(last);
            }

            void Next(int last)
            {
                units.Add((LineOfFirst(), all[last].Line));
                (first, acts, isBroken, hidden) = (last + 1, false, false, 0);
                open.Clear();
            }

            // The beginning of a statement with too many ")" is in the hidden line.
            int LineOfFirst() => isBroken && hidden > 0 ? hidden : all[first].Line;

            // A type stands before the name, as in "int g(int);". Only words and signs of types are looked at, so no part is read twice.
            bool IsDeclared(int name)
            {
                var at = name - 1;
                while (at >= first && (all[at].Kind == PseudoTokenKind.Word ? !Keywords.Contains(all[at].Text) : Is(at, "*") || Is(at, "&")))
                    at--;
                return at < first && first < name && all[first].Kind == PseudoTokenKind.Word && all[name].Kind == PseudoTokenKind.Word;
            }

            // Between a name and its arguments there is nothing, or the end of a line that was too long. A type has a space.
            bool IsCall(int at) => at > 0 && all[at - 1] is { Kind: PseudoTokenKind.Word } name && !Keywords.Contains(name.Text)
                && (name.End == all[at].Start || name.Line < all[at].Line) && !(Is(at + 1, "*") && Is(at + 2, ")"));
        }
    }
}
