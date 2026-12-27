using System.Text.RegularExpressions;
using Prybar.Core.Models;
using Prybar.Native;

namespace Prybar.Specification.Facts;

/// <summary>
/// Finds the main function through the function with which the C library starts a program, and values whose use the engine
/// lost. Both only become notes. What is not certain is not said.
/// </summary>
internal static partial class PseudocodeFacts
{
    /// <summary>Functions that hand over a place for the arguments of the main function, and those that give them back.</summary>
    private static readonly HashSet<string> GetsArguments = ["getmainargs", "wgetmainargs"];
    private static readonly HashSet<string> CountOfArguments = ["p___argc"];
    private static readonly HashSet<string> ListOfArguments = ["p___argv", "p___wargv"];

    /// <summary>What only the C library calls while it starts a program. Its other functions there begin with <c>__scrt_</c>.</summary>
    private static readonly HashSet<string> OnlyAtStart = ["initterm", "initterm_e", .. GetsArguments];

    /// <summary>The same with a static C library. These are plain words, so only the names with an underscore count.</summary>
    private static readonly HashSet<string> OnlyAtStaticStart = ["cinit", "heap_init", "ioinit", "setargv"];

    /// <summary>What the note about the main function begins with.</summary>
    internal const string StartNote = "The program starts with ";

    /// <summary>Whether a function calls one that only the C library calls at the start of a program.</summary>
    private static bool HasSign(PseudocodeFile file) => file.Calls.Any(c => IsSign(c.Name));

    private static bool IsSign(string name) => OnlyAtStart.Contains(name.TrimStart('_')) || name.StartsWith('_') && OnlyAtStaticStart.Contains(name.TrimStart('_')) || name.StartsWith("__", StringComparison.Ordinal) && name.TrimStart('_').StartsWith("scrt_", StringComparison.Ordinal);

    /// <summary>
    /// The start function of the C library when the engine did not recognize it. <c>entry</c> is only where the file begins,
    /// whoever wrote that, so it has to call exactly one function without a name that has a sign of the C library.
    /// </summary>
    internal static NativeFunction? UnnamedStart(IReadOnlyList<NativeFunction> functions)
    {
        if (functions.Where(f => f.Name == "entry" && !f.IsThunk && !string.IsNullOrWhiteSpace(f.Pseudocode)).Take(2).ToList() is not [var entry] || Parse(entry) is var code && HasSign(code))
            return null;
        var called = code.Calls.Select(c => WithoutStub(c.Name)).ToHashSet(StringComparer.Ordinal);
        return functions.Where(f => f is { Origin: CodeOrigin.Unknown, IsThunk: false, IsExternal: false } && called.Contains(f.Name) && !string.IsNullOrWhiteSpace(f.Pseudocode) && EngineNames.IsMadeUp(f) && HasSign(Parse(f)))
            .Take(2).ToList() is [var start] ? start : null;

        static PseudocodeFile Parse(NativeFunction function) => PseudocodeFile.Parse(new EvidenceFile("", "", "", "", "", []), function.Pseudocode!);
    }

    internal static bool IsMainName(string name) => EntryName().IsMatch(name);

    /// <summary>Whether this is a name of the function with which the C library starts a program.</summary>
    internal static bool IsStartName(string name) => StartName().IsMatch(name);

    /// <param name="Caller">The start function of the C library.</param>
    /// <param name="Line">Of the call in it.</param>
    /// <param name="Main">The function that it calls as the main function.</param>
    /// <param name="ExitLine">Where its result goes to <c>exit</c>; null when it does not.</param>
    private sealed record MainCall(PseudocodeFile Caller, int Line, PseudocodeFile Main, int? ExitLine);

    /// <param name="Call">Null when nobody can tell which function it is.</param>
    /// <param name="IsWeak">Something in the start function speaks against it. That does not count beside a function that gets the arguments of a main function.</param>
    private readonly record struct Candidate(MainCall? Call, bool HasArguments = false, bool IsWeak = false);

