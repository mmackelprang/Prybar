using FluentAssertions;
using Prybar.Core.Models;
using Prybar.Specification.Facts;
using Prybar.Tests.Probes;

namespace Prybar.Specification.Tests;

/// <summary>Facts from the pseudocode of the invented program ValvePanel.exe.</summary>
public sealed class PseudocodeFactsTests
{
    private const string Folder = "pseudocode/ValvePanel/";
    private const string Program = "11";
    private const string Partial = "The engine did not get all of this function, so what stands around it can be missing.";
    private const string OrderOfText = "This is the order of the text. Loops and jumps can change it.";
    private const string ByTool = "The pseudocode was made from the program by a tool, and it can be wrong.";
    private const string NoStart = "The function with which the program starts was not found. \"called by\" in the head of each file leads upwards.";

    private static (EvidenceFile File, string Text) File(string path, string text, params int[] changedLines) =>
        (new EvidenceFile(path, "ValvePanel", "22", "33", Program, changedLines), text);

    private static (EvidenceFile File, string Text) Range(string range = "0x400000 to 0x41F000") => File("program.txt", $"address range: {range}\n");

    /// <summary>One function with this body, whose first line is line 9.</summary>
    private static (EvidenceFile File, string Text) Function(string body, string name = "Panel::Send", string origin = "own", string engine = "ghidra, complete", string[]? texts = null, string file = "a") => File($"{Folder}{file}.c", $$"""
        // function: {{name}}
        // origin: {{origin}}
        // address: 0x{{AddressIn($"{name}")}}
        // engine: {{engine}}{{string.Concat((texts ?? []).Select(t => $"\n// text at {t}"))}}

        void f(void)

        {
        {{body}}
        }

        """.ReplaceLineEndings("\n"));

    private static string AddressIn(string name) => name.LastIndexOf("_00", StringComparison.Ordinal) is > 0 and var at ? name[(at + 1)..] : "00401000";

    private static FoundFacts Extract(params (EvidenceFile File, string Text)[] copies) => PseudocodeFacts.Extract([Range(), .. copies], Program);

    private static IReadOnlyList<SpecFact> Facts(string body, string[]? texts = null, string engine = "ghidra, complete") => Extract(Function(body, texts: texts, engine: engine)).Facts;

    private static string[] Values(IEnumerable<SpecFact> facts, FactKind kind) => [.. facts.Where(f => f.Kind == kind).Select(f => f.Value)];

    // ── Uses of Windows ──────────────────────────────────────────────────────

    [Fact]
    public void System_call_names_its_parameters()
    {
        var fact = Facts("""
              hFile = CreateFileA("\\\\.\\pipe\\ValvePanel",0xc0000000,0,(LPSECURITY_ATTRIBUTES)0x0,3,0,
                                  (HANDLE)0x0);
            """).Should().ContainSingle().Subject;

        fact.Should().BeEquivalentTo(new
        {
            Kind = FactKind.SystemCall, Subject = "Panel::Send", File = Folder + "a.c", Line = 9, Sha256 = Program, Evidence = EvidenceKind.Derivation, ByAgent = false, Limitations = Array.Empty<string>(),
            Value = """CreateFileA(lpFileName = "\\.\pipe\ValvePanel", dwDesiredAccess = 0xC0000000, dwShareMode = 0, lpSecurityAttributes = 0, dwCreationDisposition = 3, dwFlagsAndAttributes = 0, hTemplateFile = 0)""",
            Quote = "hFile = CreateFileA(\"\\\\\\\\.\\\\pipe\\\\ValvePanel\",0xc0000000,0,(LPSECURITY_ATTRIBUTES)0x0,3,0,\n(HANDLE)0x0);",
        });
    }

    [Theory]
    [InlineData("WaitNamedPipeA(\"\\\\\\\\.\\\\pipe\\\\ValvePanel\",5000,0x4117e0);", "WaitNamedPipeA(lpNamedPipeName = \"\\\\.\\pipe\\ValvePanel\", nTimeOut = 5000)")]
    [InlineData("Sleep(1000,0x4117e0,uVar1);", "Sleep(dwMilliseconds = 1000)")]
    [InlineData("Sleep(0x4117e0);", "Sleep(dwMilliseconds = (an address in the program))")]
    public void Return_address_is_no_argument(string call, string value) => Values(Facts(call), FactKind.SystemCall).Should().Equal(value);

    [Theory]
    [InlineData("WaitNamedPipeA(/* unknown arguments */);", "(not known)", "(not known)")]
    [InlineData("WaitNamedPipeA();", "(not known)", "(not known)")]
    [InlineData("WaitNamedPipeA(v1 /* , more arguments unknown */);", "(a variable or expression)", "(not known)")]
    [InlineData("WaitNamedPipeA(L\"valve\" /* 0x403000 */, /*?*/ 5);", "\"valve\"", "(not known)")]
    public void Unknown_arguments_are_said_to_be_unknown(string call, string first, string second) =>
        Values(Facts(call, engine: "zword, complete"), FactKind.SystemCall).Should().Equal($"WaitNamedPipeA(lpNamedPipeName = {first}, nTimeOut = {second})");

