using System.Buffers.Binary;
using System.Reflection.PortableExecutable;
using System.Text;
using System.Text.RegularExpressions;
using Prybar.Core.Models;
using Prybar.Native.DotNet;

namespace Prybar.Native;

/// <summary>The files of one native Windows program in a folder that can hold many. All are plain file names in that folder, except <see cref="Missing"/>.</summary>
/// <param name="Program">The program.</param>
/// <param name="Files">The program first, then the libraries next to it that it imports, directly or through others.</param>
/// <param name="RuntimeFiles">Imported and next to it, but by their names a runtime of Visual C++, MFC or Visual Basic, or a part of Windows that programs bring along; not analyzed.</param>
/// <param name="Missing">Imported, neither next to it nor part of Windows or Visual C++. The names are as the files give them.</param>
/// <param name="SettingsLike">Files next to it with its name and the extension .ini, .cfg, .conf, .xml or .json; not read.</param>
public sealed record NativeProgramFileSet(string Program, IReadOnlyList<string> Files, IReadOnlyList<string> RuntimeFiles, IReadOnlyList<string> Missing, IReadOnlyList<string> SettingsLike)
{
    /// <summary>The program itself imports the runtime of Visual Basic 5 or 6.</summary>
    public bool IsVisualBasic { get; init; }

    /// <summary>A file next to it with the name of its debug file; null when there is none. Not read here.</summary>
    public string? DebugFile { get; init; }

    /// <summary>Those of <see cref="Files"/> whose import tables could not be read, or only in part. They can need more than is said here.</summary>
    public IReadOnlyList<string> UnreadImports { get; init; } = [];
}

/// <summary>Where a library comes from, by its name alone.</summary>
public enum LibrarySource
{
    /// <summary>The program, or another maker.</summary>
    Other,
    Windows,

    /// <summary>A runtime of Visual C++ or MFC that has to be installed.</summary>
    VisualCpp,

    /// <summary>The same for debugging. It comes only with Visual Studio.</summary>
    VisualCppDebug,

    /// <summary>The runtime of Visual Basic 5. Windows has the one of version 6.</summary>
    VisualBasic,
}

/// <summary>
/// Finds the files that belong to one native Windows program by its import tables. Files are only read. What the program
/// loads by a name at run time, and what a .NET library among them refers to, is not found.
/// </summary>
public static partial class NativeProgramFiles
{
    /// <summary>The limitation of a program with <see cref="NativeProgramFileSet.IsVisualBasic"/>.</summary>
    public const string VisualBasicLimitation = "This is a Visual Basic program. Most of its rules are not in the pseudocode.";

    private const int ImportDirectory = 1;
    private const int DelayImportDirectory = 13;

    /// <summary>Far more than a program has; a damaged table can seem to have no end.</summary>
    private const int MaxLibraries = 4096;
    private const int MaxNameLength = 260;

    private static readonly string[] SettingsExtensions = [".ini", ".cfg", ".conf", ".xml", ".json"];

