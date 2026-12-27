namespace Prybar.Specification.Facts;

/// <summary>
/// The ways through the code of one function, from token to token. Pseudocode can be anything, so where a way is not clear
/// there is one more here than in the program: something that nothing here reaches is not reached there either. The code is
/// read once in each direction, and nothing calls itself.
/// </summary>
internal sealed class PseudoFlow
{
    /// <summary>How often all tokens can be looked at in one function, whatever it asks.</summary>
    private const int MaxVisits = 100;

    private static readonly string[] Open = ["(", "{", "["];
    private static readonly string[] Close = [")", "}", "]"];

    private readonly IReadOnlyList<PseudoToken> _tokens;
    private readonly int[] _match;
    private readonly int[] _end;

    /// <summary>The ways beside the one to the next token, and the tokens from which there is none to the next.</summary>
    private readonly Dictionary<int, List<int>> _ways = [];
    private readonly HashSet<int> _cut = [];
    private readonly int[] _seen;
    private int _question;
    private long _visits;

    public PseudoFlow(IReadOnlyList<PseudoToken> tokens)
    {
        _tokens = tokens;
        _match = MatchesOf(tokens);
        _end = EndsOf();
        _seen = new int[tokens.Count];
        _visits = (long)tokens.Count * MaxVisits;
        AddWays();
    }

    /// <summary>What was found on the ways from one token.</summary>
    /// <param name="IsFound">One of them reaches a token that was asked for, or not all were followed.</param>
    /// <param name="IsAtEnd">One of them reaches the end of the function.</param>
    public readonly record struct Result(bool IsFound, bool IsAtEnd);

    /// <param name="first">Where the ways begin.</param>
    /// <param name="isWanted">Whether a token is one that is looked for.</param>
    /// <param name="isStop">Whether a way does not go on behind this token, unless it is the first one.</param>
    public Result From(int first, Func<int, bool> isWanted, Func<int, bool> isStop)
    {
        _question++;
        var isAtEnd = false;
        var open = new Stack<int>([first]);
        while (open.TryPop(out var at))
        {
            // One way after the other, as long as it was not gone before.
            for (; ; at++)
            {
                if (at >= _tokens.Count)
                {
                    isAtEnd = true;
                    break;
                }
                if (_seen[at] == _question)
                    break;
                _seen[at] = _question;
                if (--_visits < 0 || isWanted(at))
                    return new Result(true, isAtEnd);
                if (at != first && isStop(at))
                    break;
                foreach (var way in _ways.GetValueOrDefault(at) ?? [])
                    open.Push(way);
                if (_cut.Contains(at))
                    break;
            }
        }
        return new Result(false, isAtEnd);
    }

    private bool Is(int at, string text) => at >= 0 && at < _tokens.Count && _tokens[at].Text == text && _tokens[at].Kind != PseudoTokenKind.Text;

    private static int[] MatchesOf(IReadOnlyList<PseudoToken> tokens)
    {
        var match = new int[tokens.Count];
        Array.Fill(match, tokens.Count);
        var open = new Stack<int>();
        for (var i = 0; i < tokens.Count; i++)
        {
            if (tokens[i].Kind != PseudoTokenKind.Sign)
                continue;
            if (Array.IndexOf(Open, tokens[i].Text) >= 0)
                open.Push(i);
            else if (Array.IndexOf(Close, tokens[i].Text) is >= 0 and var kind && open.TryPeek(out var last) && tokens[last].Text == Open[kind])
                match[open.Pop()] = i;
        }
        return match;
    }

