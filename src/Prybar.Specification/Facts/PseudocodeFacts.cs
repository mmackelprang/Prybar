using System.Globalization;
using System.Text.RegularExpressions;
using Prybar.Core.Models;
using Prybar.Core.Utilities;
using Prybar.Export.Generators;
using Prybar.Native;

namespace Prybar.Specification.Facts;

/// <summary>
/// Reads from pseudocode what a program asks of Windows, what it tells its user, how it ends, in which order it works, and
/// its other texts. What the engine did not find is said not to be known, and never guessed. A subject or value has no
/// address and no name that was made from one, because both are others in the next build.
/// </summary>
internal static partial class PseudocodeFacts
{
    internal const string Unnamed = "unnamed function";

    /// <summary>
    /// The subject for one without a name that is only handed over. With the other one, its facts would be joined with those of
    /// functions that were known before it, and change them.
    /// </summary>
    internal const string UnnamedHandedOver = "unnamed function behind a handed-over address";
    internal const string PartialLimit = "The engine did not get all of this function, so what stands around it can be missing.";
    internal const string NotOwnLimit = "The function is not known to be the program's own. It can belong to the compiler or a library.";
    internal const string InStartLimit = "This is in the code with which the C library starts the program.";
    internal const string StepLimit = "This is the order of the text. Loops and jumps can change it.";
    internal const string ToolNote = "The pseudocode was made from the program by a tool, and it can be wrong.";
    internal const string NoStartNote = "The function with which the program starts was not found. \"called by\" in the head of each file leads upwards.";

    /// <summary>A value that does not stand in the call. It can be a fixed one all the same: the code can put it into the variable before.</summary>
    internal const string NotFixed = "(a variable or expression)";

    /// <summary>What an earlier Prybar wrote for it, which said too much.</summary>
    internal const string NotFixedBefore = "(not a fixed value)";
    private const string NotKnown = "(not known)";
    private const string AnAddress = "(an address in the program)";

    /// <summary>With this, zword says in the code what it could not translate.</summary>
    private const string EngineRemark = "__opaque";

    /// <summary>How many different texts become facts. A program without debug names has those of its libraries too.</summary>
    private const int MaxTexts = 500;

    /// <summary>A quote is only so long that a person still reads it.</summary>
    private const int MaxQuote = 2000;

    /// <summary>The same for the calls of the function with which the program starts.</summary>
    private const int MaxSteps = 2000;

    /// <summary>A value that can be read has fewer tokens, also with its casts. More are not looked at, so that calls in calls take no time.</summary>
    private const int MaxTokens = 64;

    /// <summary>What shows a text to the user, and which argument it is.</summary>
    private static readonly Dictionary<string, int> Shows = new(StringComparer.Ordinal)
    {
        ["printf"] = 0, ["wprintf"] = 0, ["puts"] = 0, ["fputs"] = 0, ["fprintf"] = 1, ["perror"] = 0,
        ["MessageBoxA"] = 1, ["MessageBoxW"] = 1, ["OutputDebugStringA"] = 0, ["OutputDebugStringW"] = 0,
    };

    private static readonly HashSet<string> Formats = ["printf", "wprintf", "fprintf"];

    /// <summary>What ends the program. The value is the place of the exit code; -1 when there is none.</summary>
    private static readonly Dictionary<string, int> Ends = new(StringComparer.Ordinal) { ["exit"] = 0, ["_exit"] = 0, ["ExitProcess"] = 0, ["abort"] = -1, ["TerminateProcess"] = 1 };

    /// <summary>The functions of the C library. A 32-bit program that holds the library can have them with one more underscore.</summary>
    private static readonly HashSet<string> InCLibrary = ["printf", "wprintf", "puts", "fputs", "fprintf", "perror", "exit", "_exit", "abort"];

