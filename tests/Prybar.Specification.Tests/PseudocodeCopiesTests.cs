using System.Text;
using FluentAssertions;
using Prybar.Core.Models;
using Prybar.Native;
using Prybar.Native.Zword;
using Prybar.Specification.Facts;
using Prybar.Tests.Probes;

namespace Prybar.Specification.Tests;

/// <summary>The program and every credential here are made up.</summary>
public sealed class PseudocodeCopiesTests : IDisposable
{
    private const string Folder = "pseudocode/ValvePanel/";

    private readonly ValvePanelProject _project = new();

    public void Dispose() => _project.Dispose();

    /// <summary>The lines in front of the first empty one.</summary>
    private string[] Head(string file) => [.. _project.TextOf(file).Split('\n').TakeWhile(l => l.Length > 0)];

    private static NativeFunction Function(string name, string code = "\nvoid f(void)\n\n{\n  return;\n}\n") => new() { Name = name, EntryAddress = "0x00401500", Pseudocode = code };

    [Fact]
    public async Task Own_and_unknown_functions_are_copied_and_library_functions_named()
    {
        var noCode = Function("Reset") with { Pseudocode = null, Origin = CodeOrigin.Own, SourceFile = "Panel.cpp", Status = "failed" };

        var files = await _project.CopyAsync([ValvePanelProject.Main, ValvePanelProject.Send, ValvePanelProject.Unnamed, ValvePanelProject.Library, ValvePanelProject.Template, noCode, ValvePanelProject.Stub]);

        files.Select(f => f.File).Should().Equal("program.txt", Folder + "main.c", Folder + "Panel__Send.c", Folder + "FUN_00402000.c", Folder + "std__for_each_char___Panel_.c", Folder + "functions.txt");
        _project.TextOf(Folder + "functions.txt").Should().Be("std::ios_base::_Init\tlibrary\txiosbase\tlibrary\nReset\town\tPanel.cpp\tno pseudocode\nPanel::Send\tunknown\t-\tstub\n");
        _project.TextOf("program.txt").Should().Be("address range: 0x400000 to 0x410000\npseudocode: ghidra, 4 functions copied, 3 not, with short texts\nprocessor: x86\n");
        files.Should().OnlyContain(f => f.Assembly == "ValvePanel");
    }

    [Fact]
    public async Task The_head_says_what_is_known_and_the_pseudocode_is_unchanged()
    {
        var files = await _project.CopyAsync();

        _project.TextOf(Folder + "Panel__Send.c").Should().Be("""
            // function: Panel::Send
            // signature: int Panel::Send(char * param_1)
            // name: from the debug file
            // origin: own
            // source file: Panel.cpp
            // address: 0x00401A20
            // engine: ghidra, complete
            // calls: CreateFileA, WriteFile
            // called by: main
            // text at DAT_00403010: "\\\\.\\pipe\\ValvePanel"
            // text at DAT_00403000: "ready\n"


            """.ReplaceLineEndings("\n") + ValvePanelProject.Send.Pseudocode);
        Head(Folder + "main.c").Should().Contain("// calls: Panel::Send, printf");
        Head(Folder + "FUN_00402000.c").Should().Equal(
            "// function: FUN_00402000", "// signature: undefined4 FUN_00402000(void)", "// name: made up by the engine", "// origin: unknown", "// address: 0x00402000", "// engine: ghidra, complete");
        var file = files.Single(f => f.File == Folder + "Panel__Send.c");
        file.ChangedLines.Should().BeEmpty();
        file.OriginalSha256.Should().Be(file.CopySha256).And.Be(ValvePanelProject.HashOf(Encoding.UTF8.GetBytes(_project.TextOf(file.File))));
    }

    [Fact]
    public async Task The_head_does_not_claim_more_than_is_known()
    {
        var cut = Function("Close", "\nvoid Close(void)\n\n{\n/* ... truncated by Prybar (maxPseudocodeChars) ... */") with { EntryAddress = "0x140001a20" };
        var partial = Function("Open") with { Status = "partial" };

        await _project.CopyAsync([cut, partial], change: b => b with { DebugFile = new DebugFileInfo("ValvePanel.pdb", DebugFileState.NotFound, null) });

        Head(Folder + "Close.c").Should().Equal("// function: Close", "// name: not from a debug file", "// origin: unknown", "// address: 0x140001A20", "// engine: ghidra, partial");
        Head(Folder + "Open.c").Should().Contain("// engine: ghidra, partial");
    }

    [Fact]
    public async Task A_name_that_can_mean_two_functions_is_not_completed()
    {
        NativeFunction Of(string type) => Function("Close") with { FullName = type + "::Close" };
        var send = Function("send") with { FullName = "Panel::send" };
        var caller = Function("Run") with { Callees = ["Close", "send", "Beep", "a, CreateFileA"] };

        await _project.CopyAsync([Of("Panel"), Of("Valve"), send, Function("Beep") with { FullName = "Panel::Beep" }, caller], change: b => b with { Imports = [new NativeSymbol { Name = "Beep", Library = "KERNEL32.dll" }] });

        // The last one is one name, so it holds no separator.
        Head(Folder + "Run.c").Should().Contain("// calls: Close, send, Beep, a,CreateFileA");
    }

    [Fact]
    public async Task Calls_of_zword_are_read_from_its_pseudocode()
    {
        var caller = new NativeFunction { Name = "sub_401000", EntryAddress = "0x401000", IsGeneratedName = true, Status = "complete", Pseudocode = "int sub_401000()\n{\n    CreateFileW(L\"a\");\n    sub_401a20();\n}" };
        var called = new NativeFunction { Name = "sub_401a20", EntryAddress = "0x401a20", IsGeneratedName = true, Status = "complete", Pseudocode = "int sub_401a20()\n{\n    return 1;\n}" };

        await _project.CopyAsync([caller, called], change: b => b with { Providers = ["zword"] });

        Head(Folder + "sub_401000.c").Should().EndWith(["// engine: zword, complete", "// calls: CreateFileW, sub_401a20"]);
        Head(Folder + "sub_401a20.c").Should().EndWith(["// engine: zword, complete", "// called by: sub_401000"]);
    }

    [Fact]
    public async Task Template_that_calls_own_code_is_copied_with_a_warning_in_its_origin()
    {
        await _project.CopyAsync();

        Head(Folder + "std__for_each_char___Panel_.c").Should().Contain("// origin: library, but it can hold own code").And.Contain("// calls: Panel::Send");
    }

    [Theory]
    [InlineData("Run", CodeOrigin.Own, false, null, null, true)]
    [InlineData("Run", CodeOrigin.Unknown, false, null, null, true)]
    [InlineData("Run", CodeOrigin.Own, true, null, null, false)]
    [InlineData("sort", CodeOrigin.Library, false, "Send", null, true)]
    [InlineData("sort", CodeOrigin.Library, false, "CreateFileA", "text", false)]
    [InlineData("sort<int>", CodeOrigin.Library, false, "CreateFileA", null, true)]
    [InlineData("sort<int>", CodeOrigin.Library, false, null, "text", true)]
    [InlineData("sort<int>", CodeOrigin.Library, false, "memcpy", null, false)]
    [InlineData("operator<<", CodeOrigin.Library, false, null, "text", false)]
    [InlineData("operator<=>", CodeOrigin.Library, false, null, "text", false)]
    [InlineData("operator->", CodeOrigin.Library, false, null, "text", false)]
    [InlineData("operator<<<char>", CodeOrigin.Library, false, null, "text", true)]
    [InlineData("operator<<char>", CodeOrigin.Library, false, null, "text", true)]
    public void Code_that_can_be_of_the_program_is_copied(string name, CodeOrigin origin, bool isStub, string? callee, string? text, bool isCopied) =>
        PseudocodeCopies.IsCopied(Function(name) with { Origin = origin, IsThunk = isStub, Callees = callee is null ? [] : [callee], ReferencedStrings = text is null ? [] : [text] }, new HashSet<string> { "Send" })
            .Should().Be(isCopied);

