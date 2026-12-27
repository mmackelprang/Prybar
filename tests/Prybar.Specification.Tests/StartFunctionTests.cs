using FluentAssertions;
using Prybar.Core.Models;
using Prybar.Specification.Facts;
using Prybar.Tests.Probes;

namespace Prybar.Specification.Tests;

/// <summary>Where the invented program ValvePanel.exe starts, and which values the engine lost, without a debug file.</summary>
public sealed class StartFunctionTests : IDisposable
{
    private const string Folder = "pseudocode/ValvePanel/";
    private const string Main = "FUN_00401000";
    private const string StartFile = Folder + "___tmainCRTStartup.c";

    private readonly ValvePanelProject _project = new();

    public void Dispose() => _project.Dispose();

    private static NativeFunction Function(uint address, string body, string? name = null, CodeOrigin origin = CodeOrigin.Unknown, string type = "void")
    {
        var shown = name ?? $"FUN_{address:x8}";
        return new() { Name = shown, EntryAddress = $"0x{address:x8}", IsGeneratedName = name is null, Origin = origin, Pseudocode = $"\n{type} {shown.Split(':')[^1]}(void)\n\n{{\n{body}\n}}\n" };
    }

    /// <summary>What only the C library calls. It stands at the end, so that no line in front of it moves.</summary>
    private const string Sign = "\n  __initterm(1,2);";

    private static NativeFunction Start(string body, string name = "___tmainCRTStartup", CodeOrigin origin = CodeOrigin.Library) => Function(0x401800, body + Sign, name, origin, "int");

    private async Task<IReadOnlyList<string>> NotesAsync(params NativeFunction[] functions)
    {
        _project.Write(functions, change: b => b with { DebugFile = null });
        return (await _project.ReadFactsAsync()).Changes.Spec.Notes;
    }

    private static string StartsWith(string start = "___tmainCRTStartup", string main = Main) => $"The program starts with {main} ({Folder}{main}.c). {start}, with which the C library starts a program, calls it as the main function: {Folder}{PseudocodeCopies.FileNameOf(start)}.c line ";

    // ── The copy ─────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("___tmainCRTStartup")]
    [InlineData("__tmainCRTStartup")]
    [InlineData("__scrt_common_main_seh")]
    [InlineData("___scrt_common_main_seh")]
    [InlineData("_mainCRTStartup")]
    [InlineData("_wmainCRTStartup")]
    [InlineData("_WinMainCRTStartup")]
    [InlineData("wWinMainCRTStartup")]
    [InlineData("FID_conflict:_wmainCRTStartup")]
    [InlineData("entry")]
    public async Task Start_function_of_the_C_library_is_copied_and_its_origin_says_so(string name)
    {
        var files = await _project.CopyAsync([Function(0x401000, "  return;"), Start("  return 0;", name), ValvePanelProject.Library]);

        var file = Folder + PseudocodeCopies.FileNameOf(name) + ".c";
        files.Select(f => f.File).Should().Contain(file);
        _project.TextOf(file).Should().Contain("// function: " + name + "\n").And.Contain("\n// origin: library, copied because the C library starts the program with it\n");
        _project.TextOf(Folder + "functions.txt").Should().Be("std::ios_base::_Init\tlibrary\txiosbase\tlibrary\n");
        _project.TextOf("program.txt").Should().Contain("pseudocode: ghidra, 2 functions copied, 1 not, with short texts\n");
    }

    [Theory]
    [InlineData("Panel::entry")]
    [InlineData("entry_2")]
    [InlineData("___tmainCRTStartupEx")]
    [InlineData("__DllMainCRTStartup")]
    public async Task Other_library_functions_are_not_copied(string name) =>
        (await _project.CopyAsync([Function(0x401000, "  return;"), Start("  return 0;", name)])).Should().HaveCount(3);

    [Fact]
    public async Task A_start_function_that_can_hold_own_code_is_copied_as_before()
    {
        await _project.CopyAsync([ValvePanelProject.Main, Start("  return main(1,0);") with { Callees = ["main"] }]);

        _project.TextOf(StartFile).Should().Contain("// origin: library, but it can hold own code\n");
    }

    [Fact]
    public async Task No_other_copy_gets_another_name_from_it()
    {
        await _project.CopyAsync([Start("  return 0;", "FID_conflict:_mainCRTStartup"), Function(0x401000, "  return;", "FID_conflict__mainCRTStartup")]);

        _project.TextOf(Folder + "FID_conflict__mainCRTStartup.c").Should().Contain("// origin: unknown");
        _project.TextOf(Folder + "FID_conflict__mainCRTStartup-2.c").Should().Contain("// origin: library, copied");
    }

