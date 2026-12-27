using System.Text;

namespace Prybar.Tests.Probes;

/// <param name="Type">The number or name of its kind: 4 for a menu, 5 a dialog, 6 a block of strings, 9 shortcut keys.</param>
/// <param name="Name">Its number or name.</param>
/// <param name="Data">Its content.</param>
/// <param name="Language">The number of its language; 1033 is English.</param>
internal sealed record TestResource(object Type, object Name, byte[] Data, ushort Language = 1033)
{
    /// <summary>The size that the file claims, when it is not that of the data.</summary>
    public uint? Size { get; init; }

    /// <summary>The place that the file claims.</summary>
    public uint? Place { get; init; }
}

/// <param name="Text">The text; empty for a line between commands.</param>
/// <param name="Number">The number of the command.</param>
/// <param name="Items">What is in it, when it opens a menu.</param>
/// <param name="Flags">Of the old format: 1 is disabled, 8 checked.</param>
internal sealed record TestMenu(string Text, int Number = 0, TestMenu[]? Items = null, int Flags = 0);

/// <param name="Class">A number, such as 0x80 for a button, or a name.</param>
/// <param name="Text">The text, or the number of a picture.</param>
/// <param name="Number">Its number; 0xFFFF for none.</param>
/// <param name="Style">Its style.</param>
internal sealed record TestControl(object Class, object Text, ushort Number, uint Style = 0x50000000)
{
    /// <summary>Data that only the program understands.</summary>
    public byte[] Extra { get; init; } = [];
}

/// <summary>Writes the resources of a program as <c>rc.exe</c> does: https://learn.microsoft.com/windows/win32/menurc/resource-file-formats.</summary>
internal static class TestResources
{
    private const uint IsDirectory = 0x80000000;

    public static byte[] Section(params IReadOnlyList<TestResource> resources)
    {
        var types = resources.GroupBy(r => r.Type).Select(t => (Id: t.Key, Names: t.GroupBy(r => r.Name).Select(n => (Id: n.Key, All: n.ToList())).ToList())).ToList();
        var section = new List<byte>(new byte[SizeOf(types.Count)]);
        var data = new List<(int At, TestResource Resource)>();
        for (var t = 0; t < types.Count; t++)
        {
            var names = types[t].Names;
            var atNames = Directory(0, types.Count, t, types[t].Id, names.Count);
            for (var n = 0; n < names.Count; n++)
            {
                var languages = names[n].All;
                var atLanguages = Directory(atNames, names.Count, n, names[n].Id, languages.Count);
                for (var l = 0; l < languages.Count; l++)
                {
                    Entry(atLanguages, languages.Count, l, (int)languages[l].Language, (uint)section.Count);
                    data.Add((section.Count, languages[l]));
                    section.AddRange(new byte[16]);
                }
            }
        }
        foreach (var (at, resource) in data)
        {
            section.AddRange(new byte[-section.Count & 3]);
            Set(section, at, resource.Place ?? TestPe.ResourcesRva + (uint)section.Count);
            Set(section, at + 4, resource.Size ?? (uint)resource.Data.Length);
            section.AddRange(resource.Data);
        }
        return [.. section];

        static int SizeOf(int entries) => 16 + (entries * 8);

        int Directory(int parent, int siblings, int index, object id, int entries)
        {
            var at = section.Count;
            section.AddRange(new byte[SizeOf(entries)]);
            Entry(parent, siblings, index, id, (uint)at | IsDirectory);
            return at;
        }

        void Entry(int directory, int siblings, int index, object id, uint offset)
        {
            section[directory + 14] = (byte)siblings;
            section[directory + 15] = (byte)(siblings >> 8);
            var number = id is string name ? NameAt(name) | IsDirectory : Convert.ToUInt32(id, null);
            Set(section, directory + 16 + (index * 8), number);
            Set(section, directory + 20 + (index * 8), offset);
        }

        uint NameAt(string name)
        {
            var at = section.Count;
            section.AddRange([.. U16(name.Length), .. Encoding.Unicode.GetBytes(name)]);
            section.AddRange(new byte[-section.Count & 3]);
            return (uint)at;
        }
    }

