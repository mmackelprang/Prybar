using Prybar.Specification.Facts;

namespace Prybar.Specification;

/// <summary>The functions in which a new build of a native program differs from the build before, as <see cref="CodeChanges"/> does it for C# source.</summary>
internal static class NativeChanges
{
    /// <summary>Said about each new build that was compared, because a value behind an address is not in the evidence.</summary>
    internal const string Limit = "Not compared: numbers and tables that the code only points to, and texts that Prybar cannot read. A changed limit or message can be among them.";

    /// <summary>Behind the name of a function that is not in the results because the analysis stopped at its limit.</summary>
    internal const string NotAnalyzed = " (not analyzed this time)";

    /// <summary>The same for a function without a name. It can also have changed.</summary>
    private const string ChangedOrNotAnalyzed = " (changed, or not analyzed this time)";

    /// <summary>Behind a function without a name of which the text is still in the program, and perhaps in another function.</summary>
    private const string NotTold = " (Prybar cannot tell which function it is now)";

    /// <summary>Whether it is the name of a function that was not compared, so that nobody can say that it changed.</summary>
    internal static bool IsNotCompared(string member) => member.EndsWith(NotAnalyzed, StringComparison.Ordinal) || member.EndsWith(ChangedOrNotAnalyzed, StringComparison.Ordinal) || member.EndsWith(NotTold, StringComparison.Ordinal);

