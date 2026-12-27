using FluentAssertions;
using Prybar.Core.Models;
using Prybar.Native;
using Prybar.Specification.Documents;
using Prybar.Tests.Probes;
using static Prybar.Specification.Tests.SpecFolder;

namespace Prybar.Specification.Tests;

/// <summary>The documents of ValvePanel.exe, which is no .NET program.</summary>
public sealed partial class DocumentTests
{
    private const FactKind Uses = FactKind.SystemCall;

    private static async Task<Dictionary<string, string>> DocumentsOfAsync(ValvePanelProject valve, Func<AppSpec, AppSpec>? change = null)
    {
        await valve.ReadFactsAsync();
        var spec = (await valve.Store.LoadAsync())!;
        spec = change is null ? spec : change(spec);
        var knowledge = (await NativeKnowledge.LoadAsync(Path.Combine(valve.Folder, "knowledge")))!;
        return Safe(new DocumentInput("Valves", spec, EffectiveSpec.Build(spec, Nothing), knowledge)).ToDictionary(d => d.Name, d => d.Content);
    }

    private static SpecFact Call(int id, string value) => Fact($"F-{id}", Uses, value + ";", id, "pseudocode/ValvePanel/Send.c") with { Subject = "Panel::Send", Value = value };

    [Fact]
    public async Task Design_of_a_native_program_does_not_speak_of_dotnet()
    {
        using var valve = new ValvePanelProject();
        valve.Write();

        var documents = await DocumentsOfAsync(valve);

        documents.Keys.Should().Equal(All);
        foreach (var (name, content) in documents)
            content.Should().NotContainAny([".NET", "C#", "ilspycmd", "mapped table"], $"{name} is about a program in C or C++");
        documents["design.md"].Should().Contain("`ValvePanel.exe` is a 32-bit Windows program. Which compiler made it was not looked for.")
            .And.Contain("\n## Platform\n").And.NotContain("a current version lacks");
        Section(documents["design.md"], "How it runs").Should().Contain("Valve %s set.").And.Contain("such as %s").And.NotContain("*observed*", "nothing from pseudocode is observed");
    }

    [Fact]
    public async Task A_program_in_Visual_Basic_is_called_one()
    {
        using var valve = new ValvePanelProject();
        valve.Write(change: b => b with { Limitations = [NativeProgramFiles.VisualBasicLimitation] });

        Section((await DocumentsOfAsync(valve))["design.md"], "Overview").Should().Contain("is a 32-bit Windows program. It was made with Visual Basic 5 or 6.").And.NotContain("compiler");
    }

    private static async Task<string> OverviewAsync(string[] imports, string[]? calls = null, TestPe.Extras? extras = null)
    {
        using var valve = new ValvePanelProject { Imports = imports };
        valve.Write(extras: extras, change: b => b with { Imports = [.. (calls ?? []).Select(c => new NativeSymbol { Library = c, Name = "Open" })] });
        return Section((await DocumentsOfAsync(valve))["design.md"], "Overview");
    }

    [Theory]
    [InlineData("MSVCR71.dll", "Visual C++ .NET 2003")]
    [InlineData("MSVCR100.dll", "Visual C++ 2010")]
    [InlineData("MSVCR100D.dll", "Visual C++ 2010")]
    [InlineData("msvcp90.dll", "Visual C++ 2008")]
    [InlineData("VCRUNTIME140.dll", "Visual C++ 2015 or later")]
    [InlineData("MFC100u.dll", "Visual C++ 2010")]
    [InlineData("MFC30.dll", "Visual C++")]
    [InlineData("MFC42D.DLL", "Visual C++")]
    [InlineData("mfc140ud.dll", "Visual C++ 2015 or later")]
    [InlineData("msvcp140d_atomic_wait.dll", "Visual C++ 2015 or later")]
    [InlineData("vcruntime140_1.dll", "Visual C++ 2015 or later")]
    [InlineData("BORLNDMM.DLL", "Delphi or C++Builder")]
    public async Task A_library_of_a_compiler_tells_which_one_it_was(string library, string compiler) =>
        (await OverviewAsync(["KERNEL32.dll", library])).Should().Contain($"It needs `{library}` (F-").And.Contain($"), a library of {compiler}. So it was probably made with {compiler}, which is *concluded* from the name.")
            .And.NotContain("was not looked for");

