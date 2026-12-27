using System.Buffers.Binary;
using System.Globalization;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Text;
using Prybar.Native.DotNet;

namespace Prybar.Native;

/// <summary>
/// A native program or library for Windows, as it lies in memory. The file is only read. Everything in it is untrusted, so
/// what does not fit is left out.
/// </summary>
public sealed class PeImage
{
    private const int MinText = 4;

    /// <summary>Texts about the use of a program can be this long.</summary>
    private const int MaxText = 4000;

    /// <summary>The last letter of the Latin alphabet with the signs of the European languages.</summary>
    private const char LastLatin = '\u024F';

    /// <summary>Windows loads no program with more.</summary>
    private const int MaxSections = 96;

    private const int ResourceDirectory = 2;

    private readonly byte[] _image;
    private readonly uint _resources;
    private PeResources? _read;
    private readonly List<(uint Start, uint Size, uint FileOffset, bool IsReadOnly)> _sections;

    private PeImage(byte[] image, PEHeaders headers, PEHeader header)
    {
        _image = image;
        _sections = [.. headers.SectionHeaders.Take(MaxSections).Select(s => ((uint)s.VirtualAddress, (uint)s.SizeOfRawData, (uint)s.PointerToRawData, (s.SectionCharacteristics & (SectionCharacteristics.MemWrite | SectionCharacteristics.MemExecute | SectionCharacteristics.ContainsCode)) == 0))];
        First = header.ImageBase;
        var size = unchecked((uint)header.SizeOfImage);
        Last = First > ulong.MaxValue - size ? ulong.MaxValue : First + size;
        Build = BuildOf(headers.CoffHeader, header);
        // The header says how many directories it has, and what follows them is something else.
        _resources = header.NumberOfRvaAndSizes > ResourceDirectory && header.ResourceTableDirectory is { Size: not 0 } resources ? unchecked((uint)resources.RelativeVirtualAddress) : 0;
    }

    /// <summary>The address at which the program wants to be loaded.</summary>
    public ulong First { get; }

    /// <summary>The first address behind the program.</summary>
    public ulong Last { get; }

    /// <summary>What the file states about its own build.</summary>
    public ProgramBuild Build { get; }

    /// <summary>Its menus, dialogs, shortcut keys and strings. They are read when they are asked for.</summary>
    public PeResources Resources => _read ??= _resources == 0 ? new PeResources() : PeResources.Read(From(_resources), place => From(place));

    /// <summary>
    /// Whether it uses the MFC library of Microsoft: it imports one, or has the names of classes of MFC as MFC or the compiler
    /// writes them. A program with MFC can have menus, dialogs and texts of MFC. One word in a text shows nothing.
    /// </summary>
    public bool HasMfc => NativeProgramFiles.ImportsOf(_image).Any(NativeProgramFiles.IsMfc)
        || Has(".?AVCCmdTarget@@\0"u8) || (Has("\0CCmdTarget\0"u8) && Has("\0CWnd\0"u8));

    private bool Has(ReadOnlySpan<byte> bytes) => _image.AsSpan().IndexOf(bytes) >= 0;

    /// <summary>Null when it is no program or library for Windows, or its headers are damaged.</summary>
    public static PeImage? Read(byte[] image)
    {
        ArgumentNullException.ThrowIfNull(image);
        try
        {
            using var stream = new MemoryStream(image, writable: false);
            var headers = new PEHeaders(stream);
            return headers.PEHeader is { } header ? new PeImage(image, headers, header) : null;
        }
#pragma warning disable CA1031 // The reader throws many kinds of errors for damaged files.
        catch (Exception ex) when (ex is not OutOfMemoryException)
#pragma warning restore CA1031
        {
            return null;
        }
    }

    /// <summary>
    /// The text at an address, in ASCII or UTF-16, up to a zero: 4 to 4000 printable characters, with which tab and line
    /// breaks count. Null when there is none.
    /// </summary>
    public string? TextAt(ulong address) => TextAt(address, out _);

