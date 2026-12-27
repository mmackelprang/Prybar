using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace Prybar.Native;

/// <summary>
/// Reads <see cref="PeResources"/>. No size, offset or number of the file is believed: each is compared with the bytes that
/// are there, nothing is allocated by it, and all work has a limit, because many entries can name the same bytes.
/// </summary>
internal sealed class ResourceReader(PeResources.Memory from)
{
    private const uint IsDirectory = 0x80000000;

    /// <summary>Entries in the tree of types, names and languages.</summary>
    private const int MaxNodes = 100_000;

    /// <summary>Entries of menus, controls of dialogs, shortcut keys and strings, of each as many.</summary>
    private const int MaxItems = 20_000;

    /// <summary>Bytes of menus, dialogs, shortcut keys and strings in all. A large program has less than one million.</summary>
    private const int MaxData = 8_000_000;

    /// <summary>Menus in menus. Nobody can use more than a few.</summary>
    private const int MaxDepth = 32;
    private const int MaxNames = 10;

    private readonly List<MenuEntry> _menus = [];
    private readonly List<ResourceDialog> _dialogs = [];
    private readonly List<ShortcutKey> _shortcuts = [];
    private readonly List<StringResource> _strings = [];
    private readonly List<UnreadResources> _notRead = [];
    private readonly List<(ResourceKind, ResourceName)> _damaged = [];
    private int _controls;
    private int _nodes;
    private int _data;
    private int _cutTexts;
    private int _cutNames;
    private bool _isListDamaged;
    private bool _isCut;

    public PeResources Found => new()
    {
        Menus = _menus, Dialogs = _dialogs, Shortcuts = _shortcuts, Strings = _strings, NotRead = _notRead, Damaged = _damaged,
        IsListDamaged = _isListDamaged, IsCut = _isCut, CutTexts = _cutTexts, CutNames = _cutNames,
    };

    public void Read(ReadOnlySpan<byte> resources)
    {
        var types = Entries(resources, 0);
        var numbers = types.Where(t => t.Name.Name is null).Select(t => t.Name.Number).ToHashSet();
        foreach (var (type, offset) in types)
        {
            if (type.Name is null && type.Number == 16)
                continue; // The version data.
            if ((offset & IsDirectory) == 0)
            {
                _isListDamaged = true;
                continue;
            }
            var names = Entries(resources, offset & ~IsDirectory);
            if (type.Name is null && KindOf(type.Number) is { } kind)
                ReadAll(resources, kind, names);
            // One icon or cursor is a group with a picture for each size.
            else if (names.Count > 0 && !(type is { Name: null, Number: 1 or 3 } && numbers.Contains(type.Number + 11)))
                _notRead.Add(new UnreadResources(type, names.Count, [.. names.Take(MaxNames).Select(n => n.Name)]));
        }
    }

    private static ResourceKind? KindOf(uint type) => type switch { 4 => ResourceKind.Menu, 5 => ResourceKind.Dialog, 6 => ResourceKind.Text, 9 => ResourceKind.Shortcuts, _ => null };

    private void ReadAll(ReadOnlySpan<byte> resources, ResourceKind kind, List<(ResourceName Name, uint Offset)> names)
    {
        foreach (var (name, offset) in names)
        {
            if ((offset & IsDirectory) == 0)
            {
                _damaged.Add((kind, name));
                continue;
            }
            foreach (var (language, place) in Entries(resources, offset & ~IsDirectory))
            {
                if (!Read(resources, kind, name, (ushort)language.Number, place))
                    _damaged.Add((kind, name));
            }
        }
    }

    /// <summary>False when it is damaged. What stands before the damage is found all the same.</summary>
    private bool Read(ReadOnlySpan<byte> resources, ResourceKind kind, ResourceName name, ushort language, uint place)
    {
        if ((place & IsDirectory) != 0 || place >= resources.Length || resources.Length - place < 8)
            return false;
        var entry = resources[(int)place..];
        var data = from(BinaryPrimitives.ReadUInt32LittleEndian(entry));
        var size = BinaryPrimitives.ReadUInt32LittleEndian(entry[4..]);
        var isWhole = size <= data.Length;
        data = isWhole ? data[..(int)size] : data;
        if (data.Length > MaxData - _data)
        {
            _isCut = true;
            return isWhole;
        }
        _data += data.Length;
        var bytes = new Bytes(data);
        switch (kind)
        {
            case ResourceKind.Menu: ReadMenu(ref bytes, name, language); break;
            case ResourceKind.Dialog: ReadDialog(ref bytes, name, language); break;
            case ResourceKind.Shortcuts: ReadShortcuts(ref bytes, name, language); break;
            default: ReadStrings(ref bytes, name, language); break;
        }
        return isWhole && !bytes.IsDamaged;
    }