    [Fact]
    public async Task A_library_of_a_compiler_that_Windows_has_too_counts() =>
        (await OverviewAsync(["KERNEL32.dll", "MFC42.DLL"], ["MFC42.DLL", "MFC42.DLL"])).Should().Contain("It needs `MFC42.DLL` (F-1), a library of Visual C++. So it was probably made with Visual C++, which is");

    [Fact]
    public async Task Libraries_of_several_compilers_are_named_together()
    {
        (await OverviewAsync(["MSVCR100.dll", "MSVCP100.dll"])).Should().Contain("), libraries of Visual C++ 2010. So it was probably made with Visual C++ 2010, which is *concluded* from the names.");
        (await OverviewAsync(["MSVCR100.dll", "MSVCP90.dll"])).Should().Contain("), libraries of Visual C++. So it was probably made with Visual C++, which is");
        (await OverviewAsync(["MSVCR100.dll", "BORLNDMM.DLL"])).Should().Contain("They belong to different compilers, so which one made it is not certain.").And.NotContain("probably made");
    }

    [Theory]
    [InlineData("msvcrt.dll")] // Programs of many compilers use it, and so does Windows.
    [InlineData("api-ms-win-crt-runtime-l1-1-0.dll")]
    [InlineData("MSVCR100Valve.dll")]
    [InlineData("ValveMSVCR100.dll")]
    [InlineData("MFCValve.dll")]
    [InlineData("MFC100_valve.dll")]
    [InlineData("MFC100enu.dll")]
    [InlineData("MSVCR1.dll")]
    [InlineData("MSVCR2000.dll")]
    [InlineData("MSVCR140.dll")]
    [InlineData("VCRUNTIME100.dll")]
    public async Task Other_libraries_do_not_tell_the_compiler(string library) =>
        (await OverviewAsync(["KERNEL32.dll", library], [library])).Should().Contain("Which compiler made it was not looked for.").And.NotContain("probably");

    [Fact]
    public async Task What_a_library_of_the_program_needs_does_not_tell_the_compiler()
    {
        using var valve = new ValvePanelProject();
        valve.Write(library: [ValvePanelProject.Unnamed]);

        (await DocumentsOfAsync(valve, s => s with { Facts = [Fact("F-1", FactKind.Reference, "library: MSVCR100.dll", 1, "libraries/ValveIo.dll.txt") with { Subject = "ValveIo.dll: library", Value = "MSVCR100.dll" }] }))["design.md"]
            .Should().Contain("Which compiler made it was not looked for.");
    }

    [Theory]
    [InlineData(2, "program with windows")]
    [InlineData(3, "console program")]
    public async Task The_kind_of_the_program_is_a_fact(int subsystem, string kind)
    {
        using var valve = new ValvePanelProject { Imports = ["KERNEL32.dll", "ValveIo.dll"] };
        valve.Write();
        await valve.ReadFactsAsync();
        var before = (await valve.Store.LoadAsync())!.Facts;

        valve.Write(extras: new TestPe.Extras { Data = ValvePanelProject.Texts, Subsystem = (ushort)subsystem });
        var design = (await DocumentsOfAsync(valve))["design.md"];

        valve.TextOf("program.txt").Should().EndWith($"\nlibrary: ValveIo.dll\nsubsystem: {kind}\n");
        var facts = (await valve.Store.LoadAsync())!.Facts;
        var added = facts.Single(f => f.Subject == "subsystem");
        (added.Kind, added.Value, added.Evidence).Should().Be((FactKind.Metadata, kind, EvidenceKind.Observation));
        added.Limitations.Should().Equal("This is what the header asks of Windows. What the program shows is not said there.");
        facts.Where(f => f != added).Should().BeEquivalentTo(before, o => o.Excluding(f => f.Sha256), "no other fact moves");
        Section(design, "Overview").Should().Contain($"Its header says that it is a {kind} ({added.Id}).");
        Section(design, "The program file").Should().Contain($"- {added.Id}: subsystem `{kind}`");
        Section(design, "Platform").Should().NotContain("subsystem");
    }