    [Theory]
    [InlineData("(*pcVar1)(5)", "(a variable or expression)")] // What a call through a pointer gives back.
    [InlineData("(**(code **)(iVar1 + 4))(5)", "(a variable or expression)")]
    [InlineData("(*DAT_00403000)(0)", "(a variable or expression)")]
    [InlineData("(DAT_00403000)(5)", "(a variable or expression)")]
    [InlineData("(pcVar1)(5)", "(a variable or expression)")]
    [InlineData("(uint)(*pcVar1)(1)", "(a variable or expression)")]
    [InlineData("(uint)(5)", "5")]
    [InlineData("(unsigned int)(5)", "5")]
    [InlineData("(char *)(5)", "5")]
    [InlineData("local_8", "(a variable or expression)")]
    [InlineData("&local_401000", "(a variable or expression)")] // A place on the stack.
    [InlineData("&local_8", "(a variable or expression)")]
    [InlineData("uVar1 + 1", "(a variable or expression)")]
    [InlineData("(DWORD)(uVar1 - 2)", "(a variable or expression)")]
    [InlineData("*(uint *)0x403000", "(a variable or expression)")]
    [InlineData("DAT_00403000", "(a variable or expression)")] // What lies there, not the address.
    [InlineData("(uVar1 != 0) ? 1 : 2", "(a variable or expression)")]
    [InlineData("(uVar1 & uVar2) - 1", "(a variable or expression)")] // Brackets around a value, not a cast.
    [InlineData("(uVar1 * uVar2) - 1", "(a variable or expression)")]
    [InlineData("(uVar1 & uVar2) & DAT_00403000", "(a variable or expression)")]
    [InlineData("(uVar1 & uVar2) & 5", "(a variable or expression)")]
    [InlineData("(DWORD)(uVar1 & uVar2) - 1", "(a variable or expression)")]
    [InlineData("(uVar1) - 1", "(a variable or expression)")]
    [InlineData("(uVar1) & 5", "(a variable or expression)")]
    [InlineData("(uVar1) & DAT_00403000", "(a variable or expression)")]
    [InlineData("(DAT_00403000) - 1", "(a variable or expression)")]
    [InlineData("(Panel::count) - 1", "(a variable or expression)")]
    [InlineData("(COUNT) - 1", "(a variable or expression)")] // Both engines write a cast directly before its value.
    [InlineData("(uint)-1", "-1")]
    [InlineData("(HANDLE)0xffffffff", "0xFFFFFFFF")]
    [InlineData("(DWORD)0x5", "5")]
    [InlineData("(LPCSTR)0x0", "0")]
    [InlineData("(Panel::Handle *)0x5", "5")]
    [InlineData("(Panel **)-1", "-1")]
    [InlineData("(unsigned int)-1", "-1")]
    [InlineData("(char *)&DAT_00403000", "(an address in the program)")]
    [InlineData("&DAT_00403000", "(an address in the program)")]
    [InlineData("&g_403000", "(an address in the program)")]
    [InlineData("FUN_00401000", "(an address in the program)")]
    [InlineData("thunk_FUN_00401000", "(an address in the program)")]
    [InlineData("&LAB_00401000", "(an address in the program)")]
    [InlineData("s_ready_00403000", "(an address in the program)")] // The name alone does not say what the text is.
    [InlineData("(uint32_t)0x3e8", "0x3E8")]
    [InlineData("(uint32_t)(uint64_t)(0x3e8)", "0x3E8")]
    [InlineData("10U", "10")]
    [InlineData("0x0", "0")]
    [InlineData("0x9ULL", "9")]
    [InlineData("-1", "-1")]
    [InlineData("(DWORD)-1", "-1")]
    [InlineData("0xffffffff", "0xFFFFFFFF")]
    [InlineData("L'\\\\'", "'\\\\'")]
    [InlineData("true", "true")]
    public void Value_of_an_argument_is_read_or_said_not_to_be_known(string argument, string value) =>
        Values(Facts($"Sleep({argument});"), FactKind.SystemCall).Should().Equal($"Sleep(dwMilliseconds = {value})");

    [Theory]
    [InlineData("&local_10068", "(a variable or expression)")]
    [InlineData("&auStack_10068", "(a variable or expression)")]
    [InlineData("&DAT_00403000", "(an address in the program)")]
    [InlineData("&PTR_FUN_00403000", "(an address in the program)")]
    [InlineData("FUN_00401000", "(an address in the program)")]
    public void Without_the_range_of_the_program_only_some_names_are_addresses(string argument, string value) =>
        Values(PseudocodeFacts.Extract([Function($"Sleep({argument});")], Program).Facts, FactKind.SystemCall).Should().Equal($"Sleep(dwMilliseconds = {value})");

