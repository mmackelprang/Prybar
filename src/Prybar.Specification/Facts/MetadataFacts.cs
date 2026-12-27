using System.Text.RegularExpressions;
using Prybar.Core.Models;
using Prybar.Native.DotNet;

namespace Prybar.Specification.Facts;

/// <summary>Reads <c>program.txt</c> and the files in <c>libraries/</c>, in which each line states one thing about an assembly.</summary>
internal static partial class MetadataFacts
{
    internal const string AddressLimit = "The address is in the file. Whether the program uses it is not known.";
    internal const string CallLimit = "The function is declared in the file. Whether it is called is not known.";

    internal const string PdbLimit = "This is a path on the computer that built the program, not on this one. It can hint at the project and its purpose. Look at it before you share it: a folder can have the name of a person or a customer.";
    internal const string UserLimit = $"{ProgramBuild.User} stands for the name of a user, which is not given.";
    internal const string MappedLimit = "The build replaced the beginning of the path.";
    internal const string NameLimit = "The build left out the folders.";

    internal const string TemplateLimit = "This can be the default of a Visual Studio template, and need not name the product or its maker.";
    internal const string BuildLimit = "This is no proof of a Debug configuration.";

    internal const string TargetFramework = "target framework";
    internal const string PdbFile = "PDB file";
    internal const string Processor = "processor";
    internal const string Build = "build";
    internal const string Optimized = "optimized";
    internal const string NotOptimized = "not optimized";
    internal const string Product = "product";
    internal const string Company = "company";
    internal const string Copyright = "copyright";
    internal const string Description = "description";

    /// <summary>What the header of a native program asks of Windows, and its two values.</summary>
    internal const string Subsystem = "subsystem";
    internal const string Console = "console program";
    internal const string Windows = "program with windows";
    internal const string SubsystemLimit = "This is what the header asks of Windows. What the program shows is not said there.";

    /// <summary>Where a native program lies in memory. It changes with each build and says nothing about the program, so it is no fact.</summary>
    internal const string AddressRange = "address range";

    /// <summary>How many functions of a native program are in the evidence, and whether short texts are shown in them. No fact either: another engine finds others.</summary>
    internal const string Pseudocode = "pseudocode";

    /// <summary>A library that a native program needs and that is no part of Windows.</summary>
    internal const string Library = "library";

    /// <summary>What could not be read when the import tables of a native program are empty or damaged.</summary>
    internal const string Libraries = "the libraries that the program needs";

    /// <summary>A line that says what could not be read, and why.</summary>
    internal const string NotRead = "not read";

    /// <summary>What a program says about its build, in the order in which it is shown.</summary>
    internal static readonly IReadOnlyList<string> OfBuild = [Subsystem, PdbFile, Processor, Build, Product, Company, Copyright, Description];

    private static readonly Dictionary<string, (FactKind Kind, string? Limitation)> Labels = new(StringComparer.Ordinal)
    {
        [TargetFramework] = (FactKind.Metadata, null),
        ["runtime version"] = (FactKind.Metadata, null),
        ["assembly version"] = (FactKind.Metadata, null),
        ["file version"] = (FactKind.Metadata, null),
        ["reference"] = (FactKind.Reference, null),
        [Library] = (FactKind.Reference, null),
        ["native call"] = (FactKind.NativeCall, CallLimit),
        ["address"] = (FactKind.Address, AddressLimit),
    };

    static MetadataFacts()
    {
        foreach (var label in OfBuild)
            Labels[label] = (FactKind.Metadata, label == Subsystem ? SubsystemLimit : null);
    }

