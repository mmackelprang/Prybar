using System.Globalization;
using System.Text.RegularExpressions;
using Prybar.Core.Models;
using Prybar.Core.Utilities;
using Prybar.Native;
using Prybar.Specification.Facts;

namespace Prybar.Specification;

/// <summary>
/// Finds facts from pseudocode that are only gone because the analysis was made in another way: another engine wrote the
/// code, the list of functions was cut earlier, or a debug file came or went. That says nothing about the program, and a
/// retired id does not come back when the next analysis is like the first one again.
/// </summary>
internal static partial class OtherAnalysis
{
    /// <param name="Folder">The name of the program or library.</param>
    /// <param name="Reasons">What is different; at least one.</param>
    /// <param name="Facts">The ids of its facts that would be gone, or are.</param>
    /// <param name="Engine">The engine of the earlier analysis, when it was another one.</param>
    /// <param name="Limit">The limit that keeps all functions, when the list was cut.</param>
    /// <param name="Step">What a person has to do before the next analysis; null for nothing.</param>
    /// <param name="Used">Those of the facts that an agent chose or an entry rests on. Prybar finds its own facts again by itself, so losing another one is no reason to stop.</param>
    internal sealed record Lost(string Folder, IReadOnlyList<string> Reasons, IReadOnlyList<string> Facts, string? Engine, int? Limit, string? Step, IReadOnlyList<string> Used);

    /// <param name="earlier">The specification so far.</param>
    /// <param name="gone">The facts that were not found again.</param>
    /// <param name="knowledge">The results of the analysis.</param>
    /// <param name="earlierIndex">The index of the earlier copies.</param>
    /// <param name="earlierCopies">The text of its pseudocode, of <c>program.txt</c> and of <c>libraries/</c>.</param>
    /// <param name="now">The new copies.</param>
    /// <param name="debugFilePlaces">Where the debug file of a program is now, in words; null when that is not known.</param>
    public static IReadOnlyList<Lost> Find(AppSpec earlier, IReadOnlyList<SpecFact> gone, NativeKnowledge knowledge, IReadOnlyList<EvidenceFile> earlierIndex, IReadOnlyDictionary<string, string> earlierCopies, IReadOnlyList<(EvidenceFile File, string Text)> now, Func<NativeBinaryInfo, IReadOnlyList<string>?> debugFilePlaces)
    {
        var lost = new List<Lost>();
        if (!IsPossible(gone))
            return lost;
        var used = earlier.Entries.SelectMany(e => e.BasedOn).ToHashSet(StringComparer.Ordinal);
        foreach (var facts in gone.Where(f => PseudocodeFile.IsOne(f.File)).GroupBy(f => NativeBuilds.FolderOf(f.File), StringComparer.Ordinal))
        {
            var before = earlierIndex.Where(f => PseudocodeFile.IsOne(f.File) && NativeBuilds.FolderOf(f.File) == facts.Key).ToList();
            var after = now.Where(c => PseudocodeFile.IsOne(c.File.File) && NativeBuilds.FolderOf(c.File.File) == facts.Key).ToList();
            if (before.Count == 0 || after.Count == 0 || knowledge.Binaries.FirstOrDefault(b => b.Sha256.Equals(after[0].File.BinarySha256, StringComparison.OrdinalIgnoreCase)) is not { } binary)
                continue; // It is not in the program any more, or was not analyzed.
            var summary = earlierIndex.Where(f => NativeBuilds.HasRange(f.File) && f.BinarySha256.Equals(before[0].BinarySha256, StringComparison.OrdinalIgnoreCase))
                .Select(f => Summary().Match(earlierCopies.GetValueOrDefault(f.File) ?? "")).FirstOrDefault(m => m.Success);
            var reasons = new List<string>();
            var lostHere = facts.Select(f => f.Id).ToList();

            var engine = PseudocodeCopies.Program.EngineOf(binary);
            var isOtherEngine = summary is not null && summary.Groups["engine"].Value != engine;
            if (isOtherEngine)
                reasons.Add($"{Shown(summary!.Groups["engine"].Value)} wrote its pseudocode before, and {engine} did now.");

            // zword does not use a debug file. The copies say it, and one that gave no function a name changed nothing.
            var heads = before.Where(f => earlierCopies.ContainsKey(f.File)).Select(f => PseudocodeFile.Parse(f, earlierCopies[f.File])).ToList();
            var (hadDebugFile, hasDebugFile) = (heads.Exists(h => h.HasNameFromDebugFile), after.Exists(c => PseudocodeFile.Parse(c.File, c.Text).HasNameFromDebugFile));
            var isOtherDebugFile = !isOtherEngine && heads.Count > 0 && hadDebugFile != hasDebugFile;
            string? step = null;
            if (isOtherDebugFile)
            {
                reasons.Add(hasDebugFile ? "The debug file was used this time and not before, so the functions have other names and other code. Mostly that is worth more than the facts."
                    : "The debug file was used before and not this time, so the functions have other names and other code.");
                step = hasDebugFile ? TakeAway(debugFilePlaces(binary)) : "put the debug file of this build beside the program";
            }

            int? limit = null;
            if (IsCut(binary) && summary is not null && CountOf(summary) is var count && count > binary.Functions.Count)
            {
                var names = binary.Functions.Select(PseudocodeCopies.NameOf).ToHashSet(StringComparer.Ordinal);
                var isSameFile = before[0].BinarySha256.Equals(binary.Sha256, StringComparison.OrdinalIgnoreCase);
                var cut = facts.Where(f => IsAbsent(f, names, isSameFile)).Select(f => f.Id).ToList();
                if (cut.Count > 0)
                {
                    reasons.Add(string.Create(CultureInfo.InvariantCulture, $"The analysis stopped at its limit of {binary.Functions.Count} functions, and the one before had {count}."));
                    limit = Math.Max(count, binary.FunctionTotal ?? 0);
                }
                if (!isOtherEngine && !isOtherDebugFile)
                    lostHere = cut;
            }
            if (reasons.Count > 0)
            {
                lost.Add(new Lost(facts.Key.Split('/')[^2], reasons, lostHere, isOtherEngine ? Shown(summary!.Groups["engine"].Value) : null, limit, step,
                    [.. facts.Where(f => f.ByAgent || used.Contains(f.Id)).Select(f => f.Id).Intersect(lostHere, StringComparer.Ordinal)]));
            }
        }
        return lost;

        string Shown(string engine) => TerminalText.Escape(engine);

        // An address in a name says nothing about another build.
        bool IsAbsent(SpecFact fact, HashSet<string> names, bool isSameFile)
        {
            var function = PseudocodeFacts.IsUnnamed(fact.Subject) && earlierCopies.TryGetValue(fact.File, out var text) ? FunctionLine().Match(text).Groups["name"].Value : fact.Subject;
            return !names.Contains(function) || !isSameFile && EngineNames.IsMadeUp(function);
        }
    }

