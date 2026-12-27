using System.Security.Cryptography;
using System.Text;
using Prybar.Core.Models;
using Prybar.Core.Utilities;
using Prybar.Native;
using Prybar.Native.DotNet;

namespace Prybar.Cli.Commands;

/// <summary>
/// What <c>prybar native analyze --program</c> adds to an application run: the files of one program instead of a whole
/// folder, and a copy of the settings file of a .NET program. That file is data: it is copied and hashed, and never
/// interpreted here.
/// </summary>
internal sealed class NativeProgram
{
    /// <summary>Far more than settings need. A larger file is only listed.</summary>
    internal const int MaxSettingsBytes = 4 * 1024 * 1024;

    private const string SettingsFolder = "native/settings/";
    private const string Selection = "The program was named when the analysis was started. The other files are the assemblies that it refers to, directly or through others, as far as they lie next to it, and the files with which it starts and its settings.";

    private const string NativeSelection = "The program was named when the analysis was started. The other files are the libraries that it imports, directly or through others, as far as they lie next to it, and files with its name that can hold settings. What a .NET library among them refers to was not looked for.";

    private readonly ProgramFileSet _set;

    /// <summary>Null for a .NET program.</summary>
    private readonly NativeProgramFileSet? _native;
    private readonly string _given;
    private readonly int _otherFiles;
    private byte[]? _settings;
    private string? _settingsCopy;
    private string? _settingsSha256;
    private string? _settingsProblem;
    private string? _earlierFolder;

    private NativeProgram(string folder, string given, ProgramFileSet set)
    {
        (Folder, _given, _set) = (folder, given, set);
        _otherFiles = Math.Max(0, new DirectoryInfo(folder).EnumerateFiles().Count() - set.Assemblies.Count - set.StartFiles.Count
            - (set.SettingsFile is null ? 0 : 1) - (set.SecondSettingsFile is null ? 0 : 1));
    }

    private NativeProgram(string folder, string given, NativeProgramFileSet native)
        : this(folder, given, new ProgramFileSet(native.Program, native.Files, null, native.Missing))
    {
        _native = native;
        _otherFiles = Math.Max(0, _otherFiles - native.RuntimeFiles.Count - native.SettingsLike.Count - (native.DebugFile is null ? 0 : 1));
    }

    public string Folder { get; }

    /// <summary>Machine code for Windows, so its rules can only be read in pseudocode.</summary>
    public bool IsNative => _native is not null;