    [Fact]
    public async Task Errors_in_code_that_is_not_known_to_be_its_own_stand_apart()
    {
        const string mark = "In functions that are not known to be the program's own. They can belong to the compiler or a library:";
        static SpecFact Exit(int id, string subject) => Fact($"F-{id}", FactKind.Failure, $"exit({id});", id, "pseudocode/ValvePanel/a.c") with { Subject = subject, Value = $"exit code {id}" };
        static SpecFact OfAgent(int id, string subject) => Exit(id, subject) with { Kind = FactKind.Code, ByAgent = true, Value = $"The exit code is {id}." };
        SpecFact[] facts = [Exit(1, "main"), NotOwn(Exit(2, "__tmainCRTStartup")), OfAgent(3, "Panel::Send"), OfAgent(4, "std::ios_base::_Init")];
        using var valve = new ValvePanelProject();
        valve.Write();

        async Task<string> ErrorsAsync() => (await DocumentsOfAsync(valve, s => s with { Facts = facts }))["design.md"].Split("### Errors and exit codes")[1].Split("\n## ")[0];

        var errors = await ErrorsAsync();
        errors.Split(mark).Should().HaveCount(2);
        errors.Split(mark)[0].Should().Contain("- F-3: ").And.Contain("- F-1: `exit code 1`").And.NotContain("- F-2").And.NotContain("- F-4");
        errors.Split(mark)[1].Should().Contain("- F-4: ").And.Contain("- F-2: ").And.NotContain("- F-1").And.NotContain("- F-3");

        facts = [facts[0], facts[2]];
        (await ErrorsAsync()).Should().NotContain(mark);

        // Without a debug file, nothing says whose code it is.
        valve.Write([ValvePanelProject.Main with { Origin = CodeOrigin.Unknown }, ValvePanelProject.Send with { Origin = CodeOrigin.Unknown }], change: b => b with { DebugFile = null });
        errors = await ErrorsAsync();
        errors.Split(mark)[0].Should().NotContain("- F-").And.NotContain("None were found.");
        errors.Split(mark)[1].Should().Contain("- F-1: ").And.Contain("- F-3: ");
        facts = [];
        (await ErrorsAsync()).Should().Contain("None were found.").And.NotContain(mark);
    }

    [Fact]
    public async Task Coverage_names_what_the_design_names_as_not_read()
    {
        const string notRead = "What was not read:\n\n- pictures, icons and other data in the resources of the files\n- numbers, tables and some texts to which the code only points\n";
        const string all = "Apart from these parts, every file that belongs to the program was read.";
        using var valve = new ValvePanelProject();
        valve.Write();

        foreach (var (name, content) in (await DocumentsOfAsync(valve)).Where(d => d.Key != "questions.md"))
        {
            Section(content, "Coverage").Should().Contain(notRead + "\n" + all + "\n", name).And.NotContain("- settings files")
                .And.Contain("Prybar did not look for the arguments of the program, for tables and database commands, or for an exit code that `main` gives back.").And.NotContain("Every file that belongs to the program was read.");
        }

        valve.WriteUnknowns(new ResidualUnknown { Id = "settings-like-1", Question = "Does ValvePanel.exe use the settings in ValvePanel.ini?", Source = NativeKnowledge.InventorySource, Context = NativeKnowledge.InventoryContext + "ValvePanel.ini" });
        Section((await DocumentsOfAsync(valve))["prd.md"], "Coverage").Should().Contain(notRead + "- settings files\n").And.NotContain(all);
    }