    /// <param name="copies">All copies, in the order of their names.</param>
    /// <param name="program">The hash of the program; null when it is no native one.</param>
    /// <param name="ct">Cancels the reading.</param>
    public static FoundFacts Extract(IReadOnlyList<(EvidenceFile File, string Text)> copies, string? program, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(copies);
        var heads = copies.Where(c => PseudocodeFile.IsOne(c.File.File)).Select(c => PseudocodeFile.Parse(c.File, c.Text)).ToList();
        if (heads.Count == 0)
            return new FoundFacts([], []);

        var functions = heads.Where(h => !h.IsStart).GroupBy(h => FolderOf(h.Evidence), StringComparer.Ordinal).ToDictionary(g => g.Key, g => new Functions(g), StringComparer.Ordinal);
        foreach (var (file, text) in copies.Where(c => c.File.File.EndsWith("/" + EvidenceCopies.FunctionsFile, StringComparison.Ordinal)))
        {
            if (functions.TryGetValue(FolderOf(file), out var known))
                known.AddNotCopied(text);
        }
        var ranges = NativeBuilds.RangesOf(copies);

        var found = new Found();
        found.Facts.Note(ToolNote);
        var hasStart = program is null;
        // Only so many texts become facts, so the functions that an earlier Prybar did not know come last.
        foreach (var head in heads.Where(h => !h.IsStart).OrderBy(h => h.IsHandedOver))
        {
            ct.ThrowIfCancellationRequested();
            var ofFolder = functions[FolderOf(head.Evidence)];
            var isStart = head.Evidence.BinarySha256 == program && head.Origin != CodeOrigin.Library && EntryName().IsMatch(head.Function);
            hasStart |= isStart;
            // Parsed again, because a file keeps its tokens, and those of a large program need much memory.
            var file = PseudocodeFile.Parse(head.Evidence, head.Text);
            var range = RangeOf(head.Evidence.BinarySha256);
            new Reader(file, ofFolder, range, found).Read(isStart);
            foreach (var (variable, line, isError) in UnreadValues(file, range))
                found.IsUnread(head.Evidence, line, variable, isError);
        }
        if (program is not null && FindMain(heads, program, RangeOf(program)) is { } main)
        {
            AddMain(main, heads.Exists(h => h.Evidence.BinarySha256 == program && h.HasNameFromDebugFile), found.Facts);
        }
        else if (!hasStart)
        {
            var missing = functions.Values.Where(f => f.Program == program).SelectMany(f => f.WithoutPseudocode).FirstOrDefault(n => EntryName().IsMatch(n));
            found.Facts.Note(missing is null ? NoStartNote : $"The steps of {missing} are not known, because its pseudocode is missing.");
        }
        return found.ToFacts();

        NativeBuilds.AddressRange? RangeOf(string sha256) => ranges.TryGetValue(sha256, out var known) ? known : null;
    }

    /// <summary>Whether the engine made the name of the function from an address, so that a fact says <see cref="Unnamed"/> or <see cref="UnnamedHandedOver"/>.</summary>
    internal static bool IsUnnamed(PseudocodeFile file) => IsUnnamed(Functions.NameOf(file));

    internal static bool IsUnnamed(string subject) => subject is Unnamed or UnnamedHandedOver;

    /// <summary>Whether a variable is on the stack. Its name can end with its place there, which is no address of the program.</summary>
    internal static bool IsOnStack(string name) => OnStack().IsMatch(name);

    private static string FolderOf(EvidenceFile file) => file.File[..file.File.LastIndexOf('/')];