    [Fact]
    public async Task It_gives_no_facts_and_no_notes_of_its_own()
    {
        _project.Write([Function(0x401000, "  puts(\"open\");"), Start("  puts(\"ready\");\n  puts(pcVar1);\n  Sleep(5);\n  exit(3);\n  exit(iVar1);")], change: b => b with { DebugFile = null });

        var spec = (await _project.ReadFactsAsync()).Changes.Spec;

        spec.Facts.Where(f => f.Kind != FactKind.Metadata).Select(f => f.Value).Should().Equal("open");
        spec.Notes.Should().NotContain(n => n.Contains("not read", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_program_of_which_only_the_start_was_copied_has_no_rules_from_code() =>
        (await NotesAsync(Start("  return 0;"))).Should().Contain("There are no rules from code, because no pseudocode of the program was copied.");

    // ── The main function ────────────────────────────────────────────────────

    [Theory]
    [InlineData("  DAT_00403100 = thunk_FUN_00401000();\n  if (DAT_00403104 == 0) {\n    exit(DAT_00403100);\n  }\n  __cexit();\n  return DAT_00403100;")]
    [InlineData("  iVar1 = FUN_00401000(DAT_00403100,DAT_00403104,DAT_00403108);\n  _exit(iVar1);")]
    [InlineData("  int iVar1;\n  FUN_00401100();\n  iVar1 = (int)FUN_00401000();\n  return (int)iVar1;")]
    [InlineData("  FUN_00401100();\n  exit(FUN_00401000());")]
    [InlineData("  FUN_00401100();\n  return FUN_00401000();")]
    [InlineData("  __getmainargs(&DAT_00403100,&DAT_00403104,&DAT_00403108,0);\n  FUN_00401000(DAT_00403100,DAT_00403104);\n  FUN_00401100();")]
    [InlineData("  piVar1 = __p___argc();\n  ppcVar2 = (char ***)__p___argv();\n  FUN_00401000(*piVar1,*ppcVar2,DAT_00403108);\n  FUN_00401100();")]
    [InlineData("  FUN_00401000((HINSTANCE)&IMAGE_DOS_HEADER_00400000,(HINSTANCE)0x0,pcVar1,10);\n  FUN_00401100();")]
    [InlineData("  pHVar1 = GetModuleHandleA((LPCSTR)0x0);\n  FUN_00401000(pHVar1,0,pcVar1,10);")]
    [InlineData("  FUN_00401000(GetModuleHandleW((LPCWSTR)0x0),0,pcVar1,10);")]
    [InlineData("  FUN_00401000(0x400000,0,pcVar1,10);")]
    [InlineData("  iVar1 = FUN_00401100();\n  if (iVar1 != 0) {\n    return 0xff;\n  }\n  iVar1 = FUN_00401000();\n  exit(iVar1);")] // Code of the library that was not recognized.
    [InlineData("  while( true ) {\n    if (DAT_00403100 == 1) {\n      iVar1 = FUN_00401100();\n      if (iVar1 != 0) goto LAB_00401900;\n    }\n    iVar1 = FUN_00401000();\n    if (DAT_00403104 == 0) break;\n    return iVar1;\n  }\n  exit(iVar1);\nLAB_00401900:\n  return 1;")]
    public async Task Function_that_is_called_as_main_is_named_as_the_start(string body)
    {
        ArgumentNullException.ThrowIfNull(body);
        var call = body.Split('\n').Single(l => l.Contains(Main, StringComparison.Ordinal));

        var notes = await NotesAsync(Function(0x401000, "  return;"), Function(0x401100, "  return;"), Start(body));

        var line = Array.IndexOf(_project.TextOf(StartFile).Split('\n'), call) + 1;
        line.Should().BePositive();
        notes.Should().Contain($"{StartsWith()}{line}.").And.NotContain(PseudocodeFacts.NoStartNote);
    }

    /// <summary>Another function gets the arguments, and leaves them in the program. Then nothing else can be the main function.</summary>
    [Fact]
    public async Task Arguments_that_another_function_got_show_the_main_function()
    {
        const string Body = "  iVar1 = FUN_00401100(&DAT_00403200,&DAT_00403204);\n  if (iVar1 != 0) {\n    return 0xff;\n  }\n  DAT_00403300 = FUN_00401000(DAT_00403100,DAT_00403104);\n  exit(DAT_00403300);";
        NativeFunction[] others = [Function(0x401000, "  return;"), Function(0x401100, "  return;")];

        (await NotesAsync([.. others, Start(Body)])).Should().Contain(PseudocodeFacts.NoStartNote);
        (await NotesAsync([.. others, Function(0x401200, "  _DAT_00403308 = __wgetmainargs(&DAT_00403100,(wchar_t ***)&DAT_00403104,&DAT_00403108,0);"), Start(Body)])).Should().Contain(StartsWith() + "15.");
    }

    public static TheoryData<string, CodeOrigin, bool> KnownNames()
    {
        var data = new TheoryData<string, CodeOrigin, bool>();
        foreach (var name in (string[])["___tmainCRTStartup", "__scrt_common_main_seh", "__scrt_common_main", "mainCRTStartup", "_wmainCRTStartup", "_WinMainCRTStartup", "wWinMainCRTStartup", "FID_conflict:_mainCRTStartup", "entry"])
        {
            foreach (var origin in (CodeOrigin[])[CodeOrigin.Library, CodeOrigin.Own, CodeOrigin.Unknown])
            {
                data.Add(name, origin, true);
                data.Add(name, origin, false);
            }
        }
        return data;
    }

    /// <summary>
    /// In a program that holds the C library itself, other functions of it call what only the library calls. But a program
    /// without the library can have a function of its own with such a name.
    /// </summary>
    [Theory]
    [MemberData(nameof(KnownNames))]
    public async Task A_start_function_needs_a_sign_unless_the_engine_recognized_the_library(string name, CodeOrigin origin, bool hasSign)
    {
        var notes = await NotesAsync(Function(0x401000, "  return;"), Function(0x401100, "  return;"),
            Function(0x401800, "  FUN_00401000();\n  uVar1 = FUN_00401100();\n  ExitProcess(uVar1);" + (hasSign ? Sign : ""), name, origin));

        notes.Contains(PseudocodeFacts.NoStartNote).Should().Be(!hasSign && (origin != CodeOrigin.Library || name == "entry"));
        notes.Any(n => n.StartsWith(PseudocodeFacts.StartNote + "FUN_00401100 ", StringComparison.Ordinal)).Should().Be(!notes.Contains(PseudocodeFacts.NoStartNote));
    }

    // ── A start function without a name ──────────────────────────────────────

    /// <summary>The first function of a file can be anything: the program can have its own, or no C library.</summary>
    [Theory]
    [InlineData("  FUN_00401000();\n  uExitCode = FUN_00401100();\n                    /* WARNING: Subroutine does not return */\n  ExitProcess(uExitCode);")]
    [InlineData("  puts(\"open\");\n  exit(FUN_00401000());")]
    [InlineData("  iVar1 = initterm_valves(1,2);\n  exit(FUN_00401000());")]
    [InlineData("  setargv();\n  cinit();\n  exit(FUN_00401000());")] // The library has underscores there.
    public async Task Entry_without_a_sign_of_the_C_library_does_not_tell_the_main_function(string body) =>
        (await NotesAsync(Function(0x401000, "  return;"), Function(0x401100, "  return;"), Function(0x401800, body, "entry"))).Should().Contain(PseudocodeFacts.NoStartNote).And.NotContain(n => n.StartsWith("The program starts", StringComparison.Ordinal));

    [Theory]
    [InlineData("__initterm(1,2);")]
    [InlineData("iVar9 = _initterm_e(1,2);")]
    [InlineData("__getmainargs(0,0,0,0);")]
    [InlineData("___wgetmainargs(0,0,0,0);")]
    [InlineData("___scrt_release_startup_lock(cVar9);")]
    [InlineData("iVar9 = __cinit(1);")]
    [InlineData("iVar9 = __heap_init(1);")]
    [InlineData("iVar9 = __ioinit();")]
    [InlineData("iVar9 = __setargv();")]
    public async Task The_start_function_behind_entry_is_found_by_what_it_calls(string sign)
    {
        const string Start = "FUN_00401300";
        var notes = await NotesAsync(Function(0x401000, "  return;"), Function(0x401200, "  Sleep(5);"), Function(0x401300, $"  {sign}\n  Sleep(7);\n  iVar1 = FUN_00401000();\n  return iVar1;"), Function(0x401800, "  FUN_00401200();\n  FUN_00401300();", "entry") with { Callees = ["FUN_00401200", Start] });

        notes.Should().Contain(StartsWith(Start) + "13.").And.NotContain(PseudocodeFacts.NoStartNote);
        _project.TextOf($"{Folder}{Start}.c").Should().Contain("\n// origin: library, copied because the C library starts the program with it\n");
        _project.TextOf($"{Folder}entry.c").Should().Contain("\n// origin: unknown\n");
        // An earlier Prybar copied it too, and its facts keep their ids.
        (await _project.Store.LoadAsync())!.Facts.Select(f => f.Value).Should().Contain("Sleep(dwMilliseconds = 7)");
    }

    [Fact]
    public async Task Only_one_function_directly_behind_entry_can_be_the_start_function()
    {
        var start = Function(0x401300, "  __initterm(1,2);\n  exit(FUN_00401000());");
        var main = Function(0x401000, "  return;");
        async Task<bool> IsFoundAsync(params NativeFunction[] functions) => !(await NotesAsync([main, .. functions])).Contains(PseudocodeFacts.NoStartNote);

        (await IsFoundAsync(start, Function(0x401800, "  thunk_FUN_00401300();", "entry"))).Should().BeTrue();
        (await IsFoundAsync(start, Function(0x401400, "  __initterm(1,2);"), Function(0x401800, "  FUN_00401300();\n  FUN_00401400();", "entry"))).Should().BeFalse("two have the sign");
        (await IsFoundAsync(start, Function(0x401400, "  FUN_00401300();"), Function(0x401800, "  FUN_00401400();", "entry"))).Should().BeFalse("entry does not call it");
        (await IsFoundAsync(start with { Name = "Prepare", IsGeneratedName = false }, Function(0x401800, "  Prepare();", "entry"))).Should().BeFalse("somebody gave it its name");
        (await IsFoundAsync(start, Function(0x401800, "  FUN_00401300();\n  __initterm(1,2);", "entry"))).Should().BeFalse("entry is the start function itself");
    }

    [Theory]
    [InlineData("  FUN_00401000();\n  return 0;")]
    [InlineData("  if (DAT_00403100 == 0) {\n    iVar1 = FUN_00401000();\n  }\n  else {\n    iVar1 = FUN_00401100();\n  }\n  exit(iVar1);")]
    [InlineData("  iVar1 = FUN_00401000();\n  if (iVar1 != 0) {\n    return iVar1;\n  }\n  iVar2 = FUN_00401100();\n  exit(iVar2);")]
    [InlineData("  iVar1 = FUN_00401000() + 1;\n  exit(iVar1);")]
    [InlineData("  iVar1 = FUN_00401000();\n  exit(iVar1 + 1);")]
    [InlineData("  iVar1 = FUN_00409000();\n  exit(iVar1);")] // It is not in the results.
    [InlineData("  FUN_00401000(DAT_00403100,DAT_00403104);")]
    [InlineData("  iVar1 = __initterm_e(1,2);\n  return iVar1;")]
    [InlineData("  iVar1 = (*pcVar2)();\n  exit(iVar1);")]
    [InlineData("  FUN_00401000(0x400000,1,0);")] // As a library is started.
    [InlineData("  iVar1 = FUN_00401100();\n  if (iVar1 != 0) {\n    exit(iVar1);\n  }\n  iVar2 = FUN_00401000(DAT_00403100,DAT_00403104,DAT_00403108);\n  FUN_00401200(iVar2);")]
    [InlineData("  iVar1 = FUN_00401000();\n  if (iVar1 != 0) {\n    exit(iVar1);\n  }")] // Only an error leads there.
    [InlineData("  iVar1 = FUN_00401000();\n  if (iVar1 != 0) {\n    return iVar1;\n  }")]
    [InlineData("  iVar1 = FUN_00401000();\n  iVar2 = iVar1;\n  if (iVar2 != 0) {\n    exit(iVar1);\n  }")]
    [InlineData("  DAT_00403100 = FUN_00401100(1,2);\n  iVar1 = FUN_00401000();\n  exit(iVar1);")] // The other one can be it too.
    [InlineData("  if (FUN_00401100(DAT_00403104) == 0) {\n    Close();\n  }\n  exit(FUN_00401000());")]
    [InlineData("  DAT_00403100 = (*DAT_00403200)(DAT_00403104,DAT_00403108);\n  iVar1 = FUN_00401000();\n  exit(iVar1);")]
    [InlineData("  if (DAT_00403104 == 0) {\n    iVar1 = FUN_00401000();\n    exit(iVar1);\n  }\n  iVar1 = (int)(*pcVar2)();\n  exit(iVar1);")]
    [InlineData("  if (DAT_00403104 == 0) {\n    exit(FUN_00401000());\n  }\n  return (*pcVar2)();")]
    [InlineData("  __getmainargs(&DAT_00403100,&DAT_00403104,&DAT_00403108,0);\n  FUN_00401100(DAT_00403100,DAT_00403104);\n  iVar1 = (*DAT_00403200)(DAT_00403100,DAT_00403104);\n  exit(iVar1);")]
    [InlineData("  if (DAT_00403104 == 0) {\n    return FUN_00401100();\n  }\n  FUN_00401000(DAT_00403108,DAT_0040310c);\n  exit(extraout_EAX);")] // The engine lost whose result this is.
    [InlineData("  if (DAT_00403104 == 0) {\n    exit(FUN_00401100());\n  }\n  FUN_00401000();\n  return (int)extraout_EAX_00;")]
    [InlineData("  if (DAT_00403104 == 0) {\n    exit(FUN_00401100());\n  }\n  FUN_00401000();\n  iVar1 = extraout_EAX;\n  exit(iVar1);")]
    [InlineData("  __getmainargs(&DAT_00403100,&DAT_00403104,&DAT_00403108,0);\n  FUN_00401100(DAT_00403100,DAT_00403104);\n  FUN_00401000();\n  exit(extraout_EAX);")]
    public async Task Without_a_certain_call_the_start_was_not_found(string body) =>
        (await NotesAsync(Function(0x401000, "  return;"), Function(0x401100, "  return;"), Start(body))).Should().Contain(PseudocodeFacts.NoStartNote).And.NotContain(n => n.StartsWith("The program starts", StringComparison.Ordinal));

    /// <summary>Such a function often only calls the next one of the C library, which has no name when it was not recognized.</summary>
    [Theory]
    [InlineData("entry")]
    [InlineData("_mainCRTStartup")]
    [InlineData("__scrt_common_main")]
    public async Task What_the_first_function_only_gives_back_can_come_from_the_C_library(string name)
    {
        const string Body = "  FUN_00401100();\n  iVar1 = FUN_00401000();\n";
        (await NotesAsync(Function(0x401000, "  return;"), Function(0x401100, "  return;"), Start(Body + "  return iVar1;", name))).Should().Contain(PseudocodeFacts.NoStartNote);
        (await NotesAsync(Function(0x401000, "  return;"), Function(0x401100, "  return;"), Start(Body + "  exit(iVar1);", name, CodeOrigin.Unknown))).Should().Contain(StartsWith(name) + "12.");
    }

    /// <summary>Visual C++ has a small function between both in a program that is not optimized. It gets nothing and hands over the arguments.</summary>
    [Fact]
    public async Task A_function_that_only_hands_over_the_arguments_is_not_the_main_function() =>
        (await NotesAsync(Function(0x401000, "  return;"), Function(0x401100, "  int iVar1;\n  iVar1 = FUN_00401000(*piVar1,*piVar2,uVar3);\n  return iVar1;", type: "int"), Start("  iVar1 = FUN_00401100();\n  exit(iVar1);")))
            .Should().Contain(PseudocodeFacts.NoStartNote);

    [Fact]
    public async Task Two_start_functions_with_two_answers_give_none() =>
        (await NotesAsync(Function(0x401000, "  return;"), Function(0x401100, "  return;"), Start("  exit(FUN_00401000());"), Start("  exit(FUN_00401100());", "entry") with { EntryAddress = "0x00401900" }))
            .Should().Contain(PseudocodeFacts.NoStartNote);

    [Fact]
    public async Task The_start_of_a_library_is_not_the_start_of_the_program()
    {
        _project.Write([Function(0x401000, "  return;")], library: [Function(0x401000, "  return;"), Start("  exit(FUN_00401000());")]);

        (await _project.ReadFactsAsync()).Changes.Spec.Notes.Should().Contain(PseudocodeFacts.NoStartNote);
    }

    // ── What the program returns ─────────────────────────────────────────────

    [Fact]
    public async Task A_lost_exit_code_is_named_with_both_places()
    {
        _project.Write([Function(0x401000, "  return;"), Start("  DAT_00403100 = FUN_00401000();\n  exit(DAT_00403100);")], change: b => b with { DebugFile = null });

        var spec = (await _project.ReadFactsAsync()).Changes.Spec;

        spec.Notes.Should().Contain($"The engine can have lost the value that the program returns, or the main function returns nothing: ___tmainCRTStartup hands the result of {Main} to exit ({StartFile} line 12), but {Main} has the type void in the pseudocode ({Folder}{Main}.c line 8).");
        _project.TextOf(StartFile).Split('\n')[11].Should().Contain("exit(");
        _project.TextOf($"{Folder}{Main}.c").Split('\n')[7].Should().Contain("void ");
        spec.Facts.Should().NotContain(f => f.Kind == FactKind.Failure);
    }

    [Theory]
    [InlineData("int", "  exit(FUN_00401000());")]
    [InlineData("void *", "  exit(FUN_00401000());")]
    [InlineData("void", "  FUN_00401000(0x400000,0,pcVar1,10);\n  exit(0);")]
    public async Task Nothing_is_lost_when_the_main_function_has_a_type_or_nobody_takes_its_result(string type, string body) =>
        (await NotesAsync(Function(0x401000, "  return;", type: type), Start(body))).Should().Contain(n => n.StartsWith("The program starts with", StringComparison.Ordinal)).And.NotContain(n => n.StartsWith("The engine can have lost the value", StringComparison.Ordinal));

    /// <summary>The debug file knows the type, so this function returns nothing.</summary>
    [Fact]
    public async Task Nothing_is_lost_when_a_debug_file_was_used()
    {
        _project.Write([Function(0x401000, "  return;"), Start("  exit(FUN_00401000());")]);

        (await _project.ReadFactsAsync()).Changes.Spec.Notes.Should().NotContain(n => n.Contains("lost", StringComparison.Ordinal));
    }

    // ── A new build ──────────────────────────────────────────────────────────

    [Fact]
    public async Task The_first_copy_of_the_start_function_moves_no_fact_and_changes_nothing()
    {
        NativeFunction[] Build(uint moved, string? start) =>
        [
            Function(0x401000 + moved, $"  puts(\"open\");\n  FUN_{0x401100 + moved:x8}(1);\n  exit(2);"), Function(0x401100 + moved, "  puts(\"done\");\n  Sleep(5);"),
            .. start is null ? [] : (NativeFunction[])[Function(0x401800 + moved, $"  puts(\"done\");\n  exit(FUN_{0x401000 + moved:x8}());\n  FUN_{0x401100 + moved:x8}(1);", start, CodeOrigin.Library, "int")],
        ];
        // An earlier Prybar did not copy it, which here another name does.
        _project.Write(Build(0, "__library_start"), change: b => b with { DebugFile = null });
        var before = (await _project.ReadFactsAsync()).Changes.Spec;
        before.Facts.Should().HaveCountGreaterThan(4);

        _project.Write(Build(0x1000, "___tmainCRTStartup"), new() { Data = [.. new byte[0x1000], 1] }, b => b with { DebugFile = null });
        var result = await _project.ReadFactsAsync();

        _project.TextOf(StartFile).Should().Contain("exit(FUN_00402000())");
        (result.IsNewBuild, result.Code.Any, result.Changes.Added.Count, result.Changes.Gone.Count).Should().Be((true, false, 0, 0));
        result.Changes.Spec.Facts.Select(f => (f.Id, f.Value)).Should().Equal(before.Facts.Select(f => (f.Id, f.Value)));
        result.Changes.Spec.LastIds.Should().Equal(before.LastIds);
        result.Code.Unsure.Should().BeEmpty();
    }

    [Fact]
    public async Task A_quote_in_the_start_function_is_found_in_the_next_build()
    {
        NativeFunction[] Build(uint moved) => [Function(0x401000 + moved, "  puts(\"open\");"), Function(0x401800 + moved, $"  Prepare(7);\n  exit(FUN_{0x401000 + moved:x8}());", "___tmainCRTStartup", CodeOrigin.Library, "int")];
        _project.Write(Build(0));
        var spec = (await _project.ReadFactsAsync()).Changes.Spec;
        var quote = SpecFolder.Fact("F-901", FactKind.Code, "Prepare(7);", SourceSamples.LineWith(_project.TextOf(StartFile), "Prepare(7);"), StartFile) with { Subject = "___tmainCRTStartup", Sha256 = spec.Facts[0].Sha256 };
        await _project.Store.SaveAsync(spec with { Facts = [.. spec.Facts, quote], Entries = [SpecFolder.Entry("REQ-1", EntryKind.Requirement, Certainty.FromCode, "F-901")] });

        _project.Write(Build(0x1000), new() { Data = [.. new byte[0x1000], 1] });
        var result = await _project.ReadFactsAsync();

        (result.Code.Any, result.Changes.Gone.Count, result.Review.Count).Should().Be((false, 0, 0));
        result.Changes.Spec.Facts.Should().Contain(f => f.Id == "F-901");
    }

    // ── Its facts in the documents ───────────────────────────────────────────

    private const string InStart = "This is in the code with which the C library starts the program.";

    private async Task<(AppSpec Spec, string Design)> DesignAsync(params NativeFunction[] functions)
    {
        _project.Write(functions, change: b => b with { DebugFile = null });
        await _project.ReadFactsAsync();
        var spec = (await _project.Store.LoadAsync())!;
        var knowledge = (await Prybar.Native.NativeKnowledge.LoadAsync(Path.Combine(_project.Folder, "knowledge")))!;
        return (spec, Documents.DesignDocument.Generate(new Documents.DocumentInput("Valves", spec, EffectiveSpec.Build(spec, new OwnerAnswers()), knowledge)));
    }

    private static NativeFunction[] WithUnnamedStart(string main, string start = "  __initterm(1,2);") =>
        [Function(0x401000, main), Function(0x401300, start + "\n  Sleep(7);\n  exit(FUN_00401000());"), Function(0x401800, "  FUN_00401300();", "entry")];

    [Fact]
    public async Task What_the_start_function_uses_is_not_what_the_program_uses()
    {
        var before = (await DesignAsync(WithUnnamedStart("  DeleteFileA(\"valves.txt\");", "  Prepare(1,2);"))).Spec.Facts;
        var (spec, design) = await DesignAsync(WithUnnamedStart("  DeleteFileA(\"valves.txt\");"));

        spec.Facts.Select(f => (f.Id, f.Value)).Should().Equal(before.Select(f => (f.Id, f.Value)));
        var sleep = spec.Facts.Single(f => f.Value.StartsWith("Sleep(", StringComparison.Ordinal));
        sleep.Limitations.Should().Contain(InStart);
        spec.Facts.Where(f => f != sleep).Should().NotContain(f => f.Limitations.Contains(InStart));
        design.Should().Contain("Of Windows, its code uses: files; see What it uses of Windows.")
            .And.Contain($"### Waiting, and taking turns\n\nIn the code with which the C library starts the program:\n\n- {sleep.Id}: ")
            .And.Contain("### Steps\n\nThe start of the program is known, but Prybar made no list of its steps. An entry above or under Components can describe them.\n").And.NotContain("The order of its steps was not found.");
    }

    [Fact]
    public async Task The_overview_says_when_only_the_start_function_uses_Windows()
    {
        var (_, design) = await DesignAsync(WithUnnamedStart("  return;"));

        design.Should().Contain("Apart from the code with which the C library starts it, no use of Windows was found that Prybar knows; see What it uses of Windows.").And.NotContain("its code uses").And.NotContain("Some of these calls");
    }

    /// <summary>Two functions without a name give one fact when they do the same.</summary>
    [Fact]
    public async Task What_the_program_does_too_is_its_own_use()
    {
        var (spec, design) = await DesignAsync(WithUnnamedStart("  Sleep(7);"));

        spec.Facts.Should().ContainSingle(f => f.Value.StartsWith("Sleep(", StringComparison.Ordinal));
        design.Should().Contain("Of Windows, its code uses: waiting; see").And.NotContain("In the code with which the C library starts the program:");
    }

    [Fact]
    public async Task Without_a_start_the_design_says_that_the_steps_were_not_found()
    {
        (await DesignAsync(Function(0x401000, "  return;"))).Design.Should().Contain("The order of its steps was not found.");
        (await DesignAsync(Function(0x401000, "  return;", "main"), Start("  exit(main(DAT_00403100,DAT_00403104));"))).Design.Should().Contain("The order of its steps was not found.");
    }

    // ── Values that nothing reads ────────────────────────────────────────────

    private const string Lost = "A call can still read it through the address of a neighbor, or the engine can have lost the use, for example as the value that the function returns";

    private async Task<IReadOnlyList<string>> StoredAsync(string body, string status = "complete") =>
        [.. (await NotesAsync(Function(0x401000, "  DWORD DVar1;\n  int iVar2;\n  undefined4 local_8;\n  undefined4 local_90;\n  char *pcVar3;\n" + body) with { Status = status })).Where(n => n.Contains("lost", StringComparison.Ordinal))];

    [Fact]
    public async Task A_stored_value_that_nothing_reads_is_named_with_its_place()
    {
        (await StoredAsync("  DVar1 = GetLastError();\n  iVar2 = 5;\n  puts(\"open\");\n  return;")).Should().Equal(
            $"1 result of GetLastError is stored in a variable that nothing reads afterwards by its name: {Folder}{Main}.c line 16 (DVar1). {Lost}.",
            $"1 number is stored in a variable that nothing reads afterwards by its name: {Folder}{Main}.c line 17 (iVar2). {Lost}.");
        _project.TextOf($"{Folder}{Main}.c").Split('\n')[15].Should().Contain("DVar1 = GetLastError();");
        (await StoredAsync("  if (iVar2 == 1) {\n    puts(\"open\");\n    iVar2 = -1;\n  }\n  else {\n    iVar2 = (int)0x57;\n  }\n  return;")).Should().Equal(
            $"2 numbers are stored in variables that nothing reads afterwards by their names: {Folder}{Main}.c line 18 (iVar2), 21 (iVar2). {Lost}.");
    }

    [Theory]
    [InlineData("  DVar1 = GetLastError();\n  return DVar1;")]
    [InlineData("  iVar2 = 5;\n  if (param_1 == 1) {\n    Log(iVar2);\n  }")]
    [InlineData("  while (Log(iVar2)) {\n    iVar2 = 5;\n  }")] // The next round reads it.
    [InlineData("  do {\n    if (iVar2 == 3) break;\n    iVar2 = 3;\n  } while( true );")]
    [InlineData("  for (; Log(iVar2) != 0; ) iVar2 = 5;")]
    [InlineData("LAB_00401010:\n  Log(iVar2);\n  iVar2 = 5;\n  goto LAB_00401010;")]
    [InlineData("  Fill(&iVar2);\n  iVar2 = 5;")]
    [InlineData("  iVar2 = 5;\n  iVar2 = iVar2 + 1;")]
    [InlineData("  iVar2 = 5;\n  iVar2 = Open();")] // It never gets to the end of the function.
    [InlineData("  iVar2 = 5;\n  exit(1);")]
    [InlineData("  iVar2 = 5;\n  goto LAB_00409999;")]
    [InlineData("  switch(param_1) {\n  case 1:\n    iVar2 = 5;\n  case 2:\n    Log(iVar2);\n    break;\n  }")]
    [InlineData("  while (Open()) {\n    if (Log(iVar2)) goto LAB_00401020;\n    iVar2 = 5;\n    if (Open()) continue;\n    break;\nLAB_00401020:\n    Open();\n  }")]
    [InlineData("  undefined1 local_408 [1024];\n  local_8 = 5;\n  Fill(local_408);")]
    [InlineData("  local_8 = 5;\n  Fill(&local_90);")] // It can be a part of what the other function reads.
    [InlineData("  local_8 = GetLastError();\n  Send(piVar5,(int)&stack0xfffffff4,8);")] // The address of what lies there, in another form.
    [InlineData("  local_8 = 5;\n  Send(&stack0xffffffe0 + param_1 * 4);")]
    [InlineData("  local_8 = 5;\n  uVar4 = *(undefined8 *)&stack0xfffffff4;")]
    [InlineData("  local_8 = 5;\n  uVar4 = DAT_00403000 ^ (uint)&stack0xfffffff0;")]
    [InlineData("  local_8 = 5;\n  uVar4 = 3 ^ (uint)&stack0xfffffffc;")]
    [InlineData("  local_8 = 5;\n  Log(local_90 ^ (uint)&stack0xfffffffc);")]
    [InlineData("  local_90 = 1;\n  local_8 = GetLastError();\n  Log(_local_90);")] // A larger value, with what lies behind it.
    [InlineData("  undefined4 uStack_8;\n  uStack_8 = 5;\n  Log(_uStack_8);")]
    [InlineData("  iVar2 = Open();")] // Only the result of GetLastError, or a number.
    [InlineData("  pcVar3 = \"open\";")]
    [InlineData("  iVar2._0_1_ = 5;")]
    [InlineData("  DAT_00403100 = 5;\n  param_1 = 5;\n  other = 5;")] // Not declared here.
    [InlineData("  *pcVar3 = 5;")]
    [InlineData("  *(undefined4 *)pcVar3 = 5;")] // The variable only says where the number goes.
    [InlineData("  *(undefined4 *)(iVar2) = 5;")]
    [InlineData("  iVar2 = 0x401020;\n  Log(1);")] // Where a call returns to.
    [InlineData("  local_8 = 0;\n  Log(1);\n  local_8 = 0xffffffff;\n  ExceptionList = pvVar4;")] // The state for exceptions, which only the C library reads.
    public async Task A_value_that_can_be_read_has_no_note(string body) => (await StoredAsync(body)).Should().BeEmpty();

    /// <summary>A read that stands later in the text is none when no way leads there.</summary>
    [Theory]
    [InlineData("  DVar1 = GetLastError();\n  goto LAB_00401030;\n  Log(DVar1);\nLAB_00401030:\n  Close();")]
    [InlineData("  if (Open()) {\n    DVar1 = GetLastError();\n  }\n  else {\n    Log(DVar1);\n  }")]
    [InlineData("  do {\n    if (Open()) {\n      DVar1 = GetLastError();\n      return;\n    }\n    Log(DVar1);\n  } while (true);")]
    [InlineData("  while (Log(DVar1)) {\n    if (Open()) {\n      DVar1 = GetLastError();\n      break;\n    }\n  }\n  Close();")]
    [InlineData("  switch(param_1) {\n  case 1:\n    DVar1 = GetLastError();\n    break;\n  case 2:\n    Log(DVar1);\n  }")]
    [InlineData("  if (Open()) DVar1 = GetLastError();\n  else Log(DVar1);")]
    public async Task A_value_that_no_way_leads_to_a_read_of_is_named(string body)
    {
        ArgumentNullException.ThrowIfNull(body);
        var line = Array.FindIndex(body.Split('\n'), l => l.Contains("GetLastError", StringComparison.Ordinal)) + 16;

        (await StoredAsync(body)).Should().ContainSingle().Which.Should().Contain($"{Main}.c line {line} (DVar1).");
    }

    /// <summary>The number with which a variable begins is lost with the errors that it can get later.</summary>
    [Fact]
    public async Task A_number_beside_a_result_of_GetLastError_is_named_too() =>
        (await StoredAsync("  local_8 = 0;\n  if (Fill(&local_90)) {\n    local_8 = GetLastError();\n    Log(local_8);\n  }")).Should().ContainSingle().Which.Should().StartWith("1 number is stored").And.Contain("line 16 (local_8)");

    /// <summary>With this, the function checks at its end whether something wrote over its stack.</summary>
    [Fact]
    public async Task The_security_cookie_does_not_read_a_variable() =>
        (await StoredAsync("  local_90 = DAT_00403100 ^ (uint)&stack0xfffffffc;\n  local_8 = 5;\n  FUN_00401200(local_90 ^ (uint)&stack0xfffffffc);")).Should().ContainSingle().Which.Should().Contain("line 17 (local_8)");

    /// <summary>The other function can go on behind the variable whose address it gets, so the note must stay true.</summary>
    [Fact]
    public async Task A_value_beside_a_variable_that_is_handed_over_is_named_with_its_doubt() =>
        (await StoredAsync("  local_90 = 1;\n  local_8 = GetLastError();\n  Send(&local_90,8);")).Should().Equal(
            $"1 result of GetLastError is stored in a variable that nothing reads afterwards by its name: {Folder}{Main}.c line 17 (local_8). {Lost}.");

    /// <summary>A debug build compares the bytes around its variables, and not their values.</summary>
    [Theory]
    [InlineData("_RTC_CheckStackVars((int)&stack0xfffffffc,(int *)&DAT_00403100);")]
    [InlineData("_RTC_CheckStackVars2(&stack0xfffffffc,(int *)&DAT_00403100,0);")]
    public async Task The_check_of_a_debug_build_does_not_read_a_variable(string check) =>
        (await StoredAsync($"  local_8 = GetLastError();\n  {check}")).Should().ContainSingle().Which.Should().Contain("line 16 (local_8)");

    [Theory]
    [InlineData("_RTC_CheckStackVars((int)&stack0xfffffff4,(int *)&DAT_00403100);")]
    [InlineData("_RTC_CheckStackVars((int)&stack0xfffffffc + 4,(int *)&DAT_00403100);")]
    [InlineData("_RTC_CheckStackVars(param_1,&stack0xfffffffc);")]
    [InlineData("_RTC_CheckStackVars(Read(&stack0xfffffffc),(int *)&DAT_00403100);")]
    [InlineData("_RTC_CheckStackVars3((int)&stack0xfffffffc,(int *)&DAT_00403100);")]
    [InlineData("_RTC_CheckStackVarsOfPanel((int)&stack0xfffffffc,(int *)&DAT_00403100);")]
    [InlineData("Panel::_RTC_CheckStackVars((int)&stack0xfffffffc,(int *)&DAT_00403100);")]
    [InlineData("FUN_00401200((int)&stack0xfffffffc,(int *)&DAT_00403100);")]
    [InlineData("_RTC_CheckStackVars((int)&stack0xfffffffc,(int *)&DAT_00403100);\n  Send(&stack0xfffffffc);")]
    public async Task Any_other_call_with_the_address_of_the_stack_can_read_a_variable(string call) =>
        (await StoredAsync($"  local_8 = GetLastError();\n  {call}")).Should().BeEmpty();

    /// <summary>zword declares the variables of the program inside of each function that uses them.</summary>
    [Fact]
    public async Task Variables_of_the_program_are_none_of_the_function()
    {
        static NativeFunction Zword(string body) => Function(0x401000, "") with { Name = "sub_401000", Pseudocode = $"// assumes: i386_cdecl\nuint32_t sub_401000() {{\n{body}\n}}" };

        (await NotesAsync(Zword("    extern uint32_t g_404000;\n    extern uint32_t g_404004, g_404008[4];\n    extern uint32_t Open(uint32_t);\n    g_404000 = GetLastError();\n    g_404004 = 5;\n    return 1;")))
            .Should().NotContain(n => n.Contains("nothing reads", StringComparison.Ordinal));
        (await NotesAsync(Zword("    extern uint32_t g_404000;\n    uint32_t v1;\n    g_404000 = 5;\n    v1 = GetLastError();\n    return 1;")))
            .Should().ContainSingle(n => n.Contains("nothing reads", StringComparison.Ordinal)).Which.Should().Contain("(v1)");
    }

    [Fact]
    public async Task What_is_missing_in_a_function_can_read_a_value()
    {
        (await StoredAsync("  iVar2 = 5;\n  Log(1);", "partial")).Should().BeEmpty();
        (await StoredAsync("  iVar2 = 5;\n  /* WARNING: Bad instruction - Truncating control flow here */\n  Log(1);")).Should().BeEmpty();
    }

    [Theory]
    [InlineData("iVar2 = 5;\n")]
    [InlineData("while (iVar2) {\n")]
    [InlineData("do iVar2 = 5;\n")]
    [InlineData("if (iVar2) goto LAB_1; else {\n")]
    [InlineData("switch(iVar2) { case 1: iVar2 = 5; break; default: continue;\n")]
    [InlineData("if (iVar2) while (iVar2) {\n")]
    [InlineData("LAB_1: iVar2 = GetLastError(); goto LAB_1;\n")]
    [InlineData("FUN_00401000(")]
    [InlineData("iVar2 = FUN_00401000(); exit(iVar2);\n")]
    public void Hostile_code_is_read_in_linear_time(string part) => LinearTime.Check(count => string.Concat(Enumerable.Repeat(part, count)), 100_000 / $"{part}".Length, body =>
    {
        static EvidenceFile File(string name) => new(Folder + name + ".c", "ValvePanel", "22", "33", "11", []);
        PseudocodeFacts.Extract([
            (File(Main), $"// function: {Main}\n// engine: ghidra, complete\n\nvoid {Main}(void)\n\n{{\n  int iVar2;\n  {body}\n}}\n"),
            (File("entry"), $"// function: entry\n// engine: ghidra, complete\n\nvoid entry(void)\n\n{{\n  int iVar2;\n  {body}\n}}\n")], "11");
    });
}