    [Fact]
    public async Task Design_lists_what_it_uses_of_Windows_by_area()
    {
        using var valve = new ValvePanelProject();
        valve.Write();

        var design = (await DocumentsOfAsync(valve, s => s with
        {
            Facts = [Call(1, "WriteFile(hFile = (not a fixed value))"), Call(2, "RegOpenKeyA(hKey = 0x80000001, lpSubKey = \"Valves\")"), Call(3, "CreateFileA(lpFileName = \"valves.txt\")")],
        }))["design.md"];

        var uses = Section(design, "What it uses of Windows");
        uses.Should().Contain("### Files\n\n- F-3: `CreateFileA(lpFileName = \"valves.txt\")` in `Panel::Send`\n\n### The registry\n\n- F-2: ")
            .And.Contain("### Files, pipes or devices\n\nReadFile and WriteFile work on all three, and the call does not say on which.\n\n- F-1: `WriteFile(hFile = (not a fixed value))` in `Panel::Send`\n")
            .And.Contain("*from code, not seen running*").And.Contain("`(not a fixed value)`").And.NotContain("### Services");
        Section(design, "Overview").Should().Contain("Of Windows, its code uses: files, the registry; see What it uses of Windows.");
    }

    private static SpecFact NotOwn(SpecFact fact) => fact with { Subject = "__tmainCRTStartup", Limitations = ["The function is not known to be the program's own. It can belong to the compiler or a library."] };

    [Fact]
    public async Task Overview_leaves_out_code_that_is_not_known_to_be_the_programs_own()
    {
        using var valve = new ValvePanelProject();
        valve.Write();

        var design = (await DocumentsOfAsync(valve, s => s with
        {
            Facts =
            [
                Call(1, @"CreateFileA(lpFileName = ""\\.\pipe\ValvePanel"", dwDesiredAccess = 0xC0000000)"), Call(2, "WriteFile(hFile = (not a fixed value))"), Call(3, "ReadFile(hFile = (not a fixed value))"),
                NotOwn(Call(4, "Sleep(dwMilliseconds = 1000)")), Call(5, "WaitNamedPipeA(nTimeOut = 5)"), NotOwn(Call(6, "WaitNamedPipeA(nTimeOut = 9)")),
            ],
        }))["design.md"];

        Section(design, "Overview").Should().Contain("Of Windows, its code uses: pipes; see What it uses of Windows.");
        const string mark = "In functions that are not known to be the program's own. They can belong to the compiler or a library:";
        Section(design, "What it uses of Windows").Should().NotContain("### Files\n")
            .And.Contain($"- F-5: `WaitNamedPipeA(nTimeOut = 5)` in `Panel::Send`\n\n{mark}\n\n- F-6: ").And.Contain($"### Waiting, and taking turns\n\n{mark}\n\n- F-4: ");
    }

    [Fact]
    public async Task Overview_says_when_only_other_code_uses_Windows()
    {
        using var valve = new ValvePanelProject();
        valve.Write();

        Section((await DocumentsOfAsync(valve, s => s with { Facts = [NotOwn(Call(1, "Sleep(dwMilliseconds = 1000)"))] }))["design.md"], "Overview")
            .Should().Contain("In the code that is known to be its own, no use of Windows was found that Prybar knows; see What it uses of Windows.").And.NotContain("waiting");
    }

    [Fact]
    public async Task Overview_says_when_nobody_can_tell_whose_code_it_is()
    {
        const string doubt = "Some of these calls can belong to the compiler or a library, because nothing shows which code is the program's own.";
        using var valve = new ValvePanelProject();
        valve.Write();
        Section((await DocumentsOfAsync(valve))["design.md"], "Overview").Should().NotContain(doubt);

        valve.Write([ValvePanelProject.Send with { Origin = CodeOrigin.Unknown }]);
        Section((await DocumentsOfAsync(valve))["design.md"], "Overview").Should().Contain(doubt);
    }