    /// <summary>The call of the main function; null when it is not certain.</summary>
    /// <param name="heads">All functions in the evidence.</param>
    /// <param name="program">The hash of the program.</param>
    /// <param name="range">Its addresses.</param>
    private static MainCall? FindMain(List<PseudocodeFile> heads, string program, NativeBuilds.AddressRange? range)
    {
        var ofProgram = heads.FindAll(h => h.Evidence.BinarySha256 == program);
        var starts = ofProgram.FindAll(IsStart).ConvertAll(s => PseudocodeFile.Parse(s.Evidence, s.Text)).FindAll(s => !NeedsSign(s) || HasSign(s));
        if (starts.Count == 0)
            return null;
        var byName = ofProgram.Where(h => !IsStart(h)).ToLookup(h => h.Function, StringComparer.Ordinal);
        var arguments = ArgumentsIn(ofProgram);
        var candidates = starts.SelectMany(s => MainCallsIn(s, byName, arguments, range)).ToList();
        var hasArguments = candidates.Exists(c => c.HasArguments);
        var found = candidates.Where(c => !(hasArguments && c.IsWeak)).Select(c => c.IsWeak ? null : c.Call).ToList();
        // Two answers are none, and a function that is not in the evidence can be anything.
        return found.Count > 0 && found.TrueForAll(f => f is not null && f.Main == found[0]!.Main) ? found.Find(f => f!.ExitLine is not null) ?? found[0] : null;

        // Anyone can give a function such a name, and only the origin says that its code is that of the library. "entry" is
        // the name of a place and not of code.
        static bool NeedsSign(PseudocodeFile file) => file.Origin != CodeOrigin.Library || file.IsGeneratedName || file.Function.TrimStart('_') == "entry";

        static bool IsStart(PseudocodeFile file) => IsStartName(file.Function) || file.IsUnnamedStart;
    }

    /// <summary>The variables of the program in which any of its functions lets the C library put the arguments of the main function.</summary>
    private static (HashSet<string> Counts, HashSet<string> Lists) ArgumentsIn(List<PseudocodeFile> heads)
    {
        var (counts, lists) = (new HashSet<string>(StringComparer.Ordinal), new HashSet<string>(StringComparer.Ordinal));
        foreach (var head in heads.Where(h => h.Text.Contains("getmainargs", StringComparison.Ordinal)))
        {
            foreach (var (count, list) in PseudocodeFile.Parse(head.Evidence, head.Text).Calls.Select(PlacesOfArguments).OfType<(string, string)>().Where(p => p.Item1.StartsWith("DAT_", StringComparison.Ordinal) && p.Item2.StartsWith("DAT_", StringComparison.Ordinal)))
                (_, _) = (counts.Add(count), lists.Add(list));
        }
        return (counts, lists);
    }

    /// <summary>Where a call lets the C library put the number of the arguments and their list.</summary>
    private static (string Count, string List)? PlacesOfArguments(PseudoCall call) =>
        GetsArguments.Contains(call.Name.TrimStart('_')) && call.Arguments.Count > 1 && AddressIn(call.Arguments[0]) is { } count && AddressIn(call.Arguments[1]) is { } list ? (count, list) : null;

    private static string? AddressIn(IReadOnlyList<PseudoToken> argument) => Reader.Bare(argument) is [{ Text: "&" }, { Kind: PseudoTokenKind.Word } word] ? word.Text : null;