    [Fact]
    public void Method_with_the_name_of_a_function_of_Windows_is_another_one()
    {
        var found = Extract(Function("this->send(1,2);\nobj.connect(1);\nx->exit(5);\nx->puts(\"open\");\nx->Sleep(1);", "main"));

        found.Facts.Select(f => (f.Kind, f.Value)).Should().Equal((FactKind.Text, "open"));
    }

    [Theory]
    [InlineData("own", 0)]
    [InlineData("unknown", 1)]
    [InlineData("library, but it can hold own code", 1)]
    public void Beside_own_functions_the_others_can_belong_to_the_compiler(string origin, int limitations)
    {
        const string Body = "Sleep(1);\nputs(\"open\");\nexit(1);";
        const string Other = "The function is not known to be the program's own. It can belong to the compiler or a library.";

        Extract(Function(Body, "Check", origin), Function("return;", file: "b")).Facts.Should().HaveCount(3).And.OnlyContain(f => f.Limitations.Count(l => l == Other) == limitations);
        // Without a debug file nothing is known to be own.
        Extract(Function(Body, "Check", "unknown")).Facts.Should().HaveCount(3).And.OnlyContain(f => f.Limitations.Count == 0);
    }

    [Fact]
    public void Names_of_fixed_numbers_of_Windows_are_fixed_values() =>
        Values(Facts("FindFirstFileExW(pwVar3,FindExInfoStandard,&local_260,FindExSearchNameMatch,(LPVOID)0x0,0);"), FactKind.SystemCall)
            .Should().Equal("FindFirstFileExW(lpFileName = (a variable or expression), fInfoLevelId = FindExInfoStandard, lpFindFileData = (a variable or expression), fSearchOp = FindExSearchNameMatch, lpSearchFilter = 0, dwAdditionalFlags = 0)");

    [Theory]
    [InlineData("&DAT_00403000", "DAT_00403000")]
    [InlineData("(LPCWSTR)&DAT_00403000", "DAT_00403000")]
    [InlineData("0x403000", "0x403000")]
    [InlineData("(uint64_t)0x403000", "0x403000")]
    [InlineData("s_C:\\_00403000", "s_C:\\_00403000")]
    [InlineData("u_C:__00403000", "u_C:__00403000")]
    public void Text_behind_an_address_is_given(string argument, string token)
    {
        var facts = Facts($"DeleteFileW({argument});", [$"{token}: \"C:\\\\valve \\\"1\\\".txt\""]);

        facts.Should().ContainSingle().Which.Value.Should().Be("""DeleteFileW(lpFileName = "C:\valve \"1\".txt")""");
    }

    [Fact]
    public void Text_that_zword_cut_is_taken_whole_from_the_head_or_not_at_all()
    {
        const string body = "puts(\"Usage: \" \"valve...\" /* 0x403000, truncated, 86 bytes */);";

        Facts(body, ["0x403000: \"Usage: valvepanel <name>\\n  /open\""]).Should().ContainSingle().Which.Value.Should().Be("Usage: valvepanel <name>\n  /open");

        var found = Extract(Function(body));
        found.Facts.Should().BeEmpty();
        found.Notes.Should().Contain("1 text was not read, because only its beginning is known: pseudocode/ValvePanel/a.c line 9.");
        Values(Facts("DeleteFileA(\"C:\\\\val...\" /* TRUNCATED STRING LITERAL */);"), FactKind.SystemCall).Should().Equal("DeleteFileA(lpFileName = (not known))");
    }

    [Fact]
    public void Words_of_the_engine_are_no_text_of_the_program() =>
        Facts("v1 = __opaque(\"instruction is not modeled\", memory);\ng(\"valve open\");").Should().ContainSingle().Which.Value.Should().Be("valve open");

    [Fact]
    public void Code_that_was_read_as_a_text_is_none()
    {
        // Ghidra writes four digits in a wide text. Characters for private use stand in no text.
        var found = Extract(Function("pw = L\"\u7c83\u4824\\xe82c\u2a4c\";\nDeleteFileW(L\"\u7c83\\xe82c\");\nputs(\"\\x1b[1mopen\");\ng(L\"\\x00e9t\\x00e9\");"));

        found.Facts.Select(f => f.Value).Should().BeEquivalentTo("DeleteFileW(lpFileName = (not known))", "\u001b[1mopen", "\u00e9t\u00e9");
        found.Notes.Should().NotContain(n => n.Contains("beginning", StringComparison.Ordinal));
        found.Notes.Should().Contain("2 texts were not read, because of their characters: they are icons, or code that the tool took for a text: pseudocode/ValvePanel/a.c line 9, 10.");
    }

    [Fact]
    public void Message_with_an_icon_is_noted_with_this_reason()
    {
        var found = Extract(Function("puts(L\"\\xe700 Save\");"));

        found.Facts.Should().BeEmpty();
        found.Notes.Should().Contain("1 text was not read, because of its characters: it is an icon, or code that the tool took for a text: pseudocode/ValvePanel/a.c line 9.")
            .And.NotContain(n => n.Contains("message", StringComparison.Ordinal));
    }

