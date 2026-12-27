using System.Diagnostics;
using FluentAssertions;
using Prybar.Core.Models;
using Prybar.Export;
using Prybar.Native;
using Prybar.Specification.Facts;
using Prybar.Tests.Probes;
using static Prybar.Specification.Tests.SpecFolder;

namespace Prybar.Specification.Tests;

/// <summary>Quotes from the pseudocode of the invented program ValvePanel.exe.</summary>
public sealed class PseudocodeQuoteTests : IDisposable
{
    private const string Copy = "pseudocode/ValvePanel/Panel__Send.c";

    // The first line of the code is 9.
    private const string Send = """
        // function: Panel::Send
        // signature: int Panel::Send(char * param_1)
        // name: from the debug file
        // origin: own
        // address: 0x00401A20
        // engine: ghidra, complete
        // text at DAT_00403000: "ready\n"


        /* WARNING: Unknown calling convention */

        int __cdecl Panel::Send(char *param_1)

        {
          int iVar1;
          undefined4 *puVar2;
          HWND hWnd;
          code *pcVar3;
          undefined1 auStack_c [4];

          iVar1 = ReadSetting(&DAT_00403010,0x20,0,
                              (LPCSTR)0x0,3,0,(HWND)0x0);
          Close();
          switch(iVar1) {
          case 1:
            (*pcVar3)(1);
            break;
          default:
            iVar1 = iVar1 +
                    puVar2;
          }
        LAB_00401b30:
          iVar1 = iVar1 + 1;
          do {
            if ((puVar2 == (undefined4 *)0x0) ||
               (iVar1 = GetLastError(), iVar1 == 0x50)) {
              printf("Log of %s is full; {stop}\n",param_1);
              break;
            }
            else {
              Close();
              iVar1 = Close();
              goto LAB_00401b30;
            }
          } while (iVar1 < 5);
          return 0;
        }
        """;

    private readonly ValvePanelProject _project = new();

    public void Dispose() => _project.Dispose();

    private static SpecFact Quote(string quote, string subject = "Panel::Send", int line = 1, string file = Copy) =>
        Fact("F-1", FactKind.Code, quote, line, file) with { Subject = subject };

    private static (SpecFact? Fact, string Property, string Problem) Place(SpecFact fact, string text = Send) =>
        new CitedFile(new EvidenceFile(fact.File, "ValvePanel", "", "", SourceSamples.Sha, []), text.ReplaceLineEndings("\n")).Place(fact);

    private static int LineOf(string line) => Send.ReplaceLineEndings("\n").Split('\n').Index().First(l => l.Item.Trim() == line).Index + 1;

    // ── What is quoted ───────────────────────────────────────────────────────

    [Theory]
    [InlineData("printf(\"Log of %s is full; {stop}\\n\",param_1);")]
    [InlineData("goto LAB_00401b30;")]
    [InlineData("} while (iVar1 < 5);")]
    [InlineData("switch(iVar1) {")]
    [InlineData("case 1:")]
    [InlineData("(*pcVar3)(1);")]
    [InlineData("iVar1 = iVar1 + 1;")]
    [InlineData("return 0;")]
    [InlineData("int __cdecl Panel::Send(char *param_1)")]
    public void Quote_of_whole_lines_is_found_with_its_line(string quote)
    {
        var (fact, _, problem) = Place(Quote($"  {quote} "));

        problem.Should().BeEmpty();
        (fact!.Line, fact.Quote, fact.Sha256).Should().Be((LineOf(quote), quote, SourceSamples.Sha));
    }

    [Theory]
    [InlineData("iVar1 = ReadSetting(&DAT_00403010,0x20,0,\n(LPCSTR)0x0,3,0,(HWND)0x0);")]
    [InlineData("if ((puVar2 == (undefined4 *)0x0) ||\n   (iVar1 = GetLastError(), iVar1 == 0x50)) {")]
    [InlineData("iVar1 = iVar1 +\npuVar2;")]
    public void Statement_over_several_lines_can_be_quoted(string quote) => Place(Quote(quote)).Fact!.Line.Should().Be(LineOf(CitedFile.LinesOf(quote)[0]));

    [Theory]
    [InlineData("}")]
    [InlineData("{")]
    [InlineData("else {")]
    [InlineData("do {")]
    [InlineData("break;", 27)]
    [InlineData("default:")]
    [InlineData("LAB_00401b30:")]
    [InlineData("int iVar1;")]
    [InlineData("undefined1 auStack_c [4];")]
    [InlineData("int iVar1;\nundefined4 *puVar2;")]
    [InlineData("// origin: own")]
    [InlineData("// text at DAT_00403000: \"ready\\n\"")]
    [InlineData("/* WARNING: Unknown calling convention */")]
    [InlineData("iVar1 = ReadSetting(&DAT_00403010,0x20,0,")]
    [InlineData("(LPCSTR)0x0,3,0,(HWND)0x0);")]
    [InlineData("if ((puVar2 == (undefined4 *)0x0) ||")]
    [InlineData("(iVar1 = GetLastError(), iVar1 == 0x50)) {")]
    [InlineData("iVar1 = iVar1 +")]
    [InlineData("puVar2;")]
    public void Quote_that_proves_nothing_is_refused(string quote, int line = 1)
    {
        var (fact, property, problem) = Place(Quote(quote, line: line));

        fact.Should().BeNull();
        (property, problem).Should().Be(("quote", "this proves nothing: it is only a comment, a line of the head, a brace, a label, a declaration without a value, or a piece of a statement. Quote the whole statement with all of its lines; if that is not enough, add the condition or line before it."));
    }