    private static ulong? NumberOf(string text)
    {
        var digits = text.AsSpan().TrimEnd("uUlL");
        return digits.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            ? ulong.TryParse(digits[2..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var hex) ? hex : null
            : ulong.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : null;
    }

    // ── Results ──────────────────────────────────────────────────────────────

    /// <summary>What was found in all files.</summary>
    private sealed class Found
    {
        /// <summary>How many files a note names, and how many lines of each.</summary>
        private const int Shown = 5;

        private readonly HashSet<(string, string)> _texts = [];
        private readonly HashSet<(string, string)> _moreTexts = [];
        private readonly HashSet<(string, string)> _otherTexts = [];
        private readonly List<(string File, int Line)> _notOwn = [];
        private readonly List<(string File, int Line)> _signs = [];
        private readonly List<(string File, int Line)> _messages = [];
        private readonly List<(string File, int Line)> _exits = [];
        private readonly List<(string File, int Line)> _cut = [];
        private readonly List<(string File, int Line, string Variable)> _errors = [];
        private readonly List<(string File, int Line, string Variable)> _numbers = [];

        public FactList Facts { get; } = new();

        /// <summary>Whether the text can still be a fact. The same one again in a function is no other text.</summary>
        public bool Takes(string subject, string text)
        {
            if (_texts.Contains((subject, text)) || _texts.Count < MaxTexts && _texts.Add((subject, text)))
                return true;
            _moreTexts.Add((subject, text));
            return false;
        }

        /// <summary>A text of a function that can belong to the compiler or a library.</summary>
        public void IsNotOwn(EvidenceFile file, int line, string subject, string text)
        {
            if (_otherTexts.Add((subject, text)))
                _notOwn.Add((file.File, line));
        }

        /// <summary>A text with characters that say nothing.</summary>
        public void HasSigns(EvidenceFile file, int line) => _signs.Add((file.File, line));

        public void NoMessage(EvidenceFile file, int line) => _messages.Add((file.File, line));

        public void NoExitCode(EvidenceFile file, int line) => _exits.Add((file.File, line));

        public void IsCut(EvidenceFile file, int line) => _cut.Add((file.File, line));

        /// <summary>A result of <c>GetLastError</c> or a number in a variable that nothing reads afterwards.</summary>
        public void IsUnread(EvidenceFile file, int line, string variable, bool isError) => (isError ? _errors : _numbers).Add((file.File, line, variable));

        public FoundFacts ToFacts()
        {
            NoteUnread(_errors, "result of GetLastError is", "results of GetLastError are");
            NoteUnread(_numbers, "number is", "numbers are");
            // One note for all files: a program can have thousands of them.
            Note(_messages, "message was not read, because it is made at another place or while the program runs", "messages were not read, because they are made at another place or while the program runs");
            Note(_exits, "exit code was not read, because it is only known when the program runs", "exit codes were not read, because they are only known when the program runs");
            Note(_cut, "text was not read, because only its beginning is known", "texts were not read, because only their beginnings are known");
            Note(_signs, "text was not read, because of its characters: it is an icon, or code that the tool took for a text", "texts were not read, because of their characters: they are icons, or code that the tool took for a text");
            Note(_notOwn, "text was left out, because it is in a function that is not known to be the program's own", "texts were left out, because they are in functions that are not known to be the program's own");
            if (_moreTexts.Count > 0)
                Facts.Note($"{_moreTexts.Count} more {(_moreTexts.Count == 1 ? "text in the code was" : "texts in the code were")} left out, because only the first {MaxTexts} are facts.");
            return Facts.ToFacts();
        }

        private void NoteUnread(List<(string File, int Line, string Variable)> places, string one, string many)
        {
            if (places.Count == 0)
                return;
            var files = places.GroupBy(p => p.File, StringComparer.Ordinal).ToList();
            var shown = files.Take(Shown).Select(f => $"{f.Key} line {string.Join(", ", f.Take(Shown).Select(p => $"{p.Line} ({p.Variable})"))}{(f.Count() > Shown ? " and more" : "")}");
            Facts.Note($"{places.Count} {(places.Count == 1 ? one + " stored in a variable" : many + " stored in variables")} that nothing reads afterwards by {(places.Count == 1 ? "its name" : "their names")}: {string.Join("; ", shown)}{(files.Count > Shown ? $"; and {files.Count - Shown} more files" : "")}. A call can still read it through the address of a neighbor, or the engine can have lost the use, for example as the value that the function returns.");
        }

        private void Note(List<(string File, int Line)> places, string one, string many)
        {
            if (places.Count == 0)
                return;
            var files = places.GroupBy(p => p.File, p => p.Line, StringComparer.Ordinal).ToList();
            var shown = files.Take(Shown).Select(f => $"{f.Key} line {string.Join(", ", f.Distinct().Order().Take(Shown))}{(f.Distinct().Count() > Shown ? " and more" : "")}");
            Facts.Note($"{places.Count} {(places.Count == 1 ? one : many)}: {string.Join("; ", shown)}{(files.Count > Shown ? $"; and {files.Count - Shown} more files" : "")}.");
        }
    }

    // ── Functions ────────────────────────────────────────────────────────────

    /// <summary>The functions of one program or library, by the names that the code has for them.</summary>
    private sealed class Functions
    {
        private const string Thunk = "thunk_";
        private readonly Dictionary<string, (string Name, CodeOrigin Origin)> _all = new(StringComparer.Ordinal);

        public Functions(IEnumerable<PseudocodeFile> copied)
        {
            foreach (var file in copied)
            {
                Program ??= file.Evidence.BinarySha256;
                HasOwn |= file.Origin == CodeOrigin.Own;
                Add(file.Function, NameOf(file), file.Origin);
            }
        }

        public string? Program { get; }

        /// <summary>Whether the debug file tells the code of the program from that of its libraries.</summary>
        public bool HasOwn { get; }

        /// <summary>Functions that can hold code of the program and have none in the evidence.</summary>
        public List<string> WithoutPseudocode { get; } = [];

        /// <param name="list">The text of <c>functions.txt</c>.</param>
        public void AddNotCopied(string list)
        {
            foreach (var line in list.Split('\n'))
            {
                if (line.Split('\t') is not [var name, var origin, _, var reason])
                    continue;
                if (reason == PseudocodeCopies.NoPseudocode)
                    WithoutPseudocode.Add(name);
                // A stub that is not the program's own leads to another file.
                if (origin == "own" || origin == "unknown" && reason == PseudocodeCopies.NoPseudocode)
                    Add(name, IsMadeUp(name) ? Unnamed : name, origin == "own" ? CodeOrigin.Own : CodeOrigin.Unknown);
            }
        }

        private void Add(string name, string shown, CodeOrigin origin)
        {
            var key = InCode(name);
            if (!_all.TryGetValue(key, out var known) || Rank(known.Origin) < Rank(origin))
                _all[key] = (shown, origin);

            static int Rank(CodeOrigin origin) => origin switch { CodeOrigin.Own => 2, CodeOrigin.Unknown => 1, _ => 0 };
        }

        /// <summary>The code has <c>_</c> for the quotes of a name such as <c>`vector_deleting_destructor'</c>.</summary>
        private static string InCode(string name) => name.Replace('`', '_').Replace('\'', '_').Replace(' ', '_');

        /// <summary>The function that a call means; null when the program has none with this name.</summary>
        /// <param name="name">The name in the call.</param>
        /// <param name="scopes">The namespaces and classes around the call, the innermost first. Ghidra leaves them out.</param>
        public (string Name, CodeOrigin Origin)? Find(string name, IReadOnlyList<string> scopes)
        {
            foreach (var scope in scopes)
            {
                if (_all.TryGetValue(InCode(scope + "::" + name), out var inside))
                    return inside;
            }
            while (true)
            {
                if (_all.TryGetValue(InCode(name), out var function))
                    return function;
                if (!name.StartsWith(Thunk, StringComparison.Ordinal))
                    return null;
                name = name[Thunk.Length..];
            }
        }

        public static string NameOf(PseudocodeFile file) => file.IsGeneratedName || file.Function.StartsWith(Thunk, StringComparison.Ordinal) && IsMadeUp(file.Function) ? file.IsHandedOver ? UnnamedHandedOver : Unnamed : file.Function;

        private static bool IsMadeUp(string name)
        {
            while (name.StartsWith(Thunk, StringComparison.Ordinal))
                name = name[Thunk.Length..];
            return EngineNames.IsMadeUp(name);
        }

        /// <summary>The namespaces and classes in a name, the innermost first.</summary>
        public static List<string> ScopesOf(string name)
        {
            var scopes = new List<string>();
            var depth = 0;
            for (var at = 0; at + 1 < name.Length && scopes.Count < 10; at++)
            {
                if (depth == 0 && name[at] == ':' && name[at + 1] == ':')
                {
                    scopes.Insert(0, name[..at]);
                    at++;
                }
                else if (name[at] is '<' or '>')
                {
                    depth += name[at] == '<' ? 1 : -1;
                }
            }
            return scopes;
        }
    }

    // ── Values ───────────────────────────────────────────────────────────────

    private enum ValueKind
    {
        /// <summary>A text, without quotes and escapes.</summary>
        Text,

        /// <summary>A number or a name for one.</summary>
        Number,

        /// <summary>The address of something in the program.</summary>
        Address,

        /// <summary>A text of which only the beginning is known.</summary>
        CutText,

        /// <summary>A text with characters that say nothing.</summary>
        Signs,

        /// <summary>The engine did not find it, or is not certain.</summary>
        NotKnown,
        NotFixed,
    }

    private readonly record struct Value(ValueKind Kind, string Text = "");

    // ── One function ─────────────────────────────────────────────────────────

    private sealed class Reader(PseudocodeFile file, Functions functions, NativeBuilds.AddressRange? range, Found found)
    {
        private readonly string _subject = Functions.NameOf(file);
        private readonly List<string> _scopes = Functions.ScopesOf(file.Function);
        private readonly string[] _partial = file.IsPartial || file.Gaps().Any(g => LostParts().IsMatch(g)) ? [PartialLimit] : [];
        private readonly string[] _notOwn = functions.HasOwn && file.Origin != CodeOrigin.Own ? [NotOwnLimit] : [];
        private readonly string[] _inStart = file.IsUnnamedStart ? [InStartLimit] : [];
        private readonly int[] _changed = [.. file.Evidence.ChangedLines.Order()];

        /// <summary>The texts of other facts of this function, the places of the calls that were left out, and of the texts with a note.</summary>
        private readonly HashSet<string> _used = new(StringComparer.Ordinal);
        private readonly List<(int Start, int End)> _done = [];
        private readonly HashSet<int> _noted = [];
        private int[]? _starts;
        private string[]? _lines;

        public void Read(bool isStart)
        {
            var streams = StreamCalls();
            foreach (var call in file.Calls)
            {
                // A stub has the name of the function that it leads to.
                if (call.Name.TrimStart('_') == file.Function.TrimStart('_') || IsMethod(call) || TargetOf(call)?.Origin == CodeOrigin.Own)
                    continue;
                var name = NameOf(call);
                if (WindowsCalls.Find(name) is { } known)
                    AddSystemCall(call, known);
                else if (Shows.TryGetValue(name, out var text))
                    AddMessage(call, text, Formats.Contains(name));
                else if (streams.ContainsKey(call.Start))
                    AddStreamed(call);
                else if (Ends.TryGetValue(name, out var code))
                    AddEnd(call, code, name == "TerminateProcess");
            }
            if (isStart)
                AddSteps(streams);
            AddTexts();
        }

        /// <summary>The name as the lists of functions have it.</summary>
        private static string NameOf(PseudoCall call) =>
            call.Name.StartsWith('_') && InCLibrary.Contains(call.Name[1..]) && !InCLibrary.Contains(call.Name) ? call.Name[1..] : call.Name;

        /// <summary>A method of an object, which only has the name of a function of Windows.</summary>
        private bool IsMethod(PseudoCall call) => file.Text.AsSpan(0, call.Start).TrimEnd() is [.., '.'] or [.., '-', '>'];

        private (string Name, CodeOrigin Origin)? TargetOf(PseudoCall call)
        {
            var isGlobal = file.Text.AsSpan(0, call.Start).EndsWith("::", StringComparison.Ordinal);
            return functions.Find(call.Name, isGlobal ? [] : _scopes);
        }

        // ── Calls ────────────────────────────────────────────────────────────

        private void AddSystemCall(PseudoCall call, WindowsCall known)
        {
            var values = known.Parameters.Select((p, i) => i < call.Arguments.Count ? ValueOf(call, i, p) : new Value(ValueKind.NotKnown)).ToList();
            var shown = known.Parameters.Zip(values, (p, v) => $"{p} = {Shown(v)}");
            if (Add(FactKind.SystemCall, call, $"{WindowsCalls.NameOf(call.Name)}({string.Join(", ", shown)})"))
                _used.UnionWith(values.Where(v => v.Kind == ValueKind.Text).Select(v => v.Text));
        }

        private static string Shown(Value value) => value.Kind switch
        {
            ValueKind.Text => $"\"{value.Text.Replace("\"", "\\\"", StringComparison.Ordinal)}\"",
            ValueKind.Number => value.Text,
            ValueKind.Address => AnAddress,
            ValueKind.NotFixed => NotFixed,
            _ => NotKnown,
        };