    [Fact]
    public void Stub_of_a_function_that_ends_the_program_has_no_note() =>
        Extract(Function("_exit(param_1);", "exit", "unknown")).Notes.Should().NotContain(n => n.Contains("exit code", StringComparison.Ordinal));

    [Fact]
    public void Call_inside_a_text_or_comment_is_none()
    {
        var facts = Facts("/* DeleteFileA(\"b\") */ printf(\"CreateFileA(x)\"); // ExitProcess(3)");

        facts.Should().ContainSingle().Which.Should().BeEquivalentTo(new { Kind = FactKind.Message, Value = "CreateFileA(x)" });
    }

    [Theory]
    [InlineData("own", 0)]
    [InlineData("unknown", 1)]
    [InlineData("library, but it can hold own code", 1)]
    public void Own_function_with_the_name_of_a_Windows_function_is_no_system_call(string origin, int calls)
    {
        var facts = Extract(Function("send(1,2,3,4);\nprintf(\"open\");\nexit(2);"), Function("return;", "send", origin, file: "b"), Function("return;", "printf", origin, file: "c"), Function("return;", "exit", origin, file: "d")).Facts;

        Values(facts, FactKind.SystemCall).Should().HaveCount(calls);
        Values(facts, FactKind.Message).Should().HaveCount(calls);
        Values(facts, FactKind.Failure).Should().HaveCount(calls);
    }

    [Fact]
    public void Own_function_counts_also_without_its_class_and_without_a_copy()
    {
        // Ghidra leaves out the class inside of the class.
        Values(Extract(Function("send(1);", "Net::Panel::Open"), Function("return;", "Net::send", file: "b")).Facts, FactKind.SystemCall).Should().BeEmpty();
        Values(Extract(Function("::send(1);", "Net::Panel::Open"), Function("return;", "Net::send", file: "b")).Facts, FactKind.SystemCall).Should().ContainSingle();
        Values(Extract(Function("send(1);"), File(Folder + "functions.txt", "send\town\tPanel.cpp\tno pseudocode\n")).Facts, FactKind.SystemCall).Should().BeEmpty();
    }

    [Fact]
    public void Stub_that_only_calls_on_gives_no_fact() => Extract(Function("exit(param_1);\nSleep(1);", "exit", "unknown")).Facts.Select(f => f.Kind).Should().Equal(FactKind.SystemCall);

    // ── Messages ─────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("printf(\"Valve %s is \\\"open\\\".\\n\",param_1);", "Valve %s is \"open\".\n")]
    [InlineData("wprintf(L\"open\");", "open")]
    [InlineData("puts(\"100 %\");", "100 %")]
    [InlineData("fputs(\"open\",(FILE *)&DAT_00403000);", "open")]
    [InlineData("fprintf(pFVar1,\"open %d\",5);", "open %d")]
    [InlineData("perror(\"open\");", "open")]
    [InlineData("MessageBoxA((HWND)0x0,\"open\",(LPCSTR)0x0,0x30);", "open")]
    [InlineData("MessageBoxW((HWND)0x0,L\"open\",(LPCWSTR)0x0,0x30);", "open")]
    [InlineData("OutputDebugStringA(\"open\");", "open")]
    [InlineData("OutputDebugStringW(L\"open\");", "open")]
    [InlineData("_printf(\"open\");", "open")]
    [InlineData("puts(\"op\" \"en\" /* 0x403000 */);", "open")]
    [InlineData("std::operator<<<std::char_traits<char>_>((basic_ostream<char,std::char_traits<char>_> *)&std::cout,\"open\");", "open")]
    [InlineData("std::operator<<((ostream *)cout_exref,\"open\");", "open")]
    [InlineData("std::operator<<(std::cerr,\"open\");", "open")]
    [InlineData("std::operator<<(wcout_exref,L\"open\");", "open")]
    public void Text_that_the_user_sees_is_a_message(string call, string text)
    {
        var fact = Facts(call).Should().ContainSingle().Subject;

        fact.Should().BeEquivalentTo(new { Kind = FactKind.Message, Value = text, Subject = "Panel::Send", Quote = call, Evidence = EvidenceKind.Derivation });
    }

    [Fact]
    public void Parts_that_go_to_one_stream_are_messages()
    {
        var facts = Facts("std::operator<<((ostream *)std::operator<<(std::basic_ostream<char>::operator<<(std::operator<<(std::cout,\"Valve \"),iVar1),\" open\"),\"\\n\");\nstd::operator<<(aoStack_10,\"in a file\");\noperator<<char>(cout,\"less\");");

        Values(facts, FactKind.Message).Should().BeEquivalentTo("Valve ", " open");
        Values(facts, FactKind.Text).Should().Equal("in a file", "less");
    }