    [Theory]
    [InlineData("(LPCSTR)0x0,3,0,(HWND)0x0);\nClose();\nswitch(iVar1) {")]
    [InlineData("puVar2;\n}\nLAB_00401b30:\niVar1 = iVar1 + 1;\ndo {\nif ((puVar2 == (undefined4 *)0x0) ||\n(iVar1 = GetLastError(), iVar1 == 0x50)) {")]
    [InlineData("return 0;\n}", true)]
    [InlineData("iVar1 = Close();\ngoto LAB_00401b30;\n}\n} while (iVar1 < 5);\nreturn 0;", true)]
    [InlineData("Close();\nswitch(iVar1) {\ncase 1:", true)]
    [InlineData("break;\ndefault:\niVar1 = iVar1 +")]
    [InlineData("(*pcVar3)(1);\nbreak;\ndefault:\niVar1 = iVar1 +")]
    [InlineData("int iVar1;\nundefined4 *puVar2;\nHWND hWnd;\ncode *pcVar3;\nundefined1 auStack_c [4];\n\niVar1 = ReadSetting(&DAT_00403010,0x20,0,")]
    public void Quote_cannot_begin_or_end_inside_a_statement(string quote, bool isWhole = false)
    {
        var (fact, _, problem) = Place(Quote(quote));

        (fact is not null).Should().Be(isWhole);
        if (!isWhole)
            problem.Should().NotBeEmpty();
    }

    [Fact]
    public void Whole_statement_beside_a_piece_of_another_one_is_refused_with_the_reason() =>
        Place(Quote("(*pcVar3)(1);\nbreak;\ndefault:\niVar1 = iVar1 +")).Problem.Should().Be("its first or last line is only a piece of a statement. Quote the whole statement with all of its lines, or leave it out.");

    [Fact]
    public void Pieces_around_a_hidden_line_and_at_the_end_cannot_be_quoted()
    {
        var file = Read("  Log(1);\n  Open(1,\n  [REDACTED: this line held a credential]\n  2);\n  Close();\n  Send(1,", 6);

        (file.Says(4, 4), file.Says(4, 5), file.Says(7, 8), file.Says(8, 8), file.Says(8, 9)).Should().Be((true, false, false, true, false));
    }

    [Theory]
    [InlineData("void f(void)")]
    [InlineData("undefined4 f()")]
    public void Signature_without_parameters_proves_nothing(string signature) =>
        Place(Quote(signature, "f"), $"// function: f\n\n{signature}\n\n{{\n  return;\n}}\n").Problem.Should().StartWith("this proves nothing");

    [Theory]
    [InlineData("printf(\"Log of %s is full; {stop}\\n\",param_1)")] // Without its last sign
    [InlineData("GetLastError()")]
    [InlineData("iVar1 < 5")]
    [InlineData("ReadSetting(&DAT_00403010,0x20,0,\n(LPCSTR)0x0,3,0,(HWND)0x0);")]
    [InlineData("switch(iVar1) {\ncase")]
    public void Part_of_a_line_is_not_found(string quote) => Place(Quote(quote)).Problem.Should().Be($"this is not in {Copy}, compared by whole lines. Copy all of its lines from there exactly.");

    [Fact]
    public void Same_line_in_several_places_needs_its_number()
    {
        // "iVar1 = Close();" holds these words too, but it is another line.
        Place(Quote("Close();")).Problem.Should().Be($"the quote is not at line 1 of {Copy}, but at lines 23, 41. Give the line that is meant.");
        Place(Quote("Close();", line: 41)).Fact!.Line.Should().Be(41);
    }

    [Theory]
    [InlineData("Send")]
    [InlineData("Panel::Close")]
    [InlineData("Panel.Send")]
    public void Wrong_function_is_refused_and_the_right_one_named(string subject)
    {
        var (fact, property, problem) = Place(Quote("return 0;", subject));

        (fact, property).Should().Be((null, "subject"));
        problem.Should().Be("it has to be the function that holds the quote. Here that is Panel::Send.");
    }

    [Fact]
    public void List_of_the_functions_that_were_not_copied_is_no_code()
    {
        var (fact, property, problem) = Place(Quote("exit(1);", file: "pseudocode/ValvePanel/functions.txt"), "exit(1);");

        (fact, property).Should().Be((null, "file"));
        problem.Should().Contain("functions.txt").And.Contain("no code");
    }

    // ── Tokens and calls ─────────────────────────────────────────────────────