        private void AddMessage(PseudoCall call, int argument, bool isFormat)
        {
            var value = argument < call.Arguments.Count ? ValueOf(call, argument) : new Value(ValueKind.NotKnown);
            if (value.Kind is ValueKind.CutText or ValueKind.Signs)
                return; // It has a note of its own.
            if (value.Kind != ValueKind.Text)
            {
                found.NoMessage(file.Evidence, call.Line);
            }
            else if (HasWords(isFormat ? FormatPlace().Replace(value.Text, "") : value.Text))
            {
                if (Add(FactKind.Message, call, value.Text))
                    _used.Add(value.Text);
            }
            else
            {
                _used.Add(value.Text);
                if (HasWords(value.Text)) // Such as "%s\n".
                    found.NoMessage(file.Evidence, call.Line);
            }
        }

        private static bool HasWords(string text) => !string.IsNullOrWhiteSpace(text);

        private void AddStreamed(PseudoCall call)
        {
            // Numbers and variables between the texts are no messages by themselves.
            if (ValueOf(call, 1) is { Kind: ValueKind.Text } text && HasWords(text.Text) && Add(FactKind.Message, call, text.Text))
                _used.Add(text.Text);
        }

        /// <summary>The calls of <c>operator&lt;&lt;</c> that write to the console, also those that go on with the result of another one.</summary>
        private Dictionary<int, int> StreamCalls()
        {
            var streams = new Dictionary<int, int>(); // From the start of each to its end.
            // A call in an argument comes later in the list.
            foreach (var call in file.Calls.Reverse())
            {
                if (call.Arguments.Count < 2 || !IsStreamOperator().IsMatch(call.Name) || TargetOf(call)?.Origin == CodeOrigin.Own)
                    continue;
                var stream = Bare(call.Arguments[0]);
                if (stream.Count > 1 && stream[0] is { Kind: PseudoTokenKind.Sign, Text: "&" or "*" })
                    stream = stream[1..];
                if (stream is [{ Kind: PseudoTokenKind.Word, Text: var name }] ? IsConsole().IsMatch(name) : stream.Count > 0 && streams.TryGetValue(stream[0].Start, out var end) && stream[^1].End == end)
                    streams.Add(call.Start, call.End);
            }
            return streams;
        }

