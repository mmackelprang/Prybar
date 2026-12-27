using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Prybar.Core.Models;
using Prybar.Core.Utilities;
using Prybar.Export;
using Prybar.Export.Generators;
using Prybar.Native;
using Prybar.Native.Zword;
using Prybar.Specification.Facts;

namespace Prybar.Specification;

/// <summary>
/// Decides which functions of a native program are copied as evidence, and writes the head of each copy. Everything in
/// the head is one line, so that no name or text of the program can look like another line.
/// </summary>
internal static partial class PseudocodeCopies
{
    internal const string MadeUpName = "made up by the engine";
    internal const string NameFromDebugFile = "from the debug file";
    internal const string OtherName = "not from a debug file";
    internal const string LibraryOrigin = "library, but it can hold own code";

    /// <summary>For the function that <see cref="IsStart"/> names, and for <see cref="PseudocodeFacts.UnnamedStart"/>.</summary>
    internal const string StartOrigin = "library, copied because the C library starts the program with it";
    internal const string Complete = "complete";
    internal const string Partial = "partial";

    /// <summary>What stands before a function in the line "called by" when it only hands over the address.</summary>
    internal const string HandedOverBy = "handed over by ";

    /// <summary>The head of a function that only a handed-over one leads to has this line, and none of an earlier Prybar.</summary>
    internal const string FoundThrough = "found through";
    internal const string HandedOverAddress = "a function whose address is only handed over";

    /// <summary>The reason for a function that could hold code of the program.</summary>
    internal const string NoPseudocode = "no pseudocode";
    internal const string Stub = "stub";
    internal const string LibraryCode = "library";

    private const int MaxValue = 500;
    private const int MaxFileName = 100;
    private const string Cut = "...";

    /// <summary>What Prybar writes at the end of pseudocode that was too long.</summary>
    private const string CutByPrybar = "truncated by Prybar (maxPseudocodeChars) ... */";

    /// <summary>
    /// Whether the function can hold code of the program. A function of a library counts when it calls such code, or when
    /// it was made from a template and works with Windows or a text: the compiler can have put code of the program into it.
    /// </summary>
    /// <param name="function">The function.</param>
    /// <param name="ownNames">The names of the functions of origin <see cref="CodeOrigin.Own"/>.</param>
    public static bool IsCopied(NativeFunction function, IReadOnlySet<string> ownNames) =>
        !string.IsNullOrWhiteSpace(function.Pseudocode) && !IsStub(function) && CanHoldOwnCode(function, ownNames);

    /// <summary>
    /// Whether the function is only copied because the C library starts the program with it. Its code shows which function is
    /// the main one, and what happens with the value that this one returns. It gives no facts.
    /// </summary>
    public static bool IsStart(NativeFunction function, IReadOnlySet<string> ownNames) =>
        !string.IsNullOrWhiteSpace(function.Pseudocode) && !IsStub(function) && !CanHoldOwnCode(function, ownNames) && PseudocodeFacts.IsStartName(NameOf(function));

    /// <summary>Why a function is not copied; null when it is.</summary>
    public static string? WhyNotCopied(NativeFunction function, IReadOnlySet<string> ownNames) =>
        IsCopied(function, ownNames) || IsStart(function, ownNames) ? null : IsStub(function) ? Stub : CanHoldOwnCode(function, ownNames) ? NoPseudocode : LibraryCode;

    public static HashSet<string> OwnNames(IReadOnlyList<NativeFunction> functions) =>
        functions.Where(f => f.Origin == CodeOrigin.Own).SelectMany(f => (string[])[f.Name, NameOf(f)]).ToHashSet(StringComparer.Ordinal);

    private static bool IsStub(NativeFunction function) => function.IsThunk || function.IsExternal;

    private static bool CanHoldOwnCode(NativeFunction function, IReadOnlySet<string> ownNames) =>
        function.Origin != CodeOrigin.Library
        || function.Callees.Any(ownNames.Contains)
        || (HasTemplateArguments(NameOf(function)) && (function.ReferencedStrings.Count > 0 || function.Callees.Any(c => WindowsCalls.Find(c) is not null)));