    /// <summary>A menu in the old format.</summary>
    public static byte[] Menu(params TestMenu[] items)
    {
        return [0, 0, 0, 0, .. Items(items)];

        static byte[] Items(TestMenu[] items) => [.. items.SelectMany((m, i) =>
        {
            var flags = m.Flags | (i == items.Length - 1 ? 0x80 : 0);
            return m.Items is null ? (byte[])[.. U16(flags), .. U16(m.Number), .. Text(m.Text)] : [.. U16(flags | 0x10), .. Text(m.Text), .. Items(m.Items)];
        })];
    }

    /// <summary>A menu in the new format. A text that is empty is a line between commands.</summary>
    public static byte[] MenuEx(params TestMenu[] items)
    {
        var data = new List<byte>([1, 0, 4, 0, 0, 0, 0, 0]);
        Add(items);
        return [.. data];

        void Add(TestMenu[] items)
        {
            for (var i = 0; i < items.Length; i++)
            {
                Align(data);
                var last = i == items.Length - 1 ? 0x80 : 0;
                data.AddRange([.. U32(items[i].Text.Length == 0 ? 0x800u : 0), .. U32((uint)items[i].Flags), .. U32((uint)items[i].Number), .. U16(last | (items[i].Items is null ? 0 : 1)), .. Text(items[i].Text)]);
                if (items[i].Items is not { } inner)
                    continue;
                Align(data);
                data.AddRange(U32(0));
                Add(inner);
            }
        }
    }

    /// <summary>A dialog in the old format, or in the new one.</summary>
    public static byte[] Dialog(string title, TestControl[] controls, bool isNew = false, object? menu = null, object? window = null)
    {
        const uint style = 0x80C80040; // With a font.
        var data = new List<byte>(isNew ? [1, 0, 0xFF, 0xFF, .. U32(0), .. U32(0), .. U32(style)] : [.. U32(style), .. U32(0)]);
        data.AddRange([.. U16(controls.Length), .. new byte[8], .. menu is null ? [0, 0] : Id(menu), .. window is null ? [0, 0] : Id(window), .. Text(title), .. U16(8), .. isNew ? new byte[4] : [], .. Text("MS Shell Dlg")]);
        foreach (var control in controls)
        {
            Align(data);
            data.AddRange([.. isNew ? [.. U32(0), .. U32(0), .. U32(control.Style)] : (byte[])[.. U32(control.Style), .. U32(0)], .. new byte[8]]);
            data.AddRange([.. isNew ? U32(control.Number == 0xFFFF ? uint.MaxValue : control.Number) : U16(control.Number), .. Id(control.Class), .. Id(control.Text), .. U16(control.Extra.Length), .. control.Extra]);
        }
        return [.. data];
    }

    /// <param name="keys">Flags (1 a key by its number, 4 Shift, 8 Ctrl, 16 Alt), the key, and the number of the command.</param>
    public static byte[] Shortcuts(params (int Flags, int Key, int Number)[] keys) =>
        [.. keys.SelectMany((k, i) => (byte[])[.. U16(k.Flags | (i == keys.Length - 1 ? 0x80 : 0)), .. U16(k.Key), .. U16(k.Number), 0, 0])];

    /// <summary>The blocks of 16 strings that hold these.</summary>
    public static IEnumerable<TestResource> Strings(ushort language, params (int Number, string Text)[] texts) => texts.GroupBy(t => t.Number / 16)
        .Select(b => new TestResource(6, b.Key + 1, [.. Enumerable.Range(b.Key * 16, 16).SelectMany(n => b.Where(t => t.Number == n).Select(t => t.Text).DefaultIfEmpty("").First() is var text ? (byte[])[.. U16(text.Length), .. Encoding.Unicode.GetBytes(text)] : [])], language));

    private static byte[] Id(object id) => id is string name ? Text(name) : [0xFF, 0xFF, .. U16(Convert.ToInt32(id, null))];

    private static byte[] Text(string text) => Encoding.Unicode.GetBytes(text + "\0");

    private static byte[] U16(int value) => BitConverter.GetBytes((ushort)value);

    private static byte[] U32(uint value) => BitConverter.GetBytes(value);

    private static void Align(List<byte> data) => data.AddRange(new byte[-data.Count & 3]);

    private static void Set(List<byte> data, int at, uint value)
    {
        var bytes = U32(value);
        for (var i = 0; i < bytes.Length; i++)
            data[at + i] = bytes[i];
    }
}