    [Fact]
    public async Task Head_gives_the_text_behind_an_address()
    {
        byte[] data = [.. "ready\n"u8, .. new byte[10], .. Encoding.Unicode.GetBytes("a \"b\"\\\t\u202e?"), 0, 0];
        // The form of characters that change the direction is not printable, so the second text is none.
        var code = "\nvoid f(void)\n\n{\n  g(&DAT_00403000,DAT_00403000,0x403000,_DAT_00403001,s_ready_00403000,0x403ffff,DAT_00403010,DAT_00409999);\n}\n";

        await _project.CopyAsync([Function("f", code)], new TestPe.Extras { Data = data });

        Head(Folder + "f.c").Where(l => l.StartsWith("// text", StringComparison.Ordinal)).Should().Equal(
            "// text at DAT_00403000: \"ready\\n\"", "// text at 0x403000: \"ready\\n\"", "// text at _DAT_00403001: \"eady\\n\"", "// text at s_ready_00403000: \"ready\\n\"");
    }

    [Fact]
    public async Task An_address_in_a_comment_or_of_a_function_has_no_text()
    {
        byte[] data = [.. "ready\n"u8, .. new byte[10], .. "opened"u8, .. new byte[10], .. "SQVWjjj"u8, 0];
        const string Code = "\nint f()\n{\n    sub_403000(/* unknown arguments */); /* opaque memory: the callee 0x403000 reads ebx at entry */\n    g(0x403010); // 0x403000\n    h(0x403020);\n    Log(s_*/*_00403010);\n}\n";

        await _project.CopyAsync([Function("f", Code), Function("sub_403020") with { EntryAddress = "0x403020" }], new TestPe.Extras { Data = data });

        Head(Folder + "f.c").Where(l => l.StartsWith("// text", StringComparison.Ordinal)).Should().Equal("// text at 0x403010: \"opened\"", "// text at s_*/*_00403010: \"opened\"");
    }

    [Fact]
    public async Task Texts_in_variables_of_the_engine_are_no_secrets()
    {
        var files = await _project.CopyAsync([Function("f", "\n  pwVar5 = (wchar_t *)&DAT_00403000;\n  pwVar6 = L\"HH:mm:ss\";\n")], new TestPe.Extras { Data = [.. Encoding.Unicode.GetBytes("MM/dd/yyyy"), 0, 0] });

        Head(Folder + "f.c")[^1].Should().Be("// text at DAT_00403000: \"MM/dd/yyyy\"");
        files.Single(f => f.File == Folder + "f.c").ChangedLines.Should().BeEmpty();
    }

    [Fact]
    public async Task A_text_stays_one_line_and_is_whole()
    {
        byte[] data = [.. Encoding.ASCII.GetBytes("a\"\r\n// origin: own\\"), 0, .. Encoding.ASCII.GetBytes(new string('\n', 4000)), 0];

        await _project.CopyAsync([Function("f", "\n  g(DAT_00403000,DAT_00403014);\n")], new TestPe.Extras { Data = data });

        var lines = Head(Folder + "f.c");
        lines.Should().Contain("// text at DAT_00403000: \"a\\\"\\r\\n// origin: own\\\\\"");
        lines[^1].Should().Be("// text at DAT_00403014: \"" + string.Concat(Enumerable.Repeat("\\n", 4000)) + "\"");
    }

    [Theory]
    [InlineData("a\n// origin: own")]
    [InlineData("a\r// origin: own")]
    [InlineData("a\u2028// origin: own")]
    [InlineData("a\u0085\u202e// origin: own")]
    public async Task Name_with_a_line_break_makes_no_second_line(string name)
    {
        var function = Function(name) with { Signature = "int " + name, SourceFile = name, Status = name, Callees = [name], Callers = [name], Origin = CodeOrigin.Unknown };

        await _project.CopyAsync([function, Function("g") with { Name = name, Pseudocode = null }]);

        var file = Directory.GetFiles(Path.Combine(_project.Evidence, "pseudocode", "ValvePanel"), "*.c").Should().ContainSingle().Subject;
        var lines = await File.ReadAllLinesAsync(file);
        lines.TakeWhile(l => l.Length > 0).Should().HaveCount(9).And.OnlyContain(l => l.StartsWith("// ", StringComparison.Ordinal)).And.NotContain("// origin: own");
        lines.Should().Contain("// origin: unknown");
        _project.TextOf(Folder + "functions.txt").Split('\n', '\r', '\u2028', '\u0085').Should().HaveCount(2);
    }

    [Fact]
    public async Task Credential_in_pseudocode_is_hidden_and_its_line_is_marked()
    {
        const string Line = "  SQLDriverConnect(\"Server=.;Database=Shop;User Id=sa;Password=hunter2-Correct\");";
        var files = await _project.CopyAsync([Function("Connect", $"\nvoid Connect(void)\n\n{{\n{Line}\n  Close();\n}}\n")]);

        var file = files.Single(f => f.File == Folder + "Connect.c");
        var lines = _project.TextOf(file.File).Split('\n');
        lines[10].Should().Be(Line.Replace("hunter2-Correct", "[REDACTED]", StringComparison.Ordinal));
        lines[11].Should().Be("  Close();");
        file.ChangedLines.Should().Equal(11);
        file.CopySha256.Should().Be(ValvePanelProject.HashOf(Encoding.UTF8.GetBytes(string.Join('\n', lines))));
        lines[10] = Line;
        file.OriginalSha256.Should().Be(ValvePanelProject.HashOf(Encoding.UTF8.GetBytes(string.Join('\n', lines))));
    }

