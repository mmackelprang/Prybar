using System.Buffers.Binary;
using FluentAssertions;
using Prybar.Tests.Probes;

namespace Prybar.Native.Tests;

public sealed class NativeProgramFilesTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("prybar-native-program-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string Put(string file, params string[] imports) => Put(file, TestPe.Create(imports));

    private string Put(string file, byte[] content)
    {
        var path = Path.Combine(_dir, file);
        File.WriteAllBytes(path, content);
        return path;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Follows_imports_to_libraries_next_to_the_program(bool is64Bit)
    {
        var program = Put("A.exe", TestPe.Create(["KERNEL32.dll", "b.DLL"], is64Bit: is64Bit));
        Put("B.dll", TestPe.Create(["C.dll", "A.exe"], is64Bit: is64Bit));
        Put("C.dll", TestPe.Create(["B.dll"], is64Bit: is64Bit));
        Put("D.dll");

        var files = NativeProgramFiles.Of(program);

        files.Program.Should().Be("A.exe");
        files.Files.Should().Equal("A.exe", "B.dll", "C.dll");
        files.RuntimeFiles.Should().BeEmpty();
        files.Missing.Should().BeEmpty();
        files.IsVisualBasic.Should().BeFalse();
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void Delay_loaded_libraries_count_too(bool is64Bit, bool oldTable)
    {
        var program = Put("A.exe", TestPe.Create(["B.dll"], ["C.dll", "ValveIo.dll"], is64Bit, oldTable));
        Put("B.dll");
        Put("C.dll");

        var files = NativeProgramFiles.Of(program);

        files.Files.Should().Equal("A.exe", "B.dll", "C.dll");
        files.Missing.Should().Equal("ValveIo.dll");
    }

    [Fact]
    public void Libraries_of_Windows_and_Visual_Cpp_are_not_missing()
    {
        var program = Put("A.exe", "KERNEL32.dll", "api-ms-win-core-file-l1-1-0.dll", "ext-ms-win-ntuser-window-l1-1-0.dll", "WINSPOOL.DRV", "WS2_32", "MSVCRT.dll",
            "MSVCP100D.dll", "MSVCR71.dll", "VCRUNTIME140_1.dll", "CONCRT140.dll", "ucrtbased.dll", "MFC42u.DLL", "mfc140ud.dll", "MFCO42D.DLL", "ATL100.dll", "MSVCP140_ATOMIC_WAIT.dll",
            "ValveIo.dll");

        NativeProgramFiles.Of(program).Missing.Should().Equal("ValveIo.dll");
    }

    [Theory]
    [InlineData("Atlas.dll")]
    [InlineData("MfcPanel.dll")]
    [InlineData("msvcrypt.dll")]
    public void A_library_whose_name_only_starts_like_Visual_Cpp_belongs_to_the_program(string name)
    {
        var program = Put("A.exe", name);
        NativeProgramFiles.Of(program).Missing.Should().Equal(name);

        Put(name);
        NativeProgramFiles.Of(program).Files.Should().Equal("A.exe", name);
    }

    [Fact]
    public void A_runtime_library_next_to_the_program_is_listed_and_not_analyzed()
    {
        var program = Put("A.exe", "msvcp100.dll", "MSVCR100.dll");
        // What only a runtime library imports is no matter of the program.
        Put("MSVCP100.dll", "Gone.dll");
        Put("mfc100.dll");

        var files = NativeProgramFiles.Of(program);

        files.Files.Should().Equal("A.exe");
        files.RuntimeFiles.Should().Equal("MSVCP100.dll");
        files.Missing.Should().BeEmpty();
    }

    [Theory]
    [InlineData("hal.dll")]
    [InlineData("version.dll")]
    [InlineData("winspool.drv")]
    public void A_library_of_the_program_with_the_name_of_one_of_Windows_is_followed(string name)
    {
        var program = Put("A.exe", name);
        NativeProgramFiles.Of(program).Missing.Should().BeEmpty();

        Put(name, "ValveBus.dll", "Gone.dll", "KERNEL32.dll");
        Put("ValveBus.dll");
        var files = NativeProgramFiles.Of(program);

        files.Files.Should().Equal("A.exe", name, "ValveBus.dll");
        files.RuntimeFiles.Should().BeEmpty();
        files.Missing.Should().Equal("Gone.dll");
    }

    [Theory]
    [InlineData("api-ms-win-crt-runtime-l1-1-0.dll")]
    [InlineData("ext-ms-win-ntuser-window-l1-1-0.dll")]
    [InlineData("dbghelp.dll")]
    [InlineData("MSVBVM60.DLL")]
    public void What_Microsoft_ships_for_programs_to_bring_along_is_not_analyzed(string name)
    {
        var program = Put("A.exe", name);
        Put(name, "Gone.dll");

        var files = NativeProgramFiles.Of(program);

        files.Files.Should().Equal("A.exe");
        files.RuntimeFiles.Should().Equal(name);
        files.Missing.Should().BeEmpty();
    }

    [Fact]
    public void A_dotnet_library_belongs_to_the_program_and_a_file_that_is_no_library_does_not()
    {
        var program = Put("A.exe", "Bridge.dll", "Text.dll", "Linux.dll");
        Put("Bridge.dll", TestAssembly.Create("Bridge"));
        Put("Text.dll", "text"u8.ToArray());
        Put("Linux.dll", Elf());

        var files = NativeProgramFiles.Of(program);

        files.Files.Should().Equal("A.exe", "Bridge.dll");
        files.Missing.Should().Equal("Text.dll", "Linux.dll");
    }

    [Fact]
    public void A_name_with_a_path_leads_nowhere()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "app"));
        Put("B.dll");
        var program = Put("app/A.exe", @"..\B.dll", "../B.dll");

        NativeProgramFiles.Of(program).Files.Should().Equal("A.exe");
    }

    [Fact]
    public void Files_with_the_name_of_the_program_can_hold_settings()
    {
        var program = Put("ValvePanel.exe");
        foreach (var name in new[] { "ValvePanel.ini", "valvepanel.CFG", "ValvePanel.conf", "ValvePanel.xml", "ValvePanel.json", "ValvePanel.txt", "Other.ini" })
            Put(name, "x"u8.ToArray());

        NativeProgramFiles.Of(program).SettingsLike.Should().Equal("ValvePanel.ini", "valvepanel.CFG", "ValvePanel.conf", "ValvePanel.xml", "ValvePanel.json");
    }

    [Theory]
    [InlineData("MSVBVM50.DLL")]
    [InlineData("msvbvm60.dll")]
    public void A_Visual_Basic_program_is_known_by_its_runtime(string runtime)
    {
        var files = NativeProgramFiles.Of(Put("A.exe", runtime));

        files.IsVisualBasic.Should().BeTrue();
        files.Missing.Should().BeEmpty();
    }

    [Fact]
    public void What_is_no_native_Windows_program_is_refused()
    {
        foreach (var path in new[] { Put("a.elf", Elf()), Put("a.txt", "text"u8.ToArray()), Put("Net.exe", TestAssembly.Create("Net")), Put("cut.exe", TestPe.Create([])[..0x90]) })
            FluentActions.Invoking(() => NativeProgramFiles.Of(path)).Should().Throw<InvalidDataException>();
        FluentActions.Invoking(() => NativeProgramFiles.Of(Path.Combine(_dir, "gone.exe"))).Should().Throw<IOException>();
    }

    [Fact]
    public void Damaged_tables_give_fewer_names_and_no_error()
    {
        var whole = TestPe.Create(["B.dll", "C.dll"], ["D.dll"]);
        for (var length = 0x400; length < whole.Length; length += 7)
            NativeProgramFiles.Of(Put("A.exe", whole[..length])).Missing.Should().BeSubsetOf(["B.dll", "C.dll", "D.dll"]);

        // The first name lies outside of the file, and the table has no end.
        BinaryPrimitives.WriteUInt32LittleEndian(whole.AsSpan(0x600 + 12), 0xFFFFFFF0);
        NativeProgramFiles.Of(Put("A.exe", whole)).Missing.Should().Equal("C.dll", "D.dll");
        whole.AsSpan(0x600).Fill(0xFF);
        NativeProgramFiles.Of(Put("A.exe", whole)).Missing.Should().BeEmpty();

        // The header names two tables only, so what stands at the place of the delay table is something else.
        NativeProgramFiles.Of(Put("A.exe", TestPe.Create(["B.dll"], ["D.dll"], directories: 2))).Missing.Should().Equal("B.dll");
    }

    [Fact]
    public void A_debug_file_beside_the_program_is_named()
    {
        var program = Put("A.exe", TestPe.Create(["B.dll"], extras: new TestPe.Extras { Pdb = @"D:\build\a.pdb" }));
        NativeProgramFiles.Of(program).DebugFile.Should().BeNull();
        Put("A.pdb", "text"u8.ToArray());

        NativeProgramFiles.Of(program).DebugFile.Should().Be("A.pdb");
    }

    [Theory]
    [InlineData("KERNEL32.dll", LibrarySource.Windows)]
    [InlineData("api-ms-win-crt-stdio-l1-1-0.dll", LibrarySource.Windows)]
    [InlineData("MSVCRT.dll", LibrarySource.Windows)]
    [InlineData("MFC42u.DLL", LibrarySource.Windows)]
    [InlineData("MSVBVM60.DLL", LibrarySource.Windows)]
    [InlineData("MSVBVM50.DLL", LibrarySource.VisualBasic)]
    [InlineData("MSVCR100.dll", LibrarySource.VisualCpp)]
    [InlineData("mfc140u.dll", LibrarySource.VisualCpp)]
    [InlineData("VCRUNTIME140_1.dll", LibrarySource.VisualCpp)]
    [InlineData("MSVCR100D.dll", LibrarySource.VisualCppDebug)]
    [InlineData("mfc140ud.dll", LibrarySource.VisualCppDebug)]
    [InlineData("VCRUNTIME140_1D.dll", LibrarySource.VisualCppDebug)]
    [InlineData("msvcp140d_atomic_wait.dll", LibrarySource.VisualCppDebug)]
    [InlineData("ucrtbased.dll", LibrarySource.VisualCppDebug)]
    [InlineData("MSVCRTD.dll", LibrarySource.VisualCppDebug)]
    [InlineData("ValveIo.dll", LibrarySource.Other)]
    public void The_name_of_a_library_says_where_it_comes_from(string library, LibrarySource source) =>
        NativeProgramFiles.SourceOf(library).Should().Be(source);

    [Fact]
    public void Imports_are_read_from_the_content_of_a_file()
    {
        NativeProgramFiles.ImportsOf(TestPe.Create(["B.dll", "b.DLL"], ["C.dll"])).Should().Equal("B.dll", "C.dll");
        NativeProgramFiles.ImportsOf("text"u8.ToArray()).Should().BeEmpty();
    }

    [Fact]
    public void Import_table_that_cannot_be_read_is_named()
    {
        var damaged = TestPe.Create(["B.dll"]);
        // The address of the table, in the second entry of the list of directories.
        BinaryPrimitives.WriteInt32LittleEndian(damaged.AsSpan(BinaryPrimitives.ReadInt32LittleEndian(damaged.AsSpan(0x3C)) + 24 + (damaged[BinaryPrimitives.ReadInt32LittleEndian(damaged.AsSpan(0x3C)) + 25] == 2 ? 120 : 104)), 0x7F000000);

        NativeProgramFiles.ImportsOf(damaged, out var isWhole).Should().BeEmpty();
        isWhole.Should().BeFalse();
        NativeProgramFiles.ImportsOf(TestPe.Create(["B.dll"], ["C.dll"]), out isWhole).Should().HaveCount(2);
        isWhole.Should().BeTrue();

        Put("ValvePanel.exe", damaged);
        NativeProgramFiles.Of(Path.Combine(_dir, "ValvePanel.exe")).UnreadImports.Should().Equal("ValvePanel.exe");
        Put("ValvePanel.exe", TestPe.Create(["KERNEL32.dll"]));
        NativeProgramFiles.Of(Path.Combine(_dir, "ValvePanel.exe")).UnreadImports.Should().BeEmpty();
    }

    private static byte[] Elf() => [0x7F, (byte)'E', (byte)'L', (byte)'F', 2, 1, 1, .. new byte[57]];
}