    /// <summary>The same, with the address of the zero behind the text.</summary>
    public string? TextAt(ulong address, out ulong end)
    {
        end = address;
        if (address < First || address >= Last || address - First > uint.MaxValue)
            return null;
        var data = From((uint)(address - First));

        var length = data[..Math.Min(data.Length, MaxText + 1)].IndexOf((byte)0);
        if (length >= MinText && !data[..length].ContainsAnyExcept(Printable))
        {
            end = address + (ulong)length;
            return Encoding.ASCII.GetString(data[..length]);
        }

        if (address % 2 != 0)
            return null; // Compilers align wide characters.
        var wide = MemoryMarshal.Cast<byte, char>(data[..Math.Min(data.Length & ~1, (MaxText + 1) * 2)]);
        length = wide.IndexOf('\0');
        if (length < MinText || !IsPrintable(wide[..length]) || !WideText.CanBeOneLanguage(wide[..length]) || IsNarrow(wide[..length]) || IsTableOfAddresses(wide[..length]))
            return null;
        end = address + ((ulong)length * 2);
        return wide[..length].ToString();
    }

    /// <summary>
    /// The texts of 1 to 3 characters that the bytes at an address can be, in data that nothing changes. So few bytes are a
    /// number just as well, so the caller has to know that a text is meant. There are two when one byte for each character
    /// gives another text than two bytes do.
    /// </summary>
    /// <param name="address">Where the text begins.</param>
    /// <param name="end">The address of the zero behind the longer one.</param>
    public IReadOnlyList<string> ShortTextsAt(ulong address, out ulong end)
    {
        end = address;
        if (address < First || address >= Last || address - First > uint.MaxValue || TextAt(address) is not null)
            return [];
        var place = (uint)(address - First);
        if (!_sections.Exists(s => s.IsReadOnly && place >= s.Start && place - s.Start < s.Size))
            return [];
        var data = From(place);
        var texts = new List<string>();
        var length = data[..Math.Min(data.Length, MinText)].IndexOf((byte)0);
        if (length > 0 && !data[..length].ContainsAnyExcept(Printable))
        {
            texts.Add(Encoding.ASCII.GetString(data[..length]));
            end = address + (ulong)length;
        }
        if (address % 2 != 0)
            return texts;
        var wide = MemoryMarshal.Cast<byte, char>(data[..Math.Min(data.Length & ~1, MinText * 2)]);
        length = wide.IndexOf('\0');
        // Two letters of one byte each look like one Chinese sign.
        if (length > 0 && !wide[..length].ContainsAnyExceptInRange('\t', LastLatin) && IsPrintable(wide[..length]) && !texts.Contains(wide[..length].ToString()))
        {
            texts.Add(wide[..length].ToString());
            end = Math.Max(end, address + ((ulong)length * 2));
        }
        return texts;
    }

    private static readonly System.Buffers.SearchValues<byte> Printable =
        System.Buffers.SearchValues.Create([(byte)'\t', (byte)'\r', (byte)'\n', .. Enumerable.Range(' ', '~' - ' ' + 1).Select(c => (byte)c)]);

    private static bool IsPrintable(ReadOnlySpan<char> text)
    {
        while (text.Length > 0)
        {
            if (Rune.DecodeFromUtf16(text, out var rune, out var length) != System.Buffers.OperationStatus.Done)
                return false;
            if (rune.Value is not ('\t' or '\r' or '\n') && Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.PrivateUse
                or UnicodeCategory.OtherNotAssigned or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)
            {
                return false;
            }
            text = text[length..];
        }
        return true;
    }