    private static string TakeAway(IReadOnlyList<string>? places)
    {
        const string Better = "because Prybar keeps the better result";
        return places is { Count: 0 }
            ? $"delete the folder native/debug-files of the project, because the debug file is now only as a copy in the project, and the file knowledge/native-binaries.json, {Better}"
            : $"take the debug file away, which is {(places is null ? "beside the program or in the folder whose path is stored in it" : string.Join(" and also ", places))}. Then delete the folder native/debug-files and the file knowledge/native-binaries.json of the project, {Better}";
    }

    /// <summary>Whether <see cref="Find"/> has something to look at.</summary>
    public static bool IsPossible(IReadOnlyList<SpecFact> gone) => gone.Any(f => PseudocodeFile.IsOne(f.File));

    /// <summary>Whether the results do not have all functions of the program.</summary>
    public static bool IsCut(NativeBinaryInfo binary) => binary.FunctionTotal is { } total && total > binary.Functions.Count;

    /// <exception cref="InvalidDataException">There are such facts, and an agent chose one of them or an entry rests on it.</exception>
    public static void Refuse(IReadOnlyList<Lost> all, string unchanged)
    {
        var lost = all.Where(l => l.Used.Count > 0).ToList();
        if (lost.Count == 0)
            return;
        // One command for all files.
        var options = string.Concat([.. lost.Select(l => l.Engine).OfType<string>().Distinct(StringComparer.Ordinal).Take(1).Select(e => $" --engine {e}"),
            .. lost.Max(l => l.Limit) is { } limit ? [string.Create(CultureInfo.InvariantCulture, $" --max-functions {limit}")] : (string[])[]]);
        throw new InvalidDataException("The program was analyzed in another way than before. Facts from its pseudocode would be gone with their ids because of that, and not because the program changed. "
            + string.Join(" ", lost.Select(l => TerminalText.Escape($"{l.Folder} ({l.Used.Count} {(l.Used.Count == 1 ? "fact" : "facts")}): {string.Join(" ", l.Reasons)}")))
            + $" To keep them, run the same `prybar native analyze --program` command again{(options.Length > 0 ? " with" + options : "")}, and then this one.{string.Concat(lost.Select(l => l.Step).OfType<string>().Distinct(StringComparer.Ordinal).Select(s => $" Before that, {TerminalText.Escape(s)}."))} Or add --accept-missing to go on without these facts, which do not come back later. {unchanged}");
    }

    private static int CountOf(Match summary) =>
        int.Parse(summary.Groups["copied"].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture) + int.Parse(summary.Groups["left"].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture);

    /// <summary>As <see cref="EvidenceCopies"/> writes it.</summary>
    [GeneratedRegex($"^{MetadataFacts.Pseudocode}: (?<engine>[^,\r\n]+), (?<copied>[0-9]{{1,8}}) functions copied, (?<left>[0-9]{{1,8}}) not", RegexOptions.CultureInvariant | RegexOptions.Multiline)]
    private static partial Regex Summary();

    [GeneratedRegex("^// function: (?<name>[^\r\n]*)", RegexOptions.CultureInvariant | RegexOptions.Multiline)]
    private static partial Regex FunctionLine();
}
