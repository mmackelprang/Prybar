using Prybar.Specification.Facts;

namespace Prybar.Specification;

/// <summary>The menus, dialogs, tables of shortcut keys and texts in which a new build of a native program differs from the build before.</summary>
internal static class ResourceChanges
{
    /// <param name="spec">The specification of the earlier build.</param>
    /// <param name="earlier">Its index of the copies; empty when it cannot be used.</param>
    /// <param name="texts">The text of these copies. Those that were changed are missing.</param>
    /// <param name="now">The new copies.</param>
    public static CodeChanges Between(AppSpec spec, IReadOnlyList<EvidenceFile> earlier, IReadOnlyDictionary<string, string> texts, IReadOnlyList<(EvidenceFile File, string Text)> now)
    {
        var after = CodeChanges.Programs(now.Select(c => c.File));
        var old = earlier.Where(f => ResourceFacts.IsOne(f.File) && !after.Contains(f.BinarySha256)).ToList();
        // An earlier Prybar did not read them, or the build before had none. Then nothing tells what is new.
        if (old.Count == 0)
            return CodeChanges.None;
        var before = CodeChanges.Programs(earlier);
        var (oldFolders, newFolders) = (old.ToLookup(f => ResourceFacts.FolderOf(f.File), StringComparer.Ordinal), now.Where(c => ResourceFacts.IsOne(c.File.File) && !before.Contains(c.File.BinarySha256)).ToLookup(c => ResourceFacts.FolderOf(c.File.File), StringComparer.Ordinal));
        // Without its file, nobody knows what a program has.
        var unread = now.Where(c => (c.File.File == EvidenceCopies.ProgramFile || c.File.File.StartsWith(EvidenceCopies.LibrariesCopies, StringComparison.Ordinal))
            && !c.Text.Split('\n').Any(l => l.StartsWith(MetadataFacts.AddressRange + ": ", StringComparison.Ordinal))).Select(c => c.File.Assembly).ToHashSet(StringComparer.Ordinal);

        var (changed, added, removed) = (new List<string>(), new List<string>(), new List<string>());
        var members = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var lost = new HashSet<string>(StringComparer.Ordinal);
        var isMissing = false;
        foreach (var folder in oldFolders.Select(f => f.Key).Union(newFolders.Select(f => f.Key), StringComparer.Ordinal))
        {
            var (left, right) = (oldFolders[folder].ToList(), newFolders[folder].ToList());
            var assembly = left.Count > 0 ? left[0].Assembly : right[0].File.Assembly;
            var ofLibrary = assembly == now.First(c => c.File.File == EvidenceCopies.ProgramFile).File.Assembly ? "" : " of " + assembly;
            var facts = spec.Facts.Where(f => f.File.StartsWith(folder, StringComparison.Ordinal) && ResourceFacts.IsOne(f.File)).ToList();
            if (left.Exists(f => !texts.ContainsKey(f.File)) || right.Count == 0 && unread.Contains(assembly))
            {
                isMissing = true;
                lost.UnionWith(facts.Select(f => f.Id));
                continue;
            }
            if (left.Count == 0 || right.Count == 0 && ofLibrary.Length > 0)
            {
                var all = $"all menus, dialogs, shortcut keys and texts{(ofLibrary.Length > 0 ? ofLibrary : " of " + assembly)}";
                (left.Count == 0 ? added : removed).Add(all);
                foreach (var fact in facts)
                    members[fact.Id] = [all];
                continue;
            }
            var read = ResourceFacts.In(folder, spec);
            var (oldLines, newLines) = (LinesOf(left.Select(f => (f, texts[f.File]))), LinesOf(right));
            var main = MainLanguage.Of(read, earlier, oldLines);
            var (oldItems, newItems) = (ItemsOf(oldLines, main), ItemsOf(newLines, MainLanguage.Of(read, earlier, newLines)));
            changed.AddRange(oldItems.Where(i => newItems.TryGetValue(i.Key, out var other) && !other.SequenceEqual(i.Value)).Select(i => i.Key + ofLibrary));
            removed.AddRange(oldItems.Keys.Where(i => !newItems.ContainsKey(i)).Select(i => i + ofLibrary));
            added.AddRange(newItems.Keys.Where(i => !oldItems.ContainsKey(i)).Select(i => i + ofLibrary));
            // A fact is one line, so another line of the same menu does not touch it.
            var oldFiles = left.ToDictionary(f => f.File, f => ResourceLine.In(f, texts[f.File]).ToList(), StringComparer.Ordinal);
            foreach (var fact in facts)
            {
                // The whole lines at its place: a quote can be cut, and then others begin like it.
                var gone = (oldFiles.GetValueOrDefault(fact.File) ?? []).Skip(fact.Line - 1).Take(CitedFile.LinesOf(fact.Quote).Length).OfType<ResourceLine>()
                    .Where(l => !(newItems.TryGetValue(l.NameIn(main), out var values) && values.Contains(l.Value))).Select(l => l.NameIn(main) + ofLibrary).Distinct(StringComparer.Ordinal).ToList();
                if (gone.Count > 0)
                    members[fact.Id] = gone;
            }
        }
        return new CodeChanges(CodeChanges.Sorted(changed), CodeChanges.Sorted(added), CodeChanges.Sorted(removed))
        {
            IsNotCompared = isMissing,
            ChangedResources = CodeChanges.Sorted(changed),
            Resources = members.Values.SelectMany(m => m).ToHashSet(StringComparer.Ordinal),
            Entries = CodeChanges.EntriesOn(spec, members, lost),
        };
    }

    private static List<ResourceLine> LinesOf(IEnumerable<(EvidenceFile File, string Text)> files) => [.. files.SelectMany(f => ResourceLine.In(f.File, f.Text)).OfType<ResourceLine>()];

    /// <summary>What each menu, dialog, table or text says.</summary>
    private static Dictionary<string, List<string>> ItemsOf(List<ResourceLine> lines, string? main) =>
        lines.GroupBy(l => l.NameIn(main), l => l.Value, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
}