    [Fact]
    public async Task Overview_does_not_guess_what_is_read_or_written()
    {
        using var valve = new ValvePanelProject();
        valve.Write();

        Section((await DocumentsOfAsync(valve, s => s with { Facts = [Call(1, "WriteFile(hFile = (not a fixed value))")] }))["design.md"], "Overview")
            .Should().Contain("Of Windows, its code uses: files, pipes or devices; see");
    }

    [Theory]
    [InlineData(@"\\.\pipe\ValvePanel", "Pipes, ")]
    [InlineData(@"\\valve-server\pipe\ValvePanel", "Pipes, ")]
    [InlineData(@"\\.\COM1", "Devices")]
    [InlineData("COM1", "Devices")]
    [InlineData("LPT1:", "Devices")]
    [InlineData(@"\\valve-server\share\pipe\valves.txt", "Files\n")]
    [InlineData(@"\\?\C:\valves.txt", "Files\n")]
    [InlineData("COM1.txt", "Files\n")]
    public async Task The_name_of_an_opened_file_says_whether_it_is_one(string name, string area)
    {
        using var valve = new ValvePanelProject();
        valve.Write();

        Section((await DocumentsOfAsync(valve, s => s with { Facts = [Call(1, $"CreateFileW(lpFileName = \"{name}\", dwDesiredAccess = 0xC0000000)")] }))["design.md"], "What it uses of Windows")
            .Should().Contain("### " + area);
    }

    [Fact]
    public async Task Test_plan_does_not_take_every_write_for_a_file()
    {
        using var valve = new ValvePanelProject();
        valve.Write();

        async Task<string> NeededAsync(params SpecFact[] facts) => Section((await DocumentsOfAsync(valve, s => s with { Facts = [.. facts] }))["test-plan.md"], "What is needed to run the tests");

        var pipe = await NeededAsync(Call(1, "WriteFile(hFile = (not a fixed value))"), Call(2, @"CreateFileA(lpFileName = ""\\.\pipe\ValvePanel"", dwDesiredAccess = 0xC0000000)"),
            Fact("F-3", FactKind.NativeCall, "native call: KERNEL32.dll!WriteFile", 3, "program.txt") with { Value = "KERNEL32.dll!WriteFile" });
        pipe.Should().Contain("signs of: a file, pipe or device that it writes to (F-1), other programs (F-2).").And.NotContain("F-3");
        (await NeededAsync(Call(1, @"CreateFileA(lpFileName = ""valves.txt"", dwDesiredAccess = 0x40000000, dwCreationDisposition = 3)"), Call(2, @"CreateFileA(lpFileName = ""\\.\COM1"", dwDesiredAccess = 0xC0000000)"),
            Call(3, @"CreateFileA(lpFileName = ""valves.txt"", dwDesiredAccess = 0x80000000, dwCreationDisposition = 3)"))).Should().Contain("files (F-1)").And.Contain("devices (F-2)").And.NotContain("F-3");
    }

    [Fact]
    public async Task How_it_runs_says_what_the_steps_and_exit_codes_do_not_show()
    {
        using var valve = new ValvePanelProject();
        valve.Write();

        Section((await DocumentsOfAsync(valve))["design.md"], "How it runs").Should().Contain("The program starts in `main`, which makes these calls in the order of the code, ").And.NotContain("calls these parts")
            .And.Contain("Prybar does not recognize an exit code that `main` gives back");
    }

    [Fact]
    public async Task Coverage_counts_functions_that_were_not_read()
    {
        using var valve = new ValvePanelProject();
        valve.Write([ValvePanelProject.Main, ValvePanelProject.Send, ValvePanelProject.Unnamed, ValvePanelProject.Library, ValvePanelProject.Stub, ValvePanelProject.Unnamed with { Name = "FUN_00402100", EntryAddress = "0x00402100", Pseudocode = null }],
            change: b => b with { FunctionTotal = 9 });

        foreach (var (name, content) in (await DocumentsOfAsync(valve)).Where(d => d.Key != "questions.md"))
        {
            Section(content, "Coverage").Should().Contain("- the file `ValvePanel.exe`: 3 functions as pseudocode. Not read: 1 function of a library, 1 stub, which only jumps to another function, 1 function of which the engine gave no pseudocode, 3 functions that were found but not stored", name)
                .And.Contain("The pseudocode was made from the program by Ghidra. It is not the original code, and it can be wrong.").And.Contain("A debug file was used");
        }
    }

