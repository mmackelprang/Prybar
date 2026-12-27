using System.Globalization;
using Prybar.Core.Models;
using Prybar.Native;

namespace Prybar.Specification.Facts;

/// <summary>A line of a file in <c>resources/</c>.</summary>
/// <param name="Label">What it belongs to, such as <c>menu 101 (0x65)</c>, without the language.</param>
/// <param name="Language">Its language; null when nothing tells it.</param>
/// <param name="Value">What it says.</param>
internal sealed record ResourceLine(string Label, string? Language, string Value)
{
    /// <summary>MFC uses these numbers for its own texts and dialogs. The program can use them too.</summary>
    public bool HasNumberOfMfc => (NumberAfter("text ") ?? 0) >= 0xF000 || NumberAfter("dialog ") is >= 0x7000 and <= 0x7FFF;

    private uint? NumberAfter(string kind) => Label.StartsWith(kind, StringComparison.Ordinal)
        && uint.TryParse(Label.AsSpan(kind.Length) is var rest && rest.IndexOf(' ') is >= 0 and var end ? rest[..end] : rest, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : null;

    /// <summary>The lines of a file. Those of another form are null.</summary>
    public static IEnumerable<ResourceLine?> In(EvidenceFile file, string text) => text.Split('\n').Select(l => Parse(l, file.Language));

    /// <param name="line">The line.</param>
    /// <param name="only">The language of a line that names none.</param>
    /// <returns>Null when the line has another form.</returns>
    public static ResourceLine? Parse(string line, string? only = null)
    {
        // A name in quotes can hold a colon itself.
        var isInQuotes = false;
        for (var i = 0; i < line.Length; i++)
        {
            if (line[i] == '\\' && isInQuotes)
                i++;
            else if (line[i] == '"')
                isInQuotes = !isInQuotes;
            else if (!isInQuotes && line[i] == ':' && i + 2 < line.Length && line[i + 1] == ' ')
                return Of(line[..i], line[(i + 2)..], only);
        }
        return null;
    }

    private static ResourceLine Of(string label, string value, string? only) => label.LastIndexOf(ResourceCopies.Language, StringComparison.Ordinal) is > 0 and var at && at > label.LastIndexOf('"')
        ? new ResourceLine(label[..at], label[(at + ResourceCopies.Language.Length)..], value) : new ResourceLine(label, only, value);

    /// <summary>What it belongs to, with a language that is not the main one.</summary>
    /// <param name="main">From <see cref="MainLanguage"/>.</param>
    public string NameIn(string? main) => Language is null || Language == main ? Label : Label + ResourceCopies.Language + Language;
}

/// <summary>
/// The language of a program that its facts and changes do not name. The ids of facts hang on it, so it stays what it was in
/// the first specification: a new language, or one with more lines now, changes no fact in another one.
/// </summary>
internal static class MainLanguage
{
    private const string English = "en-US";

    /// <param name="facts">The facts of the earlier specification from the resources of the same program or library.</param>
    /// <param name="earlier">The index of its copies; empty when it cannot be used.</param>
    /// <param name="lines">The lines of the program or library, now or before.</param>
    /// <returns>Null when all languages have to be named, because the main one of the earlier facts is not known any more.</returns>
    public static string? Of(IReadOnlyList<SpecFact> facts, IReadOnlyList<EvidenceFile> earlier, IReadOnlyList<ResourceLine> lines)
    {
        var languages = lines.Select(l => l.Language).OfType<string>().CountBy(l => l, StringComparer.Ordinal).ToList();
        if (facts.Count == 0)
            return First(languages);
        var unnamed = facts.Select(f => (Fact: f, Line: ResourceLine.Parse(f.Quote, earlier.FirstOrDefault(e => e.File == f.File)?.Language)))
            .Where(f => f.Line is not null && f.Fact.Subject.EndsWith(f.Line.Label, StringComparison.Ordinal)).ToList();
        if (unnamed.Count == 0)
            return null;
        if (unnamed.Select(f => f.Line!.Language).FirstOrDefault(l => l is not null) is { } known)
            return known;
        // The earlier copies had one language and nothing says which: it is the one in which the same lines are there again.
        var same = unnamed.Select(f => (f.Line!.Label, f.Fact.Value)).ToHashSet();
        var found = lines.Where(l => l.Language is not null && same.Contains((l.Label, l.Value))).CountBy(l => l.Language!, StringComparer.Ordinal).ToList();
        return First(found.Count > 0 ? found : languages);
    }

    /// <summary>The one with the most lines. A whole translation has as many as the original, and then English comes first, and after it the alphabet decides.</summary>
    private static string? First(IEnumerable<KeyValuePair<string, int>> languages) => languages.OrderByDescending(l => l.Value).ThenBy(l => l.Key != English)
        .ThenBy(l => !l.Key.StartsWith("en-", StringComparison.Ordinal)).ThenBy(l => l.Key, StringComparer.Ordinal).Select(l => l.Key).FirstOrDefault();
}

/// <summary>Reads the files in <c>resources/</c>, in which each line is an item of a menu or dialog, a shortcut key or a text.</summary>
internal static class ResourceFacts
{
    internal const string Limit = "This is in the resources of the file. Whether and when the program shows or uses it is not known.";
    internal const string CanBeOfMfc = "It has a number that MFC, a library of Microsoft, uses for its own texts; it can come from MFC.";