    /// <summary>The operators with these signs in their names are none, but can have some: <c>operator&lt;&lt;&lt;char&gt;</c>.</summary>
    private static bool HasTemplateArguments(string name) => Operators().Replace(name, "").AsSpan().IndexOfAny('<', '>') >= 0;

    /// <summary>The name with its class, as it stands in the first line of the head.</summary>
    public static string NameOf(NativeFunction function) => (function.FullName ?? function.Name) is { Length: > 0 } name ? name : function.EntryAddress;

    public static string OriginOf(NativeFunction function) => function.Origin switch { CodeOrigin.Own => "own", CodeOrigin.Library => "library", _ => "unknown" };

    /// <summary>A plain name for a file, without its number and extension. Only signs that every system allows stay.</summary>
    public static string FileNameOf(string name)
    {
        var safe = EndsOfName().Replace(NotInFileName().Replace(name, "_"), "_");
        safe = EndsOfName().Replace(safe[..Math.Min(safe.Length, MaxFileName)], "_");
        return safe.Length == 0 || DeviceName().IsMatch(safe) ? "_" + safe : safe;
    }

    /// <summary>A value of a head or a list, in one line and not longer than 500 characters.</summary>
    public static string ValueOf(string value)
    {
        var line = TerminalText.Escape(value.Trim());
        if (line.Length <= MaxValue)
            return line;
        var end = MaxValue - Cut.Length;
        return line[..(char.IsHighSurrogate(line[end - 1]) ? end - 1 : end)] + Cut;
    }

    // ── Head ─────────────────────────────────────────────────────────────────

    /// <summary>Everything that the heads of the functions of one program need beside the function.</summary>
    public sealed class Program
    {
        private readonly NativeBinaryInfo _binary;
        private readonly string _engine;
        private readonly HashSet<string> _ownNames;
        private readonly NativeFunction? _unnamedStart;
        private readonly Dictionary<string, string> _fullNames;
        private readonly Dictionary<string, (IReadOnlyList<string> Calls, List<string> CalledBy)>? _calls;

        /// <param name="binary">The results for the program.</param>
        public Program(NativeBinaryInfo binary)
        {
            _binary = binary;
            _ownNames = OwnNames(binary.Functions);
            _unnamedStart = PseudocodeFacts.UnnamedStart(binary.Functions);
            _engine = EngineOf(binary);
            var imports = binary.Imports.Select(i => i.Name).ToHashSet(StringComparer.Ordinal);
            // Ghidra calls a stub by its library too, as in MSVCRT.DLL::memset, and the code does not.
            var named = binary.Functions.Where(f => !IsStub(f)).Select(f => f.Name).ToHashSet(StringComparer.Ordinal);
            // The results hold calls without the class. It is only added where the name can mean nothing else.
            _fullNames = binary.Functions.GroupBy(f => f.Name, f => NameOf(f), StringComparer.Ordinal)
                .Where(g => named.Contains(g.Key) && !imports.Contains(g.Key) && WindowsCalls.Find(g.Key) is null && g.Distinct(StringComparer.Ordinal).Take(2).Count() == 1)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
            _calls = _engine == "zword" ? CallsOfZword(binary) : null;
        }

        public static string EngineOf(NativeBinaryInfo binary) => NativeBinaryAnalyzer.FunctionEngine(binary) ?? "unknown engine";

        /// <summary>zword does not store calls, but its pseudocode names them.</summary>
        private static Dictionary<string, (IReadOnlyList<string>, List<string>)> CallsOfZword(NativeBinaryInfo binary)
        {
            var calls = new Dictionary<string, (IReadOnlyList<string> Calls, List<string> CalledBy)>(StringComparer.Ordinal);
            foreach (var function in binary.Functions)
                calls.TryAdd(function.Name, (ZwordSweepParser.ExtractCalls(function.Pseudocode ?? ""), []));
            foreach (var (caller, (called, _)) in calls)
            {
                foreach (var name in called)
                {
                    if (calls.TryGetValue(name, out var target))
                        target.CalledBy.Add(caller);
                }
            }
            return calls;
        }