        private void AddEnd(PseudoCall call, int argument, bool canBeOther)
        {
            if (argument < 0)
            {
                Add(FactKind.Failure, call, "aborts the program");
                return;
            }
            if (argument >= call.Arguments.Count || ValueOf(call, argument) is not { Kind: ValueKind.Number, Text: var text } || ExitCode(text) is not { } code)
                found.NoExitCode(file.Evidence, call.Line);
            else
                Add(FactKind.Failure, call, canBeOther && !IsThisProcess(call.Arguments[0]) ? $"ends a process with exit code {code}" : $"exit code {code}");
        }

        /// <summary>A small number as Windows shows it. A large one is a code of Windows, which has hexadecimal digits in its documentation.</summary>
        private static string? ExitCode(string number)
        {
            if (NumberOf(number.TrimStart('-')) is not { } digits)
                return null;
            // Windows keeps 32 bits of it, so 0xffffffff and -1 are the same.
            var code = unchecked((int)(number[0] == '-' ? 0 - digits : digits));
            return code is >= -0x10000 and < 0x10000 ? code.ToString(CultureInfo.InvariantCulture) : string.Create(CultureInfo.InvariantCulture, $"0x{code:X}");
        }

        private static bool IsThisProcess(IReadOnlyList<PseudoToken> argument) => Bare(argument) switch
        {
            [{ Text: "GetCurrentProcess" }, { Text: "(" }, { Text: ")" }] => true,
            [{ Kind: PseudoTokenKind.Number, Text: var number }] => NumberOf(number) is uint.MaxValue or ulong.MaxValue,
            [{ Text: "-" }, { Text: "1" }] => true,
            _ => false,
        };

        // ── Steps ────────────────────────────────────────────────────────────

        private void AddSteps(Dictionary<int, int> streams)
        {
            if (file.Tokens.Any(t => t.Kind == PseudoTokenKind.Word && t.Text[0] == '['))
            {
                found.Facts.Note($"The steps of {_subject} were left out: a line of it is hidden.");
                return;
            }
            // A call that is an argument of another one runs first, so the end of a call counts.
            var steps = file.Calls.OrderBy(c => c.End).Select(c => StepOf(c, streams)).OfType<string>().ToList();
            if (steps.Count == 0)
            {
                found.Facts.Note($"No steps of {_subject} were found, because none of its calls is known to lead to a function of the program.");
                return;
            }
            var (shown, length) = (0, 0);
            while (shown < steps.Count && (shown == 0 || length + steps[shown].Length <= MaxSteps))
                length += steps[shown++].Length + EntryPointFacts.Then.Length;
            var more = steps.Count - shown;
            var value = string.Join(EntryPointFacts.Then, steps.Take(shown).Concat(more == 0 ? [] : [$"and {more} more {(more == 1 ? "call" : "calls")}"]));
            if (FactList.HasMark(value))
            {
                found.Facts.Note($"The steps of {_subject} were left out: a value in its lines is hidden.");
                return;
            }
            var line = LineOfSignature();
            found.Facts.AddKnown(file.Evidence, FactKind.Step, _subject, value, line, QuoteOf(line, line, 0), EvidenceKind.Derivation, [StepLimit, .. _partial]);
        }