    /// <summary>
    /// A text with one byte for each character that is too long, or not in ASCII, looks like Chinese when two bytes are taken
    /// for one character. In a real one, few characters have two bytes that are both printable.
    /// </summary>
    private static bool IsNarrow(ReadOnlySpan<char> text)
    {
        var narrow = 0;
        foreach (var c in text)
        {
            if (Printable.Contains((byte)c) && c >> 8 is >= ' ' and <= '~')
                narrow++;
        }
        return narrow * 2 > text.Length;
    }

    /// <summary>A list of addresses in a 32-bit program ends with a zero too, and each one looks like a Chinese character and a letter.</summary>
    private bool IsTableOfAddresses(ReadOnlySpan<char> text)
    {
        for (var i = 0; i + 1 < text.Length; i += 2)
        {
            if (text[i] >= 0x80 && ((uint)text[i + 1] << 16 | text[i]) is var address && address >= First && address < Last)
                return true;
        }
        return false;
    }

    /// <summary>The bytes from a place in memory to the end of its section; empty when the file has none for it.</summary>
    private ReadOnlySpan<byte> From(uint place)
    {
        foreach (var (start, size, fileOffset, _) in _sections)
        {
            if (place < start || place - start >= size)
                continue;
            var from = (long)fileOffset + (place - start);
            var end = Math.Min((long)fileOffset + size, _image.Length);
            return from < end ? _image.AsSpan((int)from..(int)end) : [];
        }
        return [];
    }

    // ── Build ────────────────────────────────────────────────────────────────

    private ProgramBuild BuildOf(CoffHeader file, PEHeader header)
    {
        var problems = new List<string>();
        var texts = VersionTexts(header.ResourceTableDirectory, problems);
        using var stream = new MemoryStream(_image, writable: false);
        return new ProgramBuild
        {
            PdbPath = ProgramBuild.Shown(DebugFiles.RecordedPath(stream), "path of the PDB file", problems) is { } path ? UserFolders.WithoutNames(path, ProgramBuild.User) : null,
            Processor = file.Machine switch { Machine.I386 => "x86", Machine.Amd64 => "x64", Machine.Arm64 => "ARM64", _ => null },
            // Libraries have the field too, but nobody starts them.
            IsConsole = (file.Characteristics & Characteristics.Dll) != 0 ? null : header.Subsystem switch { Subsystem.WindowsCui => true, Subsystem.WindowsGui => false, _ => null },
            FileVersion = TextOf("FileVersion", "file version"),
            Product = TextOf("ProductName", "product"),
            Company = TextOf("CompanyName", "company"),
            Copyright = TextOf("LegalCopyright", "copyright"),
            Description = TextOf("FileDescription", "description"),
            Problems = problems,
        };

        string? TextOf(string name, string what) => ProgramBuild.Shown(texts.GetValueOrDefault(name), what, problems);
    }

    private Dictionary<string, string> VersionTexts(DirectoryEntry resources, List<string> problems)
    {
        if (resources.RelativeVirtualAddress == 0 || resources.Size == 0)
            return [];
        try
        {
            return VersionResource.Read(From(unchecked((uint)resources.RelativeVirtualAddress)), place => From(place));
        }
        catch (Exception ex) when (ex is ArgumentOutOfRangeException or BadImageFormatException)
        {
            problems.Add("the version data, because it is damaged");
            return [];
        }
    }
}

/// <summary>
/// Reads the texts of the version resource from the bytes: <c>FileVersionInfo</c> does it on Windows only.
/// The form is that of https://learn.microsoft.com/windows/win32/menurc/vs-versioninfo.
/// </summary>
internal static class VersionResource
{
    private const uint VersionType = 16;
    private const uint IsDirectory = 0x80000000;
    private const int MaxLanguages = 16;

    /// <summary>Far more than a program has.</summary>
    private const int MaxNodes = 1000;

    public delegate ReadOnlySpan<byte> Reader(uint place);

