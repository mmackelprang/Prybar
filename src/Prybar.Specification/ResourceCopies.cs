using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Prybar.Native;
using Prybar.Specification.Facts;

namespace Prybar.Specification;

/// <summary>
/// Writes the menus, dialogs, shortcut keys and strings of a program as lines, one for each item: what it belongs to, a
/// colon, and what it says. <see cref="ResourceLine"/> reads them again.
/// </summary>
internal static partial class ResourceCopies
{
    internal const string Menus = "menus.txt";
    internal const string Dialogs = "dialogs.txt";
    internal const string Shortcuts = "shortcuts.txt";
    internal const string Texts = "texts.txt";

    internal const string Language = " in ";

    /// <summary>Of a menu whose items follow. A program can fill it while it runs.</summary>
    internal const string OpensMenu = ", opens a menu";
    internal const string Separator = "a line between commands";

    internal const string NotRead = "The menus, dialogs, shortcut keys and texts in the resources were not read, because the program file is missing in the project, was changed, or is damaged.";

    /// <summary>A menu shows less than this. The text is whole in the line of the menu itself.</summary>
    private const int MaxAround = 100;

    /// <summary>Characters in one file. Only a program that was made to be large has more.</summary>
    private const int MaxFile = 5_000_000;
    private const int MaxNamed = 10;

    /// <param name="File">Its name.</param>
    /// <param name="Original">The lines.</param>
    /// <param name="Copy">The same lines with credentials hidden.</param>
    public sealed record Lines(string File, List<string> Original, List<string> Copy)
    {
        public bool IsCut { get; init; }

        /// <summary>The language, when the program has only one, and the lines do not name it.</summary>
        public string? Language { get; init; }
    }

    /// <param name="image">The program.</param>
    /// <param name="hideText">Hides credentials in a text.</param>
    /// <param name="hideName">The same for a name.</param>
    /// <param name="mark">Stands for a text that is hidden whole.</param>
    /// <returns>A file for each kind that the program has.</returns>
    public static List<Lines> FilesOf(PeImage image, Func<string, string> hideText, Func<string, string> hideName, string mark)
    {
        var resources = image.Resources;
        var languages = resources.Menus.Select(m => m.Language).Concat(resources.Dialogs.Select(d => d.Language)).Concat(resources.Shortcuts.Select(s => s.Language)).Concat(resources.Strings.Select(s => s.Language)).Distinct().Take(2).ToList();
        List<Lines> files =
        [
            Write(Menus, resources.Menus, (m, w) => $"menu {w.Name(m.Menu)}{In(m.Language)}: {w.Menu(m)}"),
            Write(Dialogs, resources.Dialogs.SelectMany(d => d.Controls.Prepend(null), (d, c) => (Dialog: d, Control: c)),
                (d, w) => $"dialog {w.Name(d.Dialog.Name)}{In(d.Dialog.Language)}: {(d.Control is null ? w.Title(d.Dialog) : w.Control(d.Control))}"),
            Write(Shortcuts, resources.Shortcuts, (s, w) => $"shortcut keys {w.Name(s.Table)}{In(s.Language)}: {s.Keys}, command {NumberOf(s.Number)}"),
            Write(Texts, resources.Strings, (s, w) => $"text {NumberOf(s.Number)}{In(s.Language)}: {w.Text(s.Text)}"),
        ];
        return files.FindAll(f => f.Original.Count > 0);

        string In(ushort language) => languages.Count > 1 ? Language + NameOf(language) : "";

        Lines Write<T>(string file, IEnumerable<T> items, Func<T, Writer, string> line)
        {
            var (plain, hidden) = (new Writer(t => t, n => n, null), new Writer(hideText, hideName, mark));
            var (original, copy, length) = (new List<string>(), new List<string>(), 0);
            foreach (var item in items)
            {
                original.Add(line(item, plain));
                copy.Add(line(item, hidden));
                length += original[^1].Length;
                if (length > MaxFile)
                    return new Lines(file, original, copy) { IsCut = true, Language = OnlyLanguage() };
            }
            return new Lines(file, original, copy) { Language = OnlyLanguage() };
        }

        string? OnlyLanguage() => languages.Count == 1 ? NameOf(languages[0]) : null;
    }

    /// <summary>The number as Windows and its documentation write it, and as pseudocode does.</summary>
    internal static string NumberOf(uint number) => number < 10 ? number.ToString(CultureInfo.InvariantCulture) : string.Create(CultureInfo.InvariantCulture, $"{number} (0x{number:x})");

    private static string NameOf(ushort language)
    {
        // The lowest numbers mean the language of this computer, and none of the program.
        if ((language & 0x3FF) == 0)
            return "no language";
        try
        {
            if (language >> 10 != 0 && CultureInfo.GetCultureInfo(language) is { Name.Length: > 0 } culture && culture.LCID == language)
                return culture.Name;
        }
        catch (CultureNotFoundException)
        {
            // Named by its number.
        }
        return string.Create(CultureInfo.InvariantCulture, $"language 0x{language:x}");
    }

    private sealed class Writer(Func<string, string> hideText, Func<string, string> hideName, string? mark)
    {
        public string Text(string text) => PseudocodeCopies.Literal(hideText(text));

