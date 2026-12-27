using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using FluentAssertions;
using Prybar.Core.Models;
using Prybar.Export;
using Prybar.Native;
using Prybar.Tests.Probes;

namespace Prybar.Specification.Tests;

/// <summary>What happens to the specification of a native program when the program is another one.</summary>
public sealed partial class NativeBuildTests : IDisposable
{
    private const string Folder = "pseudocode/ValvePanel/";
    private const uint Moved = 0x1000;

    private readonly ValvePanelProject _project = new();

    public void Dispose() => _project.Dispose();

    // ── The program ──────────────────────────────────────────────────────────

    /// <summary>A function with a name that Ghidra made, or with a real one.</summary>
    private static NativeFunction Function(uint address, string body, string? name = null, string? signature = null, params string[] calls)
    {
        var shown = name ?? $"FUN_{address:x8}";
        return new()
        {
            Name = shown.Split("::")[^1], FullName = shown.Contains("::", StringComparison.Ordinal) ? shown : null, EntryAddress = $"0x{address:x8}", IsGeneratedName = name is null, Signature = signature,
            Origin = name is null ? CodeOrigin.Unknown : CodeOrigin.Own, Callees = calls, Pseudocode = $"\nvoid {shown}(int param_1)\n\n{{\n  int iVar1;\n  \n{body}\n}}\n",
        };
    }

    /// <summary>Start calls Open and Report. Behind 0x403000 lies "ready\n", and 0x403010 has the name of a pipe.</summary>
    private static NativeFunction[] Program(bool isNamed, string open = "  puts(\"opened\");", string report = "  DAT_00403100 = 0;\n  puts(\"done\");", string? start = null)
    {
        string? Name(string name) => isNamed ? "Panel::" + name : null;
        var (openName, reportName) = (Name("Open") ?? "FUN_00401100", Name("Report") ?? "FUN_00401200");
        return
        [
            Function(0x401000, start ?? $"  iVar1 = {openName}(&DAT_00403000,1);\n  if (iVar1 == 0) {{\n    goto LAB_00401080;\n  }}\n  {reportName}(iVar1);\nLAB_00401080:\n  DAT_00403100 = iVar1;", Name("Start"), calls: [openName.Split("::")[^1], reportName.Split("::")[^1]]),
            Function(0x401100, open, Name("Open")),
            Function(0x401200, report, Name("Report")),
        ];
    }

    [GeneratedRegex("(?<=_|@|0x)0040[1-9a-f][0-9a-f]{3}", RegexOptions.CultureInvariant)]
    private static partial Regex Address();

    private static string Move(string text) => Address().Replace(text, m => (uint.Parse(m.Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture) + Moved).ToString("x8", CultureInfo.InvariantCulture));

    /// <summary>The same functions at other addresses.</summary>
    private static NativeFunction[] Move(params IEnumerable<NativeFunction> functions) =>
        [.. functions.Select(f => f with { Name = Move(f.Name), EntryAddress = Move(f.EntryAddress), Callees = [.. f.Callees.Select(Move)], Pseudocode = Move(f.Pseudocode!) })];

    private static TestPe.Extras MovedTexts(string ready = "ready\n") => new() { Data = [.. new byte[Moved], .. Encoding.ASCII.GetBytes(ready.PadRight(0x10, '\0')), .. ValvePanelProject.Texts[0x10..], .. "\u0001"u8] };

    // ── The specification ────────────────────────────────────────────────────

    private async Task<AppSpec> SpecAsync() => (await _project.Store.LoadAsync())!;

    /// <summary>Reads the facts of the first build, and adds quotes with an entry on each: REQ-1 rests on F-901, and so on.</summary>
    private Task StartAsync(NativeFunction[] functions, params (string Function, string Quote)[] quotes) => StartAsync(functions, null, quotes);

    private async Task StartAsync(NativeFunction[] functions, TestPe.Extras? extras, params (string Function, string Quote)[] quotes)
    {
        _project.Write(functions, extras);
        var spec = (await _project.ReadFactsAsync()).Changes.Spec;
        var facts = quotes.Select((q, i) =>
        {
            var (function, line) = q.Function.Split(" line ") is [var name, var number] ? (name, int.Parse(number, CultureInfo.InvariantCulture)) : (q.Function, 0);
            var file = $"{Folder}{function.Replace(':', '_')}.c";
            return SpecFolder.Fact($"F-90{i + 1}", FactKind.Code, q.Quote, line > 0 ? line : SourceSamples.LineWith(_project.TextOf(file), CitedLine(q.Quote)), file) with { Subject = function, Sha256 = spec.Facts.Count > 0 ? spec.Facts[0].Sha256 : HashOfProgram() };
        }).ToList();
        await _project.Store.SaveAsync(spec with
        {
            Facts = [.. spec.Facts, .. facts],
            Entries = [.. facts.Select((f, i) => SpecFolder.Entry($"REQ-{i + 1}", EntryKind.Requirement, Certainty.FromCode, f.Id))],
        });
    }

