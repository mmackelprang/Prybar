using System.Buffers.Binary;
using System.Text;

namespace Prybar.Tests.Probes;

/// <summary>Writes small native programs and libraries for Windows. They hold headers and import tables, and no working code.</summary>
internal static class TestPe
{
    private const int HeaderAt = 0x80;
    private const int CodeAt = 0x400;
    private const int TablesAt = 0x600;
    private const uint TablesRva = 0x2000;
    private const uint ImageBase = 0x400000;
    private const uint DataRva = 0x3000;

    /// <summary>Where the section with the resources begins, counted from the start of the program.</summary>
    public const uint ResourcesRva = 0x4000;
    private const uint DebugRva = 0x5000;

    /// <summary>Where <see cref="Extras.Data"/> begins when the program is in memory.</summary>
    public const uint DataAddress = ImageBase + DataRva;

    /// <summary>What a program can hold beside its import tables.</summary>
    internal sealed record Extras
    {
        public byte[] Data { get; init; } = [];

        /// <summary>Whether the program cannot change <see cref="Data"/>.</summary>
        public bool IsDataReadOnly { get; init; }

        /// <summary>The path of the debug file, and whether it stands in the form of Visual C++ 6.</summary>
        public string? Pdb { get; init; }
        public bool OldPdb { get; init; }

        /// <summary>The names and texts of the version resource.</summary>
        public (string Name, string Text)[] Version { get; init; } = [];

        /// <summary>The whole section with the resources, from <c>TestResources.Section</c>. It takes the place of <see cref="Version"/>.</summary>
        public byte[] Resources { get; init; } = [];
        public ushort Machine { get; init; }

        /// <summary>2 for a program with windows, 3 for one in a console. Without it, the header names nothing.</summary>
        public ushort Subsystem { get; init; }
        public bool IsLibrary { get; init; }
    }

