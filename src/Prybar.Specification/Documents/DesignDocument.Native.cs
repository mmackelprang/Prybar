using System.Text.RegularExpressions;
using Prybar.Core.Models;
using Prybar.Export.Generators;
using Prybar.Native;
using Prybar.Specification.Facts;

namespace Prybar.Specification.Documents;

/// <summary>The parts for a program in C or C++.</summary>
public static partial class DesignDocument
{
    /// <summary>The areas in the order in which they are shown, with their names for a person.</summary>
    private static readonly (SystemArea Area, string Title)[] Areas =
    [
        (SystemArea.File, "Files"),
        (SystemArea.Settings, "Settings in .ini files or in the environment"),
        (SystemArea.Registry, "The registry"),
        (SystemArea.Database, "Databases"),
        (SystemArea.Network, "The network"),
        (SystemArea.Pipe, "Pipes, through which programs talk to each other"),
        (SystemArea.Memory, "Memory that programs share"),
        (SystemArea.Process, "Other programs"),
        (SystemArea.Service, "Services of Windows"),
        (SystemArea.Device, "Devices"),
        (SystemArea.Library, "Libraries that it loads while it runs"),
        (SystemArea.Synchronization, "Waiting, and taking turns"),
    ];

    private const string UsesOfWindowsTitle = "What it uses of Windows";
    private const string OnHandleTitle = "Files, pipes or devices";

    /// <summary>What a fact about a call of Windows works with. Pipes and devices are opened like files, and only the name tells.</summary>
    internal static SystemArea? AreaOf(SpecFact call) => WindowsCalls.Find(call.Value.Split('(')[0])?.Area switch
    {
        SystemArea.File when PipeName().IsMatch(call.Value) => SystemArea.Pipe,
        SystemArea.File when DeviceName().IsMatch(call.Value) => SystemArea.Device,
        var area => area,
    };

    /// <summary>The call only has a handle, which can be that of a file, a pipe or a device.</summary>
    internal static bool IsOnHandle(SpecFact call) => HandleCall().IsMatch(call.Value);