    /// <summary>As if an earlier Prybar had written the evidence.</summary>
    private async Task ReplaceInProgramFileAsync(string text, string other)
    {
        var (file, index) = (Path.Combine(_project.Evidence, "program.txt"), Path.Combine(_project.Evidence, "index.json"));
        var before = await File.ReadAllBytesAsync(file);
        var after = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(before).Replace(text, other, StringComparison.Ordinal));
        after.Should().NotEqual(before);
        await File.WriteAllBytesAsync(file, after);
        await File.WriteAllTextAsync(index, (await File.ReadAllTextAsync(index)).Replace(ValvePanelProject.HashOf(before), ValvePanelProject.HashOf(after), StringComparison.Ordinal));
        await _project.Store.SaveAsync(await SpecAsync() with { EvidenceSha256 = ValvePanelProject.HashOf(await File.ReadAllBytesAsync(index)) });
    }

    private static string CitedLine(string quote) => quote.Split('\n')[0];

    private string HashOfProgram() => ValvePanelProject.HashOf(File.ReadAllBytes(Path.Combine(_project.Folder, NativeKnowledge.AppBinariesFolder, "ValvePanel.exe")));

    /// <summary>Reads the facts of the next build.</summary>
    private Task<FactsResult> BuildAsync(IReadOnlyList<NativeFunction> functions, TestPe.Extras? extras = null, Func<NativeBinaryInfo, NativeBinaryInfo>? change = null, bool acceptMissing = false)
    {
        _project.Write(functions, extras ?? MovedTexts(), change);
        return _project.ReadFactsAsync(acceptMissing);
    }

    private static string OpenOf(bool isNamed) => isNamed ? "Panel::Open" : "FUN_00401100";

    private static string ReportOf(bool isNamed) => isNamed ? "Panel::Report" : "FUN_00401200";

    private Task StartAsync(bool isNamed) => StartAsync(Program(isNamed),
        (isNamed ? "Panel::Start" : "FUN_00401000", $"iVar1 = {OpenOf(isNamed)}(&DAT_00403000,1);"), (OpenOf(isNamed), "puts(\"opened\");"), (ReportOf(isNamed), "DAT_00403100 = 0;"));

    private static IEnumerable<string> Reviewed(FactsResult result) => result.Review.Select(r => r.Id);

    // ── What changed ─────────────────────────────────────────────────────────

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Moved_addresses_alone_change_nothing(bool isNamed)
    {
        await StartAsync(isNamed);
        var before = await SpecAsync();

        var result = await BuildAsync(Move(Program(isNamed)));

        (result.Code.Any, result.IsNewBuild).Should().Be((false, true));
        result.LastBuild.Should().BeEquivalentTo(new { Changed = Array.Empty<string>(), Added = Array.Empty<string>(), Removed = Array.Empty<string>(), IsNotCompared = false, Limit = NativeChanges.Limit });
        result.Review.Should().BeEmpty();
        result.Changes.Gone.Should().BeEmpty();
        result.Changes.Spec.Facts.Select(f => f.Id).Should().BeEquivalentTo(before.Facts.Select(f => f.Id));
        (await SpecCheck.RunAsync(await SpecAsync(), new OwnerAnswers(), _project.Store.Folder)).Should().NotContain(p => p.Id.StartsWith("F-", StringComparison.Ordinal) && p.IsError);
    }

    [Theory]
    [InlineData(false, "unnamed function at 0x00401200")]
    [InlineData(true, "Panel::Report")]
    public async Task One_changed_function_flags_only_its_entries(bool isNamed, string name)
    {
        await StartAsync(isNamed);

        var result = await BuildAsync(Move(Program(isNamed, report: "  DAT_00403100 = 1;\n  puts(\"done\");")));

        result.Code.Changed.Should().Equal(name);
        result.LastBuild!.ChangedFunctions.Should().Equal([name], "that keeps them apart from the types of a library for .NET");
        (result.Code.Added.Count, result.Code.Removed.Count, result.Code.IsNotCompared).Should().Be((0, 0, false));
        result.Review.Should().ContainSingle().Which.Should().Match<EntryReview>(r => r.Id == "REQ-3" && r.Members.Count == 1 && r.Members[0] == name);
        result.Changes.Gone.Select(f => f.Id).Should().Equal("F-903");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Caller_of_a_changed_function_is_only_a_hint(bool isNamed)
    {
        await StartAsync(isNamed);

        var result = await BuildAsync(Move(Program(isNamed, report: "  puts(\"done\");")));

        Reviewed(result).Should().Equal("REQ-3");
        result.LastBuild!.Perhaps.Should().ContainSingle().Which.Should().Match<CallsChanged>(p => p.Id == "REQ-1" && p.Members.Count == 1 && p.Members[0] == (isNamed ? "Panel::Report" : "unnamed function at 0x00401200"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Another_text_behind_an_address_is_a_change(bool isNamed)
    {
        await StartAsync(isNamed);

        var result = await BuildAsync(Move(Program(isNamed)), MovedTexts("wait\n"));

        Reviewed(result).Should().Equal("REQ-1");
        result.Changes.Gone.Select(f => f.Id).Should().Contain("F-901").And.NotContain(["F-902", "F-903"]);
    }

    [Theory]
    [InlineData("Y", "N", true)]
    [InlineData("Y", "", true)]
    [InlineData("Y", "Y", false)]
    [InlineData("?", "Y", true)]
    [InlineData(null, "Y", false)] // An earlier Prybar did not write it.
    public async Task Another_short_text_behind_an_address_is_a_change(string? before, string after, bool isChanged)
    {
        TestPe.Extras With(int moved, string text) => new() { IsDataReadOnly = before is not (null or "?") || moved > 0, Data = [.. new byte[moved], .. ValvePanelProject.Texts, .. new byte[0x200 - ValvePanelProject.Texts.Length], .. Encoding.ASCII.GetBytes(text), 0, 0, 0, 0] };
        var program = Program(isNamed: false, open: "  SetKey(&DAT_00403200);\n  puts(\"opened\");");
        var comment = before is null or "?" ? "" : " // DAT_00403200 can be the text \"Y\"";
        await StartAsync(program, With(0, before ?? "Y"), ("FUN_00401100", "SetKey(&DAT_00403200);" + comment), ("FUN_00401100", "puts(\"opened\");"), ("FUN_00401200", "DAT_00403100 = 0;"));
        if (before is null)
            await ReplaceInProgramFileAsync(", with short texts", "");

        var result = await BuildAsync(Move(program), With((int)Moved, after));

        result.Code.Changed.Should().Equal(isChanged ? ["unnamed function at 0x00401100"] : []);
        Reviewed(result).Should().Equal(isChanged ? ["REQ-1", "REQ-2"] : []);
        result.Changes.Gone.Select(f => f.Id).Should().Equal(isChanged ? ["F-901"] : []);
        if (!isChanged)
            result.Changes.Spec.Facts.Single(f => f.Id == "F-901").Quote.Should().Be("SetKey(&DAT_00404200); // DAT_00404200 can be the text \"Y\"");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Another_function_at_the_place_of_a_call_is_a_change(bool isNamed)
    {
        await StartAsync(isNamed);
        var (open, report) = (OpenOf(isNamed), ReportOf(isNamed));

        // Open is still there and did not change, but it is not called here any more.
        var start = Program(isNamed)[0].Pseudocode!.Replace($"iVar1 = {open}(", $"iVar1 = {report}(", StringComparison.Ordinal);
        var result = await BuildAsync(Move([Program(isNamed)[0] with { Pseudocode = start }, .. Program(isNamed)[1..]]));

        Reviewed(result).Should().Equal("REQ-1");
        result.Changes.Gone.Select(f => f.Id).Should().Equal("F-901");
    }

    [Fact]
    public async Task Another_variable_is_a_change_when_other_functions_show_which_one_it_was()
    {
        NativeFunction[] Build(string variable) => [Function(0x401000, $"  Log({variable},1);"), Function(0x401100, "  DAT_00403100 = 5;", "Reset"), Function(0x401200, "  Set(DAT_00403100);", "Fill"), Function(0x401300, "  Get(DAT_00403104);", "Read")];
        await StartAsync(Build("DAT_00403100"), ("FUN_00401000", "Log(DAT_00403100,1);"), ("Reset", "DAT_00403100 = 5;"));

        var result = await BuildAsync(Move(Build("DAT_00403104")));

        Reviewed(result).Should().Equal("REQ-1");
        result.Changes.Gone.Select(f => f.Id).Should().Equal("F-901");
    }

    [Theory]
    [InlineData("Sleep(5000);", "Sleep(6000);", true)]
    [InlineData("Sleep(4300000);", "Sleep(4300001);", true)] // Both engines write addresses with hexadecimal digits.
    [InlineData("Sleep(0x401);", "Sleep(0x402);", true)]
    [InlineData("Get(0x00403000);", "Get(0x00404000);", false)]
    [InlineData("Get(0x00402800);", "Get(0x00403800);", true)] // No other function uses it, so it can be a color.
    [InlineData("Paint(0x404040);", "Paint(0x424242);", true)]
    [InlineData("Paint(0x404040);", "Paint(0x404040);", false)]
    [InlineData("iVar1 = *(int *)0x00402800;", "iVar1 = *(int *)0x00403800;", false)] // The code reads what is there, so it is an address.
    [InlineData("*(uint *)(0x00402800 + param_1) = 1;", "*(uint *)(0x00403800 + param_1) = 1;", false)]
    [InlineData("iVar1 = *(int *)((param_1 + 1) * 4 + 0x00402800);", "iVar1 = *(int *)((param_1 + 1) * 4 + 0x00403800);", false)]
    [InlineData("(*(code *)0x00402800)(1);", "(*(code *)0x00403800)(1);", false)]
    [InlineData("(**(code **)0x00402800)(1);", "(**(code **)0x00403800)(1);", false)]
    [InlineData("Show((char *)0x00402800);", "Show((char *)0x00403800);", false)]
    [InlineData("iVar1 = *(int *)0x00402800;", "iVar1 = *(int *)0x00900000;", true)] // Not in the program.
    [InlineData("iVar1 = *(int *)0x00402800;", "iVar1 = *(uint *)0x00403800;", true)]
    [InlineData("*(uint *)(param_1 + 8) = 0x00404040;", "*(uint *)(param_1 + 8) = 0x00424242;", true)]
    [InlineData("*(uint *)(param_1 * 0x00404040) = 1;", "*(uint *)(param_1 * 0x00424242) = 1;", true)]
    [InlineData("iVar1 = *(int *)(Find(0x00404040) + 4);", "iVar1 = *(int *)(Find(0x00424242) + 4);", true)]
    [InlineData("iVar1 = *(int *)param_1 + 0x00404040;", "iVar1 = *(int *)param_1 + 0x00424242;", true)]
    [InlineData("iVar1 = param_1 == 0x00404040;", "iVar1 = param_1 == 0x00424242;", true)]
    [InlineData("Paint((uint)0x00404040);", "Paint((uint)0x00424242);", true)]
    [InlineData("Get(0x00400000);", "Get(0x00400000);", false)]
    [InlineData("goto switchD_00401a2b_caseD_4;", "goto switchD_00402a2b_caseD_4;", false)]
    [InlineData("goto switchD_00401a2b_caseD_4;", "goto switchD_00402a2b_caseD_5;", true)]
    [InlineData("goto switchD_00401a2b::caseD_4;", "goto switchD_00402a2b::caseD_4;", false)]
    [InlineData("uRam00402000 = 1;", "uRam00403000 = 1;", false)]
    [InlineData("Panel_500000(1);", "Panel_600000(1);", true)]
    [InlineData("local_00402000 = 1;", "local_00403000 = 1;", true)]
    [InlineData("Get(&PTR_LAB_00402000);", "Get(&PTR_LAB_00403000);", false)]
    [InlineData("Get(&PTR_s_Stack_is_full_00402000);", "Get(&PTR_s_Stack_is_full_00403000);", false)]
    [InlineData("auStackX_00402000 = 1;", "auStackX_00403000 = 1;", true)]
    [InlineData("Get(1); /* at 0x402000 */", "Get(1); /* at 0x403000, inferred */", false)]
    public async Task Only_what_can_be_an_address_loses_its_number(string before, string after, bool isChanged)
    {
        await StartAsync([Function(0x401000, $"  {before}", "Start")], ("Start", before));

        var result = await BuildAsync([Function(0x402000, $"  {after}", "Start")]);

        result.Code.Changed.Should().Equal(isChanged ? ["Start"] : []);
        (result.Changes.Spec.Facts.SingleOrDefault(f => f.Id == "F-901")?.Quote).Should().Be(isChanged ? null : after);
    }

    [Fact]
    public async Task Address_in_a_number_is_a_change_when_other_functions_show_which_one_it_was()
    {
        static NativeFunction[] Build(string variable) => [Function(0x401000, $"  Log(*(int *)0x{variable});"), Function(0x401100, "  DAT_00403100 = 5;", "Reset"), Function(0x401200, "  Set(DAT_00403100);", "Fill"), Function(0x401300, "  Get(DAT_00403104);", "Read")];
        await StartAsync(Build("00403100"), ("FUN_00401000", "Log(*(int *)0x00403100);"));

        var result = await BuildAsync(Move(Build("00403104")));

        Reviewed(result).Should().Equal("REQ-1");
        result.Changes.Gone.Select(f => f.Id).Should().Equal("F-901");
    }

    [Fact]
    public async Task Number_is_an_address_when_another_function_leads_from_the_same_one_to_the_same_one()
    {
        await StartAsync([Function(0x401000, "  Get(0x403800);", "Start"), Function(0x401100, "  DAT_00403800 = 1;", "Stop")], ("Start", "Get(0x403800);"));

        var result = await BuildAsync([Function(0x402000, "  Get(0x404800);", "Start"), Function(0x402100, "  DAT_00404800 = 1;", "Stop")]);

        result.Code.Any.Should().BeFalse();
        result.Changes.Spec.Facts.Single(f => f.Id == "F-901").Quote.Should().Be("Get(0x404800);");
    }

    [Fact]
    public async Task Number_that_leads_into_a_function_moves_with_it()
    {
        static NativeFunction[] Build(uint at, string into) => [Function(at, $"  Handler({into});", "Start"), Function(at + 0x100, "  Log(1);", "Stop"), Function(at + 0x200, "  Log(2);", "Close")];
        await StartAsync(Build(0x401000, "0x401123"), ("Start", "Handler(0x401123);"));

        (await BuildAsync(Build(0x402000, "0x402123"))).Changes.Spec.Facts.Should().Contain(f => f.Id == "F-901" && f.Quote == "Handler(0x402123);");
        (await BuildAsync(Build(0x401000, "0x401125"), MovedTexts("wait\n"))).Code.Changed.Should().Equal("Start");
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("  FUN_00401200(5);\n", false)] // It calls both, so its order can have changed.
    public async Task One_caller_is_enough_for_the_last_one_of_several_functions_with_the_same_code(string more, bool isSame)
    {
        NativeFunction[] functions =
        [
            Function(0x401000, "  FUN_00401200(1);", "Open"), Function(0x401040, "  FUN_00401200(2);", "Close"), Function(0x401080, $"{more}  FUN_00401300(3);", "Stop"),
            Function(0x401200, "  DAT_00403100 = param_1;"), Function(0x401300, "  DAT_00403104 = param_1;"),
        ];
        await StartAsync(functions, ("FUN_00401200", "DAT_00403100 = param_1;"), ("FUN_00401300", "DAT_00403104 = param_1;"));

        var result = await BuildAsync(Move(functions));

        result.Code.Any.Should().BeFalse();
        result.Changes.Gone.Select(f => f.Id).Should().Equal(isSame ? [] : ["F-902"]);
    }

    [Theory]
    [InlineData(0x401200, 0x401100, true)] // The linker changed their places, and the number is the same: it is another function now.
    [InlineData(0x401100, 0x401200, false)]
    public async Task Same_number_leads_to_another_function_when_another_one_is_there(int open, int close, bool isChanged)
    {
        static NativeFunction[] Build(int open, int close) => [Function(0x401000, "  Register(0x00401100);", "Start"), Function((uint)open, "  Log(1);", "Open"), Function((uint)close, "  Log(2);", "Close")];
        await StartAsync(Build(0x401100, 0x401200), ("Start", "Register(0x00401100);"));

        var result = await BuildAsync(Build(open, close));

        result.Code.Changed.Should().Equal(isChanged ? ["Start"] : []);
        result.Changes.Gone.Select(f => f.Id).Should().Equal(isChanged ? ["F-901"] : []);
    }

    [Fact]
    public async Task Changed_number_in_functions_with_the_same_code_is_a_change()
    {
        static NativeFunction[] Build(uint at, string second) => [Function(at, "  Paint(0x404040);"), Function(at + 0x100, $"  Paint({second});")];
        await StartAsync(Build(0x401000, "0x404140"), ("FUN_00401100", "Paint(0x404140);"));

        (await BuildAsync(Build(0x402000, "0x404240"))).Code.Changed.Should().Equal("unnamed function at 0x00401100");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Without_the_earlier_range_the_one_of_the_new_build_is_used(bool isDeleted)
    {
        // In the new build the first function has the number that the second one had.
        NativeFunction[] functions = [.. Program(false), Function(0x401300, "  Set(0x00402800);"), Function(0x401400, "  Set(0x00403800);")];
        await StartAsync(functions, ("FUN_00401400", "Set(0x00403800);"), (OpenOf(false), "puts(\"opened\");"));
        var file = Path.Combine(_project.Evidence, "program.txt");
        if (isDeleted)
            File.Delete(file);
        else
            await File.AppendAllTextAsync(file, "x\n");

        var result = await BuildAsync(Move(functions));

        result.Changes.Gone.Select(f => f.Id).Should().Equal("F-901");
        result.Code.Changed.Should().NotContain(["unnamed function at 0x00401000", "unnamed function at 0x00401100", "unnamed function at 0x00401200"]);
        result.Code.IsNotCompared.Should().BeTrue();
    }

    [Fact]
    public async Task Without_the_program_file_names_from_an_address_still_lose_it()
    {
        _project.Write(Program(false));
        File.Delete(Path.Combine(_project.Folder, NativeKnowledge.AppBinariesFolder, "ValvePanel.exe"));
        await _project.ReadFactsAsync();
        _project.TextOf("program.txt").Should().NotContain("address range");

        _project.Write(Move(Program(false)), MovedTexts());
        File.Delete(Path.Combine(_project.Folder, NativeKnowledge.AppBinariesFolder, "ValvePanel.exe"));

        (await _project.ReadFactsAsync()).Code.Any.Should().BeFalse();
    }

    [Fact]
    public async Task Text_that_zword_cut_is_compared_as_a_whole()
    {
        static NativeFunction[] Build(string address) => [Function(0x401000, $"  Send(\"rea...\" /* {address}, truncated, 6 bytes */);", "Start")];
        await StartAsync(Build("0x403000"), ("Start", "Send(\"rea...\" /* 0x403000, truncated, 6 bytes */);"));

        (await BuildAsync(Build("0x404000"))).Code.Any.Should().BeFalse();
        (await BuildAsync(Build("0x404000"), MovedTexts("reads\n"))).Code.Changed.Should().Equal("Start");
    }

    [Fact]
    public async Task New_and_missing_functions_are_named()
    {
        await StartAsync([.. Program(true), Function(0x401400, "  Log(4);")], ("Panel::Report", "DAT_00403100 = 0;"));

        // Report has other parameters now.
        var result = await BuildAsync([.. Move(Program(true)[..2]), Function(0x402200, "  Log(2);", "Panel::Close"), Function(0x402500, "  Log(4);"), Function(0x402600, "  Log(6);"), Function(0x402700, "  Log(7);")]);

        result.Code.Changed.Should().BeEmpty();
        result.Code.Added.Should().Equal("Panel::Close", "unnamed function at 0x00402600", "unnamed function at 0x00402700");
        result.Code.Removed.Should().Equal("Panel::Report");
        Reviewed(result).Should().Equal("REQ-1");
    }

    [Fact]
    public async Task Functions_with_one_name_are_told_apart_by_their_signature()
    {
        NativeFunction Set(uint address, string type, string body) => Function(address, body, "Panel::Set", $"void Panel::Set({type} param_1)");
        await StartAsync([Set(0x401000, "int", "  Log(1);"), Set(0x401100, "char *", "  Log(2);")], ("Panel::Set", "Log(1);"));

        (await BuildAsync([Set(0x402000, "char *", "  Log(3);"), Set(0x402100, "int", "  Log(1);")])).Code.Changed.Should().Equal("void Panel::Set(char * param_1)");
        var result = await BuildAsync([Set(0x402000, "char *", "  Log(3);"), Set(0x402100, "long", "  Log(1);")], MovedTexts("wait\n"));
        result.Code.Added.Should().Equal("void Panel::Set(long param_1)");
        result.Code.Removed.Should().Equal("void Panel::Set(int param_1)");
    }

    [Fact]
    public async Task When_nobody_can_tell_which_functions_are_new_only_their_number_is_given()
    {
        await StartAsync([Function(0x401000, "  Log(1);")], ("FUN_00401000", "Log(1);"));

        var result = await BuildAsync([Function(0x402000, "  Log(2);"), Function(0x402100, "  Log(3);"), Function(0x402200, "  Log(4);")]);

        result.Code.Changed.Should().Equal("unnamed function at 0x00401000");
        result.Code.Added.Should().Equal("at least 2 unnamed functions");
    }

    [Fact]
    public async Task Another_engine_is_not_compared_and_says_so()
    {
        await StartAsync(true);

        var result = await BuildAsync(Move(Program(true)), change: b => b with { Providers = ["strings", "zword"] }, acceptMissing: true);

        (result.Code.IsNotCompared, result.Code.IsOtherEngine, result.LastBuild!.IsNotCompared, result.LastBuild.IsOtherEngine).Should().Be((true, true, true, true));
        (result.Code.Changed.Count, result.Code.Added.Count, result.Code.Removed.Count).Should().Be((0, 0, 0));
        Reviewed(result).Should().Equal("REQ-1", "REQ-2", "REQ-3");
        result.Review.Should().OnlyContain(r => r.Members.Count == 0);
        (await SpecCheck.RunAsync(await SpecAsync(), new OwnerAnswers(), _project.Store.Folder)).Should().Contain(p => p.Id == "REQ-2" && p.Message.Contains("The program changed, and another engine wrote its pseudocode, so it could not be compared.", StringComparison.Ordinal));
        // What needs no address is still found, and an address of the other engine is not trusted.
        result.Changes.Spec.Facts.Select(f => f.Id).Should().Contain("F-902").And.NotContain("F-901");
    }

    [Fact]
    public async Task Same_program_with_another_engine_did_not_change()
    {
        await StartAsync(true);
        _project.Write(Program(true), change: b => b with { Providers = ["strings", "zword"] });

        var result = await _project.ReadFactsAsync();

        (result.IsNewBuild, result.Code.Any).Should().Be((false, false));
    }

    [Fact]
    public async Task Earlier_copy_that_was_changed_is_not_compared()
    {
        await StartAsync(true);
        await File.AppendAllTextAsync(Path.Combine(_project.Evidence, Folder, "Panel__Open.c"), "// by hand\n");

        var result = await BuildAsync(Move(Program(true)));

        (result.Code.IsNotCompared, result.Code.IsOtherEngine).Should().Be((true, false));
        result.Review.Should().ContainSingle().Which.Should().Match<EntryReview>(r => r.Id == "REQ-2" && r.Members.Count == 0);
        result.Code.Added.Should().BeEmpty("what is only missing in the earlier copies would look new");
    }

    [Fact]
    public async Task Fact_on_several_functions_is_about_all_of_them()
    {
        NativeFunction[] Build(string second) => [Function(0x401000, "  puts(\"busy\");\n  Log(1);"), Function(0x401100, $"  iVar1 = puts(\"busy\");\n  {second}"), Function(0x401200, "  Log(3);\n  Log(\"idle\");")];
        await StartAsync(Build("Log(2);"), ("FUN_00401200", "Log(3);"));
        var spec = await SpecAsync();
        var busy = spec.Facts.Single(f => f.Kind == FactKind.Message);
        busy.File.Should().EndWith("FUN_00401000.c");
        await _project.Store.SaveAsync(spec with { Entries = [.. spec.Entries, SpecFolder.Entry("REQ-2", EntryKind.Requirement, Certainty.FromCode, busy.Id)] });

        var result = await BuildAsync(Move(Build("Log(5);")));

        result.Review.Should().ContainSingle().Which.Should().Match<EntryReview>(r => r.Id == "REQ-2" && r.Members.Count == 1 && r.Members[0] == "unnamed function at 0x00401100");
        result.Changes.Gone.Should().BeEmpty();
    }

    [Fact]
    public async Task Function_that_is_not_copied_any_more_is_not_said_to_be_gone()
    {
        await StartAsync(true);
        NativeFunction[] now = [.. Move(Program(true))];

        var result = await BuildAsync([now[0], now[1] with { Origin = CodeOrigin.Library }, now[2]]);
        result.Code.Removed.Should().Equal("Panel::Open (not copied, because it is library code now)");
        Reviewed(result).Should().Equal("REQ-2");

        result = await BuildAsync(Move(now), MovedTexts("wait\n"));
        result.Code.Added.Should().Equal("Panel::Open (not copied, because it is library code before)");
    }

    [Fact]
    public async Task Library_that_is_gone_is_named_without_its_functions()
    {
        _project.Write(Program(true), library: Program(false));
        await _project.ReadFactsAsync();

        var result = await BuildAsync(Move(Program(true)));

        result.Code.Removed.Should().Equal("all functions of ValveIo");
        result.Code.Changed.Should().BeEmpty();
    }

    // ── Functions that look the same ─────────────────────────────────────────

    /// <summary>Two callers with a name of their own for each of two functions with the same code, in this order or the other one.</summary>
    private static NativeFunction[] Twins(uint first, uint second, string firstBody = "  return Check(7);", string secondBody = "  return Check(7);", bool hasCallers = true) =>
    [
        .. hasCallers ? (NativeFunction[])
        [
            Function(0x401000, $"  FUN_{first:x8}(1);", "Open"), Function(0x401080, $"  FUN_{first:x8}(3);", "OpenAll"),
            Function(0x401100, $"  FUN_{second:x8}(2);", "Close"), Function(0x401180, $"  FUN_{second:x8}(4);", "CloseAll"),
        ] : [],
        .. ((uint Address, string Body)[])[(first, firstBody), (second, secondBody)] is var twins ? twins.OrderBy(t => t.Address).Select(t => Function(t.Address, t.Body)) : [],
    ];

    [Theory]
    [InlineData(0x401200, 0x401300)]
    [InlineData(0x401300, 0x401200)]
    public async Task Callers_tell_functions_with_the_same_code_apart(uint first, uint second)
    {
        await StartAsync(Twins(0x401200, 0x401300), ("FUN_00401200", "return Check(7);"), ("FUN_00401300", "return Check(7);"));

        var result = await BuildAsync(Move(Twins(first, second)));

        result.Code.Any.Should().BeFalse();
        result.Changes.Spec.Facts.Single(f => f.Id == "F-901").Subject.Should().Be($"FUN_{first + Moved:x8}");
        result.Changes.Spec.Facts.Single(f => f.Id == "F-902").Subject.Should().Be($"FUN_{second + Moved:x8}");
    }

    /// <summary>Two setters with the same code, each with one caller.</summary>
    private static NativeFunction[] Setters(uint first, uint second, string more = "") =>
    [
        Function(0x401000, $"  FUN_{first:x8}(1);\n  Log(1);\n  Log(\"one\");"), Function(0x401100, $"  FUN_{second:x8}(1);\n  Log(\"two\");{more}"),
        Function(0x401200, "  DAT_00403100 = param_1;"), Function(0x401300, "  DAT_00403104 = param_1;"),
    ];

    [Fact]
    public async Task One_caller_is_no_proof_for_one_of_two_functions_with_the_same_code()
    {
        await StartAsync(Setters(0x401200, 0x401300), ("FUN_00401000", "FUN_00401200(1);"), ("FUN_00401000", "Log(1);"), ("FUN_00401200", "DAT_00403100 = param_1;"));

        // The two callers changed what they set. It looks the same as when the linker changed the places.
        var result = await BuildAsync(Move(Setters(0x401300, 0x401200)));

        result.Changes.Gone.Select(f => f.Id).Should().Equal("F-901", "F-903");
        result.Code.Changed.Should().BeEmpty();
        result.Review.Should().BeEmpty("it is only a hint");
        result.LastBuild!.Unsure.Should().BeEquivalentTo([new UnsureCall("unnamed function at 0x00401000", ["REQ-1", "REQ-2"]), new UnsureCall("unnamed function at 0x00401100", [])]);

        // Somebody looked at the first entry. The third one rests on a fact that is gone.
        await _project.Store.SaveAsync(await SpecAsync() with { Entries = [.. (await SpecAsync()).Entries.Where(e => e.Id != "REQ-3")] });
        var file = Path.Combine(_project.Folder, "draft.json");
        await File.WriteAllTextAsync(file, System.Text.Json.JsonSerializer.Serialize(new { entries = (await SpecAsync()).Entries.Where(e => e.Id == "REQ-1").Select(e => e with { BasedOn = ["F-902"] }) }, NativeBinaryAnalyzer.JsonOptions));
        (await DraftRun.ApplyAsync(_project.Folder, file, new TrafficRedactor([]), TimeSpan.Zero, isUpdate: true)).Problems.Should().BeEmpty();
        (await SpecAsync()).LastBuild!.Unsure![0].Entries.Should().Equal("REQ-2");
    }

    [Fact]
    public async Task Call_of_the_other_one_of_two_functions_with_the_same_code_is_a_change()
    {
        await StartAsync(Setters(0x401200, 0x401300), ("FUN_00401000", "FUN_00401200(1);"));

        // Both lead to the second one now, so one of them is another call.
        var result = await BuildAsync(Move(Setters(0x401300, 0x401300)));

        result.Code.Changed.Should().Equal("unnamed function at 0x00401000", "unnamed function at 0x00401100");
        result.Changes.Gone.Select(f => f.Id).Should().Equal("F-901");
    }

    [Fact]
    public async Task Data_that_two_functions_agree_on_shows_that_a_call_leads_to_another_function()
    {
        NativeFunction[] Build(uint first, uint second) => [.. Setters(first, second), Function(0x401400, "  Show(DAT_00403100);", "Show1"), Function(0x401500, "  Hide(DAT_00403100);", "Hide1"), Function(0x401600, "  Show(DAT_00403104);", "Show2"), Function(0x401700, "  Hide(DAT_00403104);", "Hide2")];
        await StartAsync(Build(0x401200, 0x401300), ("FUN_00401000", "FUN_00401200(1);"), ("FUN_00401200", "DAT_00403100 = param_1;"));

        var result = await BuildAsync(Move(Build(0x401300, 0x401200)));

        result.Code.Changed.Should().Equal("unnamed function at 0x00401000", "unnamed function at 0x00401100");
        result.Changes.Gone.Select(f => f.Id).Should().Equal(["F-901", "F-902"], "other functions use the data too, so it does not show which function this is");
    }

    [Fact]
    public async Task Functions_with_the_same_code_are_not_paired_against_the_data_that_they_use()
    {
        static NativeFunction[] Build(string first, string second) =>
        [
            Function(0x401000, "  FUN_00401200(1);", "A1"), Function(0x401040, "  FUN_00401200(1);", "A2"), Function(0x401080, "  FUN_00401300(1);", "B1"), Function(0x4010c0, "  FUN_00401300(1);", "B2"),
            Function(0x401200, $"  {first} = param_1;"), Function(0x401300, $"  {second} = param_1;"),
            Function(0x401400, "  Show(DAT_00403100);", "Show1"), Function(0x401500, "  Hide(DAT_00403100);", "Hide1"), Function(0x401600, "  Show(DAT_00403104);", "Show2"), Function(0x401700, "  Hide(DAT_00403104);", "Hide2"),
        ];
        await StartAsync(Build("DAT_00403100", "DAT_00403104"), ("FUN_00401200", "DAT_00403100 = param_1;"));

        var result = await BuildAsync(Move(Build("DAT_00403104", "DAT_00403100")));

        result.Code.Changed.Should().Contain(["unnamed function at 0x00401200", "unnamed function at 0x00401300"]);
        result.Changes.Gone.Select(f => f.Id).Should().Equal("F-901");
    }

    /// <summary>A setter that two functions call, and another one with one caller; or a third one with the same code that came for it, with a caller of its own.</summary>
    private static NativeFunction[] Replaced(bool isReplaced, bool hasTwin) =>
    [
        .. hasTwin ? (NativeFunction[])[Function(0x401000, "  FUN_00401200(1);", "Open"), Function(0x401080, "  FUN_00401200(2);", "Close"), Function(0x401200, "  DAT_00403100 = param_1;")] : [],
        isReplaced ? Function(0x401100, "  Sleep(1);\n  FUN_00401300(3);\n  Log(3);\n  Beep(3,3);") : Function(0x401100, "  FUN_00401300(3);\n  Log(2);"),
        Function(0x401300, isReplaced ? "  DAT_00403800 = param_1;" : "  DAT_00403104 = param_1;"),
    ];

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Setter_that_was_replaced_is_not_the_new_one_with_the_same_code(bool hasTwin)
    {
        await StartAsync(Replaced(false, hasTwin), ("FUN_00401300", "DAT_00403104 = param_1;"), ("FUN_00401300", "void FUN_00401300(int param_1)"));

        var result = await BuildAsync(Move(Replaced(true, hasTwin)));

        result.Changes.Gone.Select(f => f.Id).Should().Equal("F-901", "F-902");
        result.LastBuild!.Uncertain.Should().BeEquivalentTo([new UnsureCall("unnamed function at 0x00401300", ["REQ-1", "REQ-2"])]);
        result.Code.Changed.Should().Equal("unnamed function at 0x00401100");
    }

    [Fact]
    public async Task Last_one_of_several_functions_with_the_same_code_needs_a_reason_of_its_own()
    {
        // All of them use the lock, so that it is the same one says nothing about the last one.
        static NativeFunction[] Build(string last) =>
        [
            Function(0x401000, "  FUN_00401200(1);", "Open"), Function(0x401080, "  FUN_00401200(2);", "Close"), Function(0x4010c0, "  Show(DAT_00403200);", "Show"),
            Function(0x401200, "  Lock(DAT_00403200);\n  DAT_00403100 = param_1;"), Function(0x401300, $"  Lock(DAT_00403200);\n  {last} = param_1;"),
        ];
        await StartAsync(Build("DAT_00403104"), ("FUN_00401200", "DAT_00403100 = param_1;"), ("FUN_00401300", "DAT_00403104 = param_1;"));

        var result = await BuildAsync(Move(Build("DAT_00403800")));

        result.Changes.Gone.Select(f => f.Id).Should().Equal("F-902");
        result.LastBuild!.Uncertain!.Select(u => u.Function).Should().Equal("unnamed function at 0x00401300");
    }

    [Theory]
    [InlineData("DAT_00403104 = param_1;", "", false)]
    [InlineData("DAT_00403104 = param_1;", "FUN_00401300(3);", true)] // Something that is still there calls it,
    [InlineData("DAT_00403104 = param_1;", "Show(DAT_00403104);", false)] // What another function uses too is no reason.
    [InlineData("FUN_00401500(param_1);", "", true)] // It alone calls something that is still there,
    [InlineData("FUN_00401500(param_1);", "FUN_00401500(1);", false)]
    [InlineData("FUN_00401500(param_1);", "Register(0x00401500);", false)]
    [InlineData("Log(\"ready\");", "", true)] // or has a text that no other one has.
    [InlineData("Log(\"ready\");", "Show(\"ready\");", false)]
    [InlineData("puts(&DAT_00403000);", "", true)]
    [InlineData("puts(&DAT_00403000);", "Show(L\"ready\\n\");", false)]
    public async Task Short_unnamed_function_is_the_same_one_when_something_supports_it(string body, string other, bool isSame)
    {
        NativeFunction[] functions = [Function(0x401000, $"  Log(\"start\");\n  {other}"), Function(0x401300, $"  {body}\n  DAT_00403800 = 1;"), Function(0x401500, "  Log(\"helper\");")];
        await StartAsync(functions, ("FUN_00401300", body));

        var result = await BuildAsync(Move(functions));

        result.Changes.Gone.Select(f => f.Id).Should().Equal(isSame ? [] : ["F-901"]);
        (result.LastBuild!.Uncertain is null).Should().Be(isSame);
        result.Code.Any.Should().BeFalse();
    }

    [Theory]
    [InlineData("FUN_00401500(param_1);", "FUN_00401500(1);", true)]
    [InlineData("FUN_00401500(param_1);", "FUN_00401500(1);", false)]
    [InlineData("Log(\"ready\");", "Show(\"ready\");", true)]
    [InlineData("Log(\"ready\");", "Show(\"ready\");", false)]
    public async Task What_another_function_uses_in_one_of_the_builds_is_no_reason(string body, string other, bool isInEarlierBuild)
    {
        NativeFunction[] Build(string more) => [Function(0x401000, $"  Log(\"start\");\n  {more}"), Function(0x401300, $"  {body}\n  DAT_00403800 = 1;"), Function(0x401500, "  Log(\"helper\");")];
        await StartAsync(Build(isInEarlierBuild ? other : ""), ("FUN_00401300", body));

        (await BuildAsync(Move(Build(isInEarlierBuild ? "" : other)))).Changes.Gone.Select(f => f.Id).Should().Equal("F-901");
    }

    [Fact]
    public async Task Function_that_the_evidence_does_not_have_can_call_the_helper_too()
    {
        NativeFunction[] functions = [Function(0x401300, "  FUN_00401500(param_1);\n  DAT_00403800 = 1;"), Function(0x401500, "  Log(\"helper\");") with { Callers = ["FUN_00401300", "FUN_00401900"] }];
        await StartAsync(functions, ("FUN_00401300", "FUN_00401500(param_1);"));

        (await BuildAsync(Move(functions))).Changes.Gone.Select(f => f.Id).Should().Equal("F-901");
    }

    [Theory]
    [InlineData("Log(param_1 + 1);", "", true)] // Nothing in it is an address.
    [InlineData("goto LAB_00401310;", "", true)] // Only one in itself.
    [InlineData("FUN_00401500(param_1);", "FUN_00401500(1);", true)] // Another one calls the helper too, but nothing else is in the code.
    [InlineData("DAT_00403104 = param_1;", "Show(DAT_00403104);", false)] // This one can use other data now.
    [InlineData("DAT_00403104 = param_1;", "Show(DAT_00403104);\n  FUN_00401600(1);", true)] // Two agree.
    [InlineData("FUN_00401500(DAT_00403800);", "FUN_00401500(1);", false)]
    public async Task Short_function_does_the_same_when_every_address_in_it_is_known(string body, string other, bool isSame)
    {
        ArgumentNullException.ThrowIfNull(other);
        NativeFunction[] functions = [Function(0x401000, $"  {other}", "Start"), Function(0x401300, $"  {body}"), Function(0x401500, "  Log(\"helper\");"), Function(0x401600, "  Log(\"show\");\n  Show(DAT_00403104);")];
        if (!other.Contains("401600", StringComparison.Ordinal))
            functions = functions[..^1];
        await StartAsync(functions, ("FUN_00401300", body));

        var result = await BuildAsync(Move(functions));

        result.Changes.Gone.Select(f => f.Id).Should().Equal(isSame ? [] : ["F-901"]);
        (result.LastBuild!.Uncertain is null).Should().Be(isSame);
    }

    [Theory]
    [InlineData("  FUN_00401400(1);", "  FUN_00401300(2);")]
    [InlineData("  DAT_00403104 = param_1;", "  Show(DAT_00403104);")]
    [InlineData("  FUN_00401400(DAT_00403104);", "  FUN_00401300(2,DAT_00403104);")]
    public async Task Two_functions_do_not_support_each_other(string first, string second)
    {
        NativeFunction[] functions = [Function(0x401300, first), Function(0x401400, second)];
        await StartAsync(functions, ("FUN_00401300", "void FUN_00401300(int param_1)"), ("FUN_00401400", "void FUN_00401400(int param_1)"));

        var result = await BuildAsync(Move(functions));

        result.Changes.Gone.Select(f => f.Id).Should().Equal("F-901", "F-902");
        result.LastBuild!.Uncertain.Should().HaveCount(2);
    }

    [Theory]
    [InlineData("Log(param_1 + 1);", null, true)]
    [InlineData("Log(param_1 + 1);", "partial", false)]
    [InlineData("Open(\"Server=.;User Id=sa;Password=hunter2-Correct\");", null, false)] // Another password looks the same.
    public async Task Code_that_is_not_all_there_can_do_something_else_now(string body, string? status, bool isSame)
    {
        // The second function is why the text is no reason.
        NativeFunction[] functions = [Function(0x401300, $"  {body}") with { Status = status }, Function(0x401400, $"  {body}\n  Close();", "Start")];
        await StartAsync(functions, ("FUN_00401300", "void FUN_00401300(int param_1)"));

        (await BuildAsync(Move(functions))).Changes.Gone.Select(f => f.Id).Should().Equal(isSame ? [] : ["F-901"]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Last_one_of_several_functions_does_the_same_when_every_address_in_it_is_known(bool hasCallers)
    {
        NativeFunction[] functions =
        [
            .. hasCallers ? (NativeFunction[])[Function(0x401000, "  FUN_00401200(1);", "Open"), Function(0x401040, "  FUN_00401200(2);", "Close")] : [],
            Function(0x401080, "  Show(DAT_00403100);", "Show1"), Function(0x4010c0, "  Hide(DAT_00403100);", "Hide1"), Function(0x401100, "  Show(DAT_00403104);", "Show2"), Function(0x401140, "  Hide(DAT_00403104);", "Hide2"),
            Function(0x401200, "  DAT_00403100 = param_1;"), Function(0x401300, "  DAT_00403104 = param_1;"),
        ];
        await StartAsync(functions, ("FUN_00401300", "DAT_00403104 = param_1;"));

        (await BuildAsync(Move(functions))).Changes.Gone.Select(f => f.Id).Should().Equal(hasCallers ? [] : ["F-901"]);
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(30, true)]
    public async Task Long_unnamed_function_with_code_of_its_own_is_the_same_one(int lines, bool isSame)
    {
        NativeFunction[] functions = [Function(0x401300, string.Join('\n', Enumerable.Range(1, lines).Select(i => $"  Beep({i},DAT_00403800);")))];
        await StartAsync(functions, ("FUN_00401300", "void FUN_00401300(int param_1)"));

        (await BuildAsync(Move(functions))).Changes.Gone.Select(f => f.Id).Should().Equal(isSame ? [] : ["F-901"]);
    }

    [Fact]
    public async Task Functions_without_facts_are_only_counted_when_nobody_can_tell_which_one_they_are()
    {
        NativeFunction[] functions = [Function(0x401200, "  DAT_00403100 = param_1;"), Function(0x401300, "  Beep(DAT_00403104);"), Function(0x401400, "  Sleep(DAT_00403108);")];
        await StartAsync(functions, ("FUN_00401200", "DAT_00403100 = param_1;"));

        (await BuildAsync(Move(functions))).LastBuild!.Uncertain.Should().BeEquivalentTo([new UnsureCall("unnamed function at 0x00401200", ["REQ-1"]), new UnsureCall("2 other functions, on which no entry rests", [])]);
    }

    [Fact]
    public async Task What_they_call_tells_functions_with_the_same_code_apart()
    {
        // Both pass the number on, and only one of them leads to "on".
        static NativeFunction[] Build(uint on, uint off) => [Function(0x401000, $"  FUN_{on:x8}(1);"), Function(0x401100, $"  FUN_{off:x8}(1);"), Function(0x401200, on == 0x401200 ? "  Log(\"on\");" : "  Log(\"off\");"), Function(0x401300, on == 0x401300 ? "  Log(\"on\");" : "  Log(\"off\");")];
        await StartAsync(Build(0x401200, 0x401300), ("FUN_00401000", "FUN_00401200(1);"));

        var result = await BuildAsync(Move(Build(0x401300, 0x401200)));

        result.Code.Any.Should().BeFalse();
        result.Changes.Spec.Facts.Single(f => f.Id == "F-901").Should().Match<SpecFact>(f => f.Subject == "FUN_00402000" && f.Quote == "FUN_00402300(1);");
    }

    [Fact]
    public async Task Quote_is_lost_when_nothing_tells_two_functions_apart()
    {
        await StartAsync(Twins(0x401200, 0x401300, hasCallers: false), ("FUN_00401200", "return Check(7);"));

        var result = await BuildAsync(Move(Twins(0x401200, 0x401300, hasCallers: false)));

        result.Code.Any.Should().BeFalse("both are still there");
        result.Changes.Gone.Select(f => f.Id).Should().Equal("F-901");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task One_of_two_equal_functions_changed(bool hasCallers)
    {
        await StartAsync(Twins(0x401200, 0x401300, hasCallers: hasCallers), ("FUN_00401200", "return Check(7);"), ("FUN_00401300", "return Check(7);"));

        var result = await BuildAsync(Move(Twins(0x401200, 0x401300, "  return Check(8);", hasCallers: hasCallers)));

        // The line is still in the program, but not in the function that the first fact is about.
        result.Changes.Gone.Select(f => f.Id).Should().Equal(hasCallers ? ["F-901"] : ["F-901", "F-902"]);
        Reviewed(result).Should().Equal(hasCallers ? ["REQ-1"] : ["REQ-1", "REQ-2"]);
    }

    // ── Facts of Prybar in functions without a name ──────────────────────────

    /// <summary>So long that it is known again in the next build.</summary>
    private static NativeFunction Long(uint address, string text, int first) => Function(address, string.Join('\n', Enumerable.Range(first, 20).Select(i => $"  Beep({i},1);")) + $"\n  puts(\"{text}\");");

    private async Task<string> AddEntryOnAsync(string text)
    {
        var spec = await SpecAsync();
        var fact = spec.Facts.Single(f => f.Value == text);
        await _project.Store.SaveAsync(spec with { Entries = [.. spec.Entries, SpecFolder.Entry("REQ-9", EntryKind.Requirement, Certainty.FromCode, fact.Id)] });
        return fact.Id;
    }

    [Fact]
    public async Task Message_stays_in_its_function_when_another_one_before_it_says_the_same_now()
    {
        await StartAsync([Long(0x401100, "saved", 1), Long(0x401200, "no controller", 100)]);
        var id = await AddEntryOnAsync("no controller");

        var result = await BuildAsync(Move(Long(0x401100, "no controller", 1), Long(0x401200, "no controller", 100)));

        result.Changes.Spec.Facts.Single(f => f.Value == "no controller").Should().Match<SpecFact>(f => f.Id == id && f.File == Folder + "FUN_00402200.c" && f.Limitations.Any(l => l.StartsWith("This is on 2 lines", StringComparison.Ordinal)));
        _project.TextOf(Folder + "FUN_00402200.c").Split('\n')[result.Changes.Spec.Facts.Single(f => f.Id == id).Line - 1].Should().Contain("no controller");
        result.Review.Should().BeEmpty();

        // The same program again: nothing moves.
        (await _project.ReadFactsAsync()).Changes.Spec.Facts.Single(f => f.Id == id).File.Should().Be(Folder + "FUN_00402200.c");
    }

    [Fact]
    public async Task Entry_is_looked_at_again_when_nobody_can_tell_which_function_has_its_message_now()
    {
        // Short functions with the same code and nothing that tells them apart.
        NativeFunction[] Twins(params uint[] at) => [.. at.Select(a => Function(a, "  puts(\"no controller\");"))];
        await StartAsync(Twins(0x401200, 0x401300));
        var id = await AddEntryOnAsync("no controller");

        var result = await BuildAsync([Long(0x402100, "no controller", 1), .. Move(Twins(0x401200, 0x401300))]);

        var fact = result.Changes.Spec.Facts.Single(f => f.Value == "no controller");
        (fact.Id, fact.File).Should().Be((id, Folder + "FUN_00402200.c"));
        result.Code.Changed.Should().BeEmpty();
        var review = result.Review.Should().ContainSingle().Which;
        (review.Id, review.Members.Single()).Should().Be(("REQ-9", "unnamed function at 0x00401200 (Prybar cannot tell which function it is now)"));
        EntryReviews.Describe(review, "", m => m).Should().StartWith("The code behind it could not be compared: ");
        (await SpecAsync()).Review.Should().ContainSingle(r => r.Id == "REQ-9");
    }

    // ── Another analysis ─────────────────────────────────────────────────────

    private async Task RefusedAsync(string message, IReadOnlyList<NativeFunction> functions, Func<NativeBinaryInfo, NativeBinaryInfo> change, bool isSameFile)
    {
        var before = Directory.EnumerateFiles(_project.Store.Folder, "*", SearchOption.AllDirectories).ToDictionary(f => f, File.ReadAllText);
        _project.Write(functions, isSameFile ? null : MovedTexts(), change);

        (await FluentActions.Awaiting(() => _project.ReadFactsAsync()).Should().ThrowAsync<InvalidDataException>()).WithMessage($"The program was analyzed in another way than before.*ValvePanel (*): {message}*--accept-missing*not changed.");
        Directory.EnumerateFiles(_project.Store.Folder, "*", SearchOption.AllDirectories).ToDictionary(f => f, File.ReadAllText).Should().BeEquivalentTo(before);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task Facts_are_kept_when_the_list_of_functions_was_cut(bool isNamed, bool isSameFile)
    {
        await StartAsync(isNamed);
        var functions = isSameFile ? Program(isNamed) : Move(Program(isNamed));
        static NativeBinaryInfo Cut(NativeBinaryInfo b) => b with { FunctionTotal = 3 };

        await RefusedAsync("The analysis stopped at its limit of 2 functions, and the one before had 3. To keep them, run the same `prybar native analyze --program` command again with --max-functions 3, and then this one.", functions[..2], Cut, isSameFile);

        var result = await _project.ReadFactsAsync(acceptMissing: true);
        result.Changes.Gone.Select(f => f.Id).Should().Contain("F-903").And.NotContain("F-902");
        result.Changes.Spec.GoneWithoutChange["F-903"].Should().Be(GoneReason.OtherAnalysis);
        if (isSameFile)
            return;
        // A function that is not there says nothing.
        (result.Code.Changed.Count, result.Code.Added.Count, result.Code.Removed.Count).Should().Be((0, 0, 0));
        result.Code.Limit.Should().Contain("1 function of the earlier build was not found again in this one.");
        result.Review.Single(r => r.Id == "REQ-3").Members.Should().Equal(isNamed ? "Panel::Report (not analyzed this time)" : "unnamed function at 0x00401200 (changed, or not analyzed this time)");

        // With all functions again, none looks new.
        result = await BuildAsync(Program(isNamed), new TestPe.Extras { Data = [.. ValvePanelProject.Texts, 1] });
        result.Code.Added.Should().BeEmpty();
        result.Code.Limit.Should().Contain("Functions that are new are not named");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Facts_are_kept_when_another_engine_wrote_the_code(bool isSameFile)
    {
        await StartAsync(true);

        // The same code would be found again.
        await RefusedAsync("ghidra wrote its pseudocode before, and zword did now. To keep them, run the same `prybar native analyze --program` command again with --engine ghidra, and then this one.", [.. (isSameFile ? Program(true) : Move(Program(true))).Select(f => f with { Pseudocode = f.Pseudocode!.Replace("iVar1", "eax", StringComparison.Ordinal) })],
            b => b with { Providers = ["strings", "zword"] }, isSameFile);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Facts_are_kept_when_a_debug_file_came_or_went(bool hadDebugFile)
    {
        static NativeBinaryInfo Without(NativeBinaryInfo b) => b with { DebugFile = null };
        await StartAsync(hadDebugFile);
        if (!hadDebugFile)
        {
            _project.Write(Program(false), change: Without);
            await _project.ReadFactsAsync();
        }

        await RefusedAsync(hadDebugFile ? "The debug file was used before and not this time, *To keep them, run the same * command again, and then this one. Before that, put the debug file of this build beside the program."
                : "The debug file was used this time and not before, *To keep them, run the same * command again, and then this one. Before that, take the debug file away, which is beside the program or in the folder whose path is stored in it.",
            Program(!hadDebugFile), hadDebugFile ? Without : b => b, isSameFile: true);
    }

    /// <summary>Nobody used these facts, so nothing is refused. Prybar did not read them differently all the same.</summary>
    [Theory]
    [InlineData("engine")]
    [InlineData("limit")]
    [InlineData("debug file")]
    public async Task Unused_facts_that_another_analysis_lost_have_its_reason(string cause)
    {
        _project.Write(Program(cause != "debug file"), change: b => cause == "debug file" ? b with { DebugFile = null } : b);
        await _project.ReadFactsAsync();

        NativeFunction[] functions = cause switch { "engine" => Program(true, report: "  puts(pcVar1);"), "limit" => Program(true)[..2], _ => Program(true) };
        _project.Write(functions, change: b => cause switch { "engine" => b with { Providers = ["strings", "zword"] }, "limit" => b with { FunctionTotal = 3 }, _ => b });
        var changes = (await _project.ReadFactsAsync()).Changes;

        changes.Gone.Should().NotBeEmpty().And.OnlyContain(f => changes.Spec.GoneWithoutChange[f.Id] == GoneReason.OtherAnalysis);
    }

    /// <summary>The debug file can lie beside the program, in the folder that the linker stored in the program, or only in the project.</summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task Refusal_says_where_the_debug_file_is(bool isBeside, bool isInStoredFolder)
    {
        if (!OperatingSystem.IsWindows())
            return; // A stored folder has a drive.
        var (app, stored) = (Path.Combine(_project.Folder, "app"), Path.Combine(_project.Folder, "Users", "jane.doe", "build"));
        Directory.CreateDirectory(app);
        Directory.CreateDirectory(stored);
        foreach (var folder in (string[])[.. isBeside ? [app] : (string[])[], .. isInStoredFolder ? [stored] : (string[])[]])
            await File.WriteAllTextAsync(Path.Combine(folder, "ValvePanel.pdb"), "invented");
        var extras = new TestPe.Extras { Data = ValvePanelProject.Texts, Pdb = Path.Combine(stored, "ValvePanel.pdb") };
        static NativeBinaryInfo Without(NativeBinaryInfo b) => b with { DebugFile = null };
        await StartAsync(Program(false), extras, ("FUN_00401000", $"iVar1 = {OpenOf(false)}(&DAT_00403000,1);"));
        _project.Write(Program(false), extras, Without);
        await _project.ReadFactsAsync();

        _project.Write(Program(true), extras, appFolder: app);
        var message = (await FluentActions.Awaiting(() => _project.ReadFactsAsync()).Should().ThrowAsync<InvalidDataException>()).Which.Message;

        message.Contains("beside the program", StringComparison.Ordinal).Should().Be(isBeside);
        message.Contains("in the folder whose path is stored in the program (", StringComparison.Ordinal).Should().Be(isInStoredFolder);
        message.Contains("only as a copy in the project", StringComparison.Ordinal).Should().Be(!isBeside && !isInStoredFolder);
        message.Should().NotContain("jane.doe");
        message.IndexOf("To keep them, run the same", StringComparison.Ordinal).Should().BePositive().And.BeLessThan(message.IndexOf("Before that, ", StringComparison.Ordinal));
        message.Should().Contain("native/debug-files").And.Contain("knowledge/native-binaries.json");
    }

    [Fact]
    public async Task What_changed_in_the_program_is_not_refused()
    {
        await StartAsync(true);

        // The same way as before, although the list was cut both times.
        var result = await BuildAsync(Move(Program(true, open: "  puts(\"closed\");")), change: b => b with { FunctionTotal = 9 });

        result.Changes.Gone.Select(f => f.Id).Should().Contain("F-902");
        result.Changes.Spec.GoneWithoutChange.Should().NotContainKey("F-902");
        result.Code.Changed.Should().Equal("Panel::Open");
    }

    // ── Quotes ───────────────────────────────────────────────────────────────

    [Fact]
    public async Task Message_in_an_unnamed_function_keeps_its_id()
    {
        await StartAsync(false);
        var message = (await SpecAsync()).Facts.Single(f => f.Kind == FactKind.Message && f.Value == "done");
        message.Subject.Should().Be("unnamed function");

        var again = (await BuildAsync(Move(Program(false)))).Changes.Spec.Facts.Single(f => f.Value == "done");

        (again.Id, again.File).Should().Be((message.Id, Folder + "FUN_00402200.c"));
    }

    [Fact]
    public async Task Quote_of_an_agent_in_an_unnamed_function_is_found_at_its_new_place()
    {
        await StartAsync(false);

        // The function is longer now, and the quote did not change.
        var start = "  Log(1);\n" + Program(false)[0].Pseudocode!.Split("  \n")[1].Split("\n}")[0];
        var spec = (await BuildAsync(Move(Program(false, start: start)))).Changes.Spec;

        var fact = spec.Facts.Single(f => f.Id == "F-901");
        (fact.File, fact.Subject, fact.Quote).Should().Be((Folder + "FUN_00402000.c", "FUN_00402000", "iVar1 = FUN_00402100(&DAT_00404000,1);"));
        fact.Line.Should().Be(SourceSamples.LineWith(_project.TextOf(fact.File), fact.Quote));
        fact.Sha256.Should().Be(HashOfProgram());
        (await SpecCheck.RunAsync(spec, new OwnerAnswers(), _project.Store.Folder)).Should().NotContain(p => p.Id == "F-901" && p.IsError);
        Reviewed(await _project.ReadFactsAsync()).Should().Equal("REQ-1");
    }

    [Fact]
    public async Task Quote_in_a_function_that_was_split_is_found_in_its_part()
    {
        await StartAsync([Function(0x401000, "  Log(1);\n  Send(2);\n  Close(3);")], ("FUN_00401000", "Send(2);"), ("FUN_00401000", "Close(3);"));

        var result = await BuildAsync([Function(0x402000, "  Log(1);\n  FUN_00402100(2);\n  Close(3);"), Function(0x402100, "  Send(2);")]);

        result.Changes.Spec.Facts.Where(f => f.ByAgent).Select(f => (f.Id, f.Subject)).Should().BeEquivalentTo([("F-901", "FUN_00402100"), ("F-902", "FUN_00402000")]);
        Reviewed(result).Should().Equal("REQ-1", "REQ-2");
    }

    [Fact]
    public async Task Quote_is_not_taken_from_a_function_that_is_known_to_be_another_one()
    {
        await StartAsync([Function(0x401000, "  Log(1);\n  Send(2);"), Function(0x401100, "  Open(1);\n  Send(2);")], ("FUN_00401000", "Send(2);"));

        var result = await BuildAsync([Function(0x402000, "  Log(1);\n  Send(3);"), Function(0x402100, "  Open(1);\n  Send(2);")]);

        result.Changes.Gone.Select(f => f.Id).Should().Equal("F-901");
    }

    [Fact]
    public async Task Quote_with_an_unknown_address_is_not_found_in_a_changed_function()
    {
        await StartAsync([Function(0x401000, "  DAT_00403100 = 1;\n  Log(1);")], ("FUN_00401000", "DAT_00403100 = 1;"));

        // It can be another variable, and nothing tells.
        (await BuildAsync([Function(0x402000, "  DAT_00404100 = 1;\n  Log(2);")])).Changes.Gone.Select(f => f.Id).Should().Equal("F-901");
    }

    [Fact]
    public async Task Of_equal_lines_in_a_function_the_same_one_is_found()
    {
        const string Body = "  Log(DAT_00403000);\n  Open(1);\n  Log(DAT_00403000);\n  Log(DAT_00403000);";
        await StartAsync([Function(0x401000, Body)], ("FUN_00401000 line 14", "Log(DAT_00403000);"));
        (await SpecAsync()).Facts.Single(f => f.Id == "F-901").Line.Should().Be(14);
        _project.TextOf(Folder + "FUN_00401000.c").Split('\n')[13].Trim().Should().Be("Log(DAT_00403000);");

        // Another function calls it now, so its head has one more line.
        var spec = (await BuildAsync(Move([Function(0x401000, Body) with { Callers = ["Start", "Open"], SourceFile = "a.cpp" }]))).Changes.Spec;

        spec.Facts.Single(f => f.Id == "F-901").Line.Should().Be(16);
    }

    [Fact]
    public async Task Quote_over_several_lines_moves_with_all_of_its_addresses()
    {
        const string Quote = "Send(&DAT_00403000,\n&DAT_00403100);";
        await StartAsync([Function(0x401000, "  Send(&DAT_00403000,\n       &DAT_00403100);")], ("FUN_00401000", Quote));

        (await BuildAsync(Move([Function(0x401000, "  Send(&DAT_00403000,\n       &DAT_00403100);")]))).Changes.Spec.Facts.Single(f => f.Id == "F-901").Quote.Should().Be(Move(Quote));
    }

    // ── Large programs ───────────────────────────────────────────────────────

    [Theory]
    [InlineData("equal")]
    [InlineData("different")]
    [InlineData("chain")]
    public void Many_functions_are_compared_in_linear_time(string kind)
    {
        static EvidenceFile File(string name, string hash) => new(name, "ValvePanel", hash, hash, hash, []);
        LinearTime.Check(count => count.ToString(CultureInfo.InvariantCulture), 8000, text =>
        {
            var count = uint.Parse(text, CultureInfo.InvariantCulture);
            (List<EvidenceFile> Files, Dictionary<string, string> Texts) Build(string hash, uint start)
            {
                var (files, texts) = (new List<EvidenceFile> { File("program.txt", hash) }, new Dictionary<string, string> { ["program.txt"] = "address range: 0x400000 to 0x40000000\n" });
                for (var i = 0u; i < count; i++)
                {
                    var (address, next) = (start + (i * 0x10), start + ((i + 1) % count * 0x10));
                    var body = kind switch { "equal" => "return;", "different" => $"Log({i});", _ => $"FUN_{next:x8}();" };
                    var name = $"{Folder}FUN_{address:x8}.c";
                    files.Add(File(name, hash));
                    texts[name] = $"// function: FUN_{address:x8}\n// name: made up by the engine\n// address: 0x{address:X8}\n// engine: ghidra, complete\n\nvoid FUN_{address:x8}(void)\n\n{{\n  {body}\n}}\n";
                }
                return (files, texts);
            }
            var (before, after) = (Build("a", 0x401000), Build("b", 0x402000));
            NativeChanges.Between(new AppSpec { Program = "ValvePanel.exe" }, before.Files, before.Texts, after.Files, after.Texts).Any.Should().BeFalse();
        });
    }
}
