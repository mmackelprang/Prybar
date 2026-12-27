using System.Text.RegularExpressions;
using Prybar.Core.Models;
using Prybar.Core.Utilities;
using Prybar.Export;
using Prybar.Native;
using Prybar.Native.DotNet;
using Prybar.Specification.Facts;

namespace Prybar.Specification;

/// <summary>
/// Finds assemblies that still belong to the program but have no C# source any more, and native files without pseudocode.
/// Their facts did not change, and their ids would be lost for good.
/// </summary>
internal static partial class LostSource
{
    private const int ShownNames = 5;
    private const string NotMade = "ilspycmd was missing or failed when it was analyzed";

    /// <exception cref="InvalidDataException">There is such an assembly.</exception>
    public static void Refuse(AppSpec earlier, IReadOnlyList<EvidenceFile> files, NativeKnowledge knowledge, TrafficRedactor redactor, string unchanged)
    {
        var now = files.Select(f => FolderOf(f.File)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var lost = earlier.Facts.Select(f => FolderOf(f.File)).Where(f => f is not null && !now.Contains(f)).GroupBy(f => f!, StringComparer.OrdinalIgnoreCase).ToList();
        if (lost.Count == 0)
            return;

        var known = AssembliesOf(knowledge).GroupBy(a => redactor.RedactFound("name", a.Name).TrimEnd('.', ' '), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Select(a => a.Reason).FirstOrDefault(r => r is not null) ?? NotMade, StringComparer.OrdinalIgnoreCase);
        var reasons = new List<string>();
        foreach (var folder in lost)
        {
            // Two assemblies with one name have a number at the end. One that the program does not have any more is gone, which is right.
            if (known.TryGetValue(folder.Key, out var reason) || known.TryGetValue(Number().Replace(folder.Key, ""), out reason))
                reasons.Add($"{folder.Key} ({folder.Count()} {(folder.Count() == 1 ? "fact" : "facts")}): {redactor.RedactFound("note", reason).TrimEnd('.')}.");
        }
        if (reasons.Count > 0)
        {
            throw new InvalidDataException(TerminalText.Escape($"spec/spec.json has facts from C# source that the project does not have any more, and they would be gone with their ids. {string.Join(" ", reasons)} ")
                + $"The source is made by ilspycmd. {IlspyLocator.InstallHint}. Then run `prybar native analyze --program` and this command again, or add --accept-missing to go on without these facts. {unchanged}");
        }
    }

    /// <summary>Refuses a native program without pseudocode, and one of which facts from pseudocode would be lost.</summary>
    /// <param name="program">The name of the program.</param>
    /// <param name="earlier">The specification so far.</param>
    /// <param name="knowledge">The results of the analysis.</param>
    /// <param name="redactor">Hides credentials in names.</param>
    /// <param name="acceptMissing">Whether an earlier specification can go on without pseudocode, and without the facts from it.</param>
    /// <param name="unchanged">Says that nothing was changed.</param>
    /// <exception cref="InvalidDataException">There is no pseudocode.</exception>
    public static void RefuseWithoutPseudocode(string program, AppSpec? earlier, NativeKnowledge knowledge, TrafficRedactor redactor, bool acceptMissing, string unchanged)
    {
        if (EvidenceCopies.ProgramOf(knowledge) is not { Kind: AppFileKind.Native } binary || acceptMissing && earlier is not null)
            return;
        var lost = earlier is null ? [] : WithoutPseudocode(earlier, knowledge, redactor);
        if (!HasPseudocode(binary))
        {
            // Those of its libraries are named when the program has pseudocode again.
            var folder = FolderFor(binary.Path, redactor);
            var count = lost.Where(l => folder.Equals(l.Folder, StringComparison.OrdinalIgnoreCase) || folder.Equals(Number().Replace(l.Folder, ""), StringComparison.OrdinalIgnoreCase)).Sum(l => l.Facts.Count);
            throw new InvalidDataException(TerminalText.Escape($"The project has no pseudocode of {program}, so no rule could be read. Install Ghidra or zword (see prybar doctor), then run prybar native analyze --program and this command again.")
                + (earlier is null ? "" : count == 0 ? " Or add --accept-missing to go on without rules from its code." : $" Or add --accept-missing to go on without the facts from its pseudocode ({count}), which lose their ids.") + $" {unchanged}");
        }
        if (lost.Count == 0)
            return;

        // The engine worked, so looking whether it is installed does not help.
        var advice = new List<string>();
        if (lost.Any(l => l.Functions.Count == 0))
            advice.Add("Look with `prybar doctor` whether Ghidra or zword is there. Then run `prybar native analyze --program` and this command again.");
        if (lost.Any(l => l.Functions.Count > 0))
        {
            advice.Add("Where only some functions have no pseudocode, the engine was there and failed on these. Run `prybar native analyze --program` with --no-cache and the same --engine as before, and then this command again. "
                + "Another engine or another version of it can get them, but it writes all functions in another way, so more facts can be lost.");
        }
        throw new InvalidDataException(TerminalText.Escape($"spec/spec.json has facts from pseudocode that the project does not have any more, and they would be gone with their ids. {string.Join(" ", lost.Select(Describe))} ")
            + $"{string.Join(" ", advice)} When it stays like this, add --accept-missing to go on without these facts. {unchanged}");

        static string Describe(LostPseudocode lost) => $"{lost.Folder} ({lost.Facts.Count} {(lost.Facts.Count == 1 ? "fact" : "facts")}): {lost.Reason}."
            + (lost.Functions.Count == 0 ? "" : $" The engine gave none for {Shown(lost.Functions, "function")}. The {(lost.Facts.Count == 1 ? "fact is" : "facts are")} {Shown(lost.Facts, "fact")}.");

        static string Shown(IReadOnlyList<string> all, string one) => string.Join(", ", all.Take(ShownNames))
            + (all.Count > ShownNames ? $" and {all.Count - ShownNames} more {(all.Count - ShownNames == 1 ? one : one + "s")}" : "");
    }

    /// <summary>Facts of which nobody can say whether they are still true, because the pseudocode behind them is missing.</summary>
    /// <param name="Folder">The folder of the program or library.</param>
    /// <param name="Reason">Why the pseudocode is missing.</param>
    /// <param name="Facts">Their ids.</param>
    /// <param name="Functions">The functions of these facts; empty when the whole program or library has no pseudocode.</param>
    internal sealed record LostPseudocode(string Folder, string Reason, IReadOnlyList<string> Facts, IReadOnlyList<string> Functions);

    /// <summary>The facts of an earlier specification that this analysis has no pseudocode for, although their function or library is still there.</summary>
    internal static IReadOnlyList<LostPseudocode> WithoutPseudocode(AppSpec earlier, NativeKnowledge knowledge, TrafficRedactor redactor)
    {
        if (EvidenceCopies.ProgramOf(knowledge) is not { Kind: AppFileKind.Native })
            return [];
        var facts = earlier.Facts.Where(f => PseudocodeFile.IsOne(f.File)).ToLookup(f => f.File.Split('/')[1], StringComparer.OrdinalIgnoreCase);
        // What counts is the folders that EvidenceCopies would write. A library with the name of the program has a number at the end.
        var lost = new List<LostPseudocode>();
        var (used, now) = (new HashSet<string>(StringComparer.OrdinalIgnoreCase), new HashSet<string>(StringComparer.OrdinalIgnoreCase));
        foreach (var analyzed in knowledge.Binaries.Where(b => b.Kind == AppFileKind.Native && b.Functions.Count > 0 && !knowledge.IsOutsideApp(b)))
        {
            var name = FolderFor(analyzed.Path, redactor);
            var folder = name;
            for (var n = 2; !used.Add(folder); n++)
                folder = $"{name}-{n}";
            if (!IsAnyCopied(analyzed))
                continue;
            now.Add(folder);
            var found = FromLostFunctions(analyzed, facts[folder].ToList());
            if (found.Count > 0)
                lost.Add(new LostPseudocode(folder, "no pseudocode of the function any more", [.. found.Select(f => f.Fact)], [.. found.Select(f => f.Function).Distinct(StringComparer.Ordinal)]));
        }

        // A library that the program does not have any more is gone, which is right.
        var without = knowledge.Binaries.Where(b => b.Kind == AppFileKind.Native && !knowledge.IsOutsideApp(b) && !IsAnyCopied(b))
            .Select(b => (b.Path, Reason: HasPseudocode(b) ? "only library functions still have pseudocode" : "no pseudocode"))
            .Concat(knowledge.Inventory?.Files.Where(f => f.AnalyzedAs is null && f.Kind is AppFileKind.Native or AppFileKind.Unreadable).Select(f => (f.Path, Reason: "it was not analyzed")) ?? []);
        lost.AddRange(without.SelectMany(b => LostFrom(b.Path).Select(f => new LostPseudocode(f.Key, b.Reason, [.. f.Select(x => x.Id)], []))).DistinctBy(f => f.Folder));
        return lost;

        static bool IsAnyCopied(NativeBinaryInfo binary)
        {
            var names = PseudocodeCopies.OwnNames(binary.Functions);
            return binary.Functions.Any(f => PseudocodeCopies.IsCopied(f, names));
        }

        // The functions are still there, and only their code is missing. A made-up name tells that only in the same build.
        List<(string Fact, string Function)> FromLostFunctions(NativeBinaryInfo binary, List<SpecFact> quoted)
        {
            if (quoted.Count == 0)
                return [];
            var names = PseudocodeCopies.OwnNames(binary.Functions);
            var copied = binary.Functions.Where(f => PseudocodeCopies.IsCopied(f, names)).Select(PseudocodeCopies.NameOf).ToHashSet(StringComparer.Ordinal);
            var missing = binary.Functions.Where(f => PseudocodeCopies.WhyNotCopied(f, names) == PseudocodeCopies.NoPseudocode && !copied.Contains(PseudocodeCopies.NameOf(f)))
                .Select(f => PseudocodeCopies.ValueOf(redactor.RedactFound("name", PseudocodeCopies.NameOf(f)))).ToHashSet(StringComparer.Ordinal);
            // What Prybar finds in a function without a name does not say which one it is, but the file does.
            var files = missing.Where(EngineNames.IsMadeUp).GroupBy(PseudocodeCopies.FileNameOf, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
            return [.. quoted.Select(f => (f.Id, Function: FunctionOf(f))).Where(f => f.Function is not null).Select(f => (f.Id, f.Function!))];

            string? FunctionOf(SpecFact fact)
            {
                var isSameBuild = fact.Sha256.Equals(binary.Sha256, StringComparison.OrdinalIgnoreCase);
                if (missing.Contains(fact.Subject) && (isSameBuild || !EngineNames.IsMadeUp(fact.Subject)))
                    return fact.Subject;
                return isSameBuild && PseudocodeFacts.IsUnnamed(fact.Subject) ? files.GetValueOrDefault(Path.GetFileNameWithoutExtension(fact.File)) : null;
            }
        }

        IEnumerable<IGrouping<string, SpecFact>> LostFrom(string path)
        {
            var folder = FolderFor(path, redactor);
            return facts.Where(f => !now.Contains(f.Key)).Where(f => folder.Equals(f.Key, StringComparison.OrdinalIgnoreCase) || folder.Equals(Number().Replace(f.Key, ""), StringComparison.OrdinalIgnoreCase));
        }
    }

    private static bool HasPseudocode(NativeBinaryInfo binary) => binary.Functions.Any(f => !string.IsNullOrWhiteSpace(f.Pseudocode));

    private static string FolderFor(string path, TrafficRedactor redactor) => PseudocodeCopies.FileNameOf(redactor.RedactFound("name", Path.GetFileNameWithoutExtension(path)));

    private static string? FolderOf(string file) => file.StartsWith(EvidenceCopies.SourceCopies, StringComparison.Ordinal) && file.Split('/') is [_, var folder, _, ..] ? folder : null;

    /// <summary>Everything that belongs to the program, with the reason why it has no source, as far as it is known.</summary>
    private static IEnumerable<(string Name, string? Reason)> AssembliesOf(NativeKnowledge knowledge)
    {
        var own = knowledge.Binaries.Where(b => !knowledge.IsOutsideApp(b)).ToList();
        foreach (var binary in own)
        {
            yield return (Path.GetFileNameWithoutExtension(binary.Path), binary.Limitations.FirstOrDefault(l => l.StartsWith(DotNetAnalyzer.NoSource, StringComparison.Ordinal)));
            foreach (var packed in binary.Assemblies)
                yield return (packed.Name, binary.Limitations.FirstOrDefault(l => l.StartsWith(packed.Name + ".dll: ", StringComparison.Ordinal) || l.StartsWith(packed.Name + ".exe: ", StringComparison.Ordinal)));
            foreach (var unread in binary.UnreadLibraries)
                yield return (Path.GetFileNameWithoutExtension(unread), $"it is packed inside {Path.GetFileName(binary.Path)} and was not read");
        }
        foreach (var file in knowledge.Inventory?.Files.Where(f => f.AnalyzedAs is null && f.Kind is AppFileKind.DotNet or AppFileKind.Unreadable) ?? [])
            yield return (Path.GetFileNameWithoutExtension(file.Path), file.NotAnalyzedReason);
        foreach (var reference in own.SelectMany(b => b.Assemblies).SelectMany(a => a.References).Where(r => !r.IsDotNet))
            yield return (reference.Name, "the program refers to it, and no file that fits was analyzed");
    }

    [GeneratedRegex("-[0-9]+$", RegexOptions.CultureInvariant)]
    private static partial Regex Number();
}