    public static FoundFacts Extract(EvidenceFile file, string text)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(text);
        var facts = new FactList();
        var changed = file.ChangedLines.ToHashSet();
        var isProgram = file.File == EvidenceCopies.ProgramFile;
        var owner = isProgram ? "" : file.Assembly + ": ";
        var lines = text.Split('\n');
        var limitsOfBuild = LimitsOfBuild(file, [.. lines.Where((l, i) => !changed.Contains(i + 1) && !FactList.HasMark(l)).Select(l => l.Trim())]);
        for (var number = 1; number <= lines.Length; number++)
        {
            var line = lines[number - 1].Trim();
            if (line.Length == 0)
                continue;
            var end = line.IndexOf(": ", StringComparison.Ordinal);
            if (end >= 0 && line[..end] == NotRead)
            {
                facts.Note($"{file.File}: {line}.");
                continue;
            }
            if (end >= 0 && line[..end] is AddressRange or Pseudocode)
                continue;
            if (end < 0 || !Labels.TryGetValue(line[..end], out var label))
            {
                facts.NoteLine(file, "lines of an unknown form were not read", number);
                continue;
            }
            var subject = owner + line[..end];
            var value = line[(end + 2)..];
            if (changed.Contains(number) || FactList.HasMark(line) || FactList.HasMark(owner))
            {
                facts.LeaveOut(file);
                continue;
            }

            void Add(FactKind kind, string about, string what, IReadOnlyList<string> limitations) =>
                facts.AddKnown(file, kind, about, what, number, line, EvidenceKind.Observation, limitations);

            Add(label.Kind, subject, value, label.Limitation is not null ? [label.Limitation] : line[..end] == PdbFile ? LimitsOf(value) : limitsOfBuild.GetValueOrDefault(line[..end], []));
            if (label.Kind == FactKind.Reference && PlatformNotes.For(value) is { } note)
                Add(FactKind.Platform, owner + PlatformNotes.NameOf(value), note, [PlatformNotes.SourceLimit]);
            // A library runs on the version that the program runs on.
            if (isProgram && line[..end] == TargetFramework && PlatformNotes.SupportOf(value) is var (support, limitations))
                Add(FactKind.Platform, subject, support, limitations);
        }
        return facts.ToFacts();
    }

    /// <summary>What several lines together say about one of them, for its label.</summary>
    private static Dictionary<string, IReadOnlyList<string>> LimitsOfBuild(EvidenceFile file, IReadOnlyList<string> lines)
    {
        string? ValueOf(string label) => lines.FirstOrDefault(l => l.StartsWith(label + ": ", StringComparison.Ordinal))?[(label.Length + 2)..];
        var limits = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        // An assembly that Microsoft made can have the same texts.
        if (ValueOf(Company) == "Microsoft" && ValueOf(Copyright) is { } copyright && TemplateCopyright().IsMatch(copyright))
            limits[Company] = limits[Copyright] = [TemplateLimit];
        if (ValueOf(Product) == file.Assembly)
            limits[Product] = [TemplateLimit];
        var folder = ValueOf(PdbFile)?.Split('/', '\\').SkipLast(1).LastOrDefault(f => f.Equals("Debug", StringComparison.OrdinalIgnoreCase) || f.Equals("Release", StringComparison.OrdinalIgnoreCase));
        limits[Build] = [.. ValueOf(Build) == NotOptimized ? [BuildLimit] : (string[])[], .. folder is null ? [] : (string[])[$"The path of the PDB file has a folder {folder}."]];
        return limits;
    }

    [GeneratedRegex(@"^Copyright ©\s+Microsoft\s+[0-9]{4}\z", RegexOptions.CultureInvariant)]
    private static partial Regex TemplateCopyright();

    private static List<string> LimitsOf(string path)
    {
        List<string> limits = [PdbLimit];
        if (path.Contains(ProgramBuild.User, StringComparison.Ordinal))
            limits.Add(UserLimit);
        if (MappedPath().IsMatch(path))
            limits.Add(MappedLimit);
        else if (path.IndexOfAny(['/', '\\']) < 0)
            limits.Add(NameLimit);
        return limits;
    }

    /// <summary>What a build puts in the place of the folder with the source, so that every computer makes the same file.</summary>
    [GeneratedRegex("^/_[0-9]*/", RegexOptions.CultureInvariant)]
    private static partial Regex MappedPath();
}