        /// <param name="function">A function that is copied.</param>
        /// <param name="texts">The texts behind the addresses in its pseudocode.</param>
        /// <param name="name">Hides secrets in a name.</param>
        /// <param name="text">Hides secrets in a text.</param>
        public IReadOnlyList<string> HeadOf(NativeFunction function, IReadOnlyList<TextAt> texts, Func<string, string> name, Func<TextAt, TextAt> text)
        {
            var (calls, calledBy) = _calls is not null && _calls.TryGetValue(function.Name, out var known) ? known : (function.Callees, function.Callers);
            var lines = new List<string>();
            Add("function", name(NameOf(function)));
            Add("signature", function.Signature is null ? null : name(function.Signature));
            Add("name", EngineNames.IsMadeUp(function) ? MadeUpName : _binary.DebugFile?.State == DebugFileState.Used ? NameFromDebugFile : OtherName);
            Add("origin", function == _unnamedStart ? StartOrigin : function.Origin != CodeOrigin.Library ? OriginOf(function) : IsStart(function, _ownNames) ? StartOrigin : LibraryOrigin);
            Add("source file", function.SourceFile is null ? null : name(function.SourceFile));
            Add("address", ZwordSweepParser.TryParseAddress(function.EntryAddress, out var address) ? $"0x{address:X8}" : name(function.EntryAddress));
            Add("engine", $"{_engine}, {name(StatusOf(function))}");
            Add("calls", ListOf(calls, name));
            Add("called by", ListOf(calledBy, name, function.HandedOverBy));
            Add(FoundThrough, function.HandedOverBy is { Count: 0 } ? HandedOverAddress : null);
            foreach (var found in texts.Where(t => t.IsInFile).Select(text))
                lines.Add($"// text at {found.Name}: {Literal(found.Text)}"); // Whole, because a fact can say all of it.
            return lines;

            void Add(string label, string? value)
            {
                if (value is not null && ValueOf(value) is { Length: > 0 } line)
                    lines.Add($"// {label}: {line}");
            }
        }

        private static string StatusOf(NativeFunction function) =>
            function.Pseudocode!.TrimEnd().EndsWith(CutByPrybar, StringComparison.Ordinal) ? Partial : string.IsNullOrWhiteSpace(function.Status) ? Complete : function.Status;

        /// <summary>Whole names only, so that no part of one looks like another function.</summary>
        private string ListOf(IReadOnlyList<string> names, Func<string, string> hide, IReadOnlyList<string>? handedOverBy = null)
        {
            var list = new StringBuilder();
            foreach (var (name, before) in names.Select(n => (Name: n, Before: "")).Concat((handedOverBy ?? []).Select(n => (Name: n, Before: HandedOverBy))).Select(n => (_fullNames.GetValueOrDefault(n.Name, n.Name), n.Before)).Distinct())
            {
                // Only the list itself has a space behind a comma.
                var shown = SpaceAfterComma().Replace(ValueOf(hide(name)), ",").TrimEnd(',');
                if (shown.Length == 0)
                    continue;
                shown = before + shown;
                if (list.Length + shown.Length + 2 > MaxValue - Cut.Length - 2)
                    return list.Append(list.Length > 0 ? ", " : "").Append(Cut).ToString();
                list.Append(list.Length > 0 ? ", " : "").Append(shown);
            }
            return list.ToString();
        }
    }

    // ── Texts ────────────────────────────────────────────────────────────────

    /// <param name="Name">The address as it stands in the pseudocode, such as <c>DAT_00416b30</c> or <c>0x416b30</c>.</param>
    /// <param name="Address">Its number.</param>
    /// <param name="Text">What lies there.</param>
    /// <param name="End">The first address behind it.</param>
    /// <param name="IsInFile">False when the text was not found in the program and is only known from the name.</param>
    public sealed record TextAt(string Name, ulong Address, string Text, ulong End, bool IsInFile = true)
    {
        /// <summary>The same without its secret. Ghidra names a text after itself, so the name can hold the secret too.</summary>
        public TextAt Hidden(string text, string mark) => this with { Text = text, Name = Label(Name) is null ? Name : $"{Name[..2]}{mark}{Name[Name.LastIndexOf('_')..]}" };
    }

    /// <summary>The part of a name such as <c>s_ready_00416b30</c> that was made from the text; null when the name has none.</summary>
    private static string? Label(string name) => name[0] is 's' or 'u' && name.LastIndexOf('_') is > 2 and var end ? name[2..end] : null;