    [Fact]
    public async Task Coverage_does_not_say_that_calls_are_missing_when_the_copies_have_them()
    {
        using var valve = new ValvePanelProject();
        valve.Write(change: b => b with { Limitations = [NativeKnowledge.CallsNotStored, "Another limitation."] });

        Section((await DocumentsOfAsync(valve))["design.md"], "Coverage").Should().NotContain("are not stored")
            .And.Contain("Callers and callees were read from the pseudocode of zword").And.Contain("Another limitation.");
    }

    [Fact]
    public async Task Coverage_says_when_there_was_no_debug_file()
    {
        using var valve = new ValvePanelProject();
        valve.Write(change: b => b with { DebugFile = null });

        Section((await DocumentsOfAsync(valve))["prd.md"], "Coverage").Should().Contain("No debug file was used, so the names of most functions and variables are not the original ones.");
    }

    [Fact]
    public async Task Platform_names_the_libraries_that_Windows_does_not_have()
    {
        using var valve = new ValvePanelProject { Imports = ["KERNEL32.dll", "MSVCRT.dll", "MSVCR100.dll", "MSVCP100D.dll", "ValveIo.dll"] };
        valve.Write();

        var platform = Section((await DocumentsOfAsync(valve))["design.md"], "Platform");

        platform.Should().Contain("`ValveIo.dll`").And.Contain("`MSVCR100.dll`, the runtime of Visual C++").And.Contain("`MSVCP100D.dll`, the debug version of the runtime of Visual C++")
            .And.Contain("has to be installed").And.NotContain("KERNEL32").And.NotContain("MSVCRT.dll");
        valve.TextOf("program.txt").Should().EndWith("library: MSVCR100.dll\nlibrary: MSVCP100D.dll\nlibrary: ValveIo.dll\n");
        (await valve.Store.LoadAsync())!.Facts.Where(f => f.Kind == FactKind.Reference).Should().HaveCount(3).And.OnlyContain(f => f.Evidence == EvidenceKind.Observation);
    }

    [Fact]
    public async Task Platform_says_when_Windows_has_all_libraries()
    {
        using var valve = new ValvePanelProject();
        valve.Write();

        Section((await DocumentsOfAsync(valve))["design.md"], "Platform").Should().Contain("Every library in its import table is a part of Windows, as far as the names show.").And.NotContain("has to be installed");
    }

    [Fact]
    public async Task Value_that_is_not_in_the_call_is_not_called_worked_out()
    {
        using var valve = new ValvePanelProject();
        valve.Write();

        var uses = Section((await DocumentsOfAsync(valve))["design.md"], "What it uses of Windows");

        uses.Should().Contain("WriteFile(hFile = (a variable or expression), ").And.NotContain("(not a fixed value)").And.NotContain("works the value out")
            .And.Contain("`(a variable or expression)` means that the value does not stand in the call itself: the call gets it from a variable or an expression, into which the code can have put a fixed value before.");
    }

    [Fact]
    public async Task Blanks_and_line_breaks_of_texts_are_shown()
    {
        using var valve = new ValvePanelProject();
        valve.Write();
        SpecFact Text(int id, FactKind kind, string value) => Call(id, value) with { Kind = kind };

        var design = (await DocumentsOfAsync(valve, s => s with { Facts = [Text(1, FactKind.Message, "Pressure: "), Text(2, FactKind.Message, " bar\t%d "), Text(3, FactKind.Message, "\r\nDone.\n"), Text(4, FactKind.Text, "Valve  "), Text(5, FactKind.Text, " `a`")] }))["design.md"];

        design.Should().Contain("- F-1: `Pressure: ` in").And.Contain("- F-2: `  bar⇥%d  ` in").And.Contain("- F-3: `↵Done.↵` in").And.Contain("- F-4: `Valve  ` in").And.Contain("- F-5: ``  `a` `` in");
        Section(design, "How it runs").Should().Contain("In a text, `↵` stands for a line break and `⇥` for a tab.");
        design.Split("### Other texts in its code")[1].Split("\n- ")[0].Should().NotContain("stands for a line break");
    }