    /// <param name="resources">The section with the resources, from their directory on.</param>
    /// <param name="from">Gives the bytes from a place in memory on.</param>
    /// <returns>The texts by their names, in the first language that has some; empty when there is no version resource.</returns>
    /// <exception cref="BadImageFormatException">A part of it is not where it should be.</exception>
    /// <exception cref="ArgumentOutOfRangeException">As above.</exception>
    public static Dictionary<string, string> Read(ReadOnlySpan<byte> resources, Reader from)
    {
        var texts = new Dictionary<string, string>(StringComparer.Ordinal);
        if (Entries(resources, 0).Find(e => e.Id == VersionType) is not { Id: VersionType } type)
            return texts;
        foreach (var (_, language) in Entries(resources, Directory(Entries(resources, Directory(type.Offset)).FirstOrDefault().Offset)).Take(MaxLanguages))
        {
            var entry = resources[(int)Math.Min(language, int.MaxValue)..];
            var (place, size) = (BinaryPrimitives.ReadUInt32LittleEndian(entry), BinaryPrimitives.ReadUInt32LittleEndian(entry[4..]));
            var version = from(place);
            if (version.Length < size)
                throw new BadImageFormatException("The version data ends too early.");
            Collect(version[..(int)size], 0, texts);
            if (texts.Count > 0)
                break;
        }
        return texts;
    }

    private static int Directory(uint offset) => (offset & IsDirectory) != 0 ? (int)(offset & ~IsDirectory) : throw new BadImageFormatException("A directory of resources is missing.");

    private static List<(uint Id, uint Offset)> Entries(ReadOnlySpan<byte> resources, int at)
    {
        var directory = resources[at..];
        var count = BinaryPrimitives.ReadUInt16LittleEndian(directory[12..]) + BinaryPrimitives.ReadUInt16LittleEndian(directory[14..]);
        var entries = new List<(uint, uint)>();
        for (var i = 0; i < count; i++)
        {
            var entry = directory[(16 + (i * 8))..];
            entries.Add((BinaryPrimitives.ReadUInt32LittleEndian(entry), BinaryPrimitives.ReadUInt32LittleEndian(entry[4..])));
        }
        return entries;
    }

    /// <summary>Goes through parts that each have a length, a name and either a text or more parts.</summary>
    /// <param name="data">The parts, one behind the other.</param>
    /// <param name="depth">0 for the whole version data, then its groups, the languages, and the texts.</param>
    /// <param name="texts">What was found.</param>
    private static void Collect(ReadOnlySpan<byte> data, int depth, Dictionary<string, string> texts)
    {
        const int Head = 6;
        for (var n = 0; n < MaxNodes && data.Length > Head; n++)
        {
            int length = BinaryPrimitives.ReadUInt16LittleEndian(data);
            if (length <= Head)
                return;
            var part = data[..Math.Min(length, data.Length)];
            var name = MemoryMarshal.Cast<byte, char>(part[Head..]);
            var end = name.IndexOf('\0');
            if (end < 0)
                throw new BadImageFormatException("A name in the version data has no end.");
            var content = part[Math.Min(Aligned(Head + ((end + 1) * 2)), part.Length)..];
            name = name[..end];
            if (depth == 3)
            {
                var text = MemoryMarshal.Cast<byte, char>(content);
                texts.TryAdd(name.ToString(), (text.IndexOf('\0') is >= 0 and var close ? text[..close] : text).ToString());
            }
            else if (depth != 1 || name.SequenceEqual("StringFileInfo"))
            {
                // Only the first part has a value of its own, with numbers.
                var value = depth == 0 ? Aligned(BinaryPrimitives.ReadUInt16LittleEndian(part[2..])) : 0;
                Collect(content[Math.Min(value, content.Length)..], depth + 1, texts);
            }
            // The second language would mix with the first one.
            if (depth == 0 || (depth == 2 && texts.Count > 0))
                return;
            data = data[Math.Min(Aligned(length), data.Length)..];
        }
    }

    private static int Aligned(int at) => (at + 3) & ~3;
}