    /// <summary>The calls that look like the one of the main function.</summary>
    private static IEnumerable<Candidate> MainCallsIn(PseudocodeFile start, ILookup<string, PseudocodeFile> byName, (HashSet<string> Counts, HashSet<string> Lists) arguments, NativeBuilds.AddressRange? range)
    {
        var tokens = start.Tokens;
        var at = new Dictionary<int, int>(); // From the start of each token to its place.
        for (var i = 0; i < tokens.Count; i++)
            at[tokens[i].Start] = i;
        var calls = start.Calls.ToDictionary(c => c.Start);

        // Where a variable goes to exit or is given back. The first function often only gives back what the next one of the C library did.
        var isFirst = !StartsItself().IsMatch(start.Function) && !start.IsUnnamedStart;
        var plain = new HashSet<int>(); // Where a variable is only handed on.
        var (exits, returns) = (new Dictionary<string, HashSet<int>>(StringComparer.Ordinal), new Dictionary<string, HashSet<int>>(StringComparer.Ordinal));
        var (exitCalls, returnCalls) = (new Dictionary<int, int>(), new HashSet<int>());
        foreach (var call in start.Calls.Where(c => c.Arguments.Count > 0 && c.Name.TrimStart('_') is "exit" or "ExitProcess" && !byName[c.Name].Any(h => h.Origin == CodeOrigin.Own)))
        {
            var result = Reader.Bare(call.Arguments[0]);
            if (result is [{ Kind: PseudoTokenKind.Word } variable])
                AddUse(exits, variable);
            else if (OnlyCallIn(result) is { } inside)
                exitCalls.TryAdd(inside.Start, call.Line);
        }
        for (var i = 0; i < tokens.Count; i++)
        {
            if (tokens[i] is not { Kind: PseudoTokenKind.Word, Text: "return" })
                continue;
            var result = Reader.Bare(Statement(tokens, i + 1));
            if (result is [{ Kind: PseudoTokenKind.Word } given])
                plain.Add(at[given.Start]);
            if (isFirst)
                continue;
            if (result is [{ Kind: PseudoTokenKind.Word } variable])
                AddUse(returns, variable);
            else if (OnlyCallIn(result) is { } inside)
                returnCalls.Add(inside.Start);
        }
        var flow = new PseudoFlow(tokens);
        var stores = StoresIn(tokens, 0, n => exits.ContainsKey(n) || returns.ContainsKey(n));

        var (counts, lists) = (arguments.Counts.ToHashSet(StringComparer.Ordinal), arguments.Lists.ToHashSet(StringComparer.Ordinal));
        var modules = new HashSet<string>(StringComparer.Ordinal);
        foreach (var call in start.Calls)
        {
            var name = call.Name.TrimStart('_');
            if (PlacesOfArguments(call) is var (count, list))
                (_, _) = (counts.Add(count), lists.Add(list));
            else if (ResultOf(call) is { } variable)
                _ = CountOfArguments.Contains(name) ? counts.Add(variable) : ListOfArguments.Contains(name) ? lists.Add(variable) : IsModule(name) && modules.Add(variable);
        }

        // What a function left in a register, after which the engine lost whose result it is: then it can be that of any call.
        if (IsResultLost())
            yield return default;

        var uses = exits.Values.Concat(returns.Values).SelectMany(u => u).ToHashSet();
        plain.UnionWith(uses);
        var pointers = PointerCallsIn(tokens, flow, stores, uses);
        if (pointers.Ends)
            yield return default;
        var others = start.Calls.Where(IsOther).Select(c => WithoutStub(c.Name)).Distinct(StringComparer.Ordinal).Take(2).ToList();

        var handsOver = new Dictionary<PseudocodeFile, bool>(); // Read once for each function, not for each call.
        foreach (var call in start.Calls)
        {
            var name = WithoutStub(call.Name);
            if (EntryName().IsMatch(name) && !byName.Contains(name))
                yield return default;
            if (!byName.Contains(name) && !EngineNames.IsMadeUp(name))
                continue; // Of the C library, of Windows or of another file.
            var target = byName[name].Take(2).ToList();
            if (target.Exists(t => t.Origin == CodeOrigin.Library))
                continue;
            var result = ResultOf(call);
            var exit = exitCalls.TryGetValue(call.Start, out var line) ? line : LineReached(call, result, exits);
            var hasArguments = HasMainArguments(call);
            if (exit is null && !returnCalls.Contains(call.Start) && LineReached(call, result, returns) is null && !hasArguments)
                continue;
            var isWeak = !hasArguments && (pointers.IsOther || others.Exists(o => o != name) || IsReadElsewhere(call, result));
            yield return new Candidate(target is [var main] && !(call.Arguments.Count == 0 && HandsOver(main)) ? new MainCall(start, call.Line, main, exit) : null, hasArguments, isWeak);
        }

        bool IsResultLost()
        {
            static bool IsLost(PseudoToken token) => token.Kind == PseudoTokenKind.Word && token.Text.StartsWith("extraout_", StringComparison.Ordinal);
            if (exits.Keys.Concat(returns.Keys).Any(n => n.StartsWith("extraout_", StringComparison.Ordinal)))
                return true;
            for (var i = 0; i + 2 < tokens.Count; i++)
            {
                if (tokens[i].Kind != PseudoTokenKind.Word || !stores.TryGetValue(tokens[i].Text, out var stored) || !IsStore(tokens, i) || !(Reader.Bare(Statement(tokens, i + 2)) is [var value] && IsLost(value)))
                    continue;
                var (own, variable) = (i + 1, tokens[i].Text); // The value is stored at the end of its own statement.
                while (!stored.Contains(own))
                    own++;
                if (flow.From(own, t => tokens[t].Text == variable && (exits.GetValueOrDefault(variable)?.Contains(t) == true || returns.GetValueOrDefault(variable)?.Contains(t) == true), stored.Contains).IsFound)
                    return true;
            }
            return false;
        }

        void AddUse(Dictionary<string, HashSet<int>> uses, PseudoToken variable)
        {
            if (!uses.TryGetValue(variable.Text, out var places))
                uses[variable.Text] = places = [];
            places.Add(at[variable.Start]);
        }

        // The line of the first of these places that the result of the call gets to, before the variable gets another value.
        int? LineReached(PseudoCall call, string? variable, Dictionary<string, HashSet<int>> uses)
        {
            if (variable is null || !uses.TryGetValue(variable, out var places))
                return null;
            var reached = tokens.Count;
            // All of them are looked for, so that it is always the same one.
            flow.From(at[call.Start], i =>
            {
                reached = places.Contains(i) ? Math.Min(reached, i) : reached;
                return false;
            }, i => tokens[i].Start > call.End && stores[variable].Contains(i));
            return reached < tokens.Count ? tokens[reached].Line : null;
        }

        bool HandsOver(PseudocodeFile function) => handsOver.TryGetValue(function, out var known) ? known : handsOver[function] = CanHandOver(function);

        // The variable that gets the result of the call as it is.
        string? ResultOf(PseudoCall call)
        {
            var first = at[call.Start];
            while (first > 0 && at[call.Start] - first < MaxTokens && tokens[first - 1].Text is not ("=" or ";" or "{" or "}"))
                first--;
            return first > 1 && tokens[first - 1].Text == "=" && tokens[first - 2].Kind == PseudoTokenKind.Word && IsStatement(tokens, first - 2)
                && OnlyCallIn(Reader.Bare(Statement(tokens, first))) == call ? tokens[first - 2].Text : null;
        }

        PseudoCall? OnlyCallIn(ArraySegment<PseudoToken> value) => value.Count > 0 && calls.TryGetValue(value[0].Start, out var call) && call.End == value[^1].End ? call : null;

        // "main(argc,argv)", or "WinMain(module,0,commands,show)".
        bool HasMainArguments(PseudoCall call) => call.Arguments.Count is >= 2 and <= 4 && (Holds(call.Arguments[0], counts, CountOfArguments) && Holds(call.Arguments[1], lists, ListOfArguments)
            || call.Arguments.Count == 4 && Reader.Bare(call.Arguments[1]) is [{ Kind: PseudoTokenKind.Number } none] && NumberOf(none.Text) == 0 && IsThisModule(Reader.Bare(call.Arguments[0])));

        bool Holds(IReadOnlyList<PseudoToken> argument, HashSet<string> variables, HashSet<string> functions)
        {
            var value = Reader.Bare(argument);
            if (value.Count > 1 && value[0].Text == "*")
                value = Reader.Bare(value[1..]);
            return value is [{ Kind: PseudoTokenKind.Word } variable] ? variables.Contains(variable.Text) : OnlyCallIn(value) is { } call && functions.Contains(call.Name.TrimStart('_'));
        }

        bool IsThisModule(ArraySegment<PseudoToken> value) => value switch
        {
            [{ Kind: PseudoTokenKind.Number } number] => range is { } known && NumberOf(number.Text) == known.First,
            [{ Kind: PseudoTokenKind.Word } word] => modules.Contains(word.Text) || word.Text.StartsWith("IMAGE_DOS_HEADER_", StringComparison.Ordinal),
            [{ Text: "&" }, { Kind: PseudoTokenKind.Word } word] => word.Text.StartsWith("IMAGE_DOS_HEADER_", StringComparison.Ordinal),
            _ => OnlyCallIn(value) is { } call && IsModule(call.Name),
        };

        static bool IsModule(string name) => name is "GetModuleHandleA" or "GetModuleHandleW";

        // Where a variable is read in any other way than to end the program with it.
        bool IsReadElsewhere(PseudoCall call, string? variable) => variable is not null && flow.From(at[call.Start],
            i => tokens[i].Text == variable && tokens[i].Start > call.End && !plain.Contains(i) && !IsStore(tokens, i), i => tokens[i].Start > call.End && stores[variable].Contains(i)).IsFound;

        // A function without a name that gets something and whose result matters can be the main function too.
        bool IsOther(PseudoCall call) => call.Arguments.Count > 0 && WithoutStub(call.Name) is var name && !IsSign(name) && (EngineNames.IsMadeUp(name) || byName.Contains(name))
            && !byName[name].Any(h => h.Origin == CodeOrigin.Library) && !IsStatement(tokens, at[call.Start]);
    }