    [Fact]
    public async Task Steps_say_what_is_not_among_them()
    {
        using var valve = new ValvePanelProject();
        valve.Write();

        Section((await DocumentsOfAsync(valve))["design.md"], "How it runs").Should().Contain("These are only the calls of functions that can be the program's own. Functions that it hands over to others, such as the one that handles the messages of a window")
            .And.Contain("Of the calls of Windows only those that Prybar knows are listed, and none of libraries.");
    }

    [Theory]
    [InlineData(CodeOrigin.Own, false)]
    [InlineData(CodeOrigin.Unknown, true)]
    public async Task Design_says_when_the_origin_of_all_functions_is_unknown(CodeOrigin origin, bool isUnknown)
    {
        using var valve = new ValvePanelProject();
        valve.Write([.. new[] { ValvePanelProject.Main, ValvePanelProject.Send, ValvePanelProject.Unnamed }.Select(f => f with { Origin = origin })]);

        var design = (await DocumentsOfAsync(valve))["design.md"];

        foreach (var section in (string[])["How it runs", "What it uses of Windows"])
            Section(design, section).Contains("Where the functions named here come from is unknown: nothing shows which code is the program's own.", StringComparison.Ordinal).Should().Be(isUnknown);
    }

    /// <summary>One with a debug file has functions of its own, also when the program has none.</summary>
    [Fact]
    public async Task Own_library_with_a_debug_file_shows_which_code_is_own()
    {
        using var valve = new ValvePanelProject();
        valve.Write([.. new[] { ValvePanelProject.Main, ValvePanelProject.Send }.Select(f => f with { Origin = CodeOrigin.Unknown })], library: [ValvePanelProject.Send with { Origin = CodeOrigin.Own }]);

        (await DocumentsOfAsync(valve))["design.md"].Should().NotContain("Where the functions named here come from is unknown");
    }

    /// <summary>It can name the question that is still open.</summary>
    [Theory]
    [InlineData(Certainty.FromCode, "Note: How the pressure is rounded is asked in QUE-1.")]
    [InlineData(Certainty.Inferred, "Reason: How the pressure is rounded is asked in QUE-1.")]
    public async Task Test_plan_gives_the_reason_of_a_test(Certainty certainty, string expected)
    {
        using var valve = new ValvePanelProject();
        valve.Write();

        var plan = (await DocumentsOfAsync(valve, s => s with { Entries = [Entry("TST-1", EntryKind.Test, certainty, s.Facts[0].Id) with { Reason = "How the pressure is rounded is asked in QUE-1." }] }))["test-plan.md"];

        plan.Split(expected).Should().HaveCount(2, "it stands there once");
    }

    [Fact]
    public async Task Nothing_is_said_about_libraries_that_could_not_be_read()
    {
        using var valve = new ValvePanelProject { Imports = [] };
        valve.Write();

        var design = (await DocumentsOfAsync(valve))["design.md"];

        Section(design, "Platform").Should().Contain("The libraries that it needs could not be read").And.NotContain("Every library");
        Section(design, "Overview").Should().NotContain("No library was found");
        Section(design, "Coverage").Should().Contain("not read: the libraries that the program needs");
    }