        private string? StepOf(PseudoCall call, Dictionary<int, int> streams)
        {
            var target = TargetOf(call);
            if (target?.Origin == CodeOrigin.Own)
                return target.Value.Name;
            // Messages and the end of the program are facts of their own.
            if (IsMethod(call) || target?.Origin == CodeOrigin.Library || Shows.ContainsKey(NameOf(call)) || Ends.ContainsKey(NameOf(call)) || streams.ContainsKey(call.Start))
                return null;
            return target?.Name ?? (WindowsCalls.Find(call.Name) is null ? null : WindowsCalls.NameOf(call.Name));
        }

        private int LineOfSignature()
        {
            var tokens = file.Tokens;
            for (var i = 0; i + 1 < tokens.Count; i++)
            {
                if (tokens[i].Kind == PseudoTokenKind.Word && tokens[i].Text == file.Function && tokens[i + 1].Text == "(")
                    return tokens[i].Line;
            }
            return tokens[0].Line;
        }

        // ── Texts ────────────────────────────────────────────────────────────

        private void AddTexts()
        {
            var isOwn = _notOwn.Length == 0;
            var tokens = file.Tokens;
            var (next, doneUpTo) = (0, 0);
            for (var i = 0; i < tokens.Count; i++)
            {
                var token = tokens[i];
                for (; next < _done.Count && _done[next].Start <= token.Start; next++)
                    doneUpTo = Math.Max(doneUpTo, _done[next].End);
                var first = i;
                string? text;
                if (PseudocodeFile.IsLiteral(token))
                {
                    while (i + 1 < tokens.Count && PseudocodeFile.IsLiteral(tokens[i + 1]))
                        i++;
                    text = TextOf(tokens, first, i - first + 1);
                    if (text is null && isOwn)
                        NoteOnce(ValueKind.CutText, token);
                }
                else
                {
                    text = token.Kind switch
                    {
                        PseudoTokenKind.Number => file.TextAt(token.Text),
                        PseudoTokenKind.Word when IsLabel(token.Text) || first > 0 && IsAddressOf(tokens[first - 1], token) => file.TextAt(token.Text),
                        _ => null,
                    };
                }
                if (text is not null && HasSigns(text))
                {
                    if (isOwn)
                        NoteOnce(ValueKind.Signs, token);
                    continue;
                }
                if (text is null || token.Start < doneUpTo || first > 1 && tokens[first - 1].Text == "(" && tokens[first - 2].Text == EngineRemark || !HasWords(text) || _used.Contains(text))
                    continue;
                if (!isOwn)
                {
                    found.IsNotOwn(file.Evidence, token.Line, _subject, text);
                    continue;
                }
                var last = tokens[i].Line;
                if (FactList.HasMark(text) || IsChanged(token.Line, last))
                    found.Facts.LeaveOut(file.Evidence);
                else if (found.Takes(_subject, text))
                    found.Facts.AddKnown(file.Evidence, FactKind.Text, _subject, text, token.Line, QuoteOf(token.Line, last, token.Start), EvidenceKind.Derivation, _partial);
            }
        }

        /// <summary>Whether Ghidra made the name from a text. Such a name stands for the address of the text.</summary>
        private static bool IsLabel(string name) => name.Length > 2 && name[0] is 's' or 'u' && name[1] == '_';

        /// <summary>The sign for "and" has spaces around it.</summary>
        private static bool IsAddressOf(PseudoToken sign, PseudoToken name) => sign is { Kind: PseudoTokenKind.Sign, Text: "&" } && sign.End == name.Start;

        /// <summary>The whole text of literals that follow each other; null when a part of it is not known.</summary>
        private string? TextOf(IReadOnlyList<PseudoToken> tokens, int first, int count)
        {
            var end = tokens[first + count - 1].End;
            // Both engines say it directly behind the text.
            var rest = file.Text.AsSpan(end, Math.Min(file.Text.Length - end, 80));
            if (rest.StartsWith(" /* TRUNCATED", StringComparison.Ordinal))
                return null;
            if (file.CutAt(tokens[first + count - 1]) is { } address)
                return file.TextAt(address);
            var parts = new string[count];
            for (var i = 0; i < count; i++)
            {
                if (!PseudocodeFile.IsWhole(tokens[first + i]))
                    return null; // The code ends in it.
                parts[i] = PseudocodeFile.Decode(tokens[first + i]);
            }
            return Whole(string.Concat(parts));
        }