    [Fact]
    public void Message_that_is_not_there_is_noted()
    {
        var found = Extract(Function("printf(pcVar1);\nprintf(\"%s\\n\",pcVar1);\nputs(\"\\n\");\nputs(/*?*/ \"open\");\nputs(bVar1 ? \"a\" : \"b\");"));

        Values(found.Facts, FactKind.Message).Should().BeEmpty();
        Values(found.Facts, FactKind.Text).Should().Equal("open", "a", "b");
        found.Notes.Should().Contain("4 messages were not read, because they are made at another place or while the program runs: pseudocode/ValvePanel/a.c line 9, 10, 12, 13.");
    }

    // ── Exit codes ───────────────────────────────────────────────────────────

    [Theory]
    [InlineData("exit(1);", "exit code 1")]
    [InlineData("exit(0);", "exit code 0")]
    [InlineData("_exit(0xff);", "exit code 255")]
    [InlineData("exit(-1);", "exit code -1")]
    [InlineData("exit(4294967295);", "exit code -1")]
    [InlineData("ExitProcess(0xFFFFFFFF);", "exit code -1")]
    [InlineData("exit(0xffffffffffffffff);", "exit code -1")]
    [InlineData("exit((int)0xfffffffe);", "exit code -2")]
    [InlineData("exit(-65536);", "exit code -65536")]
    [InlineData("exit(-65537);", "exit code 0xFFFEFFFF")]
    [InlineData("exit(65535);", "exit code 65535")]
    [InlineData("exit(65536);", "exit code 0x10000")]
    [InlineData("exit(-2147483645);", "exit code 0x80000003")]
    [InlineData("ExitProcess((UINT)0x10);", "exit code 16")]
    [InlineData("ExitProcess(0xc0000409);", "exit code 0xC0000409")]
    [InlineData("abort();", "aborts the program")]
    [InlineData("TerminateProcess(GetCurrentProcess(), 0xc0000409);", "exit code 0xC0000409")]
    [InlineData("TerminateProcess((HANDLE)0xffffffff,3);", "exit code 3")]
    [InlineData("TerminateProcess(hProcess,3);", "ends a process with exit code 3")]
    public void End_of_the_program_is_a_failure_with_its_exit_code(string call, string value)
    {
        var fact = Facts(call).Should().ContainSingle().Subject;

        fact.Should().BeEquivalentTo(new { Kind = FactKind.Failure, Value = value, Subject = "Panel::Send", Quote = call });
    }

    [Fact]
    public void Exit_code_that_is_not_there_is_noted()
    {
        var found = Extract(Function("exit(iVar1);\nExitProcess(/* unknown arguments */);\nexit(0x401000);\nTerminateProcess(hProcess,uExitCode);\nexit((uVar1 & uVar2) - 1);"));

        found.Facts.Should().BeEmpty();
        found.Notes.Should().Contain("5 exit codes were not read, because they are only known when the program runs: pseudocode/ValvePanel/a.c line 9, 10, 11, 12, 13.");
    }

    // ── Steps ────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("main")]
    [InlineData("wmain")]
    [InlineData("WinMain")]
    [InlineData("wWinMain")]
    public void Steps_are_the_calls_of_the_entry_function_in_their_order(string name)
    {
        var main = Function("""
              if (Panel::Check(Panel::Load(argv)) == 0) {
                FUN_00402000();
                memcpy(a,b,3);
                std::vector<int>::clear();
              }
              hFile = CreateFileA(pcVar1,0,0,0,0,0,0);
              GetLastError();
              thunk_FUN_00402000();
              uVar1 = CONCAT44(1,2);
              Panel::_vector_deleting_destructor_(this);
            """, name, file: "main");
        var found = Extract(main, Function("return;", "Panel::Check", file: "b"), Function("return;", "Panel::Load", file: "c"), Function("return;", "FUN_00402000", "unknown", file: "d"), Function("return;", "Panel::`vector_deleting_destructor'", "unknown", file: "e"),
            File(Folder + "functions.txt", "std::vector<int>::clear\tlibrary\tvector\tlibrary\nmemcpy\tunknown\t-\tstub\n"));

        var step = found.Facts.Should().ContainSingle(f => f.Kind == FactKind.Step).Subject;
        step.Subject.Should().Be(name);
        step.Value.Should().Be("Panel::Load → Panel::Check → unnamed function → CreateFileA → unnamed function → Panel::`vector_deleting_destructor'");
        step.Limitations.Should().Equal(OrderOfText);
        found.Notes.Should().NotContain(NoStart);
    }

    [Fact]
    public void Messages_and_exits_are_no_steps()
    {
        var main = Function("puts(\"a\");\n_printf(\"b\");\nstd::operator<<(std::cout,\"c\");\nCloseValve();\nSleep(1);\nfail();\nTerminateProcess(h,1);\nabort();\nexit(1);", "main", file: "main");
        string[] unknown = ["puts", "_printf", "std::operator<<", "CloseValve", "TerminateProcess", "abort", "exit"];

        var facts = Extract([main, .. unknown.Select((n, i) => Function("return;", n, "unknown", file: $"f{i}")), Function("return;", "fail", file: "g")]).Facts;

        Values(facts, FactKind.Step).Should().Equal("CloseValve → Sleep → fail");
        // An own function with such a name is a step.
        Values(Extract(Function("puts(1);\nexit(1);", "main"), Function("return;", "exit", file: "b")).Facts, FactKind.Step).Should().Equal("exit");
    }