    /// <exception cref="InvalidDataException">The file is no native program or library for Windows.</exception>
    /// <exception cref="IOException">The program, or a file that it needs, is not there or cannot be opened.</exception>
    /// <exception cref="UnauthorizedAccessException">As above.</exception>
    public static NativeProgramFileSet Of(string programPath)
    {
        var path = Path.GetFullPath(programPath);
        var folder = Path.GetDirectoryName(path) ?? throw new FileNotFoundException($"{path} is no file.");
        var names = new FileNames(new DirectoryInfo(folder).EnumerateFiles().Select(f => f.Name));
        var program = names.Find(Path.GetFileName(path)) ?? throw new FileNotFoundException($"File not found: {path}.");
        var unread = new List<string>();
        if (Read(program) is not (AppFileKind.Native, var imports))
            throw new InvalidDataException($"{path} is no native program for Windows.");

        var files = new List<string> { program };
        var runtime = new List<string>();
        var missing = new List<string>();
        // A library can import from the program that loads it.
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { program };
        var next = new Queue<string>(imports);
        while (next.TryDequeue(out var name))
        {
            if (!seen.Add(name))
                continue;
            var file = FindFile(name);
            if (IsRuntime(name))
            {
                if (file is not null)
                    runtime.Add(file);
            }
            else if (file is not null && Read(file) is (_, var further))
            {
                files.Add(file);
                foreach (var library in further)
                    next.Enqueue(library);
            }
            // Only here, because a library of the program can have the name of one of Windows, such as hal.dll.
            else if (!IsPartOfWindows(name))
            {
                missing.Add(name);
            }
        }
        return new NativeProgramFileSet(program, files, runtime, missing, SettingsExtensions.Select(e => names.Find(Path.ChangeExtension(program, e))).OfType<string>().ToList())
        {
            DebugFile = DebugFiles.NameOf(DebugFiles.RecordedPath(Path.Combine(folder, program))) is { } debugFile ? names.Find(debugFile) : null,
            UnreadImports = unread,
            IsVisualBasic = imports.Any(n => VisualBasicRuntimes.Contains(Path.GetFileNameWithoutExtension(n), StringComparer.OrdinalIgnoreCase)),
        };

        // The name is only looked up in the list of files, so one with a path in it leads nowhere.
        string? FindFile(string name) =>
            names.Find(name) is { } file && !AppInventoryScanner.IsDeviceName(file) && new FileInfo(Path.Combine(folder, file)).LinkTarget is null ? file : null;

        // Null when it is no program or library for Windows. A .NET library can be imported like a native one.
        (AppFileKind Kind, IReadOnlyList<string> Imports)? Read(string name)
        {
            using var stream = new FileStream(Path.Combine(folder, name), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var found = AppFileClassifier.Classify(stream, name);
            if (found.Detection?.Format != BinaryFormat.Pe || found.Kind is not (AppFileKind.Native or AppFileKind.DotNet))
                return null;
            var (names, isWhole) = ImportsOf(stream);
            if (!isWhole)
                unread.Add(name);
            return (found.Kind, names);
        }
    }

    /// <summary>The libraries that a program or library needs, each once, in the order of its import tables. Empty also when they cannot be read.</summary>
    public static IReadOnlyList<string> ImportsOf(byte[] file) => ImportsOf(file, out _);

    /// <param name="file">The program or library.</param>
    /// <param name="isWhole">Whether the import tables could be read to their ends.</param>
    /// <inheritdoc cref="ImportsOf(byte[])"/>
    public static IReadOnlyList<string> ImportsOf(byte[] file, out bool isWhole)
    {
        ArgumentNullException.ThrowIfNull(file);
        using var stream = new MemoryStream(file, writable: false);
        (var names, isWhole) = ImportsOf(stream);
        return [.. names.Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>Whether it is a library of MFC.</summary>
    internal static bool IsMfc(string library) => library.StartsWith("mfc", StringComparison.OrdinalIgnoreCase) && VisualCppName().IsMatch(library);

    /// <summary>Where a library with this name comes from.</summary>
    public static LibrarySource SourceOf(string library)
    {
        ArgumentNullException.ThrowIfNull(library);
        if (VisualCppName().IsMatch(library) && !InWindowsToo.Contains(library))
            return DebugName().IsMatch(library) ? LibrarySource.VisualCppDebug : LibrarySource.VisualCpp;
        if (library.Equals("msvbvm50.dll", StringComparison.OrdinalIgnoreCase))
            return LibrarySource.VisualBasic;
        return IsRuntime(library) || IsPartOfWindows(library) ? LibrarySource.Windows : LibrarySource.Other;
    }

    /// <summary>
    /// The compiler to which a library with this name belongs, with its version where the name has one; null when the name
    /// does not tell. Programs of many compilers use msvcrt.dll, so it tells nothing.
    /// </summary>
    public static (string Name, string? Version)? CompilerOf(string library)
    {
        ArgumentNullException.ThrowIfNull(library);
        if (library.Equals("borlndmm.dll", StringComparison.OrdinalIgnoreCase))
            return ("Delphi or C++Builder", null);
        return CompilerLibrary().Match(library) is not { Success: true } name ? null
            : ("Visual C++", name.Groups["number"].Value switch
            {
                "70" => ".NET 2002",
                "71" => ".NET 2003",
                "80" => "2005",
                "90" => "2008",
                "100" => "2010",
                "110" => "2012",
                "120" => "2013",
                "140" => "2015 or later",
                _ => null,
            });
    }

    /// <summary>Every version that there was, with the endings that Microsoft gave its files. A program can have a library of its own with a similar name.</summary>
    [GeneratedRegex(@"^(?:msvcr(?<number>7[01]|[89]0|1[012]0)d?|msvcp(?<number>[56]0|7[01]|[89]0|1[0124]0)d?|msvcp(?<number>140)d?_(?:1|2|atomic_wait|codecvt_ids)|vcruntime(?<number>140)(?:_1|_threads)?d?"
        + @"|mfcm?(?<number>[34]0|42|7[01]|[89]0|1[0124]0)u?d?|mfc[dno](?<number>[34]0|42)u?d)\.dll\z", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex CompilerLibrary();

    /// <summary>The names in both import tables. Everything in the file is untrusted, so what does not fit is left out.</summary>
    private static (List<string> Names, bool IsWhole) ImportsOf(Stream stream)
    {
        var names = new List<string>();
        // Larger ones are not analyzed either, and the reader of the headers does not take every length.
        if (stream.Length > AppInventoryScanner.MaxFileBytes)
            return (names, false);
        PEHeaders headers;
        try
        {
            stream.Position = 0;
            headers = new PEHeaders(stream);
        }
        catch (BadImageFormatException)
        {
            return (names, false);
        }
        if (headers.PEHeader is not { } header)
            return (names, false);
        var isWhole = true;

        // Each entry is an import descriptor: the address of the name is its fourth number.
        AddNames(ImportDirectory, header.ImportTableDirectory, 20, entry => U32(entry, 12));
        // Visual C++ 6 wrote addresses that count from zero, and left the first bit out to say so.
        AddNames(DelayImportDirectory, header.DelayImportTableDirectory, 32, entry =>
        {
            var address = U32(entry, 4);
            var isRelative = address == 0 || (U32(entry, 0) & 1) != 0;
            return isRelative ? address : unchecked(address - (uint)header.ImageBase);
        });
        return (names, isWhole);

        void AddNames(int directory, DirectoryEntry table, int entrySize, Func<byte[], uint> addressOfName)
        {
            // The header says how many directories it has, and what follows them is something else.
            if (header.NumberOfRvaAndSizes <= directory || table.RelativeVirtualAddress == 0)
                return;
            for (var i = 0; i < MaxLibraries; i++)
            {
                var entry = Bytes(unchecked((uint)table.RelativeVirtualAddress + (uint)(i * entrySize)), entrySize);
                if (entry.Length < entrySize)
                {
                    isWhole = false;
                    return;
                }
                if (addressOfName(entry) is not (> 0 and var address))
                    return;
                var text = Bytes(address, MaxNameLength);
                if (Array.IndexOf(text, (byte)0) is not (> 0 and var end))
                {
                    isWhole = false;
                    continue;
                }
                var name = Encoding.Latin1.GetString(text, 0, end);
                // Windows adds the extension when there is none.
                names.Add(name.Contains('.', StringComparison.Ordinal) ? name : name + ".dll");
            }
        }

        byte[] Bytes(uint address, int count)
        {
            foreach (var section in headers.SectionHeaders)
            {
                var start = unchecked((uint)section.VirtualAddress);
                if (address >= start && address - start < unchecked((uint)section.SizeOfRawData))
                    return AppFileClassifier.ReadAt(stream, (long)unchecked((uint)section.PointerToRawData) + (address - start), count);
            }
            return address < unchecked((uint)header.SizeOfHeaders) ? AppFileClassifier.ReadAt(stream, address, count) : [];
        }
    }

    private static uint U32(byte[] data, int at) => BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(at));

    /// <summary>Made by Microsoft, wherever it lies: these names are not used for anything else.</summary>
    private static bool IsRuntime(string name) =>
        name.StartsWith("api-ms-", StringComparison.OrdinalIgnoreCase) || name.StartsWith("ext-ms-", StringComparison.OrdinalIgnoreCase)
        || VisualCppName().IsMatch(name)
        || (name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) && (VisualBasicRuntimes.Contains(name[..^4], StringComparer.OrdinalIgnoreCase) || BroughtAlong.Contains(name[..^4], StringComparer.OrdinalIgnoreCase)));

    /// <summary>Whether Windows has a library with this name, so that the program does not need a file of its own.</summary>
    private static bool IsPartOfWindows(string name) =>
        WindowsFiles.Contains(name) || (name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) && WindowsLibraries.Contains(name[..^4]));

    /// <summary>
    /// The runtime of Visual C++ and MFC, also for debugging. A number has to follow most names: a library of the program
    /// can be called Atlas.dll.
    /// </summary>
    [GeneratedRegex(@"^(?:(?:msvc[rp]|vcruntime|concrt|mfc[dmno]?|atl|vcomp|vcamp|vccorlib)[0-9]+[a-z]{0,3}|ucrtbased?|msvci?rtd?|atl)(?:_[a-z0-9_]+)?\.dll$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex VisualCppName();

    /// <summary>The names for debugging have a d behind the number, such as mfc140ud.dll and msvcp140d_atomic_wait.dll.</summary>
    [GeneratedRegex(@"(?:[0-9][a-z]?|ucrtbase|msvci?rt)d(?:_[a-z_]+)?\.dll$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex DebugName();

    /// <summary>Old runtimes, and the one for current compilers, that Windows itself has. Seen in System32 and SysWOW64 of Windows 11.</summary>
    private static readonly HashSet<string> InWindowsToo = new(["msvcrt.dll", "msvcirt.dll", "msvcrt20.dll", "msvcrt40.dll", "msvcp60.dll", "mfc40.dll", "mfc40u.dll", "mfc42.dll", "mfc42u.dll", "atl.dll", "ucrtbase.dll"], StringComparer.OrdinalIgnoreCase);

    /// <summary>Only version 6 comes with Windows, but both are the runtime of a language and no part of the program.</summary>
    private static readonly string[] VisualBasicRuntimes = ["msvbvm50", "msvbvm60"];

    /// <summary>Parts of Windows that many programs bring along in a version of their own.</summary>
    private static readonly string[] BroughtAlong = ["dbghelp", "dbgeng", "gdiplus"];

    /// <summary>System files that do not end with .dll.</summary>
    private static readonly HashSet<string> WindowsFiles = new(["winspool.drv", "bthprops.cpl", "ntoskrnl.exe", "ntkrnlpa.exe"], StringComparer.OrdinalIgnoreCase);

    /// <summary>Libraries that come with Windows and that programs import by name, without the extension.</summary>
    private static readonly HashSet<string> WindowsLibraries = new(
    [
        "kernel32", "kernelbase", "ntdll", "user32", "win32u", "gdi32", "gdi32full", "advapi32", "sechost", "rpcrt4", "combase",
        "shell32", "shlwapi", "shcore", "shfolder", "propsys", "comctl32", "comdlg32", "ole32", "oleaut32", "oledlg", "olepro32", "oleacc", "uiautomationcore",
        "imm32", "msctf", "msimg32", "usp10", "uxtheme", "dwmapi", "lz32", "normaliz", "mlang", "version", "hlink", "t2embed", "mscms",
        "ws2_32", "wsock32", "mswsock", "winhttp", "wininet", "urlmon", "iphlpapi", "dnsapi", "dhcpcsvc", "dhcpcsvc6", "httpapi", "websocket", "webservices", "icmp",
        "netapi32", "netutils", "srvcli", "wkscli", "samcli", "logoncli", "mpr", "mprapi", "rasapi32", "rasdlg", "rtm", "snmpapi", "wlanapi", "fwpuclnt", "tapi32", "bluetoothapis",
        "crypt32", "cryptui", "cryptnet", "cryptbase", "cryptsp", "bcrypt", "bcryptprimitives", "ncrypt", "secur32", "sspicli", "schannel", "wintrust", "credui", "authz", "aclui", "winscard", "tbs",
        "activeds", "adsldpc", "wldap32", "ntdsapi", "dsrole", "dsuiext", "samlib", "ntmarta",
        "psapi", "imagehlp", "faultrep", "wer", "pdh", "tdh", "wevtapi", "loadperf", "perfctrs",
        "setupapi", "cfgmgr32", "newdev", "devobj", "hid", "winusb", "powrprof", "virtdisk", "cldapi", "ktmw32", "hal", "fltlib",
        "userenv", "wtsapi32", "winsta", "profapi", "rstrtmgr", "clusapi", "resutils", "taskschd", "msi", "sfc", "sfc_os", "cabinet", "esent", "xmllite", "wsmsvc", "wsdapi",
        "winmm", "winmmbase", "avrt", "avicap32", "avifil32", "msvfw32", "msacm32", "mmdevapi", "mf", "mfcore", "mfplat", "mfplay", "mfreadwrite", "evr", "quartz", "dsound", "ddraw", "dinput", "dinput8",
        "d2d1", "d3d8", "d3d9", "d3d10", "d3d10_1", "d3d10core", "d3d11", "d3d12", "dxgi", "dxva2", "dcomp", "dwrite", "opengl32", "glu32", "windowscodecs", "wmvcore", "xinput1_4", "xinput9_1_0",
        "odbc32", "odbccp32", "mscoree", "crtdll", "mtxdm", "mtxoci", "wintypes", "twain_32", "wldp", "advpack", "apphelp",
    ], StringComparer.OrdinalIgnoreCase);
}