    [Fact]
    public async Task Functions_in_the_import_table_are_shown_by_library()
    {
        using var valve = new ValvePanelProject();
        valve.Write(change: b => b with { Imports = [.. Enumerable.Range(1, 12).Select(i => new NativeSymbol { Library = "KERNEL32.dll", Name = $"Call{i}" }), new NativeSymbol { Library = "USER32.dll", Name = "MessageBoxA" }] });

        Section((await DocumentsOfAsync(valve))["design.md"], "Interfaces and external systems").Should()
            .Contain("- `KERNEL32.dll`, 12 functions: `Call1` (F-1), `Call2` (F-2), ").And.Contain("`Call10` (F-10) and 2 more\n- `USER32.dll`, 1 function: `MessageBoxA` (F-13)\n").And.NotContain("`native call`");
    }

    [Fact]
    public async Task Texts_in_the_resources_have_a_place_of_their_own()
    {
        using var valve = new ValvePanelProject();
        valve.Write();

        var design = (await DocumentsOfAsync(valve))["design.md"];

        Section(design, "How it runs").Should().Contain("Texts in the resources of the file, such as those of windows and menus, are under Menus, dialogs and shortcut keys.").And.Contain("Loops and jumps can change this order.");
        Section(design, "Configuration").Should().NotContain("looks like");
    }

    [Fact]
    public async Task What_the_analysis_could_not_find_reaches_the_writer_and_the_owner()
    {
        const string missing = "What do these libraries do that ValvePanel.exe needs? No file that fits lies next to it: ValveGone.dll.";
        const string settings = "Does ValvePanel.exe use the settings in ValvePanel.ini? Prybar did not read the file.";
        using var valve = new ValvePanelProject();
        valve.Write();
        valve.WriteUnknowns(
            new ResidualUnknown { Id = "missing-references-1", Question = missing, Source = NativeKnowledge.InventorySource, Context = NativeKnowledge.InventoryContext + "references" },
            new ResidualUnknown { Id = "settings-like-1", Question = settings, Source = NativeKnowledge.InventorySource, Context = NativeKnowledge.InventoryContext + "ValvePanel.ini" },
            new ResidualUnknown { Id = "other", Question = "What does the engine say?", Source = "ghidra" });

        var documents = await DocumentsOfAsync(valve);

        (await valve.Store.LoadAsync())!.Notes.Should().Contain([missing, settings]).And.NotContain("What does the engine say?");
        var open = Section(documents["questions.md"], "Files that were not found or not read");
        open.Should().Contain("When the agent has asked about one of them, the question stands above with an id, and you answer it there.").And.Contain($"- {missing} If you have such a file, put it beside the program, and run `prybar native analyze` and `prybar spec facts` again as before.")
            .And.Contain($"- {settings} Open it with a text editor.").And.Contain("without passwords");
        Section(documents["questions.md"], "What is not in the program's files").Should().NotContain("ValveGone").And.NotContain("ValvePanel.ini");
        Section(documents["design.md"], "Configuration").Should().Contain("looks like");
        Section(documents["prd.md"], "Coverage").Should().Contain("ValveGone.dll").And.Contain("ValvePanel.ini");
    }

    [Fact]
    public async Task The_test_plan_of_a_native_program_names_what_a_run_can_change()
    {
        using var valve = new ValvePanelProject();
        valve.Write();

        var needed = Section((await DocumentsOfAsync(valve, s => s with
        {
            Facts =
            [
                Call(1, "DeleteFileA(lpFileName = \"valves.txt\")"), Call(2, "fopen(filename = \"a.log\", mode = \"a\")"), Call(3, "fopen(filename = \"valves.txt\", mode = \"r\")"),
                Call(4, "RegSetValueExA(hKey = (not known))"), Call(5, @"CreateFileA(lpFileName = ""\\.\pipe\ValvePanel"")"), Call(6, "connect(s = (not known))"), Call(7, "WritePrivateProfileStringA(lpAppName = \"a\")"),
            ],
        }))["test-plan.md"], "What is needed to run the tests");

        needed.Should().Contain("files (F-1, F-2, F-7)").And.Contain("the registry (F-4)").And.Contain("other programs (F-5)").And.Contain("other computers (F-6)").And.NotContain("F-3");
    }
}
