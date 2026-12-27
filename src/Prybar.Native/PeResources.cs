namespace Prybar.Native;

/// <summary>The kinds of resources that are read.</summary>
public enum ResourceKind { Menu, Dialog, Shortcuts, Text }

/// <summary>What a program calls a resource: a number, or a name. The name can hold anything.</summary>
public readonly record struct ResourceName(uint Number, string? Name = null);

/// <summary>An entry of a menu, in the order in which the menu shows it.</summary>
/// <param name="Menu">The menu.</param>
/// <param name="Text">The text as it is, with <c>&amp;</c> before the access key and a tab before the text of the shortcut.</param>
/// <param name="Number">The number that the program gets when the user chooses it; null when it has none.</param>
/// <param name="Under">The texts of the menus around it, the outermost first.</param>
/// <param name="Language">The number of its language.</param>
public sealed record MenuEntry(ResourceName Menu, string Text, uint? Number, IReadOnlyList<string> Under, ushort Language)
{
    /// <summary>It opens another menu.</summary>
    public bool IsSubmenu { get; init; }

    /// <summary>A line between commands.</summary>
    public bool IsSeparator { get; init; }
    public bool IsDisabled { get; init; }
    public bool IsChecked { get; init; }
}

/// <param name="Name">The dialog.</param>
/// <param name="Title">The title; empty when it has none.</param>
/// <param name="Menu">Its menu; null when it has none.</param>
/// <param name="Controls">What is in it, in its order, which is that of the Tab key too.</param>
/// <param name="Language">The number of its language.</param>
public sealed record ResourceDialog(ResourceName Name, string Title, ResourceName? Menu, IReadOnlyList<DialogControl> Controls, ushort Language)
{
    /// <summary>The class of its window, when it is not the usual one of Windows. Code of the program can then handle it.</summary>
    public ResourceName? Class { get; init; }
}

/// <param name="Kind">What a person calls it, such as "button". A kind that only the program knows is null.</param>
/// <param name="Class">The name of its class, when <paramref name="Kind"/> does not say everything.</param>
/// <param name="Number">Its number; null when it has none.</param>
/// <param name="Text">Its text; empty when it has none.</param>
/// <param name="Picture">The resource that it shows in the place of a text.</param>
/// <param name="States">Such as "disabled".</param>
public sealed record DialogControl(string? Kind, string? Class, uint? Number, string Text, uint? Picture, IReadOnlyList<string> States)
{
    /// <summary>The <see cref="Kind"/> of what only parts a dialog.</summary>
    public const string Frame = "line or frame";

    /// <summary>What the user types is not shown, so a text that stands there already can be a password.</summary>
    public bool IsPassword { get; init; }
}

/// <param name="Table">The table that it is in.</param>
/// <param name="Keys">Such as <c>Ctrl+O</c>.</param>
/// <param name="Number">The number that the program gets when the user presses it.</param>
/// <param name="Language">The number of its language.</param>
public sealed record ShortcutKey(ResourceName Table, string Keys, uint Number, ushort Language);

/// <summary>A text of the string table.</summary>
public sealed record StringResource(uint Number, string Text, ushort Language);

/// <param name="Type">A number of Windows, or a name of the program.</param>
/// <param name="Count">How many there are, without counting languages.</param>
/// <param name="Names">The first of them.</param>
public sealed record UnreadResources(ResourceName Type, int Count, IReadOnlyList<ResourceName> Names);

/// <summary>
/// The menus, dialogs, shortcut keys and strings in the resources of a program or library. Everything in it is untrusted:
/// what a damaged part has before the damage is given, and <see cref="Damaged"/> names it. The formats are those of
/// https://learn.microsoft.com/windows/win32/menurc/resource-file-formats.
/// </summary>
public sealed record PeResources
{
    public IReadOnlyList<MenuEntry> Menus { get; init; } = [];
    public IReadOnlyList<ResourceDialog> Dialogs { get; init; } = [];
    public IReadOnlyList<ShortcutKey> Shortcuts { get; init; } = [];
    public IReadOnlyList<StringResource> Strings { get; init; } = [];

    /// <summary>What else there is, except the version data, which <see cref="PeImage.Build"/> has.</summary>
    public IReadOnlyList<UnreadResources> NotRead { get; init; } = [];

    /// <summary>Resources of which a part, or all, could not be read.</summary>
    public IReadOnlyList<(ResourceKind Kind, ResourceName Name)> Damaged { get; init; } = [];

    /// <summary>A part of the list of resources could not be read, so nobody knows what is missing.</summary>
    public bool IsListDamaged { get; init; }

    /// <summary>There is more than Prybar reads.</summary>
    public bool IsCut { get; init; }

    /// <summary>How many texts were longer than <see cref="MaxText"/> and are cut there.</summary>
    public int CutTexts { get; init; }

    /// <summary>How many names were longer than <see cref="MaxName"/> and are cut there.</summary>
    public int CutNames { get; init; }

    /// <summary>The longest name that is read whole.</summary>
    public const int MaxName = 200;

    /// <summary>The longest text that is read whole.</summary>
    public const int MaxText = 4000;

    internal delegate ReadOnlySpan<byte> Memory(uint place);

    /// <param name="resources">The section with the resources, from their directory on.</param>
    /// <param name="from">Gives the bytes from a place in memory on.</param>
    internal static PeResources Read(ReadOnlySpan<byte> resources, Memory from)
    {
        var reader = new ResourceReader(from);
        reader.Read(resources);
        return reader.Found;
    }
}