    /// <summary>Reads code as the body of a function that begins in line 3.</summary>
    private static PseudocodeFile Read(string body, params int[] changed) =>
        PseudocodeFile.Parse(new EvidenceFile(Copy, "ValvePanel", "", "", "", changed), $"// function: f\n\nint f(int a) {{\n{body}\n}}\n");

    /// <summary>Each call with its line and arguments.</summary>
    private static string[] CallsOf(PseudocodeFile file) => [.. file.Calls.Select(c => $"{c.Line} {c.Name}({string.Join(" | ", c.Arguments.Select(a => string.Join(' ', a.Select(t => t.Text))))})")];

    [Fact]
    public void Head_says_what_the_function_is()
    {
        var file = PseudocodeFile.Parse(new EvidenceFile(Copy, "", "", "", "", []), Send.ReplaceLineEndings("\n"));

        (file.Function, file.IsGeneratedName, file.Origin, file.IsPartial, file.FirstCodeLine).Should().Be(("Panel::Send", false, CodeOrigin.Own, false, 9));
        file.Tokens[0].Should().Be(new PseudoToken("int", PseudoTokenKind.Word, 12, file.Text.IndexOf("int __cdecl", StringComparison.Ordinal), file.Text.IndexOf(" __cdecl", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("// function: FUN_1\n// name: made up by the engine\n// origin: unknown\n// engine: zword, partial\n\nx", "FUN_1", true, CodeOrigin.Unknown, true, 6)]
    [InlineData("// function: f\n// function: g\n// origin: library, but it can hold own code\n// engine: zword, complete\n\nx", "f", false, CodeOrigin.Library, false, 6)]
    [InlineData("// function: f", "f", false, CodeOrigin.Unknown, true, 2)] // Cut off.
    [InlineData("x\n// function: f", "", false, CodeOrigin.Unknown, true, 1)]
    [InlineData("", "", false, CodeOrigin.Unknown, true, 1)]
    public void Any_head_can_be_read(string text, string function, bool isGenerated, CodeOrigin origin, bool isPartial, int first)
    {
        var file = PseudocodeFile.Parse(new EvidenceFile(Copy, "", "", "", "", []), text);

        (file.Function, file.IsGeneratedName, file.Origin, file.IsPartial, file.FirstCodeLine).Should().Be((function, isGenerated, origin, isPartial, first));
        file.Calls.Should().BeEmpty();
    }

    [Theory]
    [InlineData("""x("a\"b",1);""", "x", "(", """
        "a\"b"
        """, ",", "1", ")", ";")]
    [InlineData("""x('"',1);""", "x", "(", "'\"'", ",", "1", ")", ";")]
    [InlineData("""x('\'',L'\\',1);""", "x", "(", """'\''""", ",", """L'\\'""", ",", "1", ")", ";")]
    [InlineData("x(L\"x\",u8\"y\",1);", "x", "(", "L\"x\"", ",", "u8\"y\"", ",", "1", ")", ";")]
    [InlineData("x(\"/* no comment */\",1);", "x", "(", "\"/* no comment */\"", ",", "1", ")", ";")]
    [InlineData("x(1,\"no end);", "x", "(", "1", ",", "\"no end);")]
    [InlineData("x(\"at the end\\", "x", "(", "\"at the end\\")]
    public void Tokens_do_not_end_at_a_quote_inside_a_text(string code, params string[] expected)
    {
        var file = Read(code + "\n  y(2);");

        file.Tokens.Where(t => t.Line == 4).Select(t => t.Text).Should().Equal(expected);
        CallsOf(file).Should().Contain("5 y(2)");
    }

    [Theory]
    [InlineData("std::operator<<(a,b);", "std::operator<<", 2)]
    [InlineData("std::operator<<<std::char_traits<char>>(a,b);", "std::operator<<<std::char_traits<char>>", 2)]
    [InlineData("std::operator<<char>(a,b);", "std::operator<<char>", 2)]
    [InlineData("std::basic_ostream<char,std::char_traits<char>_>::operator<<(a,b);", "std::basic_ostream<char,std::char_traits<char>_>::operator<<", 2)]
    [InlineData("std::for_each<char**,Panel>(a,b);", "std::for_each<char**,Panel>", 2)]
    [InlineData("Panel::operator()(a);", "Panel::operator()", 1)]
    [InlineData("Panel::operator->(a);", "Panel::operator->", 1)]
    [InlineData("Panel::~Panel(a);", "Panel::~Panel", 1)]
    [InlineData("Panel::`scalar_deleting_destructor'(a,1);", "Panel::`scalar_deleting_destructor'", 2)]
    [InlineData("`anonymous_namespace'::Open(a);", "`anonymous_namespace'::Open", 1)]
    [InlineData("`dynamic_atexit_destructor_for_'count''(a);", "`dynamic_atexit_destructor_for_'count''", 1)]
    [InlineData("?Send@Panel@@QAEHXZ(a);", "?Send@Panel@@QAEHXZ", 1)]
    [InlineData("a_function_with_a_long_name\n          (a,b);", "a_function_with_a_long_name", 2)]
    [InlineData("~Panel(a);", "~Panel", 1)]
    [InlineData("~Box<Panel>(a);", "~Box<Panel>", 1)]
    [InlineData("Box<Panel>::Box<Panel><char>(a,b);", "Box<Panel>::Box<Panel><char>", 2)]
    [InlineData("(anonymous_namespace)::Open(a);", "(anonymous_namespace)::Open", 1)]
    [InlineData("Panel::(anonymous_namespace)::Open(a);", "Panel::(anonymous_namespace)::Open", 1)]
    [InlineData("Panel::<lambda_1>::operator()(a,b);", "Panel::<lambda_1>::operator()", 2)]
    [InlineData("<lambda_1>::operator()(a,b);", "<lambda_1>::operator()", 2)]
    [InlineData("operator_new[](a);", "operator_new[]", 1)]
    [InlineData("operator_delete[](a);", "operator_delete[]", 1)]
    [InlineData("Panel::operator_char_*(a);", "Panel::operator_char_*", 1)]
    [InlineData("Send(s_can't_open_\"%s\",_(try_again)_00403000,1);", "Send", 2)]
    [InlineData("Send(s_[REDACTED]_00403000,1);", "Send", 2)]
    [InlineData("Send(s_count,s_ready_00403000);", "Send", 2)]
    [InlineData("s_send(a,PTR_00403000);", "s_send", 2)]
    [InlineData("Send(s_count,DAT_00403000);", "Send", 2)]
    [InlineData("Send();", "Send", 0)]
    [InlineData("Send(/* unknown arguments */);", "Send", 0)]
    [InlineData("Send((HANDLE)0x0,(a,b),c[1]);", "Send", 3)]
    public void Name_of_a_call_is_one_word(string code, string name, int arguments)
    {
        var file = Read("  " + code);
        var call = file.Calls.Should().ContainSingle().Which;

        (call.Name, call.Arguments.Count, call.Line).Should().Be((name, arguments, 4));
        file.Text[call.Start..call.End].Should().Be($"{code}"[..^1]);
    }

    [Theory]
    [InlineData("Panel::\n  Panel(a);", "Panel::Panel")]
    [InlineData("Panel::\n  ~Panel(a);", "Panel::~Panel")]
    [InlineData("std::Box<char>::\n  ~Box<char>\n  (a);", "std::Box<char>::~Box<char>")]
    [InlineData("valves::\n  Panel::\n  Open(a);", "valves::Panel::Open")]
    public void Name_goes_on_behind_a_line_break(string code, string name)
    {
        var file = Read($"  {code}\n  Next(1);");
        var call = file.Calls[0];
        var breaks = code.Count(c => c == '\n');

        (call.Name, call.Line, file.Text[call.Start..call.End]).Should().Be((name, 4, code[..^1]));
        file.Calls[1].Line.Should().Be(5 + breaks);
        (file.Says(4, 4 + breaks), file.Says(4, 4), file.Says(5, 4 + breaks)).Should().Be((true, false, false));
        file.Tokens.Should().OnlyContain(t => t.End > t.Start && !t.Text.Contains('\n'));
    }

    [Theory]
    [InlineData("x = ~f(a);", "f")]
    [InlineData("return ~f(a);", "f")]
    [InlineData("x = a ? b : ~f(a);", "f")]
    [InlineData("x = (uint)~f(a);", "f")]
    [InlineData("for (; ~f(a); ) {", "f")]
    [InlineData("if (~f(a)) {", "f")]
    [InlineData("if (a) ~Panel(a);", "~Panel")]
    [InlineData("else ~Panel(a);", "~Panel")]
    [InlineData("LAB_1: ~Panel(a);", "~Panel")]
    [InlineData("case 1: ~Panel(a);", "~Panel")]
    [InlineData("a->~Panel(a);", "~Panel")]
    [InlineData("a.~Panel(a);", "~Panel")]
    public void Tilde_belongs_to_a_name_only_where_no_value_can_stand(string code, string name) => Read(code).Calls.Should().ContainSingle().Which.Name.Should().Be(name);

    [Theory]
    [InlineData("int g(int);")]
    [InlineData("extern Box<char> *g(char *,int (*)(int));")]
    [InlineData("uint32_t __stdcall Panel::g(h(1));")]
    public void Declaration_of_a_function_is_no_call_and_proves_nothing(string code)
    {
        var file = Read(code);

        file.Calls.Should().BeEmpty();
        file.Says(4, 4).Should().BeFalse();
    }

    [Theory]
    [InlineData("int x = g(1);")]
    [InlineData("return g(1);")]
    [InlineData("*g(1) = 2;")]
    [InlineData("x = a * g(1);")]
    [InlineData("(int)g(1);")]
    [InlineData("LAB_1: g(1);")]
    [InlineData("else g(1);")]
    [InlineData("throw g(1);")]
    public void Call_behind_other_words_stays_a_call(string code)
    {
        var file = Read(code);

        file.Calls.Should().ContainSingle().Which.Name.Should().Be("g");
        file.Says(4, 4).Should().BeTrue();
    }

    [Fact]
    public void Calls_inside_arguments_are_found_too() => CallsOf(Read("""
          Outer(Inner(1,x),L"a, b" /* 0x403000 */);
          if (First() && (n = Second(2), n < 3)) return Third(n);
          for (i = Start(); i < 5; i = Next(i)) {
            (*pcVar1)(Fourth(4));
          }
        """)).Should().Equal(
        "4 Outer(Inner ( 1 , x ) | L\"a, b\")", "4 Inner(1 | x)", "5 First()", "5 Second(2)", "5 Third(n)", "6 Start()", "6 Next(i)", "7 Fourth(4)");

    [Theory]
    [InlineData("if (a) {")]
    [InlineData("while( true ) {")]
    [InlineData("v1 = a < b && c > (d);")]
    [InlineData("v1 = sizeof(int);")]
    [InlineData("uint32_t v1 __attribute__((packed));")]
    [InlineData("v1 = ((uint32_t (*)())v2)(1);")]
    [InlineData("puts(\"Send(1)\";")]
    [InlineData("// Send(1);")]
    [InlineData("/* Send(1);")]
    [InlineData("Send(1;")]
    [InlineData("switchD_00401a2b::caseD_1:")]
    public void What_is_no_whole_call_is_not_listed(string code) => Read(code).Calls.Should().BeEmpty();

    [Fact]
    public void Calls_are_only_in_the_body()
    {
        var file = PseudocodeFile.Parse(new EvidenceFile(Copy, "", "", "", "", []), "// function: f\n\nstruct __attribute__((packed)) s_1 {\n  int a __attribute__((packed));\n};\nextern int g(int);\nstruct s_1 *f(int a) {\n  g(1);\n}\n");

        CallsOf(file).Should().Equal("8 g(1)");
        (file.Says(1, 6), file.Says(7, 7), file.Says(8, 8)).Should().Be((false, true, true));
    }

    [Fact]
    public void A_hidden_line_ends_a_statement()
    {
        var file = Read("  Open(1,\n  [REDACTED: this line held a credential]\n  2);\n  Close();", 5);

        file.Tokens.Should().Contain(t => t.Line == 5 && t.Text.StartsWith("[REDACTED", StringComparison.Ordinal) && t.Text.EndsWith(']'));
        CallsOf(file).Should().Equal("7 Close()");
        (file.Says(4, 6), file.Says(7, 7)).Should().Be((false, true));
    }

    [Theory]
    [InlineData("f(")]
    [InlineData("f(a);\n")]
    [InlineData("(")]
    [InlineData(")")]
    [InlineData("{")]
    [InlineData("a<")]
    [InlineData("a<b>::")]
    [InlineData("`a")]
    [InlineData("s_;")]
    [InlineData("s_a,")]
    [InlineData("s_ _00403000 ")]
    [InlineData("s_(_00403000")]
    [InlineData("operator<")]
    [InlineData("\"")]
    [InlineData("/*")]
    [InlineData("L'\\")]
    [InlineData("x")]
    [InlineData("?")]
    [InlineData("f(a,b,c); return g(1);")]
    [InlineData("a::\n")]
    [InlineData("`a'")]
    [InlineData("`'b")]
    [InlineData("~")]
    [InlineData("~a")]
    [InlineData("a::\n~")]
    [InlineData("(anonymous_namespace)::")]
    [InlineData("a::(anonymous_namespace)")]
    [InlineData("<lambda")]
    [InlineData("<lambda>::")]
    [InlineData("a<b><c>")]
    [InlineData("operator_*")]
    [InlineData("a b(")]
    [InlineData("a * ")]
    public void Hostile_code_is_read_in_linear_time(string part) => LinearTime.Check(count => string.Concat(Enumerable.Repeat(part, count)), 2_000_000 / $"{part}".Length, text =>
    {
        var file = Read(text);
        _ = file.Calls.Count;
        _ = file.Says(1, 2);
    });

    [Fact]
    public void Two_megabytes_are_read_in_less_than_a_second()
    {
        const string Part = "  if (iVar1 == 0x50) {\n    uVar2 = WriteFile(hFile,&DAT_00403000,7,(LPDWORD)0x0,(LPOVERLAPPED)0x0); /* no answer */\n  }\n";
        var file = Read(string.Concat(Enumerable.Repeat(Part, 2_000_000 / Part.Length)));
        file.Calls.Should().HaveCount(2_000_000 / Part.Length);

        // Other work on the machine can disturb some rounds.
        Enumerable.Range(0, 8).Any(_ =>
        {
            var clock = Stopwatch.StartNew();
            return Read(file.Text).Calls.Count > 0 && clock.Elapsed < TimeSpan.FromSeconds(1);
        }).Should().BeTrue();
    }

    // ── A new run ────────────────────────────────────────────────────────────

    private static NativeFunction Function(string name, string body, bool isGenerated = false, string? fullName = null, string? signature = null, int number = 0) => new()
    {
        Name = name, FullName = fullName, EntryAddress = $"0x{0x00401000 + number:x8}", IsGeneratedName = isGenerated, Origin = isGenerated ? CodeOrigin.Unknown : CodeOrigin.Own, Signature = signature,
        Pseudocode = $"\nvoid {name}(void)\n\n{{\n{body}\n}}\n",
    };

    /// <summary>Quotes a line of one build, and returns the fact after a run with another one; null when it is gone.</summary>
    private async Task<SpecFact?> AfterNewBuildAsync(string file, string subject, string quote, NativeFunction[] before, NativeFunction[] after, bool isEarlierCopyLost = false)
    {
        _project.Write(before);
        var spec = (await _project.ReadFactsAsync()).Changes.Spec;
        var copy = Path.Combine(_project.Evidence, file);
        var line = (await File.ReadAllLinesAsync(copy)).Index().First(l => l.Item.Trim() == quote).Index + 1;
        var fact = Quote(quote, subject, line, file) with { Id = "F-900", Sha256 = spec.Facts[0].Sha256 };
        await _project.Store.SaveAsync(spec with { Facts = [.. spec.Facts, fact] });
        if (isEarlierCopyLost)
            File.Delete(copy);

        _project.Write(after, new TestPe.Extras { Data = [1, 2, 3] });
        var again = (await _project.ReadFactsAsync()).Changes.Spec;
        var found = again.Facts.SingleOrDefault(f => f.Id == "F-900");
        if (found is not null)
        {
            (await SpecCheck.RunAsync(again, new OwnerAnswers(), _project.Store.Folder)).Should().NotContain(p => p.Id == "F-900" && p.IsError);
            found.Sha256.Should().NotBe(fact.Sha256);
        }
        return found;
    }

    [Theory]
    [InlineData("  Log(1);\n  SetValve(5);", 12)]
    [InlineData("  x = SetValve(5);", null)] // Only the other function has this line now.
    public async Task Quote_is_found_again_in_the_same_function_only(string body, int? line)
    {
        var fact = await AfterNewBuildAsync("pseudocode/ValvePanel/Panel__Open.c", "Panel::Open", "SetValve(5);",
            [Function("Open", "  SetValve(5);", fullName: "Panel::Open"), Function("Other", "  return;")],
            [Function("Open", body, fullName: "Panel::Open"), Function("Other", "  SetValve(5);")]);

        (fact?.Line, fact?.Subject).Should().Be((line, line is null ? null : "Panel::Open"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Quote_in_a_function_without_a_name_is_found_in_another_one(bool isEarlierCopyLost)
    {
        var fact = await AfterNewBuildAsync("pseudocode/ValvePanel/FUN_00401000.c", "FUN_00401000", "SetValve(5);",
            [Function("FUN_00401000", "  SetValve(5);", isGenerated: true)],
            [Function("FUN_00401000", "  return;", isGenerated: true), Function("FUN_00401010", "  Log(1);\n  SetValve(5);", isGenerated: true, number: 0x10)], isEarlierCopyLost);

        (fact!.File, fact.Subject).Should().Be(("pseudocode/ValvePanel/FUN_00401010.c", "FUN_00401010"));
    }

    [Theory]
    [InlineData("Catch_All@", false)]
    [InlineData("Catch_All@", true)]
    [InlineData("Catch@", false)]
    [InlineData("Unwind@", true)]
    [InlineData("FUN_", false)]
    public async Task Quote_in_an_exception_handler_is_found_in_the_next_build(string name, bool isEarlierCopyLost)
    {
        // Results from before Prybar knew these names say that they are real.
        var fact = await AfterNewBuildAsync($"pseudocode/ValvePanel/{name}00401000.c", $"{name}00401000", "SetValve(5);",
            [Function($"{name}00401000", "  SetValve(5);\n  Log(\"closed\");")], [Function($"{name}00401010", "  SetValve(5);\n  Log(\"closed\");", number: 0x10)], isEarlierCopyLost);

        (fact!.File, fact.Subject).Should().Be(($"pseudocode/ValvePanel/{name}00401010.c", $"{name}00401010"));
        _project.TextOf(fact.File).Should().Contain("// name: made up by the engine\n");
    }

    [Fact]
    public async Task Real_name_that_looks_like_an_address_stays_a_name() =>
        (await AfterNewBuildAsync("pseudocode/ValvePanel/sub_add.c", "sub_add", "SetValve(5);",
            [Function("sub_add", "  SetValve(5);")], [Function("sub_add", "  return;"), Function("Other", "  SetValve(5);", number: 0x10)])).Should().BeNull();

    [Fact]
    public void Head_of_an_earlier_copy_can_hide_that_a_name_is_made_up()
    {
        bool IsGenerated(string head) => PseudocodeFile.Parse(new EvidenceFile(Copy, "", "", "", "", []), $"{head}\n// name: not from a debug file\n\nx").IsGeneratedName;

        IsGenerated("// function: Panel::Catch@00401a20\n// address: 0x00401A20").Should().BeTrue();
        IsGenerated("// function: FUN_00401a20\n// address: 0x00401A20").Should().BeTrue();
        IsGenerated("// function: FUN_00401a20\n// address: 0x00401A30").Should().BeFalse();
        IsGenerated("// function: _Sleep@4\n// address: 0x00401A30").Should().BeFalse();
    }

    [Fact]
    public async Task Quote_in_two_functions_without_a_name_is_in_none() =>
        (await AfterNewBuildAsync("pseudocode/ValvePanel/FUN_00401000.c", "FUN_00401000", "SetValve(5);",
            [Function("FUN_00401000", "  SetValve(5);", isGenerated: true)],
            [Function("FUN_00401010", "  SetValve(5);", isGenerated: true, number: 0x10), Function("FUN_00401020", "  SetValve(5);", isGenerated: true, number: 0x20)])).Should().BeNull();

    [Fact]
    public async Task Of_functions_with_one_name_the_one_with_the_same_signature_counts()
    {
        NativeFunction Set(string type, string body, int number) => Function("Set", body, fullName: "Panel::Set", signature: $"void Panel::Set({type})", number: number);

        // The files change their names, because the functions have another order.
        var fact = await AfterNewBuildAsync("pseudocode/ValvePanel/Panel__Set.c", "Panel::Set", "SetValve(5);", [Set("int", "  SetValve(5);", 0), Set("char *", "  return;", 16)], [Set("char *", "  SetValve(5);", 0), Set("int", "  Log(1);\n  SetValve(5);", 16)]);

        fact!.File.Should().Be("pseudocode/ValvePanel/Panel__Set-2.c");
    }

    // ── The same program, written in another way ─────────────────────────────

    /// <summary>Quotes lines of a function, and returns the fact after the same program was analyzed again.</summary>
    private async Task<SpecFact?> AfterNewAnalysisAsync(string quote, string before, string after)
    {
        const string File = "pseudocode/ValvePanel/Open.c";
        _project.Write([Function("Open", before)]);
        var spec = (await _project.ReadFactsAsync()).Changes.Spec;
        var line = _project.TextOf(File).Split('\n').Index().First(l => l.Item.Trim() == quote.Split('\n')[0]).Index + 1;
        await _project.Store.SaveAsync(spec with { Facts = [.. spec.Facts, Quote(quote, "Open", line, File) with { Id = "F-900", Sha256 = spec.Facts[0].Sha256 }] });

        _project.Write([Function("Open", after)]);
        var again = (await _project.ReadFactsAsync()).Changes.Spec;
        (await SpecCheck.RunAsync(again, new OwnerAnswers(), _project.Store.Folder)).Should().NotContain(p => p.Id == "F-900" && p.IsError);
        return again.Facts.SingleOrDefault(f => f.Id == "F-900");
    }

    [Theory]
    [InlineData("Log(\"%d open\");", "  Log(\"%d open\",iVar1);", "Log(\"%d open\",iVar1);")]
    [InlineData("Log(\"%d open\");", "  uVar1 = 2;\n  Log(\"%d open\",param_1,\n      uVar1);", "Log(\"%d open\",param_1,\nuVar1);")]
    [InlineData("iVar3 = SetValve(&LAB_00401200);\nif (iVar3 != 0) {", "  iVar9 = SetValve(FUN_00401200);\n  if (iVar9 != 0) {\n    Log(2);\n  }", "iVar9 = SetValve(FUN_00401200);\nif (iVar9 != 0) {")]
    [InlineData("SetValve(5);", "  SetValve(5); // DAT_00403000 can be the text \"Y\"", "SetValve(5); // DAT_00403000 can be the text \"Y\"")]
    [InlineData("SetValve((int)param_1);", "  SetValve((uint)param_1);", "SetValve((uint)param_1);")]
    [InlineData("pCVar6 = Find(param_1);\nBVar1 = Show(pCVar6);", "  pCVar7 = Find(param_1);\n  BVar2 = Show(pCVar7);", "pCVar7 = Find(param_1);\nBVar2 = Show(pCVar7);")]
    [InlineData("SetValve(myVar1);", "  SetValve(myVar2);", null)] // A name from the debug file.
    [InlineData("Refresh();", "  Refresh(iVar1,\"a\");", "Refresh(iVar1,\"a\");")]
    [InlineData("if (0 < param_1) {", "  if (param_2 == 0) {\n    Log(2);\n  }", null)]
    [InlineData("if (iVar1 < 5) {", "  if (iVar1 <= 5) {\n    Log(2);\n  }", null)]
    [InlineData("if (iVar1 < 5) {", "  if (uVar1 < 5) {\n    Log(2);\n  }", null)] // Below 0 this is something else.
    [InlineData("if (a && b) {", "  if (a || b) {\n    Log(2);\n  }", null)]
    [InlineData("SetValve(param_1);", "  SetValve(param_2);", null)]
    [InlineData("SetValve(in_stack_00000008);", "  SetValve(in_stack_0000000c);", null)]
    [InlineData("SetValve(local_8);", "  SetValve(local_c);", null)]
    [InlineData("SetValve(iVar1,iVar2);", "  SetValve(iVar3,iVar3);", null)]
    [InlineData("SetValve(iVar1,iVar1);", "  SetValve(iVar3,iVar4);", null)]
    [InlineData("SetValve(iVar1);", "  SetValve(iVar1 + 1);", null)]
    [InlineData("SetValve(1,2);", "  SetValve(1);", null)]
    [InlineData("SetValve(1);\nLog(2);", "  SetValve(1);\n  iVar1 = 7;\n  Log(2);", null)]
    [InlineData("goto LAB_00401200;", "  goto LAB_00401300;", null)]
    [InlineData("return 1;", "  break;", null)]
    [InlineData("a = 1;\nb = 2;\nc = 3;\nd = 4;\ne = 5;\nf = 6;", "  a = 1;\n  b = 2;\n  c = 9;\n  d = 4;\n  e = 5;\n  f = 6;", null)] // A long quote as well.
    [InlineData("SetValve(5);", "  SetValve(6);\n  Close();", null)] // Most of it is gone.
    [InlineData("SetValve(5);", "  Reset(5);", null)] // It is another function.
    [InlineData("Log(\"%d open\");", "  Log(\"%d shut\",iVar1);", null)]
    public async Task Quote_is_found_where_the_engine_writes_the_same_code_in_another_way(string quote, string after, string? found)
    {
        var body = string.Join('\n', $"{quote}".Split('\n').Select(l => "  " + l)) + ($"{quote}".EndsWith('{') ? "\n    Log(2);\n  }" : "");

        var fact = await AfterNewAnalysisAsync(quote, $"  Prepare(1);\n{body}\n  Finish(3);", $"  Prepare(1);\n  Log(\"new\");\n{after}\n  Finish(3);");

        fact?.Quote.Should().Be(found);
        (fact is null).Should().Be(found is null);
    }

    [Fact]
    public async Task Of_two_equal_lines_the_quoted_one_is_found()
    {
        var fact = await AfterNewAnalysisAsync("SetValve(iVar1);\nLog(\"second\");", "  SetValve(iVar1);\n  Log(\"first\");\n  SetValve(iVar1);\n  Log(\"second\");", "  SetValve(iVar2);\n  Log(\"first\");\n  SetValve(iVar2);\n  Log(\"second\");");

        _project.TextOf(fact!.File).Split('\n')[fact.Line..][0].Trim().Should().Be("Log(\"second\");");
    }

    [Theory]
    [InlineData(1, "  Close();\n  iVar1 = iVar2;", true)]
    [InlineData(1, "  Close();\n  iVar1 = iVar2;\n  iVar1 = iVar2;", false)]
    [InlineData(1, "  Close();\n  return;\n  return;", false)]
    [InlineData(1, "  Close();\n  iVar1 = 5;\n  iVar1 = 5;", true)]
    [InlineData(1, "  Close();\n  iVar1 = 'a';\n  iVar1 = 'a';", true)]
    [InlineData(1, "  Close();\n  Set(iVar1);\n  Set(iVar1);", true)]
    [InlineData(2, "  Close();\n  Open();\n  iVar1 = iVar2;\n  Open();\n  iVar1 = iVar2;", true)]
    public void A_single_line_that_says_nothing_is_not_placed_when_there_are_several(int lines, string body, bool isFound)
    {
        var code = new RewrittenCode(Read($"{body}"), Read($"{body}".Replace("iVar", "iVar1", StringComparison.Ordinal)));

        (code.PlaceOf(Line(body, "Close") + 1, lines) is not null).Should().Be(isFound);

        static int Line(string body, string text) => Read(body).Text.Split('\n').Index().First(l => l.Item.Contains(text, StringComparison.Ordinal)).Index + 1;
    }

    [Fact]
    public void Two_long_functions_are_compared_in_linear_time() => LinearTime.Check(
        count => string.Concat(Enumerable.Range(0, count).Select(i => $"  Log({i});\n")), 20_000,
        body => new RewrittenCode(Read(body), Read(body.Replace("Log(7", "Log(iVar1,7", StringComparison.Ordinal))).PlaceOf(5, 9_000));

    [Theory]
    [InlineData("  SetValve(5);\n  Log(1);\n  SetValve(5);", "  Log(1);\n  SetValve(5);")]
    [InlineData("  SetValve(5);\n  Log(1);", "  SetValve(5);\n  Log(1);\n  SetValve(5);\n  Log((int)2);")]
    public async Task A_quote_is_lost_when_one_of_its_places_is_gone_or_new(string before, string after)
    {
        // The line below it makes the quote itself another one.
        (await AfterNewAnalysisAsync("SetValve(5);", before + "\n  Log(iVar1);", $"{after}".Replace("SetValve(5)", "SetValve((int)5)", StringComparison.Ordinal) + "\n  Log(iVar2);")).Should().BeNull();
    }

    [Theory]
    [InlineData("a((((((((")]
    [InlineData("iVar1 iVar1 ")]
    [InlineData("f(iVar1,\n")]
    public void No_function_makes_the_search_for_a_quote_slow(string part) =>
        LinearTime.Check($"{part}", body => new RewrittenCode(Read(body + "\n" + body), Read(body + "\n" + body)).PlaceOf(5, 100_000));
}
