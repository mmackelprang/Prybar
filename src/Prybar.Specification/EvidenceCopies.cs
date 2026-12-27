using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Prybar.Core.Models;
using Prybar.Core.Utilities;
using Prybar.Export;
using Prybar.Native;
using Prybar.Native.DotNet;
using Prybar.Native.Zword;
using Prybar.Specification.Documents;
using Prybar.Specification.Facts;

namespace Prybar.Specification;

/// <summary>A copy of a file of the application, in which credentials are hidden.</summary>
/// <param name="File">Path of the copy inside <c>spec/evidence/</c>, with forward slashes.</param>
/// <param name="Assembly">The assembly or program that the file belongs to.</param>
/// <param name="OriginalSha256">Of the bytes of the original file. <c>program.txt</c>, <c>functions.txt</c> and the files in <c>libraries/</c> have none, so they have the hash of the program file that they describe. For pseudocode it is the text before credentials were hidden.</param>
/// <param name="CopySha256">Of the bytes of the copy.</param>
/// <param name="BinarySha256">Of the analyzed program file that this was taken from.</param>
/// <param name="ChangedLines">The lines, counted from 1, whose text is not that of the original.</param>
public sealed record EvidenceFile(string File, string Assembly, string OriginalSha256, string CopySha256, string BinarySha256, IReadOnlyList<int> ChangedLines)
{
    /// <summary>Of a file in <c>resources/</c>, the language when the program has only one, so that its lines do not name it; else null.</summary>
    public string? Language { get; init; }

    /// <summary>Of a file in <c>resources/</c>, whether the program uses the MFC library of Microsoft; null when it does not.</summary>
    public bool? UsesMfc { get; init; }
}

/// <summary>
/// Copies the decompiled source or pseudocode and the settings of one program to <c>spec/evidence/</c>, with credentials hidden. Agents
/// read nothing else, and every quote is checked against these copies, so each line keeps its number.
/// </summary>
public static partial class EvidenceCopies
{
    public const string IndexFile = "index.json";

    internal const string FolderName = "evidence";
    internal const string ProgramFile = "program.txt";
    internal const string LibrariesCopies = "libraries/";
    internal const string SettingsCopies = "settings/";
    internal const string SourceCopies = "source/";

    /// <summary>Has a folder for each native program or library with menus, dialogs, shortcut keys or texts in its resources.</summary>
    internal const string ResourcesCopies = "resources/";

    /// <summary>Has a folder for each native program or library, with a file for each function and <see cref="FunctionsFile"/>.</summary>
    internal const string PseudocodeFolder = "pseudocode/";

    /// <summary>In each of these folders: the functions that were not copied. No facts are read from it.</summary>
    internal const string FunctionsFile = "functions.txt";
    private const string SettingsFolder = "native/settings/";
    private const string Mark = "[REDACTED]";
    private const string Kept = "The earlier copies in spec/evidence were kept.";
    private const string AnalyzeAgain = "Run `prybar native analyze --program` again.";

    private const string About = "Copies in which credentials are hidden. Lines end with LF and keep the numbers of the original. "
        + "originalSha256 is the hash of the bytes of the original file, and copySha256 that of the bytes of the copy. binarySha256 is the hash of the analyzed program file. "
        + "program.txt and libraries/*.txt were written from the results of the analysis, so their originalSha256 is that of the program file or library. changedLines are the lines, counted from 1, that differ from the original.";

    private const string AboutPseudocode = " pseudocode/<program>/<name>.c has a head that was written from the results of the analysis, an empty line, and then the pseudocode of one function. "
        + "Its originalSha256 is that of the same text before credentials were hidden. functions.txt names the functions that were not copied, and its originalSha256 is that of the program file or library.";

    private const string AboutResources = " resources/<program>/menus.txt, dialogs.txt, shortcuts.txt and texts.txt hold what stands in the resources of a program or library, one item in each line: what it belongs to, a colon, and what it says. "
        + "Texts are as they are in the file: & stands before the letter that opens a command with the keyboard, and \\t before the name of its shortcut key. A number is written in decimal and in hex. language is that of the texts when there is only one; with several, each line names its own. originalSha256 is that of the same lines before credentials were hidden.";

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private sealed record Index(string About, IReadOnlyList<EvidenceFile> Files);

    /// <summary>
    /// Makes all copies again and replaces the earlier ones in one step. Call it under <see cref="SpecStore.LockAsync"/>:
    /// two runs would use the same folders.
    /// </summary>
    /// <exception cref="InvalidDataException">The stored results do not fit the files of the project; the earlier copies were kept.</exception>
    /// <exception cref="IOException">A file could not be read or written; the message names it, and the earlier copies were kept.</exception>
    public static async Task<IReadOnlyList<EvidenceFile>> WriteAsync(string projectDirectory, NativeKnowledge knowledge, TrafficRedactor redactor, CancellationToken ct = default)
    {
        await RecoverAsync(projectDirectory, null, ct).ConfigureAwait(false);
        using var draft = await PrepareAsync(projectDirectory, knowledge, redactor, ct).ConfigureAwait(false);
        await draft.ReplaceAsync(() => Task.CompletedTask, ct).ConfigureAwait(false);
        return draft.Files;
    }