    [Fact]
    public void Long_steps_and_long_lines_are_cut()
    {
        var facts = Extract(Function(string.Concat(Enumerable.Range(0, 3000).Select(n => $"Sleep({n + 10});")), "main")).Facts;

        var step = facts.Single(f => f.Kind == FactKind.Step);
        step.Value.Length.Should().BeInRange(1500, 2100);
        step.Value.Should().MatchRegex("^Sleep → Sleep → .* → Sleep → and [0-9]+ more calls$");
        var (shown, more) = (step.Value.Split(" → ").Length - 1, int.Parse(step.Value.Split(' ')[^3], System.Globalization.CultureInfo.InvariantCulture));
        (shown + more).Should().Be(3000);
        // The quote begins at the call, so that it holds what the fact says.
        facts.Where(f => f.Kind == FactKind.SystemCall).Should().OnlyContain(f => f.Quote.Length <= 2000 && f.Quote.StartsWith(f.Value.Replace("dwMilliseconds = ", "", StringComparison.Ordinal), StringComparison.Ordinal));
    }

    [Fact]
    public void Quote_of_the_steps_is_the_signature()
    {
        var file = File(Folder + "main.c", "// function: main\n// origin: own\n// engine: ghidra, partial\n\n\nint __cdecl main(int argc,char **argv)\n\n{\n  Sleep(1);\n}\n");

        var step = Extract(file).Facts.Single(f => f.Kind == FactKind.Step);
        (step.Quote, step.Line).Should().Be(("int __cdecl main(int argc,char **argv)", 6));
        step.Limitations.Should().Equal(OrderOfText, Partial);
    }

    [Theory]
    [InlineData("Panel::main", Program)] // A method is not where the program starts.
    [InlineData("FUN_00401000", Program)]
    [InlineData("main", "99")] // The one of a library.
    public void Without_an_entry_function_there_is_a_note(string name, string sha)
    {
        var function = Function("Sleep(1);", name);
        var found = PseudocodeFacts.Extract([Range(), (function.File with { BinarySha256 = sha }, function.Text), Function("return;", "Open", file: "b")], Program);

        found.Facts.Should().NotContain(f => f.Kind == FactKind.Step);
        found.Notes.Should().Contain(NoStart).And.Contain(ByTool);
    }

    [Fact]
    public void Entry_function_without_known_steps_is_noted()
    {
        Extract(Function("GetLastError();", "main")).Notes.Should().Contain("No steps of main were found, because none of its calls is known to lead to a function of the program.").And.NotContain(NoStart);
        Extract(Function("return;"), File(Folder + "functions.txt", "main\town\tPanel.cpp\tno pseudocode\n")).Notes.Should().Contain("The steps of main are not known, because its pseudocode is missing.").And.NotContain(NoStart);
        var hidden = File(Folder + "main.c", "// function: main\n\nint main()\n{\n  Sleep(1);\n  [REDACTED]\n}\n", 6);
        var found = Extract(hidden);
        found.Facts.Should().NotContain(f => f.Kind == FactKind.Step);
        found.Notes.Should().Contain("The steps of main were left out: a line of it is hidden.");
    }

    // ── Names and texts ──────────────────────────────────────────────────────

    [Fact]
    public void Generated_names_are_not_in_subject_or_value()
    {
        var names = new[] { "FUN_00401000", "sub_401000", "Panel::FUN_00401000", "Catch_All@00401000", "Unwind@00401000", "thunk_FUN_00401000" };
        var files = names.Select((n, i) => Function($"printf(\"open {i}\");\nReadFileEx(h,&DAT_00403000,FUN_00401000,&LAB_00401000,FUN_00401000);\ng(\"text {i}\");", n, "unknown", file: $"f{i}")).ToList();
        files.Add(Function(string.Concat(names.Select(n => n + "();\n")), "main", file: "main"));

        var facts = Extract([.. files]).Facts;

        facts.Should().OnlyContain(f => f.Subject == "unnamed function" || f.Subject == "main");
        facts.Should().OnlyContain(f => !f.Value.Contains("00401000") && !f.Value.Contains("sub_") && !f.Value.Contains("00403000"));
        facts.Single(f => f.Kind == FactKind.Step).Value.Should().Be(string.Join(" → ", names.Select(_ => "unnamed function")));
    }