    /// <summary>
    /// What the calls through a pointer in a function say, which can lead anywhere: whether the result of one ends the
    /// program, and whether one gets something and has a result that is used.
    /// </summary>
    private static (bool Ends, bool IsOther) PointerCallsIn(IReadOnlyList<PseudoToken> tokens, PseudoFlow flow, Dictionary<string, HashSet<int>> stores, HashSet<int> uses)
    {
        var (ends, isOther) = (false, false);
        var breaks = new HashSet<string>(StringComparer.Ordinal); // "pcVar1 = (code *)swi(3);" stops for a debugger.
        for (var i = 1; i + 1 < tokens.Count; i++)
        {
            if (tokens[i].Text == "=" && Statement(tokens, i + 1).Any(t => t.Text == "swi"))
                breaks.Add(tokens[i - 1].Text);
        }
        var open = new Stack<int>();
        for (var i = 0; i + 2 < tokens.Count; i++)
        {
            if (tokens[i] is { Kind: PseudoTokenKind.Sign, Text: "(" })
                open.Push(i);
            if (tokens[i] is not { Kind: PseudoTokenKind.Sign, Text: ")" } || !open.TryPop(out var first) || tokens[first + 1].Text != "*" || tokens[i + 1].Text != "(")
                continue;
            if (Enumerable.Range(first, Math.Min(i - first, MaxTokens)).Any(t => breaks.Contains(tokens[t].Text)) || IsStatement(tokens, first))
                continue;
            isOther |= tokens[i + 2].Text != ")";
            // From here back to the start of the statement: "iVar1 = (int)(*pcVar2)();", "return (*pcVar2)();" or "exit((*pcVar2)());".
            var begin = first;
            while (begin > 0 && first - begin < MaxTokens && tokens[begin - 1].Text is not (";" or "{" or "}"))
                begin--;
            var isStored = begin + 1 < first && tokens[begin + 1].Text == "=";
            ends |= !isStored && Enumerable.Range(begin, first - begin).Any(t => tokens[t].Text is "return" or "exit" or "_exit" or "ExitProcess")
                || isStored && stores.TryGetValue(tokens[begin].Text, out var stored) && flow.From(i, t => uses.Contains(t) && tokens[t].Text == tokens[begin].Text, t => stored.Contains(t) && t > EndOf(i)).IsFound;
        }
        return (ends, isOther);

        // The end of the statement in which the call stands.
        int EndOf(int from)
        {
            while (from < tokens.Count && tokens[from].Text != ";")
                from++;
            return from;
        }
    }