    /// <summary>
    /// Puts back the copies that belong to the specification, when a run was ended while it replaced them. Call it before
    /// anything is read from them.
    /// </summary>
    /// <param name="projectDirectory">The folder of the project.</param>
    /// <param name="indexSha256"><see cref="AppSpec.EvidenceSha256"/>; null when it is not known.</param>
    /// <param name="ct">Cancels it before it changes something.</param>
    internal static async Task RecoverAsync(string projectDirectory, string? indexSha256, CancellationToken ct)
    {
        var folder = Path.Combine(Path.GetFullPath(new SpecStore(projectDirectory).Folder), FolderName);
        var made = folder + ".new";
        var replaced = folder + ".old";
        try
        {
            if (!Directory.Exists(replaced))
                return;
            if (Directory.Exists(folder))
            {
                if (await IsIndexAsync(folder, indexSha256, ct).ConfigureAwait(false))
                    return;
                // A run saves the hash after the moves. So when it fits neither folder, the saved file was changed after a finished
                // run, and the copies in place are the later ones. Only a file that never had a hash can be older than them; the
                // next finished run makes both fit, and without a hash no fact is judged by these copies.
                if (!await IsIndexAsync(replaced, indexSha256, ct).ConfigureAwait(false)
                    && (await IsCompleteAsync(folder, ct).ConfigureAwait(false) || !await IsCompleteAsync(replaced, ct).ConfigureAwait(false)))
                    return;
                Delete(made);
                await MoveAsync(folder, made, ct).ConfigureAwait(false);
            }
            await MoveAsync(replaced, folder, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw NotCopied(ex);
        }
    }

    private static async Task<bool> IsIndexAsync(string folder, string? sha256, CancellationToken ct)
    {
        var path = Path.Combine(folder, IndexFile);
        return sha256 is not null && File.Exists(path) && HashOf(await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false)).Equals(sha256, StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<bool> IsCompleteAsync(string folder, CancellationToken ct)
    {
        try
        {
            return await ReadIndexOfAsync(folder, ct).ConfigureAwait(false) is { Count: > 0 } files && files.All(f => File.Exists(Path.Combine(folder, f.File)));
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }

    /// <summary>
    /// The text of these copies as they are now, before the next ones replace them. Left out is what is not there or was
    /// changed since the run that made it: the facts were not taken from that text.
    /// </summary>
    /// <param name="specFolder">The folder <c>spec</c> of the project.</param>
    /// <param name="indexSha256"><see cref="AppSpec.EvidenceSha256"/>; null when it is not known.</param>
    /// <param name="isWanted">Which of them are read.</param>
    /// <param name="ct">Cancels the reading.</param>
    /// <returns>The whole index, which is empty when it is not the one of the specification, and the texts by their paths.</returns>
    internal static async Task<(IReadOnlyList<EvidenceFile> Index, IReadOnlyDictionary<string, string> Texts)> ReadCurrentAsync(string specFolder, string? indexSha256, Func<EvidenceFile, bool> isWanted, CancellationToken ct)
    {
        var folder = Path.GetFullPath(Path.Combine(specFolder, FolderName));
        var texts = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            if (!await IsIndexAsync(folder, indexSha256, ct).ConfigureAwait(false))
                return ([], texts);
            var index = await ReadIndexOfAsync(folder, ct).ConfigureAwait(false);
            foreach (var file in index.Where(isWanted))
            {
                var path = Path.Combine(folder, file.File);
                if (File.Exists(path) && await ReadBytesAsync(path, ct).ConfigureAwait(false) is var bytes && HashOf(bytes) == file.CopySha256)
                    texts[file.File] = Encoding.UTF8.GetString(bytes);
            }
            return (index, texts);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw NotCopied(ex);
        }
    }

    /// <summary>The lines between the commands of the menus, for the design document.</summary>
    /// <param name="specFolder">The folder <c>spec</c>.</param>
    /// <param name="indexSha256">The hash of the index in the specification.</param>
    /// <param name="ct">Stops reading.</param>
    public static async Task<IReadOnlyList<MenuSeparator>> MenuSeparatorsAsync(string specFolder, string? indexSha256, CancellationToken ct = default)
    {
        var (_, texts) = await ReadCurrentAsync(specFolder, indexSha256, f => ResourceFacts.IsOne(f.File) && f.File.EndsWith("/" + ResourceCopies.Menus, StringComparison.Ordinal), ct).ConfigureAwait(false);
        return [.. texts.OrderBy(t => t.Key, StringComparer.Ordinal).SelectMany(t => t.Value.Split('\n').Index()
            .Select(l => (Line: l.Index + 1, Item: ResourceLine.Parse(l.Item))).Where(l => l.Item?.Value.EndsWith(ResourceCopies.Separator, StringComparison.Ordinal) == true)
            .Select(l => new MenuSeparator(t.Key, l.Line, l.Item!.Value)))];
    }

    private static async Task<byte[]> ReadBytesAsync(string path, CancellationToken ct)
    {
        try
        {
            var stream = await FileInUse.OpenReadAsync(path, ct).ConfigureAwait(false);
            await using var closing = stream.ConfigureAwait(false);
            using var content = new MemoryStream();
            await stream.CopyToAsync(content, ct).ConfigureAwait(false);
            return content.ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw NotCopied(ex);
        }
    }

    /// <summary>Makes the copies next to the earlier ones, which stay in use until <see cref="EvidenceDraft.ReplaceAsync"/>. Call <see cref="RecoverAsync"/> first. The errors and the lock are those of <see cref="WriteAsync"/>.</summary>
    internal static async Task<EvidenceDraft> PrepareAsync(string projectDirectory, NativeKnowledge knowledge, TrafficRedactor redactor, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(projectDirectory);
        ArgumentNullException.ThrowIfNull(knowledge);
        ArgumentNullException.ThrowIfNull(redactor);

        var folder = Path.Combine(Path.GetFullPath(new SpecStore(projectDirectory).Folder), FolderName);
        var made = folder + ".new";
        var replaced = folder + ".old";
        var isMade = false;
        try
        {
            Delete(made);
            Directory.CreateDirectory(made);

            var run = new Run(Path.TrimEndingDirectorySeparator(Path.GetFullPath(projectDirectory)), made, knowledge, redactor);
            var files = await run.CopyAsync(ct).ConfigureAwait(false);
            var entryType = await run.EntryTypeAsync(ct).ConfigureAwait(false);
            var index = JsonSerializer.SerializeToUtf8Bytes(new Index(About + (files.Any(f => f.File.StartsWith(PseudocodeFolder, StringComparison.Ordinal)) ? AboutPseudocode : "") + (files.Any(f => ResourceFacts.IsOne(f.File)) ? AboutResources : ""), files), NativeBinaryAnalyzer.JsonOptions);
            await AtomicFile.WriteAllBytesAsync(Path.Combine(made, IndexFile), index, ct).ConfigureAwait(false);
            isMade = true;
            return new EvidenceDraft(folder, made, replaced, files, HashOf(index), entryType) { Notes = run.Notes };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw NotCopied(ex);
        }
        finally
        {
            if (!isMade)
                TryDelete(made);
        }
    }

    private static IOException NotCopied(Exception ex)
    {
        var message = $"The evidence was not copied: {ex.Message} {Kept}";
        return FileInUse.Is(ex) ? FileInUse.Error(message, ex) : new IOException(message, ex);
    }

    /// <summary>New copies that are not in use yet. Disposing it deletes them, unless they replaced the earlier ones.</summary>
    internal sealed class EvidenceDraft(string folder, string made, string replaced, IReadOnlyList<EvidenceFile> files, string indexSha256, string? entryType) : IDisposable
    {
        public IReadOnlyList<EvidenceFile> Files => files;

        /// <summary>What the specification has to say about code that was not copied.</summary>
        public IReadOnlyList<string> Notes { get; init; } = [];

        /// <summary>To be saved as <see cref="AppSpec.EvidenceSha256"/>.</summary>
        public string IndexSha256 => indexSha256;

        /// <summary>The type with which the program starts, by its name in the metadata; null when it is not known.</summary>
        public string? EntryType => entryType;

        public async Task<string> ReadAsync(EvidenceFile file, CancellationToken ct) => Encoding.UTF8.GetString(await ReadBytesAsync(Path.Combine(made, file.File), ct).ConfigureAwait(false));

        /// <summary>
        /// Puts the new copies in the place of the earlier ones and then saves what was read from them. When either fails, the
        /// earlier copies come back. This also counts for a <paramref name="save"/> that is cancelled, so it may only be cancelled
        /// while the earlier file is still in place.
        /// </summary>
        public async Task ReplaceAsync(Func<Task> save, CancellationToken ct)
        {
            var hasEarlier = Directory.Exists(folder);
            var setAside = folder + ".older";
            var hasSetAside = false;
            try
            {
                ct.ThrowIfCancellationRequested();
                // RecoverAsync did not need it, but nothing that was there at the start is deleted before the save.
                if (Directory.Exists(replaced))
                {
                    Delete(setAside);
                    await MoveAsync(replaced, setAside, ct).ConfigureAwait(false);
                    hasSetAside = true;
                }
                if (hasEarlier)
                    await MoveAsync(folder, replaced, ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                if (hasSetAside)
                    TryMove(setAside, replaced);
                if (ex is IOException or UnauthorizedAccessException)
                    throw NotCopied(ex);
                throw;
            }
            var isInPlace = false;
            try
            {
                await MoveAsync(made, folder, CancellationToken.None).ConfigureAwait(false);
                isInPlace = true;
                await save().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                await PutBackAsync(isInPlace, hasEarlier, ex).ConfigureAwait(false);
                if (hasSetAside)
                    TryMove(setAside, replaced);
                if (!isInPlace && ex is IOException or UnauthorizedAccessException)
                    throw NotCopied(ex);
                throw;
            }
            TryDelete(replaced);
            TryDelete(setAside);
        }

        /// <summary>When it fails, the folder keeps the other name until the next successful run deletes it.</summary>
        private static void TryMove(string from, string to)
        {
            try
            {
                Directory.Move(from, to);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Nothing reads it.
            }
        }

        private async Task PutBackAsync(bool isInPlace, bool hasEarlier, Exception reason)
        {
            try
            {
                if (isInPlace)
                    await MoveAsync(folder, made, CancellationToken.None).ConfigureAwait(false);
                if (hasEarlier)
                    await MoveAsync(replaced, folder, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new IOException($"{reason.Message} The earlier copies in spec/evidence could not be put back either: {ex.Message} spec/spec.json was kept, but does not fit the copies. Run `prybar spec facts` again.", reason);
            }
        }

        public void Dispose() => TryDelete(made);
    }

    /// <summary>Returns an empty list when there are no copies.</summary>
    /// <param name="specFolder">The folder <c>spec</c> of the project.</param>
    /// <param name="ct">Cancels the reading.</param>
    /// <exception cref="InvalidDataException">The index is damaged; the message names it.</exception>
    public static async Task<IReadOnlyList<EvidenceFile>> ReadIndexAsync(string specFolder, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(specFolder);
        return await ReadIndexOfAsync(Path.GetFullPath(Path.Combine(specFolder, FolderName)), ct).ConfigureAwait(false);
    }

    private static async Task<IReadOnlyList<EvidenceFile>> ReadIndexOfAsync(string folder, CancellationToken ct)
    {
        var path = Path.Combine(folder, IndexFile);
        if (!File.Exists(path))
            return [];
        var index = await JsonFile.ReadAsync<Index>(path, NativeBinaryAnalyzer.JsonOptions, ct).ConfigureAwait(false);
        // An agent can edit the file, and what reads the copies trusts these paths.
        if (index?.Files is not { } files || files.Any(f => f is not { File.Length: > 0, Assembly: not null, OriginalSha256: not null, CopySha256: not null, BinarySha256: not null, ChangedLines: not null }
            || Path.IsPathRooted(f.File) || !AppInventoryScanner.IsInside(folder, Path.GetFullPath(Path.Combine(folder, f.File)))))
        {
            throw new InvalidDataException($"{path} is damaged: an entry is not complete or names a file outside this folder. Run `prybar spec facts` again.");
        }
        return files;
    }

    /// <summary>The results for the program; null when there are none.</summary>
    internal static NativeBinaryInfo? ProgramOf(NativeKnowledge knowledge)
    {
        var app = knowledge.Inventory;
        var copy = app?.Files.FirstOrDefault(f => app.Program is null ? f.IsMain : f.Path.Equals(app.Program, AppInventoryScanner.PathComparison))?.AnalyzedAs;
        return knowledge.Binaries.FirstOrDefault(b => b.Path.Equals(copy, StringComparison.OrdinalIgnoreCase))
            ?? (app?.Program is null ? knowledge.Binaries.FirstOrDefault(b => !knowledge.IsOutsideApp(b)) : null);
    }

    /// <summary>
    /// What the search for the files of a native program left open: libraries that are missing, and files that look like its
    /// settings. Nothing else tells the agent that writes, and the owner, about them.
    /// </summary>
    internal static IEnumerable<ResidualUnknown> OpenAbout(NativeKnowledge knowledge) => ProgramOf(knowledge) is not { Kind: AppFileKind.Native } ? []
        : knowledge.OpenUnknowns.Where(u => u.Source == NativeKnowledge.InventorySource);

    /// <summary>Whether it is about a file with the name of the program that can hold its settings.</summary>
    internal static bool IsSettingsLike(ResidualUnknown unknown) => unknown.Id.StartsWith(NativeKnowledge.SettingsLikeId, StringComparison.Ordinal);

    internal static bool IsMissing(ResidualUnknown unknown) => unknown.Id.StartsWith(NativeKnowledge.MissingReferencesId, StringComparison.Ordinal);

    private sealed class Run(string project, string target, NativeKnowledge knowledge, TrafficRedactor redactor)
    {
        private readonly List<EvidenceFile> _files = [];
        private readonly HashSet<string> _used = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> _notes = [];
        private readonly Dictionary<string, PeImage?> _images = new(StringComparer.Ordinal);

        /// <summary>The texts that some function uses as a password, each as <see cref="PasswordTexts.Key"/>.</summary>
        private readonly HashSet<string> _passwords = new(StringComparer.Ordinal);

        /// <summary>A .NET program with a native library is described by its C# source, so the pseudocode of the library is not copied.</summary>
        private bool _isNative;

        public IReadOnlyList<string> Notes => _notes;

        public async Task<IReadOnlyList<EvidenceFile>> CopyAsync(CancellationToken ct)
        {
            var program = FindProgram();
            _isNative = program.Kind == AppFileKind.Native;
            await AddFactsAsync(ProgramFile, program, program.Assemblies.Count > 0 ? program.Assemblies[0] : null, AssemblyOf(program), isFile: true, ct).ConfigureAwait(false);
            await AddLibrariesAsync(program, ct).ConfigureAwait(false);
            await AddSettingsAsync(program, ct).ConfigureAwait(false);
            var done = new HashSet<string>(StringComparer.Ordinal);
            foreach (var binary in knowledge.Binaries.Where(b => b.SourceFolder is not null && !knowledge.IsOutsideApp(b)))
            {
                if (done.Add(binary.SourceFolder!)) // The same file under two names.
                    await AddSourceAsync(binary, ct).ConfigureAwait(false);
            }
            if (_isNative)
            {
                await AddPseudocodeAsync(ct).ConfigureAwait(false);
                await AddResourcesAsync(ct).ConfigureAwait(false);
            }
            return _files;
        }

        private NativeBinaryInfo FindProgram() => ProgramOf(knowledge)
            ?? throw new InvalidDataException($"The project has no results for {TerminalText.Escape(knowledge.Inventory?.Program) switch { "" => "a program", var name => name }}. {AnalyzeAgain} {Kept}");

        // ── Source ───────────────────────────────────────────────────────────

        private async Task AddSourceAsync(NativeBinaryInfo binary, CancellationToken ct)
        {
            var folder = InProject(binary.SourceFolder!, DotNetAnalyzer.SourceFolder);
            if (!Directory.Exists(folder))
                throw new InvalidDataException($"The C# source of {NameOf(binary)} is not in the project any more. {AnalyzeAgain} {Kept}");
            var sources = new List<FileInfo>();
            Collect(new DirectoryInfo(folder), sources);
            if (sources.Count < binary.SourceFileCount)
                throw new InvalidDataException($"The C# source of {NameOf(binary)} is not complete: it had {binary.SourceFileCount} files and {sources.Count} are left. Run `prybar native analyze --program` again with --no-cache. {Kept}");

            // A program that is packed into one file has a folder for each assembly in it.
            var isPacked = binary.SourceFolder!.TrimEnd('/').Split('/') is { Length: 5 };
            var folders = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var source in sources.OrderBy(f => f.FullName, StringComparer.Ordinal))
            {
                ct.ThrowIfCancellationRequested();
                var parts = Path.GetRelativePath(folder, source.FullName).Split(Path.DirectorySeparatorChar);
                var assembly = isPacked && parts.Length > 1 ? parts[0] : AssemblyOf(binary);
                if (!folders.TryGetValue(assembly, out var assemblyFolder))
                    folders[assembly] = assemblyFolder = Unused(SourceCopies + (SafeName(assembly).TrimEnd('.', ' ') is { Length: > 0 } name ? name : "_")); // Windows drops them at the end.
                var inside = parts.Skip(isPacked && parts.Length > 1 ? 1 : 0).Select(SafeName);
                await AddAsync(Unused($"{assemblyFolder}/{string.Join('/', inside)}"), Name(assembly), await ReadAsync(source.FullName, ct).ConfigureAwait(false), binary, "source", ct).ConfigureAwait(false);
            }
        }

        /// <summary>Links are left out: Prybar makes none here, and they can lead to any file.</summary>
        private static void Collect(DirectoryInfo folder, List<FileInfo> files)
        {
            foreach (var entry in folder.EnumerateFileSystemInfos())
            {
                if (IsLink(entry))
                    continue;
                if (entry is DirectoryInfo inner)
                    Collect(inner, files);
                else if (entry is FileInfo file && file.Extension.Equals(".cs", StringComparison.OrdinalIgnoreCase))
                    files.Add(file);
            }
        }

        // ── Pseudocode ───────────────────────────────────────────────────────

        private async Task AddPseudocodeAsync(CancellationToken ct)
        {
            var binaries = knowledge.Binaries.Where(b => b.Kind == AppFileKind.Native && b.Functions.Count > 0 && !knowledge.IsOutsideApp(b)).ToList();
            foreach (var binary in binaries)
            {
                var (libraryFunctions, withoutFunction) = await AddFunctionsAsync(binary, ct).ConfigureAwait(false);
                var start = binaries.Count > 1 ? Name(AssemblyOf(binary)) + ": " : "";
                _notes.AddRange(PseudocodeCopies.NotesOn(binary, libraryFunctions, withoutFunction).Select(n => start + n));
            }
        }

        /// <returns>How many functions were left out as library code, and the addresses without a function, with their places in the copies.</returns>
        private async Task<(int Library, IReadOnlyList<string> WithoutFunction)> AddFunctionsAsync(NativeBinaryInfo binary, CancellationToken ct)
        {
            var folder = Unused(PseudocodeFolder + PseudocodeCopies.FileNameOf(SafeName(AssemblyOf(binary))));
            var assembly = Name(AssemblyOf(binary));
            var image = await ImageOfAsync(binary, ct).ConfigureAwait(false);
            var names = PseudocodeCopies.OwnNames(binary.Functions);
            var heads = new PseudocodeCopies.Program(binary);

            var entries = PseudocodeCopies.EntriesOf(binary.Functions);

            // The same names stand in many functions. A name of a hostile program can hold a connection text.
            var shown = new Dictionary<string, string>(StringComparer.Ordinal);
            string HideName(string name) => shown.TryGetValue(name, out var hidden) ? hidden : shown[name] = Hide(folder, () => redactor.RedactFound("string", redactor.RedactFound("name", name)));

            // The start function comes late, so that no other copy gets another name from it, and so do the functions that an earlier Prybar did not know.
            var copied = binary.Functions.Where(f => PseudocodeCopies.IsCopied(f, names)).Concat(binary.Functions.Where(f => PseudocodeCopies.IsStart(f, names))).OrderBy(f => f.HandedOverBy is not null).Select(f => (Function: f, Texts: PseudocodeCopies.TextsIn(f.Pseudocode!, image, entries), Printed: ZwordSweepParser.TextsWithAddress(f.Pseudocode!).ToList())).ToList();
            var shownTexts = new Dictionary<string, string>(StringComparer.Ordinal);
            string HideForms(string text) => shownTexts.TryGetValue(text, out var hidden) ? hidden : shownTexts[text] = Hide(folder, () => redactor.RedactFound("string", text));

            // One function can show that a text is a secret, and another one use it, or a part of it.
            var withVariables = copied.ConvertAll(c => (Code: c.Function.Pseudocode!, Texts: (IReadOnlyList<PseudocodeCopies.TextAt>)[.. c.Texts, .. PseudocodeCopies.TextsOfVariables(c.Function.Pseudocode!, image)], c.Printed));
            var found = withVariables.ConvertAll(c => PasswordTexts.In(c.Code, c.Texts, c.Printed));
            var named = withVariables.ConvertAll(c => PseudocodeCopies.SecretsIn(c.Code, c.Texts, c.Printed));
            _passwords.UnionWith(found.SelectMany(f => f.Texts).Concat(named.SelectMany(n => n.Passwords)));
            var passwords = _passwords;
            var words = new PasswordWords(passwords);
            var secrets = new PseudocodeCopies.Places(named.SelectMany(n => n.Places).Concat(found.SelectMany(f => f.Places))
                .Concat(copied.SelectMany(c => c.Texts.Select(t => (t.Text, t.Address, t.End)).Concat(c.Printed.Select(t => (t.Text, t.Address, t.End)))).Where(t => passwords.Contains(PasswordTexts.Key(t.Text))).Select(t => (t.Address, t.End))));
            // The end of a connection text does not show what it is.
            var parts = new PseudocodeCopies.Places(copied.SelectMany(c => c.Texts.Where(t => t.IsInFile).Select(t => (t.Text, t.Address, t.End)).Concat(c.Printed.Select(t => (t.Text, t.Address, t.End))))
                .Where(t => HideForms(t.Text) != t.Text).Select(t => (t.Address + 1, t.End)));
            bool IsSecret(ulong address, ulong end) => secrets.Overlap(address, end) || parts.Overlap(address, address);
            PseudocodeCopies.TextAt HideText(PseudocodeCopies.TextAt found)
            {
                if (IsSecret(found.Address, found.End))
                    return found.Hidden(Mark, Mark);
                var hidden = words.Hide(HideForms(found.Text), Mark);
                return hidden == found.Text ? found : found.Hidden(hidden, Mark);
            }

            // Texts of 1 to 3 characters hide nothing at another place: they are ordinary words. One that can be a secret is left out.
            var shortTexts = copied.ConvertAll(c => PseudocodeCopies.ShortTextsIn(LineFeeds(c.Function.Pseudocode!).Split('\n'), image));
            var shortSecrets = new PseudocodeCopies.Places(copied.Zip(shortTexts, (c, t) => (Code: c.Function.Pseudocode!, Texts: t.SelectMany(l => l.Texts).DistinctBy(x => x.Name).ToList())).Where(c => c.Texts.Count > 0)
                .SelectMany(c => PseudocodeCopies.SecretsIn(c.Code, c.Texts, []).Places.Concat(PasswordTexts.In(c.Code, c.Texts, []) is var its ? its.Places.Concat(c.Texts.Where(t => its.NamesHere.Contains(t.Name)).Select(t => (t.Address, t.End))) : [])));
            bool CanBeShown(PseudocodeCopies.TextAt text) => !shortSecrets.Overlap(text.Address, text.End) && !IsSecret(text.Address, text.End) && !passwords.Contains(PasswordTexts.Key(text.Text)) && HideForms(text.Text) == text.Text;

            var numbers = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var places = new Dictionary<ulong, List<(string File, int FirstLine, IReadOnlyDictionary<ulong, (string Name, int Line)> Addresses)>>();
            var handOver = (binary.AddressesWithoutFunction ?? []).SelectMany(a => a.HandedOverBy).Select(AddressOf).OfType<ulong>().ToHashSet();
            foreach (var (((function, texts, _), here), ofLines) in copied.Zip(found, (c, f) => (c, f.NamesHere)).Zip(shortTexts))
            {
                PseudocodeCopies.TextAt HideHere(PseudocodeCopies.TextAt text) => here.Contains(text.Name) ? text.Hidden(Mark, Mark) : HideText(text);
                ct.ThrowIfCancellationRequested();
                var file = FileOf(PseudocodeCopies.FileNameOf(HideName(PseudocodeCopies.NameOf(function))));
                var head = heads.HeadOf(function, texts, n => n, t => t);
                var hiddenHead = heads.HeadOf(function, texts, HideName, HideHere);
                var code = LineFeeds(function.Pseudocode!);
                var original = code.Split('\n');
                var renamed = PseudocodeCopies.Rename(ZwordSweepParser.HideTexts(code, t => IsSecret(t.Address, t.End), Mark), texts.Select(t => (t.Name, Hidden: HideHere(t).Name)).Where(t => t.Name != t.Hidden).ToDictionary(t => t.Name, t => t.Hidden, StringComparer.Ordinal));
                renamed = PasswordTexts.Hide(renamed, passwords, words, Mark);
                var copy = HideLines(file, "code", renamed, original);
                // The text is an addition of Prybar like the head, so the line does not count as changed.
                foreach (var (line, short_) in ofLines.Where(l => original[l.Line] == copy[l.Line]))
                    original[line] = copy[line] = PseudocodeCopies.WithTexts(copy[line], [.. short_.Where(t => short_.Where(o => o.Name == t.Name).All(CanBeShown))]);
                string[] all = [.. head, "", .. original];
                await StoreAsync(file, assembly, HashOf(Encoding.UTF8.GetBytes(string.Join('\n', all))), binary, all, [.. hiddenHead, "", .. copy], ct).ConfigureAwait(false);
                if (AddressOf(function.EntryAddress) is { } entry && handOver.Contains(entry))
                    (places.TryGetValue(entry, out var known) ? known : places[entry] = []).Add((file, hiddenHead.Count + 1, PseudocodeCopies.AddressesIn(copy)));
            }

            var left = binary.Functions.Select(f => (Function: f, Reason: PseudocodeCopies.WhyNotCopied(f, names))).Where(f => f.Reason is not null).ToList();
            await StoreAsync($"{folder}/{FunctionsFile}", assembly, binary.Sha256, binary, [.. left.Select(f => LineOf(f, n => n)), ""], [.. left.Select(f => LineOf(f, HideName)), ""], ct).ConfigureAwait(false);
            return (left.Count(f => f.Reason == "library"), [.. (binary.AddressesWithoutFunction ?? []).Where(a => AddressOf(a.Address) is not null).Select(PlaceOf)]);

            static ulong? AddressOf(string text) => ZwordSweepParser.TryParseAddress(text, out var address) ? address : null;

            string PlaceOf(AddressWithoutFunction missing)
            {
                var address = AddressOf(missing.Address)!.Value;
                var copies = missing.HandedOverBy.Select(AddressOf).OfType<ulong>().SelectMany(e => places.GetValueOrDefault(e) ?? []).ToList();
                foreach (var (file, firstLine, addresses) in copies)
                {
                    if (addresses.TryGetValue(address, out var found))
                        return string.Create(CultureInfo.InvariantCulture, $"{found.Name} ({file}:{firstLine + found.Line})");
                }
                // The engine can leave out code that it takes for unreachable.
                return string.Create(CultureInfo.InvariantCulture, $"0x{address:x8} (handed over {(copies.Count == 0 ? "by a function that was not copied" : $"in {copies[0].File}, whose pseudocode does not show it")})");
            }

            static string LineOf((NativeFunction Function, string? Reason) left, Func<string, string> hide) => string.Join('\t',
                PseudocodeCopies.ValueOf(hide(PseudocodeCopies.NameOf(left.Function))), PseudocodeCopies.OriginOf(left.Function), left.Function.SourceFile is { } source ? PseudocodeCopies.ValueOf(hide(source)) : "-", left.Reason);

            // A hostile program can give one name to all functions, so the search for a number goes on where it ended.
            string FileOf(string name)
            {
                while (true)
                {
                    var number = numbers[name] = numbers.GetValueOrDefault(name) + 1;
                    var path = $"{folder}/{name}{(number == 1 ? "" : $"-{number}")}.c";
                    if (_used.Add(path))
                        return path;
                }
            }
        }

        // ── Resources ────────────────────────────────────────────────────────

        /// <summary>Menus, dialogs, shortcut keys and texts. Call it after <see cref="AddPseudocodeAsync"/>, which finds the passwords.</summary>
        private async Task AddResourcesAsync(CancellationToken ct)
        {
            var binaries = knowledge.Binaries.Where(b => b.Kind == AppFileKind.Native && !knowledge.IsOutsideApp(b)).ToList();
            var words = new PasswordWords(_passwords);
            foreach (var binary in binaries)
            {
                var start = binaries.Count > 1 ? Name(AssemblyOf(binary)) + ": " : "";
                if (await ImageOfAsync(binary, ct).ConfigureAwait(false) is not { } image)
                {
                    _notes.Add(start + ResourceCopies.NotRead);
                    continue;
                }
                var name = ResourcesCopies + PseudocodeCopies.FileNameOf(SafeName(AssemblyOf(binary)));
                var shown = new Dictionary<string, string>(StringComparer.Ordinal);
                string HideText(string text) => shown.TryGetValue(text, out var hidden) ? hidden : shown[text] = _passwords.Contains(PasswordTexts.Key(text)) ? Mark : words.Hide(Hide(name, () => redactor.RedactFound("string", text)), Mark);
                string HideName(string text) => Hide(name, () => redactor.RedactFound("name", text));
                var files = ResourceCopies.FilesOf(image, HideText, HideName, Mark);
                var folder = files.Count > 0 ? Unused(name) : name;
                bool? usesMfc = files.Count > 0 && image.HasMfc ? true : null;
                foreach (var file in files)
                {
                    ct.ThrowIfCancellationRequested();
                    string[] original = [.. file.Original, ""];
                    await StoreAsync($"{folder}/{file.File}", Name(AssemblyOf(binary)), HashOf(Encoding.UTF8.GetBytes(string.Join('\n', original))), binary, original, [.. file.Copy, ""], ct).ConfigureAwait(false);
                    _files[^1] = _files[^1] with { Language = file.Language, UsesMfc = usesMfc };
                }
                _notes.AddRange(ResourceCopies.NotesOn(image.Resources, files, HideName).Select(n => start + n));
            }
        }

        /// <summary>The analyzed file as Windows loads it; null when its copy is not in the project, or was changed.</summary>
        private async Task<PeImage?> ImageOfAsync(NativeBinaryInfo binary, CancellationToken ct)
        {
            if (!_images.TryGetValue(binary.Path, out var image))
                _images[binary.Path] = image = await ReadAnalyzedAsync(binary, ct).ConfigureAwait(false) is var (_, content) ? PeImage.Read(content) : null;
            return image;
        }

        // ── Settings ─────────────────────────────────────────────────────────

        private async Task AddSettingsAsync(NativeBinaryInfo program, CancellationToken ct)
        {
            if (knowledge.Inventory?.SettingsCopy is not { } copy)
                return;
            var path = InProject(copy, SettingsFolder);
            if (!File.Exists(path))
                throw new InvalidDataException($"The copy of the settings file is not in the project any more. {AnalyzeAgain} {Kept}");
            var content = await ReadAsync(path, ct).ConfigureAwait(false);
            if (knowledge.Inventory.SettingsSha256 is { } sha && !sha.Equals(HashOf(content), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"The copy of the settings file was changed after the analysis. {AnalyzeAgain} {Kept}");
            await AddAsync(SettingsCopies + SafeName(HashPrefix().Replace(Path.GetFileName(path), string.Empty)), Name(AssemblyOf(program)), content, program, "settings", ct).ConfigureAwait(false);
        }

        // ── Metadata ─────────────────────────────────────────────────────────

        /// <summary>The same facts for the libraries of the program, also for those that are packed into one of its files.</summary>
        private async Task AddLibrariesAsync(NativeBinaryInfo program, CancellationToken ct)
        {
            foreach (var binary in knowledge.Binaries.Where(b => b.Path == program.Path || !knowledge.IsOutsideApp(b)))
            {
                if (binary.Path != program.Path)
                    await AddAsync(AssemblyOf(binary), binary.Assemblies.Count > 0 ? binary.Assemblies[0] : null, isFile: true).ConfigureAwait(false);
                foreach (var packed in binary.Assemblies.Skip(1))
                    await AddAsync(packed.Name, packed, isFile: false).ConfigureAwait(false);

                Task AddAsync(string name, DotNetAssembly? assembly, bool isFile) =>
                    AddFactsAsync(Unused($"{LibrariesCopies}{FileNameOf(name)}.txt"), binary, assembly, name, isFile, ct);
            }
        }

        /// <summary>A name from the metadata of an assembly can hold anything.</summary>
        private string FileNameOf(string name)
        {
            var safe = NoFileName().Replace(SafeName(name), "_");
            return safe[..Math.Min(safe.Length, 100)];
        }

        /// <summary>What one assembly states, one fact in each line.</summary>
        /// <param name="file">The path of the copy.</param>
        /// <param name="binary">The file that the assembly is in.</param>
        /// <param name="assembly">The assembly; null for a native program.</param>
        /// <param name="name">Its name.</param>
        /// <param name="isFile">Whether what is known about the file belongs to this assembly.</param>
        /// <param name="ct">Cancels the writing.</param>
        private async Task AddFactsAsync(string file, NativeBinaryInfo binary, DotNetAssembly? assembly, string name, bool isFile, CancellationToken ct)
        {
            var lines = new List<(string Original, string Copy)>();
            var known = new HashSet<(string, string)>();
            void Add(string label, string kind, string? value)
            {
                if (string.IsNullOrWhiteSpace(value))
                    return;
                var line = ($"{label}: {OneLine(value)}", $"{label}: {OneLine(Hide(file, () => redactor.RedactFound(kind, value)))}");
                if (known.Add(line))
                    lines.Add(line);
            }

            Add("target framework", "name", assembly?.TargetFramework);
            Add("runtime version", "name", assembly?.RuntimeVersion);
            foreach (var reference in assembly?.References ?? [])
                Add("reference", "name", $"{reference.Name} {reference.Version}".TrimEnd());
            foreach (var import in isFile ? binary.Imports : [])
                Add("native call", "name", import.Library is null ? import.Name : $"{import.Library}!{import.Name}");
            foreach (var url in isFile ? binary.Urls : [])
                Add("address", "url", url.Url);
            Add("assembly version", "name", assembly?.Version);
            var image = _isNative && isFile && binary.Kind == AppFileKind.Native ? await ImageOfAsync(binary, ct).ConfigureAwait(false) : null;
            if (isFile)
                Add("file version", "name", image is null ? await FileVersionAsync(binary, ct).ConfigureAwait(false) : image.Build.FileVersion);
            if (image is not null)
                Add(MetadataFacts.AddressRange, "name", $"0x{image.First:X} to 0x{image.Last:X}");
            if (_isNative && isFile && binary is { Kind: AppFileKind.Native, Functions.Count: > 0 })
            {
                var own = PseudocodeCopies.OwnNames(binary.Functions);
                var copied = binary.Functions.Count(f => PseudocodeCopies.IsCopied(f, own) || PseudocodeCopies.IsStart(f, own));
                Add(MetadataFacts.Pseudocode, "name", $"{PseudocodeCopies.Program.EngineOf(binary)}, {copied} functions copied, {binary.Functions.Count - copied} not{(image is null ? "" : PseudocodeCopies.WithShortTexts)}");
            }
            // Last, so that the other lines keep their numbers.
            if (file == ProgramFile && image is not null)
                AddBuild(image.Build);
            else if (file == ProgramFile && await ReadAnalyzedAsync(binary, ct).ConfigureAwait(false) is var (_, content))
                AddBuild(ProgramBuild.Read(content));
            if (_isNative && isFile && binary.Kind == AppFileKind.Native)
            {
                var isWhole = true;
                var libraries = await ReadAnalyzedAsync(binary, ct).ConfigureAwait(false) is var (_, analyzed) ? NativeProgramFiles.ImportsOf(analyzed, out isWhole) : [];
                foreach (var library in libraries.Where(IsNoPartOfWindows))
                    Add(MetadataFacts.Library, "name", library);
                if (libraries.Count == 0 || !isWhole)
                    Add(MetadataFacts.NotRead, "name", MetadataFacts.Libraries);
                // Last, so that the other lines keep their numbers from an earlier Prybar.
                if (file == ProgramFile && image?.Build.IsConsole is { } isConsole)
                    Add(MetadataFacts.Subsystem, "name", isConsole ? MetadataFacts.Console : MetadataFacts.Windows);
            }

            void AddBuild(ProgramBuild build)
            {
                Add(MetadataFacts.PdbFile, "name", build.PdbPath);
                Add(MetadataFacts.Processor, "name", build.Processor);
                Add(MetadataFacts.Build, "name", build.IsOptimized is not { } isOptimized ? null : isOptimized ? MetadataFacts.Optimized : MetadataFacts.NotOptimized);
                Add(MetadataFacts.Product, "string", build.Product);
                Add(MetadataFacts.Company, "string", build.Company);
                Add(MetadataFacts.Copyright, "string", build.Copyright);
                Add(MetadataFacts.Description, "string", build.Description);
                foreach (var problem in build.Problems)
                    Add(MetadataFacts.NotRead, "name", problem);
            }

            await StoreAsync(file, Name(name), binary.Sha256, binary, [.. lines.Select(l => l.Original), ""], [.. lines.Select(l => l.Copy), ""], ct).ConfigureAwait(false);
        }

        /// <summary>A library of the program can have the name of one of Windows.</summary>
        private bool IsNoPartOfWindows(string library) => NativeProgramFiles.SourceOf(library) != LibrarySource.Windows
            || knowledge.Inventory?.Files.Any(f => f.AnalyzedAs is not null && f.Path.Equals(library, StringComparison.OrdinalIgnoreCase)) == true;

        /// <summary>From the version resource of the copy in the project; null when that is not the analyzed file.</summary>
        private async Task<string?> FileVersionAsync(NativeBinaryInfo program, CancellationToken ct) =>
            // This reads the file as data and does not load it.
            await ReadAnalyzedAsync(program, ct).ConfigureAwait(false) is var (path, _) ? FileVersionInfo.GetVersionInfo(path).FileVersion?.Trim() : null;

        /// <summary>The type with which the program starts; null when its copy does not say, or is not the analyzed file.</summary>
        public async Task<string?> EntryTypeAsync(CancellationToken ct) =>
            await ReadAnalyzedAsync(FindProgram(), ct).ConfigureAwait(false) is var (_, content) ? DotNetAnalyzer.EntryTypeOf(content) : null;

        /// <summary>The copy of a program file in the project; null when it is not there or is not the analyzed file.</summary>
        private async Task<(string Path, byte[] Content)?> ReadAnalyzedAsync(NativeBinaryInfo binary, CancellationToken ct)
        {
            var path = Path.GetFullPath(Path.Combine(project, binary.Path));
            if (!AppInventoryScanner.IsInside(project, path) || HasLink(path) || !File.Exists(path))
                return null;
            var content = await ReadAsync(path, ct).ConfigureAwait(false);
            return binary.Sha256.Equals(HashOf(content), StringComparison.OrdinalIgnoreCase) ? (path, content) : null;
        }

        // ── All files ────────────────────────────────────────────────────────

        private Task AddAsync(string file, string assembly, byte[] content, NativeBinaryInfo binary, string kind, CancellationToken ct)
        {
            var text = TextOf(content);
            var original = text.Split('\n');
            return StoreAsync(file, assembly, HashOf(content), binary, original, HideLines(file, kind, text, original), ct);
        }

        private string[] HideLines(string file, string kind, string text, string[] original) =>
            // In a text that was not decoded, no credential would be recognized.
            text.Contains('\0', StringComparison.Ordinal) ? [.. original.Select(_ => Mark)] : KeepNumbers(original, LineFeeds(Hide(file, () => redactor.RedactFound(kind, text))).Split('\n'));

        private async Task StoreAsync(string file, string assembly, string originalSha256, NativeBinaryInfo binary, string[] original, string[] copy, CancellationToken ct)
        {
            var path = Path.GetFullPath(Path.Combine(target, file));
            if (!AppInventoryScanner.IsInside(target, path) || path == target)
                throw new InvalidDataException($"{TerminalText.Escape(file)} would be written outside spec/evidence. {Kept}");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var bytes = Encoding.UTF8.GetBytes(string.Join('\n', copy));
            await AtomicFile.WriteAllBytesAsync(path, bytes, ct).ConfigureAwait(false);
            _files.Add(new EvidenceFile(file, assembly, originalSha256, HashOf(bytes), binary.Sha256, [.. Enumerable.Range(1, copy.Length).Where(n => original[n - 1] != copy[n - 1])]));
        }

        /// <summary>The path of something that Prybar stored. It comes from a file that can be edited or shared.</summary>
        private string InProject(string relative, string parent)
        {
            var path = Path.GetFullPath(Path.Combine(project, relative));
            var root = Path.GetFullPath(Path.Combine(project, parent));
            if (path == Path.TrimEndingDirectorySeparator(root) || !AppInventoryScanner.IsInside(root, path) || HasLink(path))
                throw new InvalidDataException($"{TerminalText.Escape(relative)} is not a place in {parent} of the project, or it is a link. {AnalyzeAgain} {Kept}");
            return path;
        }

        /// <summary>Whether the path or a folder around it, up to the project, is a link.</summary>
        private bool HasLink(string path)
        {
            for (var at = path; at is not null && at.Length > project.Length; at = Path.GetDirectoryName(at))
            {
                if (IsLink(Directory.Exists(at) ? new DirectoryInfo(at) : new FileInfo(at)))
                    return true;
            }
            return false;
        }

        private async Task<byte[]> ReadAsync(string path, CancellationToken ct)
        {
            try
            {
                var stream = await FileInUse.OpenReadAsync(path, ct).ConfigureAwait(false);
                await using var closing = stream.ConfigureAwait(false);
                using var content = new MemoryStream();
                await stream.CopyToAsync(content, ct).ConfigureAwait(false);
                return content.ToArray();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new IOException($"{TerminalText.Escape(Path.GetRelativePath(project, path))} cannot be read: {ex.Message}", ex) { HResult = ex.HResult };
            }
        }

        private static string AssemblyOf(NativeBinaryInfo binary) => Path.GetFileNameWithoutExtension(binary.Path);

        private string NameOf(NativeBinaryInfo binary) => TerminalText.Escape(Path.GetFileName(knowledge.DisplayName(binary)));

        private string Name(string name) => TerminalText.Escape(redactor.RedactFound("name", name));

        /// <summary>A name of a file or folder that exists, in which a secret was hidden.</summary>
        private string SafeName(string name) => redactor.RedactFound("name", name);

        /// <summary>Two programs can have the same name, and two names can become the same when a secret is hidden.</summary>
        private string Unused(string path)
        {
            var name = path;
            for (var n = 2; !_used.Add(name); n++)
                name = Path.GetExtension(path) is (".cs" or ".txt") and var type ? $"{path[..^type.Length]}-{n}{type}" : $"{path}-{n}";
            return name;
        }
    }

    /// <summary>Names the file when its credentials cannot be hidden. Without that, it is not copied.</summary>
    internal static string Hide(string file, Func<string> hide)
    {
        try
        {
            return hide();
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
        {
            throw new InvalidDataException($"The credentials in {TerminalText.Escape(file)} could not be hidden, so nothing was copied: {ex.Message} {Kept}", ex);
        }
    }

    /// <summary>
    /// The copy with as many lines as the original. The redactor keeps them where it can. Otherwise everything between the
    /// first and the last change is hidden, because nothing says which line became which.
    /// </summary>
    internal static string[] KeepNumbers(string[] original, string[] copy)
    {
        if (copy.Length == original.Length)
            return copy;
        var shorter = Math.Min(original.Length, copy.Length);
        var start = 0;
        while (start < shorter && original[start] == copy[start])
            start++;
        var end = 0;
        while (end < shorter - start && original[^(end + 1)] == copy[^(end + 1)])
            end++;
        return [.. original[..start], .. Enumerable.Repeat(Mark, original.Length - start - end), .. original[^end..]];
    }

    /// <summary>The text without a byte order mark and with LF as the line end.</summary>
    private static string TextOf(byte[] content)
    {
        string text;
        // XML and JSON begin with an ASCII character, so a zero next to it shows UTF-16 also without a byte order mark.
        if (content is [not 0, 0, ..] or [0, not 0, ..])
            return LineFeeds((content[0] == 0 ? Encoding.BigEndianUnicode : Encoding.Unicode).GetString(content));
        try
        {
            using var reader = new StreamReader(new MemoryStream(content), StrictUtf8, detectEncodingFromByteOrderMarks: true);
            text = reader.ReadToEnd();
        }
        catch (DecoderFallbackException)
        {
            // Old settings files are often in the encoding of their computer. No character is lost this way.
            text = Encoding.Latin1.GetString(content);
        }
        return LineFeeds(text.TrimStart('\uFEFF'));
    }

    private static string LineFeeds(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

    /// <summary>For a file with one fact in each line. A name cannot begin a second one.</summary>
    private static string OneLine(string value) => TerminalText.Escape(value.Trim());

    private static string HashOf(byte[] content) => Convert.ToHexStringLower(SHA256.HashData(content));

    /// <summary>Other reparse points, such as files in a cloud folder, are read as normal files.</summary>
    private static bool IsLink(FileSystemInfo entry) => entry.Exists && entry.Attributes.HasFlag(FileAttributes.ReparsePoint) && entry.LinkTarget is not null;

    /// <summary>What <c>native analyze</c> puts before the name of a settings file.</summary>
    [GeneratedRegex("^[0-9a-f]{16}-(?=.)", RegexOptions.CultureInvariant)]
    private static partial Regex HashPrefix();

    [GeneratedRegex("""[\x00-\x1f<>:"/\\|?*]|[. ]+$""", RegexOptions.CultureInvariant)]
    private static partial Regex NoFileName();

    // ── Folders ──────────────────────────────────────────────────────────────

    /// <summary>Windows refuses to move a folder while another program reads a file in it, which is over in a moment.</summary>
    private static async Task MoveAsync(string from, string to, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                Directory.Move(from, to);
                return;
            }
            catch (Exception ex) when (attempt < 40 && ex is IOException or UnauthorizedAccessException)
            {
                await Task.Delay(50, ct).ConfigureAwait(false);
            }
        }
    }

    private static void Delete(string folder)
    {
        if (Directory.Exists(folder))
            Directory.Delete(folder, recursive: true);
    }

    private static void TryDelete(string folder)
    {
        try
        {
            Delete(folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // In use; the next run deletes it.
        }
    }
}