    [Fact]
    public void Every_other_text_of_an_own_function_is_a_text_once()
    {
        var facts = Extract(
            Function("""
                  g("ready");
                  pwVar1 = u_PATHEXT_00403020;
                  printf("Open %s","ready");
                  h(0x403040, &DAT_00403060, DAT_00403080, uVar1 & 0x3f, 'x', "", " ");
                  g("ready");
                  WaitNamedPipeA("pipe",1);
                  strlen("pipe");
                """, texts: ["u_PATHEXT_00403020: \"PATH EXT\"", "0x403040: \"line one\\nline two\"", "DAT_00403060: \"behind\"", "DAT_00403080: \"a value\""]),
            Function("g(\"of a library\");", "std::copy", "library, but it can hold own code", file: "b"),
            Function("g(\"not certain\");", "Other", "unknown", file: "c")).Facts;

        Values(facts, FactKind.Text).Should().Equal("ready", "PATH EXT", "ready", "line one\nline two", "behind", "ready");
        FactMerger.Merge(null, "ValvePanel.exe", new FoundFacts(facts, []), f => f, new OwnerAnswers()).Spec.Facts.Count(f => f.Kind == FactKind.Text).Should().Be(4);
        facts.Where(f => f.Kind == FactKind.Text).Should().OnlyContain(f => f.Subject == "Panel::Send");
    }

    [Fact]
    public void Texts_of_functions_that_are_not_known_to_be_own_are_counted() =>
        Extract(Function("g(\"own\");"), Function("g(\"one\");\ng(\"two\");\ng(\"one\");\nputs(\"three\");", "Other", "unknown", file: "b")).Notes
            .Should().Contain("2 texts were left out, because they are in functions that are not known to be the program's own: pseudocode/ValvePanel/b.c line 9, 10.");

    [Fact]
    public void Without_own_functions_the_texts_of_all_are_taken() =>
        Values(Extract(Function("g(\"one\");", origin: "unknown"), Function("g(\"two\");", "std::copy", "library, but it can hold own code", file: "b")).Facts, FactKind.Text).Should().Equal("one", "two");

    [Fact]
    public void Only_the_first_500_texts_are_facts()
    {
        string Calls(int first, int count) => string.Concat(Enumerable.Range(first, count).Select(n => $"g(\"text {n}\");\n"));

        var found = Extract(Function(Calls(0, 499)), Function(Calls(0, 1) + Calls(1000, 7) + Calls(1000, 2), file: "b"));

        found.Facts.Select(f => (f.Subject, f.Value)).Distinct().Should().HaveCount(500);
        found.Facts.Should().Contain(f => f.Value == "text 1000").And.NotContain(f => f.Value == "text 1001");
        found.Notes.Should().Contain("6 more texts in the code were left out, because only the first 500 are facts.");
    }

    // ── What is not certain or hidden ────────────────────────────────────────

    [Theory]
    [InlineData("ghidra, partial", "")]
    [InlineData("zword, unsupported", "")]
    [InlineData("ghidra, complete", "/* WARNING: Could not recover jumptable at 0x00401a30. Too many branches */")]
    [InlineData("ghidra, complete", "/* WARNING: Bad instruction - Truncating control flow here */")]
    [InlineData("ghidra, complete", "/* WARNING: Control flow encountered bad instruction data */")]
    [InlineData("ghidra, complete", "/* WARNING: Removing unreachable block (ram,0x00401a30) */")]
    [InlineData("ghidra, complete", "/* WARNING: Unknown calling convention -- yet parameter storage is locked */")]
    public void Function_that_is_not_complete_gives_a_limitation(string engine, string warning)
    {
        var facts = Extract(Function($"Sleep(1);\nputs(\"open\");\nexit(1);\ng(\"text\");\n{warning}", engine: engine)).Facts;

        facts.Select(f => f.Kind).Should().BeEquivalentTo([FactKind.SystemCall, FactKind.Message, FactKind.Failure, FactKind.Text]);
        facts.Should().OnlyContain(f => f.Limitations.SequenceEqual(new[] { Partial }));
    }

    [Theory]
    [InlineData("/* WARNING: Function: __security_check_cookie replaced with injection: security_check_cookie */")]
    [InlineData("/* WARNING: Subroutine does not return */")]
    [InlineData("puts(\"/* WARNING: Bad instruction */\");")]
    public void Harmless_warning_gives_no_limitation(string line) => Facts($"{line}\nSleep(1);").Should().OnlyContain(f => f.Limitations.Count == 0);

    [Fact]
    public void Hidden_value_gives_no_fact()
    {
        const string body = """
            puts("[REDACTED]");
            CreateFileA("[REDACTED]",1,
              2);
            g("Server=valves;Password=[REDACTED]");
            DeleteFileA(s_[REDACTED]_00403000);
            DeleteFileA(&DAT_00403010);
            Sleep(1);
            """;
        var function = Function(body, texts: ["s_[REDACTED]_00403000: \"[REDACTED]\"", "DAT_00403010: \"[REDACTED]\""]);

        var found = Extract((function.File with { ChangedLines = [5, 6, 11, 12, 14, 15] }, function.Text));

        found.Facts.Select(f => f.Value).Should().Equal("Sleep(dwMilliseconds = 1)");
        found.Notes.Should().Contain("pseudocode/ValvePanel/a.c: 5 facts were left out, because a value in their lines is hidden.");
    }