    /// <summary>What a directory lists. The part that is not in the file is left out.</summary>
    private List<(ResourceName Name, uint Offset)> Entries(ReadOnlySpan<byte> resources, uint at)
    {
        const int Head = 16, Size = 8;
        if (at >= resources.Length || resources.Length - at < Head)
        {
            _isListDamaged = true;
            return [];
        }
        var directory = resources[(int)at..];
        var count = BinaryPrimitives.ReadUInt16LittleEndian(directory[12..]) + BinaryPrimitives.ReadUInt16LittleEndian(directory[14..]);
        var there = Math.Min(count, (directory.Length - Head) / Size);
        _isListDamaged |= there < count;
        var room = Math.Min(there, MaxNodes - _nodes);
        _isCut |= room < there;
        _nodes += room;
        var entries = new List<(ResourceName, uint)>(room);
        for (var i = 0; i < room; i++)
        {
            var entry = directory[(Head + (i * Size))..];
            entries.Add((NameOf(resources, BinaryPrimitives.ReadUInt32LittleEndian(entry)), BinaryPrimitives.ReadUInt32LittleEndian(entry[4..])));
        }
        return entries;
    }

    private ResourceName NameOf(ReadOnlySpan<byte> resources, uint id)
    {
        if ((id & IsDirectory) == 0)
            return new ResourceName(id);
        var at = id & ~IsDirectory;
        if (at < resources.Length && resources.Length - at >= 2 && resources[(int)at..] is var name && BinaryPrimitives.ReadUInt16LittleEndian(name) is var length && length <= (name.Length - 2) / 2)
        {
            _cutNames += length > PeResources.MaxName ? 1 : 0;
            return new ResourceName(0, Text(MemoryMarshal.Cast<byte, char>(name[2..])[..Math.Min((int)length, PeResources.MaxName)]));
        }
        _isListDamaged = true;
        return new ResourceName(0, "?");
    }

    private bool HasRoom(int count)
    {
        _isCut |= count >= MaxItems;
        return count < MaxItems;
    }

    /// <summary>The text up to <see cref="PeResources.MaxText"/>.</summary>
    private string Cut(ReadOnlySpan<char> text)
    {
        if (text.Length <= PeResources.MaxText)
            return Text(text);
        _cutTexts++;
        return Text(text[..(PeResources.MaxText - (char.IsHighSurrogate(text[PeResources.MaxText - 1]) ? 1 : 0))]);
    }

    /// <summary>Half a character cannot be written to a file.</summary>
    private static string Text(ReadOnlySpan<char> text)
    {
        var result = text.ToString();
        if (!result.AsSpan().ContainsAnyInRange('\uD800', '\uDFFF'))
            return result;
        var whole = new StringBuilder(result.Length);
        foreach (var rune in result.EnumerateRunes())
            whole.Append(rune);
        return whole.ToString();
    }

    // ── Menus ────────────────────────────────────────────────────────────────

    private void ReadMenu(ref Bytes bytes, ResourceName menu, ushort language)
    {
        var version = bytes.U16();
        bytes.Skip(bytes.U16()); // The rest of the head.
        if (version == 0)
            ReadItems(ref bytes, menu, language, [], isNew: false);
        else if (version == 1)
            ReadItems(ref bytes, menu, language, [], isNew: true);
        else
            bytes.IsDamaged = true;
    }