        /// <summary>Notes a text that is no fact, also when more than one part of the code looks at it.</summary>
        private Value NoteOnce(ValueKind kind, PseudoToken text)
        {
            if (_noted.Add(text.Start))
            {
                if (kind == ValueKind.CutText)
                    found.IsCut(file.Evidence, text.Line);
                else
                    found.HasSigns(file.Evidence, text.Line);
            }
            return new Value(kind);
        }

        /// <summary>Whether it has characters for private use. They are icons, or Ghidra took code for a text: code often has such numbers.</summary>
        private static bool HasSigns(string text) => text.AsSpan().ContainsAnyInRange('\uE000', '\uF8FF');

        /// <summary>Half of a character is not kept in a file, and then the fact would be another one after it was read again.</summary>
        private static string Whole(string text) => text.AsSpan().ContainsAnyInRange('\uD800', '\uDFFF') ? string.Concat(text.EnumerateRunes()) : text;

        // ── Values ───────────────────────────────────────────────────────────

        private Value ValueOf(PseudoCall call, int argument, string parameter = "")
        {
            var tokens = call.Arguments[argument];
            // zword marks what it is not certain about.
            if (tokens.Count == 0 || file.Text.AsSpan(call.Start, tokens[0].Start - call.Start).TrimEnd().EndsWith("/*?*/", StringComparison.Ordinal))
                return new Value(ValueKind.NotKnown);
            var bare = Bare(tokens);
            if (bare.Count > 0 && bare.All(PseudocodeFile.IsLiteral))
            {
                return TextOf(bare, 0, bare.Count) is not { } text ? NoteOnce(ValueKind.CutText, bare[0])
                    : HasSigns(text) ? NoteOnce(ValueKind.Signs, bare[0]) : new Value(ValueKind.Text, text);
            }
            return bare switch
            {
                [{ Kind: PseudoTokenKind.Number } number] => OfNumber(number.Text),
                [{ Text: "-" }, { Kind: PseudoTokenKind.Number } number] => new Value(ValueKind.Number, "-" + Written(number.Text)),
                [{ Kind: PseudoTokenKind.Text } character] => new Value(ValueKind.Number, character.Text[character.Text.IndexOf('\'', StringComparison.Ordinal)..]),
                [{ Kind: PseudoTokenKind.Word } word] => OfWord(word.Text, parameter),
                [{ Text: "&" }, { Kind: PseudoTokenKind.Word } word] => OfAddress(word.Text) ?? new Value(ValueKind.NotFixed),
                _ => new Value(ValueKind.NotFixed),
            };
        }

        private Value OfNumber(string number) => file.TextAt(number) is { } text ? new Value(ValueKind.Text, text)
            : NumberOf(number) is { } value && IsInProgram(value) ? new Value(ValueKind.Address)
            : new Value(ValueKind.Number, Written(number));

        /// <summary>The number in one form. One digit is the same in each.</summary>
        private static string Written(string number) => NumberOf(number) is not { } value ? number
            : value < 10 || !number.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? value.ToString(CultureInfo.InvariantCulture)
            : string.Create(CultureInfo.InvariantCulture, $"0x{value:X}");

        private bool IsInProgram(ulong address) => range?.Holds(address) == true;

        private Value OfWord(string word, string parameter)
        {
            if (word is "true" or "false" or "TRUE" or "FALSE" or "NULL" || parameter is "fInfoLevelId" or "fSearchOp" && WindowsConstant().IsMatch(word))
                return new Value(ValueKind.Number, word);
            // The name of a function stands for its address, and that of other data for what lies there.
            return (IsLabel(word) || CodeName().IsMatch(word) ? OfAddress(word) : null)
                ?? new Value(functions.Find(word, _scopes) is null ? ValueKind.NotFixed : ValueKind.Address);
        }

        private Value? OfAddress(string name) => file.TextAt(name) is { } text ? new Value(ValueKind.Text, text)
            : AddressInName().Match(name) is { Success: true } match && NumberOf("0x" + match.Groups["address"].Value) is { } address && !OnStack().IsMatch(name)
                && (range is null ? DataName().IsMatch(name) : IsInProgram(address)) ? new Value(ValueKind.Address)
            : null;

        /// <summary>The value without casts and brackets around it.</summary>
        public static ArraySegment<PseudoToken> Bare(IReadOnlyList<PseudoToken> argument)
        {
            var tokens = (ArraySegment<PseudoToken>)argument;
            while (tokens.Count > 0 && tokens[0] is { Kind: PseudoTokenKind.Sign, Text: "(" })
            {
                var (close, depth) = (0, 0);
                do
                {
                    if (tokens[close] is { Kind: PseudoTokenKind.Sign, Text: "(" or ")" } bracket)
                        depth += bracket.Text == "(" ? 1 : -1;
                    close++;
                }
                while (depth > 0 && close < tokens.Count && close < MaxTokens);
                if (depth > 0)
                    break;
                if (close == tokens.Count)
                    tokens = tokens[1..^1];
                else if (PseudocodeFile.IsCast(tokens, 0, close - 1))
                    tokens = tokens[close..];
                else
                    break;
            }
            return tokens;
        }