    /// <summary>
    /// Whether the function can be one that the C library has between its start function and the main function: it gets
    /// nothing and calls another one with three arguments or more. Without its code nobody can tell.
    /// </summary>
    private static bool CanHandOver(PseudocodeFile function)
    {
        var file = PseudocodeFile.Parse(function.Evidence, function.Text);
        return file.IsPartial || file.Calls.Any(c => c.Arguments.Count >= 3 && EngineNames.IsMadeUp(WithoutStub(c.Name))) && file.Tokens.Any(t => t.Text == "return") && !IsVoid(file);
    }

    /// <summary>The tokens from here to the end of the statement.</summary>
    private static ArraySegment<PseudoToken> Statement(IReadOnlyList<PseudoToken> tokens, int first)
    {
        var last = first;
        // A longer one is no plain value, and then the rest of it does not matter.
        while (last < tokens.Count && last - first < MaxTokens && tokens[last].Text != ";")
            last++;
        return new ArraySegment<PseudoToken>([.. Enumerable.Range(first, last - first).Select(i => tokens[i])]);
    }

    /// <summary>Whether a statement begins at this token. Behind a bracket one only does when it ends a condition: a cast has one too.</summary>
    private static bool IsStatement(IReadOnlyList<PseudoToken> tokens, int at)
    {
        if (at == 0 || tokens[at - 1] is { Kind: PseudoTokenKind.Sign, Text: ";" or "{" or "}" or ":" } or { Kind: PseudoTokenKind.Word, Text: "else" or "do" })
            return true;
        var (open, depth) = (at - 1, 0);
        for (; open > 0 && at - open < MaxTokens * 4; open--)
        {
            if (tokens[open].Kind != PseudoTokenKind.Sign)
                continue;
            depth += tokens[open].Text switch { ")" => 1, "(" => -1, _ => 0 };
            if (depth <= 0)
                break;
        }
        return depth == 0 && tokens[open].Text == "(" && tokens[open - 1].Text is "if" or "while" or "for" or "switch";
    }