    private void ReadItems(ref Bytes bytes, ResourceName menu, ushort language, IReadOnlyList<string> under, bool isNew)
    {
        if (under.Count > MaxDepth)
        {
            bytes.IsDamaged = true;
            return;
        }
        for (var isLast = false; !isLast && HasRoom(_menus.Count);)
        {
            uint number = 0;
            bool isSubmenu, isSeparator, isDisabled, isChecked;
            if (isNew)
            {
                bytes.Align();
                isSeparator = (bytes.U32() & 0x800) != 0;
                var state = bytes.U32();
                (isDisabled, isChecked) = ((state & 3) != 0, (state & 8) != 0);
                number = bytes.U32();
                var place = bytes.U16();
                (isSubmenu, isLast) = ((place & 1) != 0, (place & 0x80) != 0);
            }
            else
            {
                var flags = bytes.U16();
                (isSubmenu, isLast, isSeparator, isDisabled, isChecked) = ((flags & 0x10) != 0, (flags & 0x80) != 0, (flags & 0x800) != 0, (flags & 3) != 0, (flags & 8) != 0);
                if (!isSubmenu)
                    number = bytes.U16();
            }
            var text = Cut(bytes.Text());
            if (bytes.IsDamaged)
                return;
            // Windows shows an entry without a text as a line, whatever its number is.
            isSeparator = !isSubmenu && (isSeparator || text.Length == 0);
            _menus.Add(new MenuEntry(menu, text, isSeparator || (isSubmenu && number == 0) ? null : number, under, language) { IsSubmenu = isSubmenu, IsSeparator = isSeparator, IsDisabled = isDisabled && !isSeparator, IsChecked = isChecked && !isSeparator });
            if (!isSubmenu)
                continue;
            if (isNew)
            {
                bytes.Align();
                bytes.Skip(4); // The number of its help.
            }
            ReadItems(ref bytes, menu, language, [.. under, text], isNew);
            if (bytes.IsDamaged)
                return;
        }
    }

    // ── Dialogs ──────────────────────────────────────────────────────────────

    private void ReadDialog(ref Bytes bytes, ResourceName name, ushort language)
    {
        const uint HasFont = 0x40;
        if (!HasRoom(_dialogs.Count))
            return;
        var style = bytes.U32();
        var isNew = style == 0xFFFF0001;
        bytes.Skip(isNew ? 8 : 4);
        if (isNew)
            style = bytes.U32();
        var count = bytes.U16();
        bytes.Skip(8); // The place and size.
        var menu = NameOrNumber(ref bytes);
        var window = NameOrNumber(ref bytes);
        var title = Cut(bytes.Text());
        if (bytes.IsDamaged)
            return;
        if ((style & HasFont) != 0)
        {
            bytes.Skip(isNew ? 6 : 2);
            bytes.Text();
        }
        var controls = new List<DialogControl>();
        _dialogs.Add(new ResourceDialog(name, title, IsNone(menu) ? null : menu, controls, language) { Class = IsNone(window) ? null : window });
        for (var i = 0; i < count && HasRoom(_controls); i++)
        {
            bytes.Align();
            bytes.Skip(isNew ? 8 : 0);
            style = bytes.U32();
            bytes.Skip(isNew ? 8 : 12);
            uint? number = isNew ? bytes.U32() : bytes.U16();
            var type = NameOrNumber(ref bytes);
            var text = NameOrNumber(ref bytes);
            bytes.Skip(bytes.U16()); // Data for the control.
            if (bytes.IsDamaged)
                return;
            controls.Add(DialogControls.Of(type, text, number == (isNew ? uint.MaxValue : ushort.MaxValue) ? null : number, style));
            _controls++;
        }
    }

    private static bool IsNone(ResourceName name) => name is { Number: 0, Name: null or "" };

    private ResourceName NameOrNumber(ref Bytes bytes)
    {
        if (!bytes.IsNext(0xFFFF))
            return new ResourceName(0, Cut(bytes.Text()));
        bytes.Skip(2);
        return new ResourceName(bytes.U16());
    }

    // ── Shortcut keys and strings ────────────────────────────────────────────

    private void ReadShortcuts(ref Bytes bytes, ResourceName table, ushort language)
    {
        for (var isLast = false; !isLast && HasRoom(_shortcuts.Count);)
        {
            var (flags, key, number) = (bytes.U16(), bytes.U16(), bytes.U16());
            bytes.Skip(2);
            if (bytes.IsDamaged)
                return;
            _shortcuts.Add(new ShortcutKey(table, KeyNames.Of(flags, key), number, language));
            isLast = (flags & 0x80) != 0;
        }
    }