    /// <param name="imports">Names of the libraries in the import table.</param>
    /// <param name="delayImports">Names of the libraries that are only loaded when they are needed.</param>
    /// <param name="is64Bit">A 64-bit file; without it, a 32-bit one.</param>
    /// <param name="oldDelayTable">The delay table holds addresses that count from zero, as Visual C++ 6 wrote it.</param>
    /// <param name="directories">How many tables the header says that it names.</param>
    /// <param name="extras">Texts, a debug entry and version data.</param>
    public static byte[] Create(string[] imports, string[]? delayImports = null, bool is64Bit = false, bool oldDelayTable = false, int directories = 16, Extras? extras = null)
    {
        delayImports ??= [];
        var delayAt = (imports.Length + 1) * 20;
        var tables = new List<byte>(new byte[delayAt + ((delayImports.Length + 1) * 32)]);
        for (var i = 0; i < imports.Length; i++)
        {
            Set(tables, (i * 20) + 12, AddName(tables, imports[i]));
            Set(tables, (i * 20) + 16, TablesRva);
        }
        for (var i = 0; i < delayImports.Length; i++)
        {
            Set(tables, delayAt + (i * 32), oldDelayTable ? 0u : 1u);
            Set(tables, delayAt + (i * 32) + 4, AddName(tables, delayImports[i]) + (oldDelayTable ? ImageBase : 0));
        }

        var held = extras ?? new Extras();
        var data = held.Data;
        var resources = held.Resources.Length > 0 ? held.Resources : held.Version.Length == 0 ? [] : Resources(held.Version);
        var debug = held.Pdb is null ? [] : Debug(held.Pdb, held.OldPdb);
        var dataAt = TablesAt + tables.Count;
        var resourcesAt = dataAt + data.Length;
        var debugAt = resourcesAt + resources.Length;
        if (debug.Length > 0)
            BitConverter.GetBytes((uint)debugAt + 28).CopyTo(debug, 24);
        var image = new byte[debugAt + debug.Length];
        "MZ"u8.CopyTo(image);
        U32(0x3C, HeaderAt);
        "PE\0\0"u8.CopyTo(image.AsSpan(HeaderAt));
        var optionalSize = is64Bit ? 240 : 224;
        U16(HeaderAt + 4, extras?.Machine is > 0 and var machine ? machine : is64Bit ? 0x8664 : 0x14C);
        U16(HeaderAt + 6, extras is null ? 2 : 5);
        U16(HeaderAt + 20, optionalSize);
        U16(HeaderAt + 22, extras?.IsLibrary == true ? 0x2102 : 0x0102);

        var optional = HeaderAt + 24;
        U16(optional, is64Bit ? 0x20B : 0x10B);
        U32(optional + 16, 0x1000);
        U32(optional + (is64Bit ? 24 : 28), ImageBase);
        U32(optional + 32, 0x1000);
        U32(optional + 36, 0x200);
        U32(optional + 56, 0x10000);
        U32(optional + 60, CodeAt);
        U16(optional + 68, extras?.Subsystem ?? 0);
        var directory = optional + (is64Bit ? 112 : 96);
        U32(directory - 4, (uint)directories);
        U32(directory + 8, TablesRva);
        U32(directory + 12, (uint)delayAt);
        U32(directory + (13 * 8), TablesRva + (uint)delayAt);
        U32(directory + (13 * 8) + 4, 32);

        Section(optional + optionalSize, ".text", 0x1000, CodeAt, 0x200, 0x60000020);
        Section(optional + optionalSize + 40, ".rdata", TablesRva, TablesAt, (uint)tables.Count, 0x40000040);
        tables.CopyTo(image, TablesAt);
        if (extras is not null)
        {
            Section(optional + optionalSize + 80, ".data", DataRva, (uint)dataAt, (uint)data.Length, held.IsDataReadOnly ? 0x40000040 : 0xC0000040);
            Section(optional + optionalSize + 120, ".rsrc", ResourcesRva, (uint)resourcesAt, (uint)resources.Length, 0x40000040);
            Section(optional + optionalSize + 160, ".debug", DebugRva, (uint)debugAt, (uint)debug.Length, 0x40000040);
            U32(directory + (2 * 8), resources.Length == 0 ? 0 : ResourcesRva);
            U32(directory + (2 * 8) + 4, (uint)resources.Length);
            U32(directory + (6 * 8), debug.Length == 0 ? 0 : DebugRva);
            U32(directory + (6 * 8) + 4, debug.Length == 0 ? 0u : 28);
            data.CopyTo(image, dataAt);
            resources.CopyTo(image, resourcesAt);
            debug.CopyTo(image, debugAt);
        }
        return image;

        void Section(int at, string name, uint rva, uint offset, uint size, uint flags)
        {
            Encoding.ASCII.GetBytes(name).CopyTo(image, at);
            U32(at + 8, size);
            U32(at + 12, rva);
            U32(at + 16, size);
            U32(at + 20, offset);
            U32(at + 36, flags);
        }

        void U16(int at, int value) => BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(at), (ushort)value);
        void U32(int at, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(at), value);
    }

    /// <summary>One entry of the debug directory, and behind it the path. The place in the file is set by the caller.</summary>
    private static byte[] Debug(string pdb, bool isOld)
    {
        byte[] entry = [.. isOld ? "NB10"u8.ToArray() : [.. "RSDS"u8, .. new byte[16]], .. isOld ? new byte[8] : [], 1, 0, 0, 0, .. Encoding.UTF8.GetBytes(pdb), 0];
        return [.. new byte[12], 2, 0, 0, 0, .. BitConverter.GetBytes(entry.Length), .. BitConverter.GetBytes(DebugRva + 28), 0, 0, 0, 0, .. entry];
    }

    private static byte[] Resources((string Name, string Text)[] texts)
    {
        var strings = texts.SelectMany(t => Node(t.Name, Encoding.Unicode.GetBytes(t.Text + "\0"), t.Text.Length + 1, 1)).ToArray();
        var version = Node("VS_VERSION_INFO", [.. new byte[52], .. Node("StringFileInfo", Node("040904b0", strings, 0, 1), 0, 1)], 52, 0);
        return
        [
            .. Directory(16, 24 | 0x80000000), .. Directory(1, 48 | 0x80000000), .. Directory(1033, 72),
            .. BitConverter.GetBytes(ResourcesRva + 88), .. BitConverter.GetBytes(version.Length), .. new byte[8], .. version,
        ];

        // A directory of resources with one entry.
        static byte[] Directory(uint id, uint offset) => [.. new byte[14], 1, 0, .. BitConverter.GetBytes(id), .. BitConverter.GetBytes(offset)];

        static byte[] Node(string key, byte[] content, int valueLength, short type)
        {
            byte[] head = [0, 0, .. BitConverter.GetBytes((ushort)valueLength), .. BitConverter.GetBytes(type), .. Encoding.Unicode.GetBytes(key + "\0")];
            byte[] node = [.. head, .. new byte[-head.Length & 3], .. content];
            BitConverter.GetBytes((ushort)node.Length).CopyTo(node, 0);
            return [.. node, .. new byte[-node.Length & 3]];
        }
    }

    private static uint AddName(List<byte> tables, string name)
    {
        var rva = TablesRva + (uint)tables.Count;
        tables.AddRange(Encoding.Latin1.GetBytes(name));
        tables.Add(0);
        return rva;
    }

    private static void Set(List<byte> tables, int at, uint value)
    {
        var bytes = BitConverter.GetBytes(value);
        for (var i = 0; i < bytes.Length; i++)
            tables[at + i] = bytes[i];
    }
}