    /// <summary>The addresses at which functions begin. Their first bytes are no text, whatever they look like.</summary>
    public static HashSet<ulong> EntriesOf(IReadOnlyList<NativeFunction> functions) =>
        [.. functions.Select(f => ZwordSweepParser.TryParseAddress(f.EntryAddress, out var address) ? address : 0)];

    /// <summary>The texts behind the addresses in the pseudocode, each name once, in the order of the code.</summary>
    /// <param name="pseudocode">The pseudocode. zword writes about addresses in comments, which are no part of the code.</param>
    /// <param name="image">The program.</param>
    /// <param name="entries">Those of <see cref="EntriesOf"/>.</param>
    public static IReadOnlyList<TextAt> TextsIn(string pseudocode, PeImage? image, IReadOnlySet<ulong> entries)
    {
        // It also prints texts with their address in a comment. A line in the head only says more when it cut the text.
        var cut = ZwordSweepParser.TextsWithAddress(pseudocode).Where(t => t.IsCut).Select(t => t.Address).ToHashSet();
        var inCode = AddressInCode().Matches(ZwordSweepParser.WithoutComments(pseudocode)).Select(m => m.Groups["name"].Value).ToHashSet(StringComparer.Ordinal);
        var texts = new List<TextAt>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match match in AddressInCode().Matches(pseudocode))
        {
            var name = match.Groups["name"].Value;
            if (!seen.Add(name) || !ulong.TryParse(match.Groups["address"].ValueSpan, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var address))
                continue;
            var end = address;
            if ((inCode.Contains(name) || cut.Contains(address)) && !entries.Contains(address) && image?.TextAt(address, out end) is { } text)
                texts.Add(new TextAt(name, address, text, end));
            else if (Label(name) is { } label) // Also in a comment, because it can hold a secret.
                texts.Add(new TextAt(name, address, label, address, IsInFile: false));
        }
        return texts;
    }

    /// <summary>
    /// The texts of 1 to 3 characters whose address the code uses, for each of its lines. A text of one character only counts
    /// where its address is handed over as it is: a number in a table looks the same.
    /// </summary>
    /// <param name="lines">The lines of the pseudocode.</param>
    /// <param name="image">The program.</param>
    public static IReadOnlyList<(int Line, IReadOnlyList<TextAt> Texts)> ShortTextsIn(IReadOnlyList<string> lines, PeImage? image)
    {
        var found = new List<(int, IReadOnlyList<TextAt>)>();
        var isComment = false;
        for (var i = 0; image is not null && i < lines.Count; i++)
        {
            var wasComment = isComment;
            var (open, close) = (lines[i].LastIndexOf("/*", StringComparison.Ordinal), lines[i].LastIndexOf("*/", StringComparison.Ordinal));
            isComment = open > close || open == close && isComment;
            if (wasComment || isComment)
                continue; // The end of the line would be a part of the comment.
            var here = new List<TextAt>();
            foreach (Match match in AddressOfData().Matches(lines[i]))
            {
                // The engine says that something else lies there, such as a number.
                if (match.Groups["type"] is { Success: true, Value: var type } && !TypeOfText().IsMatch(type))
                    continue;
                var name = match.Groups["name"].Value;
                if (here.Exists(t => t.Name == name) || !ulong.TryParse(match.Groups["address"].ValueSpan, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var address))
                    continue;
                here.AddRange(image.ShortTextsAt(address, out var end).Where(t => t.Length > 1 || match.Groups["alone"].Success).Select(t => new TextAt(name, address, t, end)));
            }
            if (here.Count > 0)
                found.Add((i, here));
        }
        return found;
    }

    /// <summary>A line of the code with its short texts behind it. A number of a few bytes can look the same, so it only says what can be there.</summary>
    public static string WithTexts(string line, IReadOnlyList<TextAt> texts) => texts.Count == 0 ? line
        : $"{line} // {string.Join(", ", texts.GroupBy(t => t.Name, StringComparer.Ordinal).Select(g => $"{g.Key}{CanBe}{string.Join(" or, with two bytes for each character, ", g.Select(t => Literal(t.Text)))}"))}";

    /// <summary>
    /// The texts that only the names around them show to be secrets, as in <c>password = DAT_00416b30</c>. The
    /// redactor knows these names, so it gets the code with the texts in the place of their addresses.
    /// </summary>
    /// <param name="pseudocode">The pseudocode.</param>
    /// <param name="texts">Those of <see cref="TextsIn"/>.</param>
    /// <param name="printed">The texts that zword printed in it.</param>
    /// <returns>Where they are, and those that are secrets at every other place too, each as <see cref="PasswordTexts.Key"/>.</returns>
    public static (IReadOnlyList<(ulong Address, ulong End)> Places, IReadOnlyList<string> Passwords) SecretsIn(string pseudocode, IReadOnlyList<TextAt> texts, IReadOnlyList<ZwordText> printed)
    {
        var byName = texts.ToDictionary(t => t.Name, StringComparer.Ordinal);
        var code = AddressInCode().Replace(ZwordSweepParser.WithoutComments(pseudocode), WithText);
        if (code.Contains(VariableOfZword, StringComparison.Ordinal))
            code = Variable().Replace(code, WithText);
        var passwords = SecretRedactor.PasswordsIn(code).Select(PasswordTexts.Key).ToList();
        if (texts.Count + printed.Count == 0)
            return ([], passwords);
        (string Text, ulong Address, ulong End)[] all = [.. texts.Select(t => (t.Text, t.Address, t.End)), .. printed.Select(t => (t.Text, t.Address, t.End))];
        var shown = TrafficRedactor.RedactNamed([.. all.Select(t => t.Text)], code);
        return ([.. all.Where((t, i) => shown[i] != t.Text).Select(t => (t.Address, t.End))], passwords);

        string WithText(Match match) => byName.TryGetValue(match.Groups["name"].Value, out var found) ? Literal(found.Text) : match.Value;
    }

    /// <summary>
    /// The texts whose address the code takes under the name that zword gives to a variable. They can also be what a variable
    /// holds at the start, so they are no lines of the head, but one can be a password.
    /// </summary>
    public static IEnumerable<TextAt> TextsOfVariables(string pseudocode, PeImage? image)
    {
        if (image is null || !pseudocode.Contains(VariableOfZword, StringComparison.Ordinal))
            yield break;
        foreach (var match in Variable().Matches(pseudocode).DistinctBy(m => m.Groups["name"].Value, StringComparer.Ordinal))
        {
            if (ulong.TryParse(match.Groups["address"].ValueSpan, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var address) && image.TextAt(address, out var end) is { } text)
                yield return new TextAt(match.Groups["name"].Value, address, text, end);
        }
    }

    private const string VariableOfZword = "&g_";

    [GeneratedRegex(@"&(?<name>g_(?<address>[0-9A-Fa-f]{6,16}))(?!\w)", RegexOptions.CultureInvariant)]
    private static partial Regex Variable();

    /// <summary>Parts of the memory of a program. Each is from its start to before its end, and has at least one address.</summary>
    public sealed class Places
    {
        private readonly List<ulong> _starts = [];
        private readonly List<ulong> _ends = [];

        public Places(IEnumerable<(ulong Start, ulong End)> places)
        {
            foreach (var (start, end) in places.Select(p => (p.Start, End: Math.Max(p.End, p.Start + 1))).Order())
            {
                if (_ends.Count > 0 && start < _ends[^1])
                {
                    _ends[^1] = Math.Max(_ends[^1], end);
                    continue;
                }
                _starts.Add(start);
                _ends.Add(end);
            }
        }

        /// <summary>Whether any address from the start to before the end is in one of them.</summary>
        public bool Overlap(ulong start, ulong end)
        {
            var next = _starts.BinarySearch(Math.Max(end, start + 1));
            next = next < 0 ? ~next : next; // The first one that begins behind the end.
            return next > 0 && _ends[next - 1] > start;
        }
    }

    /// <summary>The pseudocode with other names for some addresses.</summary>
    public static string Rename(string pseudocode, IReadOnlyDictionary<string, string> names) => names.Count == 0 ? pseudocode
        : AddressInCode().Replace(pseudocode, m => names.TryGetValue(m.Groups["name"].Value, out var other) ? (m.Value[0] == '&' ? "&" : "") + other : m.Value);

    /// <summary>The text in quotes, in one line.</summary>
    internal static string Literal(string text)
    {
        var literal = new StringBuilder("\"");
        foreach (var rune in text.EnumerateRunes())
        {
            literal.Append(rune.Value switch
            {
                '"' => "\\\"",
                '\\' => "\\\\",
                '\n' => "\\n",
                '\r' => "\\r",
                '\t' => "\\t",
                _ => TerminalText.Escape(rune.ToString()),
            });
        }
        return literal.Append('"').ToString();
    }

    // ── Notes ────────────────────────────────────────────────────────────────

    /// <summary>What the specification has to say about the functions that are not in the evidence.</summary>
    /// <param name="binary">The program.</param>
    /// <param name="libraryFunctions">How many were left out as library code.</param>
    /// <param name="withoutFunction">The addresses without a function, with their places in the copies.</param>
    public static IEnumerable<string> NotesOn(NativeBinaryInfo binary, int libraryFunctions, IReadOnlyList<string> withoutFunction)
    {
        if (libraryFunctions > 0)
        {
            yield return (libraryFunctions == 1 ? $"1 library function was not copied; {EvidenceCopies.FunctionsFile} names it." : $"{libraryFunctions} library functions were not copied; {EvidenceCopies.FunctionsFile} names them.")
                + " An optimized one can still hold code of the program.";
        }
        var candidates = binary.Functions.Where(f => !IsStub(f) && f.Origin != CodeOrigin.Library).ToList();
        // A few always have a name, such as the entry point and what a library exports.
        if (candidates.Count > 0 && candidates.TrueForAll(f => f.Origin == CodeOrigin.Unknown) && candidates.Count(EngineNames.IsMadeUp) * 2 > candidates.Count)
            yield return "The functions have no names of their own, so library code that was not recognized is among them.";
        if (binary.FunctionTotal is { } total && total > binary.Functions.Count)
            yield return $"{total - binary.Functions.Count} of {total} functions are missing, {StoppedAtLimit}. Run `prybar native analyze --program` again with a higher --max-functions.";
        if (binary.Limitations.FirstOrDefault(l => l.StartsWith(NativeBinaryAnalyzer.WithoutFunction, StringComparison.Ordinal)) is { } missing)
        {
            var more = withoutFunction.Count - ShownAddresses;
            yield return missing.Split(':')[0] + "." + (withoutFunction.Count == 0 ? " The analysis is from an earlier Prybar, which did not store the addresses. Run `prybar native analyze --program` again to see them."
                : $" These addresses are in a section for code and in no function: {string.Join(", ", withoutFunction.Take(ShownAddresses))}{(more > 0 ? $" and {more} more" : "")}.");
        }
    }

    private const string StoppedAtLimit = "because the analysis stopped at its limit";

    /// <summary>Whether a note says that functions are missing.</summary>
    internal static bool SaysThatItWasCut(string note) => note.Contains("functions are missing, " + StoppedAtLimit, StringComparison.Ordinal);

    private const int ShownAddresses = 10;

    /// <summary>The first line in which each address stands in the code of a function, as the engine writes the address of code or data.</summary>
    /// <param name="lines">The pseudocode of one function.</param>
    /// <returns>The address as it stands there, and its line, counted from 1.</returns>
    public static IReadOnlyDictionary<ulong, (string Name, int Line)> AddressesIn(IReadOnlyList<string> lines)
    {
        var found = new Dictionary<ulong, (string, int)>();
        for (var i = 0; i < lines.Count; i++)
        {
            foreach (Match match in AddressOrText().Matches(lines[i]))
            {
                if (match.Groups["address"] is { Success: true } hex && ulong.TryParse(hex.ValueSpan, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var address))
                    found.TryAdd(address, (match.Value, i + 1));
            }
        }
        return found;
    }

    /// <summary>The same signs in a text mean nothing, so texts are matched too.</summary>
    [GeneratedRegex(@"""(?>(?:[^""\\]|\\.)*)(?:""|\\?\z)|'(?:[^'\\]|\\.){1,10}'|(?:&\w*_|\b0x)(?<address>[0-9A-Fa-f]{4,16})(?!\w)", RegexOptions.CultureInvariant)]
    private static partial Regex AddressOrText();

    [GeneratedRegex(@"operator\s*(?:<=>|->\*?|<<=?|>>=?|<=|>=|<|>)", RegexOptions.CultureInvariant)]
    private static partial Regex Operators();

    [GeneratedRegex("[^A-Za-z0-9_.~$@-]", RegexOptions.CultureInvariant)]
    private static partial Regex NotInFileName();

    [GeneratedRegex(@"^[.~$@-]+|\.+\z", RegexOptions.CultureInvariant)]
    private static partial Regex EndsOfName();

    /// <summary>Windows opens a device for these names, whatever follows a dot.</summary>
    [GeneratedRegex(@"^(?:con|prn|aux|nul|com[0-9]|lpt[0-9]|conin\$|conout\$)(?:\.|\z)", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex DeviceName();

    [GeneratedRegex(@",\s+", RegexOptions.CultureInvariant)]
    private static partial Regex SpaceAfterComma();

    /// <summary>The address of data, and whether it is taken as it is: nothing is added to it, and no part of the data is chosen. The type is empty when it has brackets of its own.</summary>
    [GeneratedRegex(@"(?:(?:\((?<type>[^()\n]*)|(?<type>))\)\s?\(?)?&(?<name>_{0,2}DAT_(?<address>[0-9A-Fa-f]{6,16}))(?!\w)(?<alone>(?=\s*(?:[,;:]|$|\)(?!\s*\[))))?", RegexOptions.CultureInvariant)]
    private static partial Regex AddressOfData();

    /// <summary>What stands before a short text, behind the name of its address.</summary>
    private const string CanBe = " can be the text ";

    /// <summary>The types of characters and bytes, and numbers, which say nothing about what lies at the address.</summary>
    [GeneratedRegex(@"^(?:(?:const )?(?:char|uchar|schar|byte|sbyte|CHAR|UCHAR|BYTE|wchar_t|wchar16|WCHAR|TCHAR|undefined1?)(?: const)? ?\*|LP?C?[WT]?STR|LPBYTE|PBYTE|u?(?:int|long|longlong)|undefined[48]|DWORD|LPARAM|WPARAM)\z", RegexOptions.CultureInvariant)]
    private static partial Regex TypeOfText();

    /// <summary>
    /// What <c>program.txt</c> says when short texts are shown where the code uses them. An earlier Prybar did not show them,
    /// and copies without any do not tell the difference.
    /// </summary>
    public const string WithShortTexts = ", with short texts";

    /// <summary>The short texts that <see cref="WithTexts"/> wrote behind the code, by the names of their addresses.</summary>
    /// <param name="gaps">What stands between the tokens of the code.</param>
    public static IReadOnlyDictionary<string, string> ShortTextsOf(IEnumerable<string> gaps)
    {
        var texts = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var gap in gaps.Where(g => g.Contains(CanBe, StringComparison.Ordinal)))
        {
            foreach (Match match in ShortText().Matches(gap))
                texts.TryAdd(match.Groups["name"].Value, match.Groups["text"].Value);
        }
        return texts;
    }

    [GeneratedRegex("(?<name>_{0,2}DAT_[0-9A-Fa-f]{6,16})" + CanBe + """(?<text>"(?:[^"\\\n]|\\.){1,24}"(?: or, with two bytes for each character, "(?:[^"\\\n]|\\.){1,24}")?)""", RegexOptions.CultureInvariant)]
    private static partial Regex ShortText();

    /// <summary>
    /// Names that Ghidra makes from the address of data, or from a text and its address, and numbers that are long enough for
    /// an address. The name of a text can hold every sign of the text but spaces.
    /// </summary>
    [GeneratedRegex(@"&?(?<![\w.])(?<name>(?:_{0,2}(?:DAT|UNK)_|[su]_(?:(?!DAT_|UNK_)[!-~]){0,80}?_)(?<address>[0-9A-Fa-f]{6,16})|0x(?<address>[0-9A-Fa-f]{5,16}))(?!\w)", RegexOptions.CultureInvariant)]
    private static partial Regex AddressInCode();
}