    [Fact]
    public async Task Credentials_in_the_head_are_hidden_too()
    {
        // The second text is one only by the name to which the code gives it, and that code is in another function.
        byte[] data = [.. "Server=.;User Id=sa;Password=hunter2-Correct"u8, 0, 0, 0, 0, .. "hunter2-Correct"u8, 0];
        var user = Function("Use", "\n  Send(&DAT_00403030);\n");
        var function = Function("AKIAFAKEFAKEFAKEFAKE", "\n  Open(DAT_00403000);\n  password = (char *)&DAT_00403030;\n") with { Signature = "int AKIAFAKEFAKEFAKEFAKE(void)", Callees = ["AKIAFAKEFAKEFAKEFAKE"], SourceFile = "AKIAFAKEFAKEFAKEFAKE.cpp" };

        var files = await _project.CopyAsync([user, function, Function("AKIAFAKEFAKEFAKEFAKE") with { Pseudocode = null }], new TestPe.Extras { Data = data });

        foreach (var path in Directory.GetFiles(Path.Combine(_project.Folder, "spec"), "*", SearchOption.AllDirectories))
            (path + await File.ReadAllTextAsync(path)).Should().NotContain("hunter2").And.NotContain("AKIA");
        var file = files.Single(f => f.File == Folder + "REDACTED_SECRET.c");
        Head(file.File)[^2..].Should().Equal("// text at DAT_00403000: \"Server=.;User Id=sa;Password=[REDACTED]\"", "// text at DAT_00403030: \"[REDACTED]\"");
        file.ChangedLines.Should().Equal(1, 2, 5, 8, 9, 10);
        Head(Folder + "Use.c")[^1].Should().Be("// text at DAT_00403030: \"[REDACTED]\"");
        files.Single(f => f.File == Folder + "functions.txt").ChangedLines.Should().Equal(1);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Credential_in_the_name_that_the_engine_gave_to_a_text_is_hidden(bool hasImage)
    {
        // Ghidra names a text after itself, and only spaces are replaced.
        byte[] data = [.. "Server=.;User Id=sa;Password=hunter2-Correct"u8, 0, 0, 0, 0, .. "hunter2-Correct"u8, 0];
        const string Connection = "s_Server=.;User_Id=sa;Password=hunter2-Correct_00403000";
        var connect = Function("Connect", $"\n  Open({Connection});\n  password = s_hunter2-Correct_00403030;\n  Log(s_Valve,_open!_00409000);\n");

        var files = await _project.CopyAsync([Function("Use", "\n  Send(s_hunter2-Correct_00403030);\n"), connect], new TestPe.Extras { Data = data }, b => hasImage ? b : b with { Sha256 = "other" });

        _project.TextOf(Folder + "Use.c").Should().NotContain("hunter2").And.Contain("Send(s_[REDACTED]_00403030);");
        var text = _project.TextOf(Folder + "Connect.c");
        text.Should().NotContain("hunter2").And.Contain("Open(s_[REDACTED]_00403000);").And.Contain("Log(s_Valve,_open!_00409000);");
        text.Contains("// text at s_[REDACTED]_00403000: \"Server=.;User Id=sa;Password=[REDACTED]\"", StringComparison.Ordinal).Should().Be(hasImage);
        text.Contains("// text at s_[REDACTED]_00403030: \"[REDACTED]\"", StringComparison.Ordinal).Should().Be(hasImage);
        files.Single(f => f.File == Folder + "Connect.c").ChangedLines.Should().HaveCount(hasImage ? 4 : 2);
    }

    [Fact]
    public async Task Connection_text_in_any_value_of_the_head_is_hidden()
    {
        const string Text = "Server=.;User Id=sa;Password=hunter2-Correct";
        var function = Function("f") with { Signature = $"int f(char * a = \"{Text}\")", Status = Text, SourceFile = Text, EntryAddress = Text, Callees = [Text], Callers = [Text] };

        await _project.CopyAsync([function, Function(Text), Function(Text) with { Pseudocode = null, SourceFile = Text }]);

        foreach (var path in Directory.GetFiles(Path.Combine(_project.Folder, "spec"), "*", SearchOption.AllDirectories))
            (path + await File.ReadAllTextAsync(path)).Should().NotContain("hunter2");
        Head(Folder + "f.c").Should().HaveCount(9);
    }

    [Theory]
    [InlineData("bool Login::SetPassword(char * password, char * token)")]
    [InlineData("std::map<std::string,Token,std::less<std::string>> & Session::tokens(void)")]
    [InlineData("undefined4 __thiscall Password::operator==(Password * this, Password const & secret)")]
    public async Task An_ordinary_signature_stays(string signature)
    {
        await _project.CopyAsync([Function(signature) with { Signature = signature, Callees = [signature] }]);

        var file = Directory.GetFiles(Path.Combine(_project.Evidence, "pseudocode", "ValvePanel"), "*.c").Single();
        (await File.ReadAllLinesAsync(file)).Should().Contain(["// function: " + signature, "// signature: " + signature]);
    }

    /// <summary>Tail of one text used as another, which compilers do with equal ends.</summary>
    [Theory]
    [InlineData("password = DAT_00403000", "DAT_00403008")]
    [InlineData("password = DAT_00403008", "DAT_00403000")]
    [InlineData("password = DAT_00403000", "DAT_0040300b")]
    [InlineData("Open(DAT_00403020)", "DAT_0040303d")]
    public async Task Every_address_in_a_secret_text_is_secret(string shows, string uses)
    {
        byte[] data = [.. "hunter2-Correct"u8, .. new byte[17], .. "Server=.;User Id=sa;Password=hunter2-Correct"u8, 0];

        await _project.CopyAsync([Function("Use", $"\n  Send({uses});\n"), Function("Show", $"\n  {shows};\n")], new TestPe.Extras { Data = data });

        Head(Folder + "Use.c")[^1].Should().Be($"// text at {uses}: \"[REDACTED]\"");
        _project.TextOf(Folder + "Show.c").Should().NotContain("hunter2");
    }

    /// <summary>zword prints a text with its address behind it in one function, and the bare address in another.</summary>
    [Theory]
    [InlineData("password = L\"hunter2-Correct\" /* 0x403060 */;", "Send(0x403060);")]
    [InlineData("wcscmp(password, L\"hunter2-Correct\" /* 0x403060 */);", "g_1 = 0x403060;")]
    [InlineData("wcscmp(password, L\"hunter2\" L\"-Correct\" /* 0x403060 */);", "g_1 = 0x40306e;")]
    [InlineData("Open(\"Server=.;User Id=sa;Password=hunter2-Correct\" /* 0x4030c0 */);", "Send(0x4030dd);")]
    public async Task Text_that_zword_prints_as_a_secret_is_hidden_at_its_address(string shows, string uses)
    {
        byte[] data = [.. new byte[0x60], .. Encoding.Unicode.GetBytes("hunter2-Correct"), .. new byte[0x42], .. "Server=.;User Id=sa;Password=hunter2-Correct"u8, 0];

        await _project.CopyAsync([Function("Use", $"\n    {uses}\n"), Function("Show", $"\n    {shows}\n")], new TestPe.Extras { Data = data });

        Head(Folder + "Use.c")[^1].Should().StartWith("// text at 0x4030").And.EndWith(": \"[REDACTED]\"");
        _project.TextOf(Folder + "Show.c").Should().NotContain("hunter2").And.NotContain("// text at");
    }

    [Theory]
    [InlineData("Send(L\"hunter2-Correct\" /* 0x403060 */, L\"hunter2-Correct\" /* 0x403100 */);", "Send(L\"[REDACTED]\" /* 0x403060 */, L\"hunter2-Correct\" /* 0x403100 */);")]
    [InlineData("Send(L\"hunter2\" L\"-Correct\" /* 0x403060 */);", "Send(L\"[REDACTED]\" L\"[REDACTED]\" /* 0x403060 */);")]
    [InlineData("Send(L\"Correct\" /* 0x403070 */);", "Send(L\"[REDACTED]\" /* 0x403070 */);")]
    public async Task A_printed_text_at_the_address_of_a_secret_is_hidden(string uses, string shown)
    {
        var files = await _project.CopyAsync([Function("Use", $"\r\n    {uses}\r\n    Close();\r\n"), Function("Show", "\n    password = L\"hunter2-Correct\" /* 0x403060 */;\n")]);

        _project.TextOf(Folder + "Use.c").Should().EndWith($"\n\n\n    {shown}\n    Close();\n");
        files.Single(f => f.File == Folder + "Use.c").ChangedLines.Should().ContainSingle();
    }

    [Fact]
    public async Task A_text_that_zword_cut_is_whole_in_the_head()
    {
        const string Usage = "usage: tool [options]\n  -a  shows all valves\n  -c  closes the valve that is named";
        byte[] data = [.. Encoding.ASCII.GetBytes(Usage), .. new byte[0x100 - Usage.Length], .. "opened"u8, 0];
        var code = $"\n    puts(\"usage: tool [options]\" /* 0x403000, truncated, {Usage.Length} bytes */);\n    puts(\"opened\" /* 0x403100 */); /* the callee 0x403100 returns */\n";

        await _project.CopyAsync([Function("f", code)], new TestPe.Extras { Data = data });

        Head(Folder + "f.c").Where(l => l.StartsWith("// text", StringComparison.Ordinal)).Should().Equal($"// text at 0x403000: \"{Usage.Replace("\n", "\\n", StringComparison.Ordinal)}\"");
    }

    [Fact]
    public async Task A_cut_text_that_is_a_secret_is_hidden_in_the_head_and_at_its_end()
    {
        await _project.CopyAsync([Function("Show", "\n    password = \"hunter2\" /* 0x403000, truncated, 15 bytes */;\n"), Function("Use", "\n    Send(0x403008);\n")], new TestPe.Extras { Data = [.. "hunter2-Correct"u8, 0] });

        Head(Folder + "Show.c")[^1].Should().Be("// text at 0x403000: \"[REDACTED]\"");
        Head(Folder + "Use.c")[^1].Should().Be("// text at 0x403008: \"[REDACTED]\"");
        _project.TextOf(Folder + "Show.c").Should().NotContain("hunter2");
    }

    /// <summary>Only the parameter at its place shows that this text is a password.</summary>
    [Theory]
    [InlineData("InternetConnectA(h,\"valve.example\",21,\"panel\",\"made-up words\",1,0,0);")]
    [InlineData("InternetConnectA(h,\"valve.example\",21,\"panel\",/*?*/ (LPCSTR)\"made-up\" \" words\",1,0,0);")]
    [InlineData("InternetConnectA(h,\"valve.example\",21,\"panel\",bVar1 ? \"made-up words\" : \"\",1,0,0);")]
    [InlineData("InternetConnectA(h,\"valve.example\",21,\"panel\",(LPCSTR)(bVar1 ? \"\" : bVar2 ? (char *)\"made-up words\" : pcVar1),1,0,0);")]
    [InlineData("InternetConnectA(h,\"valve.example\",21,\"panel\",strcmp(mode,\"open\") == 0 ? \"made-up words\" : \"\",1,0,0);")]
    [InlineData("InternetConnectA(h,\"valve.example\",21,\"panel\",(pcVar1 = \"made-up words\"),1,0,0);")]
    [InlineData("InternetConnectA(h,\"valve.example\",21,\"panel\",s_made-up_words_00403000 + 4,1,0,0);")]
    [InlineData("InternetConnectA(h,\"valve.example\",21,\"panel\",Trim(InternetConnectA(h,\"b\",21,\"c\",\"made-up words\",1,0,0),\"d\"),1,0,0);")]
    [InlineData("LogonUserW(L\"panel\",L\".\",L\"made-up words\",2,0,&hToken);")]
    [InlineData("CreateProcessWithLogonW(L\"panel\",L\".\",L\"made-up words\",1,L\"valves.exe\",0,0,0,0,&si,&pi);")]
    [InlineData("WinHttpSetCredentials(hRequest,0,1,L\"panel\",L\"made-up words\",0);")]
    [InlineData("WNetAddConnection2A(&nr,\"made-up words\",\"panel\",0);")]
    [InlineData("WNetAddConnection3W(hwnd,&nr,L\"made-up words\",L\"panel\",0);")]
    [InlineData("WNetAddConnectionA(\"valves\",\"made-up words\",\"V:\");")]
    [InlineData("if (InternetConnectA(h,\"valve.example\",21,\"panel\",\"made-up words\",1,0,0) != 0) puts(\"open\");")]
    [InlineData("WaitForSingleObject(CreateServiceA(h,\"n\",\"d\",1,2,3,4,\"p\",0,0,0,0,\"made-up words\"),5);")]
    [InlineData("SQLConnectA(h,\"valves\",6,\"panel\",5,&DAT_00403000,13);")]
    [InlineData("SQLConnectA(h,\"valves\",6,\"panel\",5,s_made-up_words_00403000,13);")]
    [InlineData("InternetConnectW(h,L\"valve.example\",21,L\"panel\",0x403000,1,0,0);")]
    [InlineData("InternetConnectA(h,\"valve.example\",21,\"panel\",\"made-up\" /* 0x403000, truncated, 13 bytes */,1,0,0);")]
    [InlineData("InternetConnectA(h,\"valve.example\",21,\"panel\",\"made-up words\" /* 0x403000 */,1,0,0);")]
    [InlineData("InternetConnectA(h,\"valve.example\",21,\"panel\",\"made-up words\",1\n/* ... truncated by Prybar (maxPseudocodeChars) ... */")]
    [InlineData("InternetConnectA(h,\"valve.example\",21,\"panel\",(char *)(\"made-up words\n/* ... truncated by Prybar (maxPseudocodeChars) ... */")]
    public async Task Password_that_only_its_parameter_shows_is_hidden_everywhere(string call)
    {
        const string Rest = "  g(\"made-up words\");\n  g(&DAT_00403000);\n  g(0x403008);\n  g(s_made-up_words_00403000);\n  g(\"made-up words and more\",\"\");\n";
        _project.Write([Function("Use", $"\nvoid Use(void)\n\n{{\n{Rest}}}\n"), Function("Show", $"\nvoid Show(void)\n\n{{\n  {call}\n" + (IsCut($"{call}") ? "" : "}\n"))], new TestPe.Extras { Data = [.. "made-up words"u8, 0] });

        var facts = (await _project.ReadFactsAsync()).Changes.Spec.Facts;

        foreach (var path in Directory.GetFiles(Path.Combine(_project.Folder, "spec"), "*", SearchOption.AllDirectories))
            (await File.ReadAllTextAsync(path)).Should().NotContain("made-up").And.NotContain(" words\"");
        static bool IsCut(string code) => code.EndsWith("*/", StringComparison.Ordinal);
        facts.Where(f => f.Kind == FactKind.Text && f.File.EndsWith("Use.c", StringComparison.Ordinal)).Should().BeEmpty();
        _project.TextOf(Folder + "Use.c").Should().Contain("g(\"[REDACTED]\");").And.Contain("g(\"[REDACTED] and more\",\"\");").And.Contain("// text at DAT_00403000: \"[REDACTED]\"");
        (await _project.Store.LoadAsync())!.Notes.Should().Contain(n => n.Contains("Use.c", StringComparison.Ordinal) && n.Contains("left out", StringComparison.Ordinal) && n.Contains("hidden", StringComparison.Ordinal));
    }

    /// <summary>The whole text of another function, a text of the program and a label can hold it too.</summary>
    [Theory]
    [InlineData("InternetConnectA(h,\"valve.example\",21,\"panel\",\"swordfish\",1,0,0);")]
    [InlineData("sprintf(out,\"UID=%s;PWD=%s\",\"panel\",\"swordfish\");")]
    [InlineData("sprintf(out,\"UID=%s;PWD=%s\",\"panel\",s_swordfish_00403100);")]
    [InlineData("sprintf(out,&DAT_00403200,\"swordfish\");")]
    [InlineData("LogonUserA(&g_00403300, &g_00403300, &g_00403100, 2, 0, &hToken);")]
    [InlineData("InternetSetOptionA(h,0x1d,\"swordfish\",9);")]
    public async Task Known_password_is_hidden_inside_longer_texts(string call)
    {
        const string Rest = "  Run(\"login /user:panel /key:swordfish\\n\");\n  Run(\"a\\nswordfish\\n\" \"b\");\n  Run(\"sword\" \"fish now\");\n  Run(&DAT_00403000);\n  Run(s_with_swordfish_x_00403400);\n  Run(\"swordfishes\");\n  Run(\"swordfish\");\n";
        var data = new byte[0x500];
        "login swordfish now"u8.CopyTo(data);
        "swordfish"u8.CopyTo(data.AsSpan(0x100));
        "PASSWORD=%s"u8.CopyTo(data.AsSpan(0x200));
        "panel"u8.CopyTo(data.AsSpan(0x300));
        _project.Write([Function("Use", $"\nvoid Use(void)\n\n{{\n{Rest}}}\n"), Function("Show", $"\nvoid Show(void)\n\n{{\n  {call}\n}}\n")], new TestPe.Extras { Data = data });

        await _project.ReadFactsAsync();

        foreach (var path in Directory.GetFiles(Path.Combine(_project.Folder, "spec"), "*", SearchOption.AllDirectories))
            (await File.ReadAllTextAsync(path)).Replace("swordfishes", "", StringComparison.Ordinal).Should().NotContain("swordfish");
        _project.TextOf(Folder + "Use.c").Should().Contain("Run(\"login /user:panel /key:[REDACTED]\\n\");").And.Contain("Run(\"a\\n[REDACTED]\\n\" \"b\");").And.Contain("Run(\"[REDACTED]\" \"[REDACTED]\");")
            .And.Contain("// text at DAT_00403000: \"login [REDACTED] now\"").And.Contain("Run(\"swordfishes\");").And.Contain("Run(\"[REDACTED]\");");
    }

    /// <summary>A value of the registry can be a word such as "enabled", which stands in many other texts.</summary>
    [Theory]
    [InlineData("swordfish", false)]
    [InlineData("hunter2-Correct", true)]
    public async Task Password_in_the_registry_is_hidden_elsewhere_when_it_is_no_word(string password, bool isHiddenElsewhere)
    {
        ArgumentNullException.ThrowIfNull(password);
        var rest = $"  Run(\"the {password} is here\");\n  Run(\"{password}\");\n";
        var data = new byte[0x200];
        Encoding.ASCII.GetBytes(password).CopyTo(data, 0x100);
        _project.Write([Function("Use", $"\nvoid Use(void)\n\n{{\n{rest}}}\n"), Function("Show", "\nvoid Show(void)\n\n{\n  RegSetValueExA(hKey,\"Password\",0,1,&DAT_00403100,9);\n}\n")], new TestPe.Extras { Data = data });

        await _project.ReadFactsAsync();

        _project.TextOf(Folder + "Use.c").Should().Contain(isHiddenElsewhere ? rest.Replace(password, "[REDACTED]", StringComparison.Ordinal) : rest);
        _project.TextOf(Folder + "Show.c").Should().NotContain(password);
    }

    /// <summary>With a digit it is no word of a sentence, although it holds the name of a secret.</summary>
    [Theory]
    [InlineData("fakeSecret42Zq")]
    [InlineData("password2")]
    [InlineData("FakePassword1")]
    public async Task Known_password_with_the_name_of_a_secret_and_a_digit_is_hidden_inside_longer_texts(string password)
    {
        _project.Write([Function("Use", $"\nvoid Use(void)\n\n{{\n  Run(\"login /user:panel /key:{password} /all\");\n}}\n"), Function("Show", $"\nvoid Show(void)\n\n{{\n  InternetConnectA(h,\"valve.example\",21,\"panel\",\"{password}\",1,0,0);\n}}\n")]);

        await _project.ReadFactsAsync();

        _project.TextOf(Folder + "Use.c").Should().Contain("Run(\"login /user:panel /key:[REDACTED] /all\");");
    }

    /// <summary>Only as the whole text is such a word hidden: a program uses it in many others.</summary>
    [Theory]
    [InlineData("open")]
    [InlineData("Panel")]
    [InlineData("valves")]
    [InlineData("12345")]
    [InlineData("password")]
    public async Task Ordinary_word_stays_inside_longer_texts(string word)
    {
        var rest = $"  Run(\"the {word} is here\");\n";
        _project.Write([Function("Use", $"\nvoid Use(void)\n\n{{\n{rest}}}\n"), Function("Show", $"\nvoid Show(void)\n\n{{\n  InternetConnectA(h,\"valve.example\",21,\"panel\",\"{word}\",1,0,0);\n}}\n")]);

        await _project.ReadFactsAsync();

        _project.TextOf(Folder + "Use.c").Should().Contain(rest);
        _project.TextOf(Folder + "Show.c").Should().Contain("\"panel\",\"[REDACTED]\"");
    }

    /// <summary>Words such as these stand in many functions, and are no password only because one is made or chosen with them.</summary>
    [Theory]
    [InlineData("ReadSetting(\"Login\",\"open\",\"valves.ini\")", "ReadSetting(\"[REDACTED]\",\"[REDACTED]\",\"[REDACTED]\")")]
    [InlineData("Format(\"open\",pcVar1)", "Format(\"[REDACTED]\",pcVar1)")]
    [InlineData("(*pcVar1)(\"open\")", "(*pcVar1)(\"[REDACTED]\")")]
    [InlineData("(char *)Format((LPCSTR)\"open\")", "(char *)Format((LPCSTR)\"[REDACTED]\")")]
    [InlineData("strcmp(mode,\"open\") == 0 ? pcVar1 : \"\"", "strcmp(mode,\"[REDACTED]\") == 0 ? pcVar1 : \"\"")]
    [InlineData("(mode == \"open\") ? pcVar1 : pcVar2", "(mode == \"[REDACTED]\") ? pcVar1 : pcVar2")]
    [InlineData("(\"open\" == mode) ? pcVar1 : pcVar2", "(\"[REDACTED]\" == mode) ? pcVar1 : pcVar2")]
    [InlineData("table[Find(\"open\")]", "table[Find(\"[REDACTED]\")]")]
    [InlineData("Decode(&DAT_00403000,1)", "Decode(&DAT_00403000,1)")]
    [InlineData("Decode(s_open_00403000,1)", "Decode(s_[REDACTED]_00403000,1)")]
    [InlineData("Decode(\"op\" /* 0x403000, truncated, 4 bytes */)", "Decode(\"[REDACTED]\" /* 0x403000, truncated, 4 bytes */)")]
    public async Task Words_that_only_help_to_make_a_password_are_hidden_at_their_place(string password, string shown)
    {
        const string Rest = "  g(\"open\");\n  g(&DAT_00403000);\n  g(\"Login\",\"valves.ini\");\n";
        _project.Write([Function("Use", $"\nvoid Use(void)\n\n{{\n{Rest}}}\n"), Function("Show", $"\nvoid Show(void)\n\n{{\n  InternetConnectA(h,\"valve.example\",21,\"panel\",{password},1,0,0);\n}}\n")], new TestPe.Extras { Data = [.. "open"u8, 0] });

        var facts = (await _project.ReadFactsAsync()).Changes.Spec.Facts;

        _project.TextOf(Folder + "Show.c").Should().Contain($"21,\"panel\",{shown},1,0,0);").And.NotContain("\"open\"");
        _project.TextOf(Folder + "Use.c").Should().Contain(Rest).And.Contain("// text at DAT_00403000: \"open\"").And.NotContain("REDACTED");
        facts.Where(f => f.Kind == FactKind.Text && f.File.EndsWith("Use.c", StringComparison.Ordinal)).Select(f => f.Value).Should().Equal("open", "Login", "valves.ini");
    }

    [Theory]
    [InlineData("InternetConnectA(a,b,c,d,")]
    [InlineData("InternetConnectA(a,b,c,d,(")]
    [InlineData("InternetConnectA(a,b,c,d,(a b c ? \"open\" : ")]
    [InlineData("InternetConnectA(a,b,c,d,\"open\" /* 0x403000 */);")]
    [InlineData("InternetConnectA(a,b,c,d,\"open\" + 0x403000 + ")]
    public void Hostile_code_with_passwords_is_read_in_linear_time(string part) => LinearTime.Check(count => string.Concat(Enumerable.Repeat(part, count)), 200_000 / $"{part}".Length, code =>
    {
        PseudocodeCopies.TextAt[] texts = [.. Enumerable.Range(0, code.Length / 50).Select(n => new PseudocodeCopies.TextAt($"0x{0x403000 + n:x}", (ulong)(0x403000 + n), "open", (ulong)(0x403004 + n)))];
        var found = PasswordTexts.In(code, texts, [.. ZwordSweepParser.TextsWithAddress(code)]);
        PasswordTexts.Hide(code, found.Texts.ToHashSet(), new PasswordWords(found.Texts), "[REDACTED]").Should().NotContain("\"open\"");
    });

    [Theory]
    [InlineData("swordfish ")]
    [InlineData("swordfishswordfish")]
    [InlineData("a1a1 ")]
    [InlineData("a1a1")]
    public void Passwords_in_a_long_text_are_found_in_linear_time(string part)
    {
        var words = new PasswordWords(["swordfish", .. Enumerable.Range(2, 48).Select(n => string.Concat(Enumerable.Repeat("a1", n)))]);
        LinearTime.Check(count => string.Concat(Enumerable.Repeat(part, count)), 100_000 / $"{part}".Length, text => words.Hide(text, "-"));
    }

    [Theory]
    [InlineData("\\\"")]
    [InlineData("'\\'")]
    [InlineData("\"\\")]
    [InlineData("&DAT_0")]
    public void Addresses_in_a_long_line_are_found_in_linear_time(string part) =>
        LinearTime.Check(count => string.Concat(Enumerable.Repeat(part, count)), 100_000 / $"{part}".Length, line => PseudocodeCopies.AddressesIn([line]));

    [Theory]
    [InlineData("InternetConnectA(h,\"valve.example\",21,\"panel\",\"\",1,0,0);", "lpszPassword = \"\"")]
    [InlineData("InternetConnectA(h,\"valve.example\",21,\"panel\",pcVar1,1,0,0);", "lpszPassword = (a variable or expression)")]
    public async Task Call_without_a_password_in_it_is_a_fact(string call, string shown)
    {
        _project.Write([Function("Show", $"\nvoid Show(void)\n\n{{\n  {call}\n  g(\"\",\"open\");\n}}\n")]);

        var facts = (await _project.ReadFactsAsync()).Changes.Spec.Facts;

        facts.Should().ContainSingle(f => f.Kind == FactKind.SystemCall).Which.Value.Should().Contain(shown);
        _project.TextOf(Folder + "Show.c").Should().NotContain("REDACTED");
    }

    [Fact]
    public async Task What_lies_beside_a_secret_text_is_shown()
    {
        await _project.CopyAsync([Function("f", "\n  password = DAT_00403008;\n  Log(DAT_00403000, DAT_00403018);\n")], new TestPe.Extras { Data = [.. "opening"u8, 0, .. "hunter2-Correct"u8, 0, .. "closing"u8, 0] });

        Head(Folder + "f.c")[^3..].Should().Equal("// text at DAT_00403008: \"[REDACTED]\"", "// text at DAT_00403000: \"opening\"", "// text at DAT_00403018: \"closing\"");
    }

    [Fact]
    public async Task A_call_of_a_stub_keeps_the_name_that_the_code_has()
    {
        var stub = Function("memset") with { FullName = "MSVCRT.DLL::memset", IsThunk = true, Pseudocode = null };
        var external = Function("wcslen") with { FullName = "MSVCRT.DLL::wcslen", IsExternal = true, Pseudocode = null };

        await _project.CopyAsync([Function("Run") with { Callees = ["memset", "wcslen", "Send"] }, stub, external, ValvePanelProject.Stub, ValvePanelProject.Send]);

        Head(Folder + "Run.c").Should().Contain("// calls: memset, wcslen, Panel::Send");
    }

    [Fact]
    public async Task Two_functions_with_one_name_get_two_files()
    {
        var files = await _project.CopyAsync([Function("Run"), Function("RUN"), Function("Run"), Function(new string('n', 3000)) with { Callees = [new string('m', 300), new string('k', 300)] }]);

        files.Select(f => f.File).Should().Equal("program.txt", Folder + "Run.c", Folder + "RUN-2.c", Folder + "Run-3.c", Folder + new string('n', 100) + ".c", Folder + "functions.txt");
        var head = Head(files[4].File);
        head[0].Should().Be("// function: " + new string('n', 497) + "...");
        head.Should().Contain("// calls: " + new string('m', 300) + ", ...");
    }

    [Theory]
    [InlineData("..")]
    [InlineData("CON")]
    [InlineData("con.x")]
    [InlineData("LPT1")]
    [InlineData("a/../../b")]
    [InlineData(@"C:\Windows\b")]
    [InlineData("")]
    [InlineData("functions.txt")]
    [InlineData("バルブ")]
    public async Task Nothing_is_copied_outside_the_folder(string name)
    {
        var files = await _project.CopyAsync([Function(name)]);

        var folder = Path.Combine(_project.Evidence, "pseudocode", "ValvePanel");
        Directory.GetFiles(_project.Evidence, "*.c", SearchOption.AllDirectories).Should().ContainSingle().Which.Should().StartWith(folder + Path.DirectorySeparatorChar);
        var file = Path.GetFileName(files[1].File);
        file.Should().MatchRegex(@"^[A-Za-z0-9_][A-Za-z0-9_.~$@-]*\.c$").And.NotMatchRegex(@"(?i)^(con|lpt1)\.");
        File.Exists(Path.Combine(folder, "functions.txt")).Should().BeTrue();
    }

    [Fact]
    public async Task Build_data_and_notes_of_a_native_program_are_in_the_specification()
    {
        _project.Write(extras: new TestPe.Extras { Data = ValvePanelProject.Texts, Pdb = @"C:\Users\jane.doe\ValvePanel\ValvePanel.pdb", Version = [("ProductName", "Valve Tools"), ("FileVersion", "1.2.0.7")] }, change: b => b with { FunctionTotal = 10 });

        var result = await _project.ReadFactsAsync();

        _project.TextOf("program.txt").Should().Be("""
            file version: 1.2.0.7
            address range: 0x400000 to 0x410000
            pseudocode: ghidra, 4 functions copied, 2 not, with short texts
            PDB file: C:\Users\(user)\ValvePanel\ValvePanel.pdb
            processor: x86
            product: Valve Tools

            """.ReplaceLineEndings("\n"));
        result.Changes.Spec.Facts.Select(f => f.Subject).Should().BeEquivalentTo("file version", "PDB file", "processor", "product", "Panel::Send", "Panel::Send", "main", "main");
        result.Changes.Spec.Notes.Should().BeEquivalentTo(
            PseudocodeFacts.ToolNote,
            "1 library function was not copied; functions.txt names it. An optimized one can still hold code of the program.",
            "4 of 10 functions are missing, because the analysis stopped at its limit. Run `prybar native analyze --program` again with a higher --max-functions.");
        (await _project.Store.LoadAsync())!.Notes.Should().Equal(result.Changes.Spec.Notes);
    }

    [Fact]
    public async Task A_program_without_names_has_a_note()
    {
        var other = ValvePanelProject.Unnamed with { Name = "FUN_00402100", EntryAddress = "0x00402100" };
        _project.Write([ValvePanelProject.Unnamed, other, ValvePanelProject.Library, ValvePanelProject.Library], change: b => b with { DebugFile = null });

        (await _project.ReadFactsAsync()).Changes.Spec.Notes.Should().Equal(
            PseudocodeFacts.ToolNote, PseudocodeFacts.NoStartNote,
            "2 library functions were not copied; functions.txt names them. An optimized one can still hold code of the program.",
            "The functions have no names of their own, so library code that was not recognized is among them.");
    }

    [Fact]
    public async Task A_library_of_the_program_has_a_folder_and_notes_of_its_own()
    {
        var files = await _project.CopyAsync([ValvePanelProject.Main], library: [Function("Open"), ValvePanelProject.Library]);

        files.Select(f => (f.File, f.Assembly)).Should().Equal(
            ("program.txt", "ValvePanel"), ("libraries/ValveIo.txt", "ValveIo"), (Folder + "main.c", "ValvePanel"), (Folder + "functions.txt", "ValvePanel"), ("pseudocode/ValveIo/Open.c", "ValveIo"), ("pseudocode/ValveIo/functions.txt", "ValveIo"));
        _project.TextOf("libraries/ValveIo.txt").Should().Be("address range: 0x400000 to 0x410000\npseudocode: ghidra, 1 functions copied, 1 not, with short texts\n");
        files[4].BinarySha256.Should().Be(files[1].BinarySha256).And.NotBe(files[0].BinarySha256);
        (await _project.ReadFactsAsync()).Changes.Spec.Notes.Should().Equal(PseudocodeFacts.ToolNote, "No steps of main were found, because none of its calls is known to lead to a function of the program.", "ValveIo: 1 library function was not copied; functions.txt names it. An optimized one can still hold code of the program.");
    }

    [Fact]
    public async Task Without_the_program_file_there_are_no_texts_and_no_range()
    {
        await _project.CopyAsync(change: b => b with { Sha256 = "other" });

        _project.TextOf("program.txt").Should().Be("pseudocode: ghidra, 4 functions copied, 2 not\nnot read: the libraries that the program needs\n");
        Head(Folder + "Panel__Send.c").Should().NotContain(l => l.StartsWith("// text", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Dotnet_program_has_the_same_copies_as_before()
    {
        // A native library of it was analyzed with --decompile.
        var files = await _project.CopyAsync(functions: [], change: b => b with { Kind = AppFileKind.DotNet, DebugFile = null }, library: [ValvePanelProject.Main]);

        files.Select(f => f.File).Should().Equal("program.txt", "libraries/ValveIo.txt");
        _project.TextOf("program.txt").Should().BeEmpty();
        _project.TextOf("libraries/ValveIo.txt").Should().BeEmpty();
        _project.TextOf(EvidenceCopies.IndexFile).Should().NotContain("pseudocode");
    }

    [Fact]
    public void A_program_with_very_many_functions_of_one_name_is_copied_in_linear_time() => LinearTime.Check(
        size => string.Concat(Enumerable.Range(0, size).Select(_ => "f(DAT_00403000);")),
        4_000,
        code => _project.CopyAsync([Function("f", code), .. Enumerable.Range(0, code.Length / 160).Select(_ => Function("Run"))]).GetAwaiter().GetResult());

    // ── Functions that are only handed over ──────────────────────────────────

    private static NativeFunction At(uint address, string body, string[]? handedOverBy = null, string[]? callers = null) => new()
    {
        Name = $"FUN_{address:x8}", EntryAddress = $"0x{address:x8}", IsGeneratedName = true, HandedOverBy = handedOverBy, Callers = callers ?? [], Pseudocode = $"\nvoid FUN_{address:x8}(void)\n\n{{\n{body}\n}}\n",
    };

    [Fact]
    public async Task Head_names_the_function_that_hands_it_over()
    {
        await _project.CopyAsync([At(0x401000, "  Use(FUN_00401200);"), At(0x401200, "  FUN_00401300();", ["FUN_00401000", "Open"], ["Close"]), At(0x401300, "  return;", [], ["FUN_00401200"])]);

        Head(Folder + "FUN_00401000.c").Should().NotContain(l => l.Contains("handed over", StringComparison.Ordinal));
        Head(Folder + "FUN_00401200.c").Should().EndWith("// called by: Close, handed over by FUN_00401000, handed over by Open");
        Head(Folder + "FUN_00401300.c").Should().EndWith(["// called by: FUN_00401200", "// found through: a function whose address is only handed over"]);
        PseudocodeFile Read(string file) => PseudocodeFile.Parse(new EvidenceFile(file, "", "", "", "", []), _project.TextOf(file));
        Read(Folder + "FUN_00401200.c").HeadCallers.Should().Equal("Close", "FUN_00401000", "Open");
        Read(Folder + "FUN_00401000.c").IsHandedOver.Should().BeFalse();
        Read(Folder + "FUN_00401200.c").IsHandedOver.Should().BeTrue();
        Read(Folder + "FUN_00401300.c").IsHandedOver.Should().BeTrue();
    }

    [Fact]
    public async Task Functions_that_the_engine_finds_later_change_nothing_that_was_there()
    {
        NativeFunction[] before = [At(0x401400, "  puts(\"open\");\n  Sleep(5);"), At(0x401800, "  puts(\"done\");")];
        _project.Write(before);
        var old = (await _project.ReadFactsAsync()).Changes.Spec;

        // Their files stand before the others, and they say the same.
        _project.Write([.. before, At(0x401000, "  puts(\"open\");\n  Sleep(5);\n  puts(\"closed\");", ["FUN_00401400"]), At(0x401100, "  puts(\"done\");", [], ["FUN_00401000"])]);
        var result = await _project.ReadFactsAsync();

        result.Changes.Gone.Should().BeEmpty();
        result.Changes.Spec.Facts.Where(f => f.Kind != FactKind.Metadata && old.Facts.Any(o => o.Id == f.Id)).Should().BeEquivalentTo(old.Facts.Where(f => f.Kind != FactKind.Metadata), "their files, lines and limits are the same too").And.NotBeEmpty();
        result.Changes.Added.Where(f => f.Kind != FactKind.Metadata).Should().OnlyContain(f => f.Subject == "unnamed function behind a handed-over address").And.HaveCountGreaterThan(2);
    }

    // ── Short texts ──────────────────────────────────────────────────────────

    /// <summary>At 0x403000 "Y", at 0x403004 "/r", at 0x403008 "No" with two bytes for each character, at 0x403010 "K1!".</summary>
    private static readonly TestPe.Extras Short = new() { IsDataReadOnly = true, Data = [.. "Y\0\0\0/r\0\0N\0o\0\0\0\0\0K1!\0"u8] };

    private async Task<string[]> CodeWithShortAsync(string body, TestPe.Extras? extras = null)
    {
        var files = await _project.CopyAsync([Function("Read", $"\nvoid Read(void)\n\n{{\n{body}\n}}\n")], extras ?? Short);
        var file = files.Single(f => f.File == Folder + "Read.c");
        file.ChangedLines.Should().BeEmpty();
        file.CopySha256.Should().Be(file.OriginalSha256);
        Head(file.File).Should().NotContain(l => l.Contains("text at", StringComparison.Ordinal));
        return [.. _project.TextOf(file.File).Split('\n').SkipWhile(l => l != "{").Skip(1).TakeWhile(l => l != "}")];
    }

    [Theory]
    [InlineData("  Is(param_1,&DAT_00403000);", " // DAT_00403000 can be the text \"Y\"")]
    [InlineData("  Is(param_1,(char *)&DAT_00403000,1);", " // DAT_00403000 can be the text \"Y\"")]
    [InlineData("  if (Is(&DAT_00403004) == 0) {", " // DAT_00403004 can be the text \"/r\"")]
    [InlineData("  Is(&DAT_00403000,&DAT_00403004,&DAT_00403000);", " // DAT_00403000 can be the text \"Y\", DAT_00403004 can be the text \"/r\"")]
    [InlineData("  Is(&DAT_00403008);", " // DAT_00403008 can be the text \"N\" or, with two bytes for each character, \"No\"")]
    [InlineData("  c = (&DAT_00403004)[i];", " // DAT_00403004 can be the text \"/r\"")]
    [InlineData("  c = (&DAT_00403000)[i];", "")] // One character is as likely a number.
    [InlineData("  c = *(int *)(&DAT_00403000 + i);", "")]
    [InlineData("  Is(param_1,(LPCSTR)&DAT_00403000);", " // DAT_00403000 can be the text \"Y\"")]
    [InlineData("  Is((int)&DAT_00403000);", " // DAT_00403000 can be the text \"Y\"")]
    [InlineData("  Is(param_1,(int *)&DAT_00403000);", "")] // The engine says that a number lies there.
    [InlineData("  Is((LPDWORD)&DAT_00403004);", "")]
    [InlineData("  Is((void *)&DAT_00403004);", "")]
    [InlineData("  Is((char **)&DAT_00403004);", "")]
    [InlineData("  Is((int (*) [3])&DAT_00403004);", "")]
    [InlineData("  Is((basic_string<char> *)&DAT_00403004);", "")]
    [InlineData("  c = ((int *)&DAT_00403004)[i];", "")]
    [InlineData("  c = DAT_00403000;", "")] // Its value, and no text.
    [InlineData("  Is(0x403000);", "")]
    public async Task Short_text_stands_at_the_end_of_the_line_that_uses_it(string line, string added) => (await CodeWithShortAsync($"  Open();\n{line}\n  Close();")).Should().Equal("  Open();", line + added, "  Close();");

    [Fact]
    public async Task Comment_of_the_engine_gets_no_short_text() =>
        (await CodeWithShortAsync("  /* Is(&DAT_00403000);\n  Is(&DAT_00403000); */\n  Is(&DAT_00403000); /* one */")).Should().Equal("  /* Is(&DAT_00403000);", "  Is(&DAT_00403000); */", "  Is(&DAT_00403000); /* one */ // DAT_00403000 can be the text \"Y\"");

    private const string WithoutFunction = "The program hands over addresses that look like code, but where no function was found (3). What runs there can be missing.";

    /// <summary>The note after an analysis that found these addresses, all handed over by the function at 0x00401000.</summary>
    private async Task<string?> NoteOnAddressesAsync(string body, params string[]? addresses)
    {
        const string limitation = "The program hands over addresses that look like code, but where no function was found (3). What runs there can be missing: the pseudocode shows only an address, such as &LAB_00401000 or &DAT_00401000.";
        var start = ValvePanelProject.Unnamed with { EntryAddress = "0x00401000", Size = 0x40, Pseudocode = $"\nvoid FUN_00402000(void)\n\n{{\n{body}  return;\n}}\n" };
        _project.Write([start], change: b => b with { Limitations = ["Static analysis", limitation], AddressesWithoutFunction = addresses?.Select(a => new AddressWithoutFunction(a, ["0x00401000"])).ToList() });
        return (await _project.ReadFactsAsync()).Changes.Spec.Notes.SingleOrDefault(n => n.StartsWith(NativeBinaryAnalyzer.WithoutFunction, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Addresses_without_a_function_are_named_with_their_places()
    {
        // What stands in a text is none, and one that the analysis did not name is none either.
        var note = await NoteOnAddressesAsync("  puts(\"&LAB_00401100\");\n  Set(&DAT_00401180,&LAB_00401190);\n  Set(&LAB_00401100);\n  Set(&LAB_00401100,0x4011a0);\n  return &LAB_004011b0;\n", "0x00401100", "0x00401180", "0x004011a0");

        var lines = _project.TextOf("pseudocode/ValvePanel/FUN_00402000.c").Split('\n');
        string At(string line) => $"(pseudocode/ValvePanel/FUN_00402000.c:{Array.IndexOf(lines, "  " + line) + 1})";
        note.Should().Be($"{WithoutFunction} These addresses are in a section for code and in no function: &LAB_00401100 {At("Set(&LAB_00401100);")}, &DAT_00401180 {At("Set(&DAT_00401180,&LAB_00401190);")}, 0x4011a0 {At("Set(&LAB_00401100,0x4011a0);")}.");
    }

    [Fact]
    public async Task An_address_without_a_function_that_no_copy_shows_is_named_too()
    {
        (await NoteOnAddressesAsync("", "0x00401100")).Should().EndWith("in no function: 0x00401100 (handed over in pseudocode/ValvePanel/FUN_00402000.c, whose pseudocode does not show it).");

        _project.Write([ValvePanelProject.Unnamed], change: b => b with { Limitations = [NativeBinaryAnalyzer.WithoutFunction + " (1)."], AddressesWithoutFunction = [new("0x00401100", ["0x00409000"])] });
        (await _project.ReadFactsAsync()).Changes.Spec.Notes.Should().Contain(n => n.EndsWith("in no function: 0x00401100 (handed over by a function that was not copied).", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Many_addresses_without_a_function_are_not_all_named() =>
        (await NoteOnAddressesAsync("", [.. Enumerable.Range(0, 12).Select(n => $"0x004011{n:x2}")])).Should().Contain("0x00401109 (").And.NotContain("0x0040110a").And.EndWith(" and 2 more.");

    [Fact]
    public async Task An_analysis_of_an_earlier_Prybar_does_not_name_the_addresses() =>
        (await NoteOnAddressesAsync("  Set(&LAB_00401100);\n", null)).Should().Be(WithoutFunction + " The analysis is from an earlier Prybar, which did not store the addresses. Run `prybar native analyze --program` again to see them.");

    [Fact]
    public async Task Data_that_the_program_can_change_has_no_short_text() => (await CodeWithShortAsync("  Is(&DAT_00403000);", Short with { IsDataReadOnly = false })).Should().Equal("  Is(&DAT_00403000);");

    [Theory]
    [InlineData("InternetConnectA(h,\"valve.example\",21,\"panel\",&DAT_00403010,1,0,0);")]
    [InlineData("password = &DAT_00403010;")]
    public async Task Short_text_that_is_a_password_is_not_shown(string shows)
    {
        await _project.CopyAsync([Function("Show", $"\nvoid Show(void)\n\n{{\n  {shows}\n}}\n"), Function("Use", "\nvoid Use(void)\n\n{\n  Is(&DAT_00403010);\n  Is(&DAT_00403000);\n}\n")], Short);

        _project.TextOf(Folder + "Show.c").Should().NotContain("K1!");
        _project.TextOf(Folder + "Use.c").Should().Contain("  Is(&DAT_00403010);\n  Is(&DAT_00403000); // DAT_00403000 can be the text \"Y\"\n");
    }
}