    // ── The whole run ────────────────────────────────────────────────────────

    [Fact]
    public async Task New_words_for_a_value_that_is_not_in_the_call_cost_no_id()
    {
        using var project = new ValvePanelProject();
        project.Write([ValvePanelProject.Main, ValvePanelProject.Send, ValvePanelProject.Unnamed]);
        var spec = (await project.ReadFactsAsync()).Changes.Spec;
        var fact = spec.Facts.Single(f => f.Value.Contains("(a variable or expression)", StringComparison.Ordinal));
        var before = spec with { Facts = [.. spec.Facts.Select(f => f with { Value = f.Value.Replace("(a variable or expression)", "(not a fixed value)", StringComparison.Ordinal) })] };
        before.Should().NotBeEquivalentTo(spec);
        await project.Store.SaveAsync(before);

        var again = (await project.ReadFactsAsync()).Changes;

        (again.Added.Count, again.Gone.Count).Should().Be((0, 0));
        again.Spec.Facts.Should().BeEquivalentTo(spec.Facts);
        again.Spec.Facts.Single(f => f.Id == fact.Id).Value.Should().Be(fact.Value);
    }

    [Fact]
    public async Task Facts_of_a_project_keep_their_ids_when_the_addresses_move()
    {
        using var project = new ValvePanelProject();
        var unnamed = ValvePanelProject.Unnamed with { Pseudocode = $"\nvoid FUN_00402000(void)\n\n{{\n  puts(&DAT_{ValvePanelProject.ReadyAddress});\n}}\n" };
        project.Write([ValvePanelProject.Main, ValvePanelProject.Send, unnamed]);

        var facts = (await project.ReadFactsAsync()).Changes.Spec.Facts;

        facts.Where(f => f.Kind != FactKind.Metadata).Select(f => (f.Kind, f.Subject, f.Value)).Should().BeEquivalentTo([
            (FactKind.SystemCall, "Panel::Send", """CreateFileA(lpFileName = "\\.\pipe\ValvePanel", dwDesiredAccess = 0xC0000000, dwShareMode = 0, lpSecurityAttributes = 0, dwCreationDisposition = 3, dwFlagsAndAttributes = 0, hTemplateFile = 0)"""),
            (FactKind.SystemCall, "Panel::Send", "WriteFile(hFile = (a variable or expression), lpBuffer = \"ready\n\", nNumberOfBytesToWrite = 7, lpNumberOfBytesWritten = 0, lpOverlapped = 0)"),
            (FactKind.Message, "main", "Valve %s set.\n"), (FactKind.Message, "unnamed function", "ready\n"), (FactKind.Step, "main", "Panel::Send")]);
        (await SpecCheck.RunAsync((await project.Store.LoadAsync())!, new OwnerAnswers(), project.Store.Folder)).Should().NotContain(p => p.Message.Contains("quote", StringComparison.Ordinal));

        // The same program, built with sixteen bytes more in front of its texts and code.
        static string Moved(string code) => code.Replace("00403010", "00403020", StringComparison.Ordinal).Replace("00403000", "00403010", StringComparison.Ordinal).Replace("00402000", "00402010", StringComparison.Ordinal);
        project.Write([.. new[] { ValvePanelProject.Main, ValvePanelProject.Send, unnamed }.Select(f => f with { Name = Moved(f.Name), EntryAddress = Moved(f.EntryAddress), Pseudocode = Moved(f.Pseudocode!) })],
            new TestPe.Extras { Data = [.. new byte[16], .. ValvePanelProject.Texts] });
        var again = (await project.ReadFactsAsync()).Changes;

        (again.Added.Count, again.Gone.Count).Should().Be((0, 0));
        again.Spec.Facts.Select(f => f.Id).Should().BeEquivalentTo(facts.Select(f => f.Id));
        again.Spec.Notes.Count(n => n == ByTool).Should().Be(1);
    }

    [Theory]
    [InlineData("CreateFileA(")]
    [InlineData("puts((((")]
    [InlineData("std::operator<<(")]
    [InlineData("\"a\" ")]
    [InlineData("g(\"a\");")]
    [InlineData("Sleep((HANDLE)(")]
    [InlineData("A::")]
    [InlineData("printf(\"%s\",x),")]
    public void Hostile_code_is_read_in_linear_time(string part) => LinearTime.Check(count => string.Concat(Enumerable.Repeat(part, count)) + new string(')', count), 200_000 / $"{part}".Length,
        text => Extract(Function("main(" + text + ");", "main")));

    [Fact]
    public void Thousands_of_functions_are_read_in_linear_time() => LinearTime.Check(count => new string('x', count), 5_000, text =>
        Extract([.. Enumerable.Range(0, text.Length).Select(n => Function($"  FUN_{n:x8}();\n  puts(\"open {n}\");\n  puts(pcVar1);", $"FUN_{n + 1:x8}", "unknown", file: $"f{n}"))]));
}