    private static string WithoutStub(string name)
    {
        while (name.StartsWith("thunk_", StringComparison.Ordinal))
            name = name["thunk_".Length..];
        return name;
    }

    /// <summary>Whether the pseudocode of the function says that it gives nothing back.</summary>
    private static bool IsVoid(PseudocodeFile file) => file.Tokens.TakeWhile(t => t.Text != "(").Where(t => !t.Text.StartsWith("__", StringComparison.Ordinal)).Take(3).ToList() is [{ Text: "void" }, { Kind: PseudoTokenKind.Word }];

    /// <summary>Says where the program starts, and that the engine can have lost its exit code. A debug file knows the types.</summary>
    private static void AddMain(MainCall call, bool isFromDebugFile, FactList facts)
    {
        var (start, main) = (call.Caller.Function, call.Main.Function);
        facts.Note($"{StartNote}{main} ({call.Main.Evidence.File}). {start}, with which the C library starts a program, calls it as the main function: {call.Caller.Evidence.File} line {call.Line}.");
        var file = PseudocodeFile.Parse(call.Main.Evidence, call.Main.Text);
        if (call.ExitLine is { } exit && IsVoid(file) && !isFromDebugFile)
            facts.Note($"The engine can have lost the value that the program returns, or the main function returns nothing: {start} hands the result of {main} to exit ({call.Caller.Evidence.File} line {exit}), but {main} has the type void in the pseudocode ({call.Main.Evidence.File} line {file.Tokens[0].Line}).");
    }

    // ── Values that nothing reads ────────────────────────────────────────────