    /// <summary>The entries on facts that stand in another function now, as far as anybody knows. They kept their ids, because the program still has what they say.</summary>
    internal static IReadOnlyList<(string Id, IReadOnlyList<string> Members)> Moved(AppSpec spec, AppSpec now, NativeBuilds builds)
    {
        var after = now.Facts.Where(f => !f.ByAgent).ToDictionary(f => f.Id, StringComparer.Ordinal);
        var facts = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var fact in spec.Facts.Where(f => !f.ByAgent && after.ContainsKey(f.Id)))
        {
            if (builds.LostTrackOf(fact, after[fact.Id]) is { } function)
                facts[fact.Id] = [UnnamedAt(function) + NotTold];
        }
        return CodeChanges.EntriesOn(spec, facts, []);
    }

    private static string UnnamedAt(NativeBuilds.Function function) => $"unnamed function at {function.Head.Address ?? function.Head.Function}";

    /// <param name="spec">The specification of the earlier build.</param>
    /// <param name="earlier">Its index of the copies; empty when it cannot be used.</param>
    /// <param name="texts">The text of these copies. Those that were changed are missing.</param>
    /// <param name="now">The new index.</param>
    /// <param name="nowTexts">The text of the new copies.</param>
    internal static CodeChanges Between(AppSpec spec, IReadOnlyList<EvidenceFile> earlier, IReadOnlyDictionary<string, string> texts, IReadOnlyList<EvidenceFile> now, IReadOnlyDictionary<string, string> nowTexts) =>
        Between(spec, new NativeBuilds(earlier, texts, now, nowTexts));

    /// <param name="spec">The specification of the earlier build.</param>
    /// <param name="builds">Both builds.</param>
    /// <param name="cut">The hashes of the programs and libraries of which the results do not have all functions.</param>
    internal static CodeChanges Between(AppSpec spec, NativeBuilds builds, IReadOnlySet<string>? cut = null)
    {
        var after = CodeChanges.Programs(builds.Now.Select(c => c.File));
        var known = builds.Earlier.Select(c => c.File.File).ToHashSet(StringComparer.Ordinal);
        var other = builds.Parts.Where(p => p.IsOtherEngine).ToList();
        var lost = spec.Facts.Where(f => PseudocodeFile.IsOne(f.File) && !after.Contains(f.Sha256) && (!known.Contains(f.File) || other.Exists(p => p.OldFile(f.File) is not null))).Select(f => f.Id).ToHashSet(StringComparer.Ordinal);
        var isMissing = builds.IsMissing || lost.Count > 0;

        var (changed, added, removed) = (new List<string>(), new List<string>(), new List<string>());
        var names = new Dictionary<string, string>(StringComparer.Ordinal); // Of each changed function, by its earlier file.
        var callers = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var unsure = new Dictionary<string, string>(StringComparer.Ordinal);
        var uncertain = new Dictionary<string, string>(StringComparer.Ordinal);
        var (isCompared, notAnalyzed) = (false, 0);
        var wasCut = spec.Notes.Any(PseudocodeCopies.SaysThatItWasCut);
        foreach (var part in builds.Parts.Where(p => !p.IsOtherEngine))
        {
            var (notCopied, notCopiedBefore) = (NotCopied(builds.Now, part.Folder), NotCopied(builds.Earlier, part.Folder));
            // A library that is new or gone is named without its functions, as a type is.
            var all = $"all functions of {part.Folder.Split('/')[^2]}";
            if (part.Old.Count == 0)
            {
                added.Add(all);
                continue;
            }
            if (part.New.Count == 0)
            {
                all += notCopied.ContainsValue(PseudocodeCopies.NoPseudocode) ? $" ({Reason(PseudocodeCopies.NoPseudocode)} now)" : "";
                removed.Add(all);
                foreach (var function in part.Old)
                    names[function.Head.Evidence.File] = all;
                continue;
            }
            isCompared = true;
            // The names of functions with other parameters are the same, so these are shown where it matters.
            var overloaded = part.Old.Concat(part.New).Where(f => !f.IsUnnamed).GroupBy(f => f.Name.Name, StringComparer.Ordinal).Where(g => g.Select(f => f.Name).Distinct().Skip(1).Any()).Select(g => g.Key).ToHashSet(StringComparer.Ordinal);
            string NameOf(NativeBuilds.Function f) => f.IsUnnamed ? UnnamedAt(f) : overloaded.Contains(f.Name.Name) && f.Name.Signature is { } signature ? signature : f.Name.Name;

            // Of the new functions, those that no earlier one is known to be.
            var left = part.New.Where(f => f.Other is null && f.Twins is null).ToLookup(f => f.Name);
            var isCut = cut?.Contains(part.New[0].Head.Evidence.BinarySha256) == true;
            var present = part.New.Where(f => !f.IsUnnamed).Select(f => f.Name.Name).ToHashSet(StringComparer.Ordinal);
            var gone = part.Old.Where(f => f.IsChanged).ToList();
            foreach (var function in gone)
            {
                var name = NameOf(function);
                // Of a list that was cut, a function that is not there says nothing.
                if (isCut && function.Other is null && function.Twins is null && !present.Contains(function.Name.Name) && !notCopied.ContainsKey(function.Name.Name))
                {
                    names[function.Head.Evidence.File] = name + (function.IsUnnamed ? ChangedOrNotAnalyzed : NotAnalyzed);
                    notAnalyzed++;
                    continue;
                }
                names[function.Head.Evidence.File] = name;
                if (function.Other is not null || function.Twins is not null || left[function.Name].Any() || function.IsUnnamed && notCopied.Keys.Any(Prybar.Native.EngineNames.IsMadeUp))
                    changed.Add(name);
                else
                    removed.Add(notCopied.TryGetValue(function.Name.Name, out var reason) ? $"{name} ({Reason(reason)} now)" : name);
            }

            var open = gone.Where(f => f.Other is null).Select(f => f.Name).ToHashSet();
            gone.RemoveAll(f => IsNotCompared(names[f.Head.Evidence.File]));
            if (wasCut)
                open.UnionWith(part.New.Select(f => f.Name));
            added.AddRange(part.New.Where(f => f.Other is null && f.Twins is null && !open.Contains(f.Name))
                .Select(f => notCopiedBefore.TryGetValue(f.Name.Name, out var reason) ? $"{NameOf(f)} ({Reason(reason)} before)" : NameOf(f)));
            // Nobody can tell which of them are new, but there are more of them than before.
            var more = part.New.Count(f => f.IsUnnamed && f.Other is null) - part.Old.Count(f => f.IsUnnamed && f.Other is null) - (open.Contains(("", null)) ? 0 : left[("", null)].Count());
            if (more > 0 && !wasCut)
                added.Add($"at least {more} unnamed {(more == 1 ? "function" : "functions")}");

            AddCallers(part, gone, NameOf, callers);
            foreach (var function in part.Old.Where(f => f.IsUnsure))
                unsure[function.Head.Evidence.File] = NameOf(function);
            foreach (var function in part.Old.Where(f => f.IsUncertain))
                uncertain[function.Head.Evidence.File] = NameOf(function);
        }
        var entries = CodeChanges.EntriesOn(spec, MembersOf(spec, builds, names), lost);
        var named = entries.Select(e => e.Id).ToHashSet(StringComparer.Ordinal);
        var hints = spec.Facts.Where(f => callers.ContainsKey(f.File)).ToDictionary(f => f.Id, f => callers[f.File], StringComparer.Ordinal);
        // What is only missing in the earlier copies would look new.
        return new CodeChanges(CodeChanges.Sorted(changed), isMissing ? [] : CodeChanges.Sorted(added), CodeChanges.Sorted(removed))
        {
            IsNotCompared = isMissing || other.Count > 0,
            IsOtherEngine = other.Count > 0,
            Limit = isCompared ? string.Join(" ", new[] { Limit, notAnalyzed > 0 ? NotInResults(notAnalyzed) : null, wasCut ? NewNotNamed : null }.OfType<string>()) : null,
            Unsure = WithEntries(spec, unsure),
            Uncertain = OnlyCounted(WithEntries(spec, uncertain)),
            ChangedFunctions = CodeChanges.Sorted(changed),
            Entries = entries,
            Perhaps = [.. CodeChanges.EntriesOn(spec, hints, []).Where(e => !named.Contains(e.Id))],
        };
    }

    private const string NewNotNamed = "Functions that are new are not named, because the analysis before this one stopped at its limit and did not have all of them.";

    private static string NotInResults(int count) => $"{count} {(count == 1 ? "function" : "functions")} of the earlier build {(count == 1 ? "was" : "were")} not found again in this one. The analysis stopped at its limit, so that does not say that {(count == 1 ? "it" : "they")} changed. Use a higher --max-functions to compare all.";

    /// <summary>These functions, those with entries first.</summary>
    private static List<UnsureCall> WithEntries(AppSpec spec, Dictionary<string, string> functions)
    {
        var facts = spec.Facts.Where(f => functions.ContainsKey(f.File)).ToDictionary(f => f.Id, f => new List<string> { functions[f.File] }, StringComparer.Ordinal);
        var entries = CodeChanges.EntriesOn(spec, facts, []).SelectMany(e => e.Members, (e, name) => (e.Id, Name: name)).ToLookup(e => e.Name, e => e.Id, StringComparer.Ordinal);
        return [.. CodeChanges.Sorted(functions.Values).Select(f => new UnsureCall(f, [.. entries[f]])).OrderBy(u => u.Entries.Count == 0)];
    }

    /// <summary>With the number of those without entries, because a program can have hundreds of them.</summary>
    private static List<UnsureCall> OnlyCounted(List<UnsureCall> functions)
    {
        var named = functions.FindAll(f => f.Entries.Count > 0);
        if (functions.Count - named.Count is > 0 and var others)
            named.Add(new UnsureCall(named.Count > 0 ? $"{others} other {(others == 1 ? "function" : "functions")}, on which no entry rests" : $"{others} {(others == 1 ? "function" : "functions")}, on which no entry rests", []));
        return named;
    }

    /// <summary>The functions that are in the program and not in the evidence, with the reason.</summary>
    private static Dictionary<string, string> NotCopied(IReadOnlyList<(EvidenceFile File, string Text)> copies, string folder)
    {
        var functions = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in copies.FirstOrDefault(c => c.File.File == folder + EvidenceCopies.FunctionsFile).Text?.Split('\n') ?? [])
        {
            if (line.Split('\t') is [var name, _, _, var reason])
                functions.TryAdd(name, reason);
        }
        return functions;
    }

    private static string Reason(string reason) => reason == PseudocodeCopies.NoPseudocode ? "without pseudocode" : $"not copied, because it is {(reason == "stub" ? "a stub" : "library code")}";

    /// <summary>Adds the functions that did not change and call a changed one. Both sides of the calls are read, because a long list is cut.</summary>
    private static void AddCallers(NativeBuilds.Part part, List<NativeBuilds.Function> gone, Func<NativeBuilds.Function, string> nameOf, Dictionary<string, List<string>> callers)
    {
        var called = gone.ToLookup(f => f.Head.Function, nameOf, StringComparer.Ordinal);
        var calledBy = gone.SelectMany(f => f.Head.HeadCallers.Select(c => (Caller: c, Name: nameOf(f)))).ToLookup(c => c.Caller, c => c.Name, StringComparer.Ordinal);
        foreach (var function in part.Old.Where(f => !f.IsChanged))
        {
            // Through a stub, the code calls "thunk_" and the name.
            var found = CodeChanges.Sorted(function.Head.HeadCalls.SelectMany(c => called[c].Concat(called[c.Replace("thunk_", "", StringComparison.Ordinal)])).Concat(calledBy[function.Head.Function]));
            if (found.Count > 0)
                callers[function.Head.Evidence.File] = found;
        }
    }

    /// <summary>The changed functions behind each fact.</summary>
    private static Dictionary<string, List<string>> MembersOf(AppSpec spec, NativeBuilds builds, Dictionary<string, string> names)
    {
        var facts = spec.Facts.Where(f => PseudocodeFile.IsOne(f.File)).ToList();
        var members = facts.Where(f => names.ContainsKey(f.File)).ToDictionary(f => f.Id, f => new List<string> { names[f.File] }, StringComparer.Ordinal);
        // Only the first of its places is stored, and the fact is about all of them.
        var joined = facts.FindAll(f => !f.ByAgent && FactMerger.LinesOf(f) > 1);
        if (names.Count == 0 || joined.Count == 0)
            return members;
        var places = PseudocodeFacts.Extract(builds.Earlier, builds.Earlier.FirstOrDefault(c => c.File.File == EvidenceCopies.ProgramFile).File?.BinarySha256).Facts
            .Where(f => names.ContainsKey(f.File)).ToLookup(f => (f.Kind, f.Subject, f.Value), f => names[f.File]);
        foreach (var fact in joined.Where(f => places.Contains((f.Kind, f.Subject, f.Value))))
            members[fact.Id] = CodeChanges.Sorted((members.GetValueOrDefault(fact.Id) ?? []).Concat(places[(fact.Kind, fact.Subject, fact.Value)]));
        return members;
    }
}