        // ── Places ───────────────────────────────────────────────────────────

        private bool Add(FactKind kind, PseudoCall call, string value)
        {
            var last = LineOf(call.End - 1);
            if (IsChanged(call.Line, last) || FactList.HasMark(value))
            {
                LeaveOut(call);
                return false;
            }
            found.Facts.AddKnown(file.Evidence, kind, _subject, value, call.Line, QuoteOf(call.Line, last, call.Start), EvidenceKind.Derivation, [.. _partial, .. _notOwn, .. _inStart]);
            return true;
        }

        private void LeaveOut(PseudoCall call)
        {
            found.Facts.LeaveOut(file.Evidence);
            _done.Add((call.Start, call.End));
        }

        private bool IsChanged(int first, int last)
        {
            var next = Array.BinarySearch(_changed, first);
            next = next < 0 ? ~next : next;
            return next < _changed.Length && _changed[next] <= last;
        }

        /// <summary>Whole lines, because the name of a function and its arguments can stand in different ones. Of a line that is too long, the part from the start on.</summary>
        private string QuoteOf(int first, int last, int start)
        {
            var quote = LineText(first);
            if (quote.Length > MaxQuote)
            {
                var from = Math.Max(start, file.Text.IndexOf(quote[..1], LineStart(first), StringComparison.Ordinal));
                var end = Math.Min(LineStart(first + 1) - 1, from + MaxQuote);
                return file.Text[from..(char.IsHighSurrogate(file.Text[end - 1]) ? end - 1 : end)].Trim();
            }
            for (var line = first + 1; line <= last && quote.Length + LineText(line).Length < MaxQuote; line++)
                quote += "\n" + LineText(line);
            return quote;
        }

        private string LineText(int line) => (_lines ??= [.. file.Text.Split('\n').Select(l => l.Trim())])[line - 1];

        private int LineOf(int position)
        {
            var index = Array.BinarySearch(Starts, position);
            return index >= 0 ? index + 1 : ~index;
        }

        /// <summary>Where a line begins. The one behind the last line begins behind the text.</summary>
        private int LineStart(int line) => line <= Starts.Length ? Starts[line - 1] : file.Text.Length + 1;

        private int[] Starts => _starts ??= [0, .. Enumerable.Range(0, file.Text.Length).Where(i => file.Text[i] == '\n').Select(i => i + 1)];
    }

    [GeneratedRegex(@"^_?(?:w?main|w?WinMain(?:@16)?)\z", RegexOptions.CultureInvariant)]
    private static partial Regex EntryName();

    [GeneratedRegex("WARNING: (?:Could not recover jumptable|Bad instruction|Control flow encountered bad instruction data|Removing unreachable block|Unknown calling convention)", RegexOptions.CultureInvariant)]
    private static partial Regex LostParts();

    /// <summary><c>operator&lt;&lt;</c>, and not <c>operator&lt;</c> with template arguments.</summary>
    [GeneratedRegex(@"(?:^|::)operator<<(?:<|\z)", RegexOptions.CultureInvariant)]
    private static partial Regex IsStreamOperator();

    [GeneratedRegex(@"^(?:std::)?(?:cout|cerr|wcout)(?:_exref)?\z", RegexOptions.CultureInvariant)]
    private static partial Regex IsConsole();

    /// <summary>What <c>printf</c> puts another value in the place of.</summary>
    [GeneratedRegex(@"%[-+ #0]*[0-9*]*(?:\.[0-9*]*)?(?:hh|ll|I64|I32|[hlLzjtwI])?[a-zA-Z%]", RegexOptions.CultureInvariant)]
    private static partial Regex FormatPlace();

    /// <summary>The names that Windows has for the numbers of <c>FINDEX_INFO_LEVELS</c>, <c>FINDEX_SEARCH_OPS</c> and <c>GET_FILEEX_INFO_LEVELS</c>.</summary>
    [GeneratedRegex(@"^(?:FindEx(?:Info|Search)|GetFileEx(?:Info|Max))[A-Z][A-Za-z]*\z", RegexOptions.CultureInvariant)]
    private static partial Regex WindowsConstant();

    [GeneratedRegex(@"_(?<address>[0-9A-Fa-f]{5,16})\z", RegexOptions.CultureInvariant)]
    private static partial Regex AddressInName();

    /// <summary>What Ghidra and zword call a place in the program.</summary>
    [GeneratedRegex(@"^_{0,2}(?:thunk_)*(?:DAT|PTR|UNK|FUN|LAB|sub|g|s|u)_", RegexOptions.CultureInvariant)]
    private static partial Regex DataName();

    /// <summary>A variable, whose name can end with its place on the stack. A text in the name of data can also have the word in it.</summary>
    [GeneratedRegex(@"^(?:local_|(?:in_)?stack_|[a-z]{0,8}Stack[A-Z]?_)", RegexOptions.CultureInvariant)]
    private static partial Regex OnStack();

    [GeneratedRegex(@"^(?:thunk_)*(?:FUN|sub|LAB)_", RegexOptions.CultureInvariant)]
    private static partial Regex CodeName();
}