    /// <summary>
    /// Where a variable of the function gets the result of <c>GetLastError</c> or a number, no way through the code reads it
    /// afterwards, and one leads to the end of the function while the variable still has it.
    /// </summary>
    private static IEnumerable<(string Variable, int Line, bool IsError)> UnreadValues(PseudocodeFile file, NativeBuilds.AddressRange? range)
    {
        var tokens = file.Tokens;
        // What is missing can read the value.
        if (file.IsPartial || file.Gaps().Any(g => LostParts().IsMatch(g)) || tokens.Any(t => t.Kind == PseudoTokenKind.Word && t.Text[0] == '['))
            yield break;
        var body = 0;
        while (body < tokens.Count && tokens[body].Text != "{")
            body++;
        var (declared, first, hasPlaces) = VariablesFrom(tokens, body + 1);
        var stores = StoresIn(tokens, first, declared.Contains);
        var cookies = new HashSet<string>(StringComparer.Ordinal);
        // The check of a debug build gets the address too, and only compares the bytes around the variables that it is told.
        var checks = file.Calls.Where(c => c.Name is "_RTC_CheckStackVars" or "_RTC_CheckStackVars2" && c.Arguments.Count > 0)
            .Select(c => Reader.Bare(c.Arguments[0])).Where(a => a is [{ Text: "&" }, { Text: "stack0xfffffffc" }]).Select(a => a[1].Start).ToHashSet();
        var isStackRead = false; // What lies on the stack can be read without its name.
        var values = new List<(string Variable, int At, bool IsError)>();
        var reads = new Dictionary<string, HashSet<int>>(StringComparer.Ordinal);
        var shared = new HashSet<string>(StringComparer.Ordinal); // Through its address, anything can read a variable.
        for (var i = first; i < tokens.Count; i++)
        {
            var name = tokens[i].Text;
            if (tokens[i].Kind != PseudoTokenKind.Word)
                continue;
            isStackRead |= name.StartsWith("stack0x", StringComparison.Ordinal) && !checks.Contains(tokens[i].Start) && !IsCookie(i);
            // Ghidra writes "_local_c" for a larger value that begins at local_c.
            if (name[0] == '_' && declared.Contains(name[1..]))
            {
                shared.Add(name[1..]);
                isStackRead |= IsOnStack(name[1..]);
            }
            if (!declared.Contains(name))
                continue;
            if (IsStore(tokens, i))
            {
                if (IsError(i + 2) is { } isError)
                    values.Add((name, i, isError));
                continue;
            }
            if (tokens[i - 1].Text == "&" && tokens[i - 1].End == tokens[i].Start)
                shared.Add(name);
            if (!reads.TryGetValue(name, out var places))
                reads[name] = places = [];
            places.Add(i);
        }
        // A number can be a part of a larger value beside such a variable, or the state that only the C library reads.
        var hasOther = hasPlaces || shared.Any(IsOnStack) || tokens.Any(t => t.Kind == PseudoTokenKind.Word && ForExceptions().IsMatch(t.Text));
        var errors = values.Where(v => v.IsError).Select(v => v.Variable).ToHashSet(StringComparer.Ordinal);
        values.RemoveAll(v => shared.Contains(v.Variable) || isStackRead && IsOnStack(v.Variable) || hasOther && IsOnStack(v.Variable) && !errors.Contains(v.Variable));
        if (values.Count == 0)
            yield break;

        var flow = new PseudoFlow(tokens);
        foreach (var (variable, at, isError) in values)
        {
            var (read, stored) = (reads.GetValueOrDefault(variable) ?? [], stores[variable]);
            var own = at + 1; // The value is stored at the end of its own statement.
            while (!stored.Contains(own))
                own++;
            if (flow.From(own, read.Contains, stored.Contains) is { IsFound: false, IsAtEnd: true })
                yield return (variable, tokens[at].Line, isError);
        }

        // "local_8 = DAT_00403000 ^ (uint)&stack0xfffffffc": only a number, with which the function finds out at its end whether
        // something wrote over the stack: "local_8 ^ (uint)&stack0xfffffffc".
        bool IsCookie(int at)
        {
            if (!(at >= 8 && tokens[at].Text == "stack0xfffffffc" && tokens[at - 1].Text == "&" && tokens[at - 2].Text == ")" && tokens[at - 3].Kind == PseudoTokenKind.Word && tokens[at - 4].Text == "("
                && tokens[at - 5].Text == "^"))
            {
                return false;
            }
            if (!tokens[at - 6].Text.StartsWith("DAT_", StringComparison.Ordinal) && tokens[at - 6].Text.TrimStart('_') != "security_cookie")
                return cookies.Contains(tokens[at - 6].Text);
            if (tokens[at - 7].Text == "=")
                cookies.Add(tokens[at - 8].Text);
            return true;
        }

        // The result of GetLastError: true. A number: false. Anything else: null.
        bool? IsError(int from) => Reader.Bare(Statement(tokens, from)) switch
        {
            [{ Text: "GetLastError" }, { Text: "(" }, { Text: ")" }] => true,
            // The engine also stores where a call returns to.
            [{ Kind: PseudoTokenKind.Number } number] => NumberOf(number.Text) is { } value && range?.Holds(value) != true ? false : null,
            [{ Text: "-" }, { Kind: PseudoTokenKind.Number }] => false,
            _ => null,
        };
    }