    private void ReadStrings(ref Bytes bytes, ResourceName block, ushort language)
    {
        const int Size = 16;
        if (block is not { Name: null, Number: >= 1 and <= (ushort.MaxValue + 1) / Size })
        {
            bytes.IsDamaged = true;
            return;
        }
        for (var i = 0u; i < Size; i++)
        {
            var text = bytes.Characters(bytes.U16()).TrimEnd('\0');
            if (bytes.IsDamaged)
                return;
            if (text.Length == 0)
                continue;
            if (!HasRoom(_strings.Count))
                return;
            _strings.Add(new StringResource(((block.Number - 1) * Size) + i, Cut(text), language));
        }
    }

    /// <summary>Goes through the bytes of one resource. Behind their end everything is 0, and it is damaged.</summary>
    private ref struct Bytes(ReadOnlySpan<byte> data)
    {
        private readonly ReadOnlySpan<byte> _data = data;
        private int _at;

        public bool IsDamaged { get; set; }

        public void Skip(int count) => Take(count);

        public ushort U16() => Take(2) is { Length: 2 } bytes ? BinaryPrimitives.ReadUInt16LittleEndian(bytes) : (ushort)0;

        public uint U32() => Take(4) is { Length: 4 } bytes ? BinaryPrimitives.ReadUInt32LittleEndian(bytes) : 0;

        public ReadOnlySpan<char> Characters(int count) => MemoryMarshal.Cast<byte, char>(Take(count * 2));

        /// <summary>The characters up to a zero.</summary>
        public ReadOnlySpan<char> Text()
        {
            var rest = MemoryMarshal.Cast<byte, char>(_data[_at..]);
            var end = rest.IndexOf('\0');
            IsDamaged |= end < 0;
            if (IsDamaged)
                return [];
            _at += (end + 1) * 2;
            return rest[..end];
        }

        public readonly bool IsNext(ushort value) => _data.Length - _at >= 2 && BinaryPrimitives.ReadUInt16LittleEndian(_data[_at..]) == value;

        /// <summary>To the next place that can be divided by 4. The last item needs nothing behind it.</summary>
        public void Align() => _at = Math.Min((_at + 3) & ~3, _data.Length);

        private ReadOnlySpan<byte> Take(int count)
        {
            IsDamaged |= count > _data.Length - _at;
            if (IsDamaged)
                return [];
            _at += count;
            return _data.Slice(_at - count, count);
        }
    }
}

/// <summary>Says what a control of a dialog is: https://learn.microsoft.com/windows/win32/controls/individual-control-info.</summary>
internal static class DialogControls
{
    private const uint Visible = 0x10000000;
    private const uint Disabled = 0x08000000;

    private static readonly Dictionary<string, string> Kinds = new(StringComparer.OrdinalIgnoreCase)
    {
        ["RICHEDIT"] = "text box", ["RichEdit20A"] = "text box", ["RichEdit20W"] = "text box", ["RICHEDIT50W"] = "text box",
        ["msctls_progress32"] = "progress bar", ["msctls_trackbar32"] = "slider", ["msctls_updown32"] = "up and down buttons", ["msctls_hotkey32"] = "box for a shortcut key",
        ["msctls_statusbar32"] = "status bar", ["ToolbarWindow32"] = "toolbar", ["SysListView32"] = "list view", ["SysTreeView32"] = "tree", ["SysTabControl32"] = "tabs",
        ["SysDateTimePick32"] = "date or time", ["SysMonthCal32"] = "calendar", ["SysIPAddress32"] = "box for an IP address", ["SysAnimate32"] = "animation", ["SysLink"] = "link",
        ["ComboBoxEx32"] = "drop-down list",
    };