    /// <summary>For each file. An agent can still quote the other lines.</summary>
    private const int MaxFacts = 500;

    public static bool IsOne(string file) => file.StartsWith(EvidenceCopies.ResourcesCopies, StringComparison.Ordinal);

    /// <summary>The folder of the program or library, with the slash at its end.</summary>
    public static string FolderOf(string file) => file[..(file.LastIndexOf('/') + 1)];

    /// <summary>The facts that Prybar read from the resources in a folder.</summary>
    public static List<SpecFact> In(string folder, AppSpec? spec) => [.. (spec?.Facts ?? []).Where(f => !f.ByAgent && IsOne(f.File) && FolderOf(f.File) == folder)];

    /// <param name="copies">All copies.</param>
    /// <param name="program">The hash of the program.</param>
    /// <param name="earlier">The specification as it was; null when there is none.</param>
    /// <param name="earlierIndex">Its index of the copies; empty when it cannot be used.</param>
    public static FoundFacts Extract(IReadOnlyList<(EvidenceFile File, string Text)> copies, string? program, AppSpec? earlier, IReadOnlyList<EvidenceFile> earlierIndex)
    {
        var facts = new FactList();
        foreach (var files in copies.Where(c => IsOne(c.File.File)).GroupBy(c => FolderOf(c.File.File), StringComparer.Ordinal))
        {
            var before = In(files.Key, earlier);
            var main = MainLanguage.Of(before, earlierIndex, [.. files.SelectMany(f => ResourceLine.In(f.File, f.Text)).OfType<ResourceLine>()]);
            var known = (before.Select(f => (f.Subject, f.Value)).ToHashSet(), before.Select(f => f.Subject).ToHashSet(StringComparer.Ordinal));
            foreach (var (file, text) in files)
                Read(facts, file, text, main, file.BinarySha256 == program ? "" : file.Assembly + ": ", known);
        }
        return facts.ToFacts();
    }

    private static void Read(FactList facts, EvidenceFile file, string text, string? main, string owner, (HashSet<(string Subject, string Value)> Lines, HashSet<string> Subjects) known)
    {
        var changed = file.ChangedLines.ToHashSet();
        var lines = text.Split('\n');
        var found = new List<(string Subject, ResourceLine Item, int Number)>();
        for (var number = 1; number <= lines.Length; number++)
        {
            var line = lines[number - 1];
            if (line.Length == 0)
                continue;
            if (ResourceLine.Parse(line, file.Language) is not { } item)
                facts.NoteLine(file, "lines of an unknown form were not read", number);
            else if (changed.Contains(number) || FactList.HasMark(line) || FactList.HasMark(owner))
                facts.LeaveOut(file);
            else if (!IsOnlyLook(item.Value))
                found.Add((owner + item.NameIn(main), item, number));
        }
        // An entry or an answer can rest on what was a fact before, so new lines do not take its place, also when it was changed. The other languages mostly say the same.
        var chosen = found.GroupBy(f => (f.Subject, f.Item.Value)).OrderBy(g => known.Lines.Contains(g.Key) ? 0 : known.Subjects.Contains(g.Key.Subject) ? 1 : g.First().Item.Language == main ? 2 : 3).Take(MaxFacts).SelectMany(g => g).OrderBy(f => f.Number).ToList();
        foreach (var (subject, item, number) in chosen)
            facts.AddKnown(file, FactKind.Text, subject, item.Value, number, QuoteOf(lines[number - 1]), EvidenceKind.Observation, file.UsesMfc == true && item.HasNumberOfMfc ? [Limit, CanBeOfMfc] : [Limit]);
        if (found.Count - chosen.Count is > 0 and var more)
            facts.Note($"{file.File}: {more} more {(more == 1 ? "line is not a fact" : "lines are not facts")}, because there are {MaxFacts} at most for each file.");
        if (file.UsesMfc == true && found.Count(f => f.Item.HasNumberOfMfc) is > 0 and var ofMfc)
            facts.Note($"{file.File}: {ofMfc} {(ofMfc == 1 ? "line has" : "lines have")} a number that MFC, a library of Microsoft, uses for its own texts, so {(ofMfc == 1 ? "it" : "they")} can come from MFC.");
    }

    /// <summary>A line in a menu or dialog, which neither says something nor can be reached by the program.</summary>
    private static bool IsOnlyLook(string value) => value.EndsWith(ResourceCopies.Separator, StringComparison.Ordinal) || value == DialogControl.Frame;

    private static string QuoteOf(string line) => line.Length <= CitedFile.MaxQuote ? line
        : line[..(char.IsHighSurrogate(line[CitedFile.MaxQuote - 1]) ? CitedFile.MaxQuote - 1 : CitedFile.MaxQuote)].TrimEnd();
}