    /// <summary>A pipe of this computer or another one: <c>\\.\pipe\name</c>.</summary>
    [GeneratedRegex(@"^\w+\(\w+ = ""\\\\[^\\""]+\\pipe\\", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex PipeName();

    /// <summary>Such as <c>\\.\COM1</c> and <c>LPT1:</c>.</summary>
    [GeneratedRegex(@"^\w+\(\w+ = ""(?:\\\\\.\\|(?:COM|LPT)[0-9]:?"")", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex DeviceName();

    [GeneratedRegex(@"^(?:Read|Write)File(?:Ex)?\(", RegexOptions.CultureInvariant)]
    private static partial Regex HandleCall();

    private const string NotOwnTitle = "In functions that are not known to be the program's own. They can belong to the compiler or a library:";

    /// <summary>Without a debug file nothing tells the functions apart, and the facts do not say so one by one.</summary>
    private const string UnknownOrigin = "Where the functions named here come from is unknown: nothing shows which code is the program's own. So each of them can belong to the compiler or a library, such as the C runtime.";

    /// <summary>A library of the program with a debug file has functions of its own, also when the program has no debug file.</summary>
    private static bool IsOriginUnknown(DocumentParts parts) => parts.Native is { } program
        && parts.Input.Knowledge.Binaries.Where(b => !parts.Input.Knowledge.IsOutsideApp(b)).Append(program).SelectMany(b => b.Functions).All(f => f.Origin != CodeOrigin.Own);

    private static bool IsNotOwn(SpecFact fact) => fact.Limitations.Contains(PseudocodeFacts.NotOwnLimit, StringComparer.Ordinal);

    /// <summary>Whether it is only in the code with which the C library starts the program. One fact can stand for several functions without a name.</summary>
    private static bool IsInStart(SpecFact fact) => fact.Limitations.Contains(PseudocodeFacts.InStartLimit, StringComparer.Ordinal) && !fact.Limitations.Any(l => l.EndsWith(FactMerger.OtherLimits, StringComparison.Ordinal));

    /// <summary>The facts, and behind them those from code that can belong to the compiler or a library.</summary>
    private static void ListByOwner(DocumentParts parts, List<SpecFact> all)
    {
        var facts = all.Where(f => !IsInStart(f)).ToList();
        parts.List(parts.Grouped(facts.Where(f => !IsNotOwn(f)), ShownGroups));
        if (facts.Exists(IsNotOwn))
        {
            parts.Paragraph(NotOwnTitle);
            parts.List(parts.Grouped(facts.Where(IsNotOwn), ShownGroups));
        }
        if (facts.Count == all.Count)
            return;
        parts.Paragraph("In the code with which the C library starts the program:");
        parts.List(parts.Grouped(all.Where(IsInStart), ShownGroups));
    }

    /// <summary>
    /// Whether an error or exit code is in a function that is not known to be the program's own. Without a debug file that is
    /// true of all, and the facts do not say so. Neither do those of an agent.
    /// </summary>
    private static Func<SpecFact, bool> IsErrorOfOthers(DocumentParts parts)
    {
        if (parts.Native is null)
            return _ => false;
        var own = parts.Input.Knowledge.Binaries.SelectMany(b => b.Functions).Where(f => f.Origin == CodeOrigin.Own).Select(f => f.FullName ?? f.Name).ToHashSet(StringComparer.Ordinal);
        return f => own.Count == 0 || IsNotOwn(f) || f.ByAgent && !own.Contains(f.Subject);
    }

    /// <summary>The areas for one sentence. Where no fact is from code of its own, that is said instead.</summary>
    private static string UsedAreas(DocumentParts parts)
    {
        var all = parts.Facts(FactKind.SystemCall);
        if (all.Count == 0)
            return "No use of Windows was found that Prybar knows.";
        if (all.All(IsInStart))
            return $"Apart from the code with which the C library starts it, no use of Windows was found that Prybar knows; see {UsesOfWindowsTitle}.";
        var own = all.Where(f => !IsNotOwn(f) && !IsInStart(f)).ToList();
        if (own.Count == 0)
            return $"In the code that is known to be its own, no use of Windows was found that Prybar knows; see {UsesOfWindowsTitle}.";
        var used = own.Where(f => !IsOnHandle(f)).Select(AreaOf).ToHashSet();
        List<string> areas = [.. Areas.Where(a => used.Contains(a.Area)).Select(a => char.ToLowerInvariant(a.Title[0]) + a.Title[1..].Split(',')[0])];
        if (own.Exists(IsOnHandle) && !used.Overlaps([SystemArea.File, SystemArea.Pipe, SystemArea.Device]))
            areas.Insert(0, char.ToLowerInvariant(OnHandleTitle[0]) + OnHandleTitle[1..]);
        return $"Of Windows, its code uses: {string.Join(", ", areas)}; see {UsesOfWindowsTitle}."
            + (parts.Native!.Functions.Any(f => f.Origin == CodeOrigin.Own) ? "" : " Some of these calls can belong to the compiler or a library, because nothing shows which code is the program's own.");
    }

    /// <summary>Whether a note names a main function that has another name in the pseudocode. Its steps are no fact.</summary>
    private static bool IsStartKnown(DocumentParts parts) => parts.Native is not null && parts.Input.Spec.Notes.Any(n => n.StartsWith(PseudocodeFacts.StartNote, StringComparison.Ordinal)
        && !PseudocodeFacts.IsMainName(n[PseudocodeFacts.StartNote.Length..].Split(' ')[0]));

    private static void NativeOverview(DocumentParts parts, NativeBinaryInfo program)
    {
        parts.Section("Overview");
        var features = parts.Of(EntryKind.Feature).ToList();
        var libraries = parts.Facts(FactKind.Reference).Count(IsOfProgram);
        var hasLibraries = libraries > 0 || LibrariesWereRead(parts);
        // These two values are Prybar's own words, but the evidence is a file that anyone can change.
        var kind = parts.Facts(FactKind.Metadata).FirstOrDefault(f => f is { Subject: MetadataFacts.Subsystem, Value: MetadataFacts.Console or MetadataFacts.Windows });
        parts.List([
            $"{parts.Program} is a {(program.Bitness > 0 ? $"{program.Bitness}-bit " : "")}Windows program. {(program.Limitations.Contains(NativeProgramFiles.VisualBasicLimitation, StringComparer.Ordinal) ? "It was made with Visual Basic 5 or 6." : CompilerOf(parts))}{(kind is null ? "" : $" Its header says that it is a {kind.Value} ({parts.Cite(kind.Id)}).")}",
            $"What it does: {(features.Count > 0 ? string.Join(", ", features.Select(parts.Name)) : "no feature is written yet")}.",
            UsedAreas(parts),
            !hasLibraries ? "Which libraries it needs could not be read." : libraries == 0 ? "No library was found that it needs and that is not a part of Windows; see Platform." : $"It needs {DocumentParts.Many(libraries, "library", "libraries")} that {(libraries == 1 ? "is" : "are")} not a part of Windows; see Platform.",
        ]);
    }

    /// <summary>Which compiler probably made the program, by the libraries that it needs itself.</summary>
    private static string CompilerOf(DocumentParts parts)
    {
        // Windows has some of them too, and those only stand before the names of their functions.
        var found = parts.Facts(FactKind.Reference).Where(IsOfProgram).Select(f => (Fact: f, Library: f.Value))
            .Concat(parts.Facts(FactKind.NativeCall).Where(IsOfProgram).Select(f => (Fact: f, Library: f.Value.Split('!')[0])))
            .DistinctBy(f => f.Library, StringComparer.OrdinalIgnoreCase)
            .Select(f => (f.Fact, f.Library, Compiler: NativeProgramFiles.CompilerOf(f.Library)))
            .Where(f => f.Compiler is not null).ToList();
        if (found.Count == 0)
            return "Which compiler made it was not looked for.";
        var needs = $"It needs {string.Join(" and ", found.Select(f => $"{DocumentParts.Code(f.Library)} ({parts.Cite(f.Fact.Id)})"))}";
        var names = found.Select(f => f.Compiler!.Value.Name).Distinct(StringComparer.Ordinal).ToList();
        if (names.Count > 1)
            return $"{needs}. They belong to different compilers, so which one made it is not certain.";
        var versions = found.Select(f => f.Compiler!.Value.Version).Distinct(StringComparer.Ordinal).ToList();
        var compiler = versions is [{ } version] ? $"{names[0]} {version}" : names[0];
        return $"{needs}, {(found.Count == 1 ? "a library" : "libraries")} of {compiler}. So it was probably made with {compiler}, which is *concluded* from the {(found.Count == 1 ? "name" : "names")}.";
    }

    private const string ResourcesTitle = "Menus, dialogs and shortcut keys";

    /// <summary>A new version needs all commands and controls, and few programs have more.</summary>
    private const int ShownItems = 300;

    private static void OtherTexts(DocumentParts parts)
    {
        var texts = parts.Facts(FactKind.Text).Where(f => !ResourceFacts.IsOne(f.File)).ToList();
        if (texts.Count == 0)
            return;
        parts.Paragraph("### Other texts in its code");
        parts.Paragraph($"{DocumentParts.FromCode}. They can be names of files, parts of a message or something else.{DocumentParts.BlanksOf(texts)}{(IsOriginUnknown(parts) ? " " + UnknownOrigin : "")}");
        parts.List(parts.Grouped(texts, ShownGroups));
    }

    private static void Resources(DocumentParts parts)
    {
        parts.Section(ResourcesTitle);
        var facts = parts.Resources();
        if (facts.Count == 0)
        {
            parts.Paragraph("No menus, dialogs, shortcut keys or texts of its resources are among the facts. A program can make them in its code. When an earlier Prybar wrote the specification, run `prybar spec facts` again.");
            return;
        }
        parts.Paragraph("*observed* in the resources of its files. Whether and when the program shows each one is not said here, and its code can change them. `&` stands before the letter that chooses a command with the keyboard, and `\\t` before the name of its shortcut key.");
        if (facts.Contains(ResourceCopies.Menus) || facts.Contains(ResourceCopies.Shortcuts))
            parts.Paragraph("The number of a command connects it with the code: the function that handles the window gets it with the message `WM_COMMAND` (`0x111`), and the pseudocode often has it in hex.");
        foreach (var (file, title, shown) in new[] { (ResourceCopies.Menus, "Menus", ShownItems), (ResourceCopies.Dialogs, "Dialogs", ShownItems), (ResourceCopies.Shortcuts, "Shortcut keys", ShownItems), (ResourceCopies.Texts, "Texts", ShownGroups) })
        {
            var ofKind = facts[file].ToList();
            if (ofKind.Count == 0)
                continue;
            parts.Paragraph("### " + title);
            // Each text has a number of its own, so a group would hold one line.
            if (file == ResourceCopies.Texts)
                parts.List(ofKind.Take(shown).Select(f => $"{parts.Cite(f.Id)}: {DocumentParts.Exactly(f.Value)}, {DocumentParts.Code(f.Subject)}"));
            else
                parts.List(ofKind.Take(shown).GroupBy(f => f.Subject, StringComparer.Ordinal).Select(g => DocumentParts.Code(g.Key) + string.Concat(WithSeparators(parts, [.. g]).Select(line => "\n  - " + line))));
            if (ofKind.Count > shown)
                parts.Paragraph($"{ofKind.Count - shown} more are in spec/spec.json.");
        }
    }

    /// <summary>The items of a menu or dialog, with the lines between them where a menu has some. Such a line is no fact.</summary>
    private static IEnumerable<string> WithSeparators(DocumentParts parts, List<SpecFact> items)
    {
        var separators = parts.Input.MenuSeparators.Where(s => s.File == items[0].File && s.Line > items[0].Line && s.Line < items[^1].Line).ToList();
        return items.Select(f => (f.Line, Text: $"{parts.Cite(f.Id)}: {DocumentParts.Exactly(f.Value)}")).Concat(separators.Select(s => (s.Line, Text: DocumentParts.Exactly(s.Value)))).OrderBy(i => i.Line).Select(i => i.Text);
    }

    private static void UsesOfWindows(DocumentParts parts)
    {
        parts.Section(UsesOfWindowsTitle);
        var facts = parts.Facts(FactKind.SystemCall);
        var calls = facts.Where(f => !IsOnHandle(f)).ToLookup(AreaOf);
        if (facts.Count == 0)
        {
            parts.Paragraph("None of the functions that Prybar knows was found. Drawing, windows and many other parts of Windows are not among them.");
            return;
        }
        parts.Paragraph($"{DocumentParts.FromCode}. These are calls of functions of Windows and of the C library, with the values that stand in the code. Whether and when each one runs is not said here. Prybar does not know all functions: drawing, windows and many others are not listed.");
        var notFixed = facts.Any(f => f.Value.Contains(PseudocodeFacts.NotFixedBefore, StringComparison.Ordinal)) ? PseudocodeFacts.NotFixedBefore : PseudocodeFacts.NotFixed;
        parts.Paragraph($"`{notFixed}` means that the value does not stand in the call itself: the call gets it from a variable or an expression, into which the code can have put a fixed value before. `(not known)` means that the pseudocode does not give the value, and `(an address in the program)` that it is a place in memory whose content was not read.{DocumentParts.BlanksOf(facts)}");
        if (IsOriginUnknown(parts))
            parts.Paragraph(UnknownOrigin);
        var onHandle = facts.Where(IsOnHandle).ToList();
        if (onHandle.Count > 0)
        {
            parts.Paragraph("### " + OnHandleTitle);
            parts.Paragraph("ReadFile and WriteFile work on all three, and the call does not say on which.");
            ListByOwner(parts, onHandle);
        }
        foreach (var (area, title) in Areas.Where(a => calls.Contains(a.Area)))
        {
            parts.Paragraph("### " + title);
            ListByOwner(parts, [.. calls[area]]);
        }
    }

    private static void NativePlatform(DocumentParts parts)
    {
        parts.Section("Platform");
        var libraries = parts.Facts(FactKind.Reference);
        if (libraries.Count == 0 && !LibrariesWereRead(parts))
        {
            parts.Paragraph("The libraries that it needs could not be read.");
        }
        else if (libraries.Count == 0)
        {
            parts.Paragraph("Every library in its import table is a part of Windows, as far as the names show. A library that the program loads by its name while it runs is not in that table.");
        }
        else
        {
            parts.Paragraph("Libraries that it needs and that are not a part of Windows, *observed* in the import tables. Where each one comes from is concluded from its name:");
            parts.List([
                .. libraries.Take(ShownGroups).Select(f => $"{parts.Cite(f.Id)}: {DocumentParts.Code(f.Value)}{MeaningOf(NativeProgramFiles.SourceOf(f.Value))}{(IsOfProgram(f) ? "" : $", needed by {DocumentParts.Code(f.Subject[..f.Subject.LastIndexOf(": ", StringComparison.Ordinal)])}")}"),
                .. libraries.Count > ShownGroups ? [$"{libraries.Count - ShownGroups} more are in spec/spec.json."] : (string[])[],
            ]);
            var sources = libraries.Select(f => NativeProgramFiles.SourceOf(f.Value)).ToHashSet();
            if (sources.Contains(LibrarySource.VisualCpp))
                parts.Paragraph("The runtime of Visual C++ has to be installed on each computer on which the program runs, or lie next to it. Microsoft gives it away as the \"Visual C++ Redistributable\".");
            if (sources.Contains(LibrarySource.VisualCppDebug))
                parts.Paragraph("The debug version of the runtime comes only with Visual Studio. So this file was probably built by a developer for tests, and runs only where Visual Studio is installed or these libraries lie next to it.");
            parts.Paragraph("A library that the program loads by its name while it runs is not in these tables.");
        }
        var versions = parts.Facts(FactKind.Metadata).Where(f => !IsOfBuild(f)).ToList();
        parts.List([
            .. versions.Take(ShownGroups).Select(f => $"{parts.Cite(f.Id)}: {DocumentParts.Prose(f.Subject)} {DocumentParts.Code(f.Value)}"),
            .. versions.Count > ShownGroups ? [$"{versions.Count - ShownGroups} more are in spec/spec.json."] : (string[])[],
        ], "The files state no version.");
    }

    /// <summary>The note about the program itself; one about a library has the name of its file first.</summary>
    private static bool LibrariesWereRead(DocumentParts parts) =>
        !parts.Input.Spec.Notes.Contains($"{EvidenceCopies.ProgramFile}: {MetadataFacts.NotRead}: {MetadataFacts.Libraries}.", StringComparer.Ordinal);

    /// <summary>One line for each library, because a program imports a hundred functions and more.</summary>
    private static IEnumerable<string> ByLibrary(DocumentParts parts, IEnumerable<SpecFact> calls)
    {
        const int Shown = 10;
        foreach (var library in calls.GroupBy(f => LibraryOf(f.Value), StringComparer.OrdinalIgnoreCase))
        {
            var functions = library.DistinctBy(f => f.Value, StringComparer.Ordinal).ToList();
            yield return $"{(library.Key.Length == 0 ? "Without the name of a library" : DocumentParts.Code(library.Key))}, {DocumentParts.Many(functions.Count, "function")}: "
                + string.Join(", ", functions.Take(Shown).Select(f => $"{DocumentParts.Code(f.Value[(LibraryOf(f.Value) is { Length: > 0 } name ? name.Length + 1 : 0)..])} ({parts.Cite(f.Id)})"))
                + (functions.Count > Shown ? $" and {functions.Count - Shown} more" : "");
        }

        static string LibraryOf(string call) => call.IndexOf('!', StringComparison.Ordinal) is var end and > 0 ? call[..end] : "";
    }

    private static string MeaningOf(LibrarySource source) => source switch
    {
        LibrarySource.VisualCpp => ", the runtime of Visual C++",
        LibrarySource.VisualCppDebug => ", the debug version of the runtime of Visual C++",
        LibrarySource.VisualBasic => ", the runtime of Visual Basic 5",
        _ => "",
    };

    /// <summary>A fact about a library of the program has the name of the library first.</summary>
    private static bool IsOfProgram(SpecFact fact) => !fact.Subject.Contains(": ", StringComparison.Ordinal);
}