    public static DialogControl Of(ResourceName type, ResourceName text, uint? number, uint style)
    {
        var states = new List<string>();
        var name = type.Name ?? type.Number switch { 0x80 => "Button", 0x81 => "Edit", 0x82 => "Static", 0x83 => "ListBox", 0x84 => "ScrollBar", 0x85 => "ComboBox", var other => string.Create(CultureInfo.InvariantCulture, $"0x{other:x}") };
        var kind = name.ToUpperInvariant() switch
        {
            "BUTTON" => (style & 0xF) switch { 2 or 3 or 5 or 6 => "check box", 4 or 9 => "radio button", 7 => "group box", _ => "button" },
            "EDIT" => "text box",
            "STATIC" => (style & 0x1F) switch { 3 or 0xE or 0xF => "picture", (>= 4 and <= 9) or (>= 0x10 and <= 0x12) => DialogControl.Frame, _ => "text" },
            "LISTBOX" => "list",
            "SCROLLBAR" => "scroll bar",
            "COMBOBOX" => (style & 3) == 3 ? "drop-down list" : "text box with a list",
            _ => Kinds.GetValueOrDefault(name),
        };
        var isPassword = kind == "text box" && (style & 0x20) != 0;
        if (isPassword)
            states.Add("password");
        if (kind == "text box" && (style & 4) != 0)
            states.Add("several lines");
        if (kind == "text box" && (style & 0x800) != 0)
            states.Add("read-only");
        if (kind == "button" && (style & 0xF) is 1 or 0xD or 0xF)
            states.Add("default");
        if ((style & Disabled) != 0)
            states.Add("disabled");
        if ((style & Visible) == 0)
            states.Add("hidden");
        // An edit box with a class of its own mostly has the styles of the one of Windows. Only its text is hidden, because nothing is said about its kind.
        isPassword |= kind is null && (style & 0x20) != 0 && name.Contains("edit", StringComparison.OrdinalIgnoreCase);
        return new DialogControl(kind, kind is null ? name : null, number, text.Name ?? "", text.Name is null ? text.Number : null, states) { IsPassword = isPassword };
    }
}

/// <summary>Names keys as a person does: https://learn.microsoft.com/windows/win32/inputdev/virtual-key-codes.</summary>
internal static class KeyNames
{
    private static readonly Dictionary<int, string> Names = new()
    {
        [0x08] = "Backspace", [0x09] = "Tab", [0x0D] = "Enter", [0x13] = "Pause", [0x1B] = "Esc", [0x20] = "Space", [0x21] = "Page Up", [0x22] = "Page Down", [0x23] = "End", [0x24] = "Home",
        [0x25] = "Left", [0x26] = "Up", [0x27] = "Right", [0x28] = "Down", [0x2C] = "Print Screen", [0x2D] = "Insert", [0x2E] = "Delete", [0x2F] = "Help", [0x5D] = "Menu key",
        [0x6A] = "Number pad *", [0x6B] = "Number pad +", [0x6D] = "Number pad -", [0x6E] = "Number pad .", [0x6F] = "Number pad /",
        [0xBB] = "Plus", [0xBC] = "Comma", [0xBD] = "Minus", [0xBE] = "Period",
    };

    public static string Of(int flags, int key)
    {
        var isKey = (flags & 1) != 0;
        var alt = (flags & 0x10) != 0 ? "Alt+" : "";
        // These characters come from a key of their own too.
        if (!isKey && key is 0x08 or 0x09 or 0x0D)
            return $"{alt}{NameOf(key)} or Ctrl+{alt}{(char)(key + '@')}";
        if (!isKey && key == 0x1B)
            return alt + NameOf(key);
        // Without a key by its number, Ctrl and a letter are one character.
        var isControl = isKey ? (flags & 8) != 0 : key is >= 1 and <= 0x1A;
        var name = isKey ? NameOf(key) : isControl ? ((char)(key + '@')).ToString() : key is >= ' ' and <= '~' ? $"\"{(char)key}\"" : string.Create(CultureInfo.InvariantCulture, $"character 0x{key:x}");
        return (isControl ? "Ctrl+" : "") + alt + (isKey && (flags & 4) != 0 ? "Shift+" : "") + name;
    }

    private static string NameOf(int key) => key switch
    {
        (>= '0' and <= '9') or (>= 'A' and <= 'Z') => ((char)key).ToString(),
        >= 0x60 and <= 0x69 => string.Create(CultureInfo.InvariantCulture, $"Number pad {key - 0x60}"),
        >= 0x70 and <= 0x87 => string.Create(CultureInfo.InvariantCulture, $"F{key - 0x6F}"),
        _ => Names.GetValueOrDefault(key) ?? string.Create(CultureInfo.InvariantCulture, $"key 0x{key:x}"),
    };
}