    /// <summary>For each token, the first one behind the statement that begins there. From the last to the first, because one can hold others.</summary>
    private int[] EndsOf()
    {
        var count = _tokens.Count;
        var (ends, plain, colon) = (new int[count + 2], new int[count + 2], new int[count + 2]);
        ends[count] = ends[count + 1] = plain[count] = plain[count + 1] = colon[count] = colon[count + 1] = count;
        for (var i = count - 1; i >= 0; i--)
        {
            colon[i] = Is(i, ":") ? i : colon[i + 1];
            plain[i] = Is(i, ";") ? i + 1 : Is(i, "}") || Is(i, ")") ? i : _tokens[i].Kind == PseudoTokenKind.Sign && Array.IndexOf(Open, _tokens[i].Text) >= 0 ? plain[Behind(_match[i])] : plain[i + 1];
            var body = Is(i + 1, "(") ? Behind(_match[i + 1]) : count;
            ends[i] = _tokens[i].Text switch
            {
                "{" => Behind(_match[i]),
                "if" => ends[body] is var then && Is(then, "else") ? ends[then + 1] : then,
                "while" or "for" or "switch" => ends[body],
                "do" => ends[i + 1] is var tail && Is(tail, "while") && Is(tail + 1, "(") ? Behind(Behind(_match[tail + 1])) : tail,
                "else" => ends[i + 1],
                "case" or "default" => ends[Behind(colon[i])],
                _ => _tokens[i].Kind == PseudoTokenKind.Word && Is(i + 1, ":") ? ends[i + 2] : plain[i],
            };
        }
        return ends;

        int Behind(int at) => Math.Min(at + 1, count);
    }

    private void AddWays()
    {
        var labels = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i + 1 < _tokens.Count; i++)
        {
            if (_tokens[i].Kind == PseudoTokenKind.Word && Is(i + 1, ":"))
                labels.TryAdd(_tokens[i].Text, i);
        }
        var (loops, switches) = (new Stack<(int Head, int Next, int End)>(), new Stack<(int Head, int Next, int End)>()); // Those around a token.
        for (var i = 0; i < _tokens.Count; i++)
        {
            while (loops.TryPeek(out var last) && last.End <= i)
                loops.Pop();
            while (switches.TryPeek(out var last) && last.End <= i)
                switches.Pop();
            if (_tokens[i].Kind != PseudoTokenKind.Word)
                continue;
            var close = Is(i + 1, "(") ? _match[i + 1] : _tokens.Count;
            switch (_tokens[i].Text)
            {
                case "if" when close < _tokens.Count:
                    var then = _end[close + 1];
                    Add(close, Is(then, "else") ? then : _end[i]);
                    if (Is(then, "else"))
                        Jump(then - 1, _end[i]);
                    break;
                case "while" or "for" when close < _tokens.Count:
                    Add(close, _end[i]);
                    Add(_end[i] - 1, i);
                    loops.Push((i, i, _end[i]));
                    break;
                case "do":
                    var tail = _end[i + 1];
                    if (Is(tail, "while") && Is(tail + 1, "("))
                        Add(_match[tail + 1], i);
                    loops.Push((i, tail, _end[i]));
                    break;
                case "switch" when close < _tokens.Count:
                    Add(close, _end[i]);
                    switches.Push((close, close, _end[i]));
                    break;
                case "case" or "default" when switches.TryPeek(out var inside):
                    Add(inside.Head, i);
                    break;
                case "goto" when i + 1 < _tokens.Count:
                    // A jump to a place that is not here goes everywhere.
                    Leave(i, labels.TryGetValue(_tokens[i + 1].Text, out var label) ? label : 0);
                    break;
                case "break":
                    var (isInLoop, isInSwitch) = (loops.TryPeek(out var outer), switches.TryPeek(out var choice));
                    Leave(i, isInLoop && !(isInSwitch && choice.Head > outer.Head) ? outer.End : isInSwitch ? choice.End : 0);
                    break;
                case "continue":
                    Leave(i, loops.TryPeek(out var again) ? again.Next : 0);
                    break;
                case "return" or "throw":
                    Leave(i, _tokens.Count);
                    break;
                case "exit" or "_exit" or "ExitProcess" when Is(close + 1, ";") && (Is(i - 1, ";") || Is(i - 1, "{") || Is(i - 1, "}") || Is(i - 1, ")") || Is(i - 1, "else") || Is(i - 1, ":")):
                    _cut.Add(close + 1);
                    break;
            }
        }

        // At the end of the statement, because its value is still read.
        void Leave(int at, int to) => Jump(Is(_end[at] - 1, ";") ? _end[at] - 1 : at, to);

        void Jump(int from, int to)
        {
            if (from < 0 || !_cut.Add(from))
                return;
            Add(from, to);
        }

        void Add(int from, int to)
        {
            if (from < 0 || from >= _tokens.Count)
                return;
            if (!_ways.TryGetValue(from, out var ways))
                _ways[from] = ways = new List<int>(1);
            ways.Add(to);
        }
    }
}