    /// <exception cref="CliException">The file is not there, cannot be read or is no program for Windows.</exception>
    public static NativeProgram Find(FileInfo file)
    {
        if (Directory.Exists(file.FullName))
            throw new CliException($"{file.FullName} is a folder, and --program takes the file of a program. For a whole folder use --app. Nothing was analyzed.");
        if (file.Directory is not { Exists: true })
            throw new CliException($"Folder not found: {file.DirectoryName}. If it is on another computer or drive, check that it is connected. Nothing was analyzed.");
        if (!file.Exists)
            throw new CliException($"File not found: {file.FullName}. Nothing was analyzed.");
        try
        {
            var path = file.ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? file.FullName;
            var folder = NativeAppRun.RealPath(Path.GetDirectoryName(path)!);
            var name = Path.GetFileName(path);
            path = Path.Combine(folder, name);
            // First, because the native starter of a .NET program stands for that program.
            if (TryFindDotNet(path) is { } dotNet)
                return new NativeProgram(folder, name, dotNet);
            var native = NativeProgramFiles.Of(path);
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                // The native part of both is only the host of .NET, and says nothing about the program.
                if (AppFileClassifier.PlaceOfDotNetFiles(stream) == 0)
                    throw new CliException($"{name} only starts a .NET program. {Path.ChangeExtension(name, ".dll")} and {Path.ChangeExtension(name, ".runtimeconfig.json")} of that program must lie next to it. Nothing was analyzed.");
                if (AppFileClassifier.IsDotNetBundle(stream))
                    throw new CliException($"{name} is a .NET program that is packed into one file, and --program does not read those. Use --app with its folder. Nothing was analyzed.");
            }
            return new NativeProgram(folder, name, native);
        }
        catch (InvalidDataException ex)
        {
            throw new CliException("--program reads programs for Windows. For this file use --binary.", ex);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new CliException($"Cannot read {file.FullName} and the files that belong to it: {ex.Message} Nothing was analyzed or changed.", ex);
        }
    }

    private static ProgramFileSet? TryFindDotNet(string path)
    {
        try
        {
            return ProgramFiles.Of(path);
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }

    /// <summary>
    /// Says why the results in a project must stay, or null. A project holds one program, because the answers of its
    /// owner belong to that program. The same program is a file with the same name in the same folder, also as a new build, or
    /// in another folder with the same content.
    /// </summary>
    /// <param name="program">The program to analyze; null for a whole folder.</param>
    /// <param name="earlier">The inventory in the project.</param>
    /// <param name="stored">The results in the project.</param>
    public static string? WhyNotInProject(NativeProgram? program, AppInventory? earlier, IReadOnlyList<NativeBinaryInfo> stored)
    {
        if (!stored.Any(b => NativeKnowledge.IsAppCopy(b.Path)) && earlier is not { TotalFiles: > 0 })
            return null;
        if (program is null && earlier?.Program is null)
            return null;
        var reason = string.Empty;
        if (program is not null && program._set.Program.Equals(earlier?.Program, AppInventoryScanner.PathComparison))
        {
            if (program.Folder.Equals(earlier!.Folder, AppInventoryScanner.PathComparison))
                return null;
            var copy = earlier.Files.FirstOrDefault(f => f.Path == earlier.Program)?.AnalyzedAs;
            var before = stored.FirstOrDefault(b => b.Path.Equals(copy, StringComparison.OrdinalIgnoreCase))?.Sha256;
            if (before is not null && before.Equals(NativeAppRun.HashOf(Path.Combine(program.Folder, program._set.Program)), StringComparison.OrdinalIgnoreCase))
                return null;
            reason = $" This file is in another folder and {(before is null ? "the earlier one was not analyzed, so nothing shows that both are the same" : "has other content")}. So it counts as another program, also when it is a new version.";
        }
        return $"This project holds the results of {earlier?.Program ?? "a whole folder"}{(reason.Length > 0 ? $" in {earlier!.Folder}" : string.Empty)}, and {(program is null ? "--app" : program._set.Program)} would replace them.{reason} Use a project of its own, or add --accept-missing to replace them. Nothing was analyzed or changed.";
    }

    /// <summary>Lists the files of the program, itself first and its settings last, and reads the settings.</summary>
    public IReadOnlyList<AppFile> List(string projectDirectory, AppInventory? earlier)
    {
        var files = AppInventoryScanner.Describe(Folder, _set.Assemblies).Select((f, at) => at == 0 ? f with { IsMain = true } : f).ToList();
        var isSameFolder = Folder.Equals(earlier?.Folder, AppInventoryScanner.PathComparison);
        _earlierFolder = isSameFolder || earlier?.Program != _set.Program ? null : earlier!.Folder;
        files.AddRange(AppInventoryScanner.Describe(Folder, _set.StartFiles).Select(f => NotCode(f, "starts the program or says with which .NET and libraries it starts; not analyzed")));
        if (_native is not null)
        {
            files.AddRange(AppInventoryScanner.Describe(Folder, _native.RuntimeFiles).Select(f => NotCode(f, "by its name a runtime of Visual C++, MFC or Visual Basic, or a part of Windows; not analyzed")));
            files.AddRange(AppInventoryScanner.Describe(Folder, _native.SettingsLike).Select(f => NotCode(f, "has the name of the program and can hold its settings; not copied and not read")));
        }
        if (_set.SecondSettingsFile is not null)
            files.AddRange(AppInventoryScanner.Describe(Folder, [_set.SecondSettingsFile]).Select(f => NotCode(f, "second settings file of the program, not copied and not read")));
        if (_set.SettingsFile is not null)
            files.Add(ReadSettings(AppInventoryScanner.Describe(Folder, [_set.SettingsFile])[0], isSameFolder && earlier!.Program == _set.Program ? earlier : null, projectDirectory));
        return files;
    }

    /// <summary>A file of the program that is never analyzed as code, whatever its content is.</summary>
    private static AppFile NotCode(AppFile file, string reason) =>
        new() { Path = file.Path, Kind = file.Kind == AppFileKind.Unreadable ? file.Kind : AppFileKind.Other, SizeBytes = file.SizeBytes, NotAnalyzedReason = reason };

    private AppFile ReadSettings(AppFile file, AppInventory? earlier, string projectDirectory)
    {
        if (file.Kind != AppFileKind.Unreadable)
        {
            try
            {
                using var stream = new FileStream(Path.Combine(Folder, file.Path), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                // The file can grow while it is read, so its length alone does not limit this.
                var content = new byte[Math.Min(stream.Length, MaxSettingsBytes) + 1];
                var length = stream.ReadAtLeast(content, content.Length, throwOnEndOfStream: false);
                if (length > MaxSettingsBytes)
                    return Unread($"settings file, {AppInventoryScanner.TooLarge}{MaxSettingsBytes / (1024 * 1024)} MB, so it was not copied");
                _settings = content[..length];
                _settingsSha256 = Convert.ToHexStringLower(SHA256.HashData(_settings));
                _settingsCopy = $"{SettingsFolder}{_settingsSha256[..16]}-{file.Path}";
                return NotCode(file, AppInventory.SettingsReason);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                file = file with { Kind = AppFileKind.Unreadable, NotAnalyzedReason = "could not be read" };
            }
        }
        if (earlier?.SettingsCopy is { } copy && copy == SettingsFolder + Path.GetFileName(copy) && File.Exists(Path.Combine(projectDirectory, copy)))
        {
            (_settingsCopy, _settingsSha256) = (copy, earlier.SettingsSha256);
            return Unread($"settings file: {file.NotAnalyzedReason}; its copy is from an earlier run");
        }
        return Unread($"settings file: {file.NotAnalyzedReason}");

        AppFile Unread(string reason)
        {
            _settingsProblem = reason;
            return NotCode(file, reason);
        }
    }

    /// <summary>Stores the settings that <see cref="List"/> read. The copy can hold secrets; it stays in the project.</summary>
    public async Task CopySettingsAsync(string projectDirectory, CancellationToken ct)
    {
        if (_settings is null)
            return;
        Directory.CreateDirectory(Path.Combine(projectDirectory, SettingsFolder));
        await AtomicFile.WriteAllBytesAsync(Path.Combine(projectDirectory, _settingsCopy!), _settings, ct).ConfigureAwait(false);
    }

    /// <summary>The folder where ILSpy looks for references, with the files of this program only.</summary>
    /// <returns>Null when it could not be made; <see cref="ReferencesProblem"/> says why.</returns>
    public ProgramReferences? TryCopyReferences(string projectDirectory, CancellationToken ct)
    {
        try
        {
            return new ProgramReferences(Folder, _set, projectDirectory, ct);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ReferencesProblem = ex.Message;
            return null;
        }
    }

    /// <summary>With full paths, so for the console only.</summary>
    public string? ReferencesProblem { get; private set; }

    /// <summary>The limitation of source that was made without them.</summary>
    internal const string NoReferences = "ILSpy did not look at the other files of the program, because they could not be copied for it. The source is less exact; --no-cache makes it again.";

    public AppInventory Complete(AppInventory inventory) => inventory with
    {
        Program = _set.Program,
        MainSelection = IsNative ? NativeSelection : Selection,
        OtherFiles = _otherFiles,
        SettingsCopy = _settingsCopy,
        SettingsSha256 = _settingsSha256,
    };

    /// <summary>Adds what is known about the program and cannot be seen in the result of its analysis.</summary>
    public NativeBinaryInfo AddLimitations(NativeBinaryInfo info, AppFile file) =>
        _native is { IsVisualBasic: true } && file.Path == _set.Program && !info.Limitations.Contains(NativeProgramFiles.VisualBasicLimitation)
            ? info with { Limitations = [.. info.Limitations, NativeProgramFiles.VisualBasicLimitation] } : info;

    /// <summary>What to say when no engine can make pseudocode in this run, or null.</summary>
    public string? WhyNoSpecification(NativeEngineSelection selection) => IsNative && selection.Zword is null && selection.GhidraLauncher is null
        ? $"Note: A specification of {_set.Program} needs zword or Ghidra, which make the pseudocode, and this run uses neither. `prybar doctor` says whether they are installed." : null;

    public string Describe()
    {
        var lines = new List<string>();
        if (!_given.Equals(_set.Program, StringComparison.OrdinalIgnoreCase))
            lines.Add($"{_given} only starts {_set.Program}, so that is the program.");
        lines.Add($"Program: {_set.Program} in {Folder}. {AppInventory.DescribeOtherFiles(_otherFiles)}");
        if (_earlierFolder is not null)
            lines.Add($"The earlier results were made from {_set.Program} in {_earlierFolder}.");
        if (_set.Assemblies.Count > 1)
            lines.Add($"It {(IsNative ? "imports" : "refers to")} these files next to it: {Some(_set.Assemblies.Skip(1).ToList())}.");
        if (_native is { UnreadImports.Count: > 0 })
            lines.Add($"The lists of libraries in these files could not be read completely, so own libraries can be missing here: {Some(_native.UnreadImports)}.");
        if (_native is { RuntimeFiles.Count: > 0 })
            lines.Add($"By their names, these files next to it are runtimes of Visual C++, MFC or Visual Basic, or parts of Windows, so they are not analyzed: {Some(_native.RuntimeFiles)}.");
        if (_set.MissingReferences.Count > 0)
            lines.Add($"It also needs these, for which no file that fits lies next to it: {Some(_set.MissingReferences)}.");
        if (_native is { SettingsLike.Count: > 0 })
            lines.Add($"These files have its name and can hold its settings. They are not read: {Some(_native.SettingsLike)}.");
        else
            lines.Add(_set.SettingsFile is null ? "No settings file was found." : $"Settings file: {_set.SettingsFile}{(_settingsProblem is null ? string.Empty : $" ({_settingsProblem})")}.");
        if (_set.SecondSettingsFile is not null)
            lines.Add($"There is a second settings file: {_set.SecondSettingsFile} was not copied. The program can use both.");
        // A name from a file can hold a line break, and the caller keeps the lines.
        return string.Join(Environment.NewLine, lines.Select(l => TerminalText.Escape(l)));
    }

    /// <summary>
    /// Questions about what belongs to the program and was not read: id, what it is about, question, next step. The
    /// question is one line, with control characters of names written out, because it is stored and shown in many places.
    /// </summary>
    public IEnumerable<(string Id, string Context, string Question, string Action)> Questions() =>
        FindQuestions().Select(q => q with { Question = TerminalText.Escape(q.Question) });

    private IEnumerable<(string Id, string Context, string Question, string Action)> FindQuestions()
    {
        if (_set.MissingReferences.Count > 0)
        {
            // Another list is another question, because an open one keeps its text.
            var list = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', _set.MissingReferences))))[..8];
            yield return (NativeKnowledge.MissingReferencesId + list, "references", $"What do these {(IsNative ? "libraries" : "assemblies")} do that {_set.Program} needs? No file that fits lies next to it: {Some(_set.MissingReferences)}.",
                IsNative ? "Look for them where the program is installed, also in the system folders of that computer. Put them next to a copy of the program and run the same command for that copy, or say in the report that they were not read."
                : "Look for them where the program is installed, also in the global assembly cache of that computer. Put them next to a copy of the program and run the same command for that copy, or say in the report that they were not read. Those with names of Microsoft can also be parts of a framework that is installed there, such as ASP.NET Core.");
        }
        if (_native is { UnreadImports.Count: > 0 })
        {
            yield return ("unread-imports", "imports", $"Which libraries does {_set.Program} need? The lists of libraries in these files could not be read completely, so own libraries can be missing here: {Some(_native.UnreadImports)}.",
                "Look in the folder of the program for libraries of its own, and in the pseudocode for how they are loaded. A packed or protected program often looks like this.");
        }
        foreach (var file in _native?.SettingsLike ?? [])
        {
            yield return (NativeKnowledge.SettingsLikeId + file, file, $"Does {_set.Program} use the settings in {file}? Prybar did not read the file.",
                "Look in the pseudocode for what reads this file. If the program uses it, read the file by hand and say in the report that Prybar did not.");
        }
        if (_set.SecondSettingsFile is not null)
        {
            yield return ($"second-settings-{_set.SecondSettingsFile}", _set.SecondSettingsFile, $"Does {_set.Program} use the settings in {_set.SecondSettingsFile} too? Only {_set.SettingsFile} was copied.",
                "Look in the code for what reads settings. If it reads this file, read the file by hand and say in the report that Prybar did not.");
        }
        if (_settingsProblem is not null)
            yield return ($"settings-{_set.SettingsFile}", _set.SettingsFile!, $"Which settings does {_set.Program} use? {_set.SettingsFile} was not read: {_settingsProblem}.", "Close programs that use the file and run the same command again, or read the file by hand.");
    }

    private static string Some(IReadOnlyList<string> names) => string.Join(", ", names.Take(40)) + (names.Count > 40 ? $" and {names.Count - 40} more" : string.Empty);
}