    /// <summary>Whether a statement begins here that only gives a variable another value.</summary>
    private static bool IsStore(IReadOnlyList<PseudoToken> tokens, int at) => at > 0 && at + 1 < tokens.Count && tokens[at + 1].Text == "=" && IsStatement(tokens, at);

    /// <summary>For each variable, the ends of the statements that give it another value.</summary>
    private static Dictionary<string, HashSet<int>> StoresIn(IReadOnlyList<PseudoToken> tokens, int first, Func<string, bool> isWanted)
    {
        var stores = new Dictionary<string, HashSet<int>>(StringComparer.Ordinal);
        string? open = null;
        for (var i = first; i < tokens.Count; i++)
        {
            if (tokens[i].Kind == PseudoTokenKind.Word && isWanted(tokens[i].Text))
            {
                stores.TryAdd(tokens[i].Text, []);
                if (IsStore(tokens, i))
                    open = tokens[i].Text;
            }
            else if (open is not null && (tokens[i].Text is ";" or "{" or "}" || i == tokens.Count - 1))
            {
                stores[open].Add(i);
                open = null;
            }
        }
        return stores;
    }

    /// <summary>The names in the declarations at the start of a body, the place of the first statement behind them, and whether one on the stack has a size.</summary>
    private static (HashSet<string> Names, int End, bool HasPlaces) VariablesFrom(IReadOnlyList<PseudoToken> tokens, int first)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        var hasPlaces = false;
        while (true)
        {
            // "undefined4 *puVar1;", also with a size behind the name.
            var at = first;
            // zword writes the variables of the program here too.
            if (at < tokens.Count && tokens[at].Text == "extern")
            {
                while (at < tokens.Count && tokens[at].Text != ";")
                    at++;
                first = at + 1;
                continue;
            }
            while (at < tokens.Count && (tokens[at].Kind == PseudoTokenKind.Word && tokens[at].Text is not ("return" or "goto" or "else" or "do") || tokens[at].Text == "*"))
                at++;
            if (at >= tokens.Count || at < first + 2 || tokens[at - 1].Kind != PseudoTokenKind.Word || tokens[at].Text is not (";" or "["))
                return (names, first, hasPlaces);
            // Something with a size is handed over without "&".
            if (tokens[at].Text == ";")
                names.Add(tokens[at - 1].Text);
            else
                hasPlaces |= IsOnStack(tokens[at - 1].Text);
            while (at < tokens.Count && tokens[at].Text != ";")
                at++;
            first = at + 1;
        }
    }

    /// <summary>The names that the C library of Visual C++ and of others has for it. The two that Ghidra cannot tell apart have a mark.</summary>
    [GeneratedRegex(@"^(?:FID_conflict:)?_*(?:tmainCRTStartup|w?mainCRTStartup|w?WinMainCRTStartup|scrt_common_main(?:_seh)?|entry)\z", RegexOptions.CultureInvariant)]
    private static partial Regex StartName();

    /// <summary>Those that call the main function themselves. The others can also only call one of these.</summary>
    [GeneratedRegex(@"_(?:tmainCRTStartup|scrt_common_main_seh)\z", RegexOptions.CultureInvariant)]
    private static partial Regex StartsItself();

    /// <summary>What stands in the code of a function that handles exceptions.</summary>
    [GeneratedRegex("ExceptionList|FS_OFFSET|SEH_prolog|EH_prolog|except_handler|CxxFrameHandler", RegexOptions.CultureInvariant)]
    private static partial Regex ForExceptions();
}