        public string Name(ResourceName name) => name.Name is not { } text ? NumberOf(name.Number) : hideName(text) is var shown && PlainName().IsMatch(shown) ? shown : PseudocodeCopies.Literal(shown);

        public string Menu(MenuEntry entry)
        {
            var line = new StringBuilder();
            foreach (var around in entry.Under)
                line.Append(PseudocodeCopies.Literal(hideText(around) is { Length: > MaxAround } text ? text[..(char.IsHighSurrogate(text[MaxAround - 1]) ? MaxAround - 1 : MaxAround)] + "..." : hideText(around))).Append(" > ");
            line.Append(entry.IsSeparator ? Separator : Text(entry.Text));
            if (entry.IsSubmenu)
                line.Append(OpensMenu);
            if (entry.Number is { } number)
                line.Append(entry.IsSubmenu ? ", number " : ", command ").Append(NumberOf(number));
            return line.Append(entry.IsDisabled ? ", disabled" : "").Append(entry.IsChecked ? ", checked" : "").ToString();
        }

        public string Title(ResourceDialog dialog) => (dialog.Title.Length == 0 ? "no title" : "title " + Text(dialog.Title)) + (dialog.Menu is { } menu ? ", menu " + Name(menu) : "") + (dialog.Class is { } window ? ", window of the class " + Name(window) : "");

        public string Control(DialogControl control) => string.Concat([
            control.Kind ?? "control of the class " + Name(new ResourceName(0, control.Class)),
            // What stands in such a box before the user types is a password.
            control.Text.Length == 0 ? "" : " " + (control.IsPassword && mark is not null ? PseudocodeCopies.Literal(mark) : Text(control.Text)),
            control.Picture is { } picture ? " of the resource " + NumberOf(picture) : "",
            control.Number is { } number ? ", number " + NumberOf(number) : "",
            .. control.States.Select(s => ", " + s)]);
    }

    /// <summary>What the specification has to say about the resources that are not in the evidence.</summary>
    /// <param name="resources">Those of the program.</param>
    /// <param name="files">What was written.</param>
    /// <param name="hideName">Hides credentials in a name.</param>
    public static IEnumerable<string> NotesOn(PeResources resources, IReadOnlyList<Lines> files, Func<string, string> hideName)
    {
        var writer = new Writer(t => t, hideName, null);
        // What the compiler writes about the build of each program says nothing about this one.
        var notRead = resources.NotRead.Where(r => r.Type is not { Name: null, Number: 24 }).Select(r => $"{TypeOf(r.Type)}: {r.Count} ({Named(r.Names.Select(NameIn), r.Count)})").ToList();
        if (notRead.Count > 0)
            yield return $"The resources also hold what Prybar does not read: {string.Join("; ", notRead.Take(MaxNamed))}{(notRead.Count > MaxNamed ? $"; and {notRead.Count - MaxNamed} more types" : "")}.";
        if (resources.Damaged.Count > 0)
        {
            var damaged = resources.Damaged.Select(d => $"{KindOf(d.Kind)} {writer.Name(d.Name)}").Distinct(StringComparer.Ordinal).ToList();
            yield return $"A part of these resources is damaged, so something can be missing: {Named(damaged, damaged.Count)}.";
        }
        if (resources.IsListDamaged)
            yield return "The list of the resources is damaged, so some can be missing.";
        if (resources.IsCut || files.Any(f => f.IsCut))
            yield return "The resources hold more than Prybar reads, so some menus, dialogs, shortcut keys or texts are missing.";
        if (resources.CutTexts > 0)
            yield return $"{resources.CutTexts} {(resources.CutTexts == 1 ? "text in the resources is" : "texts in the resources are")} longer than {PeResources.MaxText} characters and {(resources.CutTexts == 1 ? "was" : "were")} cut there.";

        if (resources.CutNames > 0)
            yield return $"{resources.CutNames} {(resources.CutNames == 1 ? "name in the resources is" : "names in the resources are")} longer than {PeResources.MaxName} characters and {(resources.CutNames == 1 ? "was" : "were")} cut there.";

        string NameIn(ResourceName name) => name.Name is null ? name.Number.ToString(CultureInfo.InvariantCulture) : writer.Name(name);

        string TypeOf(ResourceName type) => type is { Name: null } && Types.TryGetValue(type.Number, out var known) ? known : "of the type " + NameIn(type);

        static string Named(IEnumerable<string> names, int count) => string.Join(", ", names.Take(MaxNamed)) + (count > MaxNamed ? $" and {count - MaxNamed} more" : "");
    }

    private static string KindOf(ResourceKind kind) => kind switch { ResourceKind.Menu => "menu", ResourceKind.Dialog => "dialog", ResourceKind.Shortcuts => "shortcut keys", _ => "block of texts" };

    private static readonly Dictionary<uint, string> Types = new()
    {
        [1] = "cursors", [2] = "pictures", [3] = "icons", [7] = "lists of fonts", [8] = "fonts", [10] = "data of its own", [11] = "tables with messages", [12] = "cursors", [14] = "icons", [21] = "moving cursors", [22] = "moving icons",
        [23] = "HTML pages", [240] = "first values of controls in dialogs", [241] = "toolbars",
    };

    [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_]*\z", RegexOptions.CultureInvariant)]
    private static partial Regex PlainName();
}
