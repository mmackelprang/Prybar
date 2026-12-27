using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Prybar.Core.Models;
using Prybar.Export;
using Prybar.Native;
using Prybar.Tests.Probes;

namespace Prybar.Specification.Tests;

/// <summary>A project on disk with the results of an analysis of the invented program ValvePanel.exe, which is written in C++.</summary>
internal sealed class ValvePanelProject : IDisposable
{
    /// <summary>Where <see cref="Texts"/> begin in the program.</summary>
    public const string ReadyAddress = "00403000";
    public const string PipeAddress = "00403010";

    public static readonly NativeFunction Main = new()
    {
        Name = "main", EntryAddress = "0x00401000", Signature = "int main(int argc, char * * argv)", Origin = CodeOrigin.Own, SourceFile = "ValvePanel.cpp",
        Callees = ["Send", "printf"], Callers = ["entry"],
        Pseudocode = "\nint main(int argc,char **argv)\n\n{\n  int iVar1;\n  \n  iVar1 = Panel::Send(argv[1]);\n  printf(\"Valve %s set.\\n\",argv[1]);\n  return iVar1;\n}\n",
    };

    public static readonly NativeFunction Send = new()
    {
        Name = "Send", FullName = "Panel::Send", EntryAddress = "0x00401a20", Signature = "int Panel::Send(char * param_1)", Origin = CodeOrigin.Own, SourceFile = "Panel.cpp",
        Callees = ["CreateFileA", "WriteFile"], Callers = ["main"],
        Pseudocode = $"\nint __cdecl Panel::Send(char *param_1)\n\n{{\n  HANDLE hFile;\n  \n  hFile = CreateFileA(&DAT_{PipeAddress},0xc0000000,0,(LPSECURITY_ATTRIBUTES)0x0,3,0,(HANDLE)0x0);\n  WriteFile(hFile,&DAT_{ReadyAddress},7,(LPDWORD)0x0,(LPOVERLAPPED)0x0);\n  return 0;\n}}\n",
    };

    public static readonly NativeFunction Library = new()
    {
        Name = "_Init", FullName = "std::ios_base::_Init", EntryAddress = "0x00401c00", Origin = CodeOrigin.Library, SourceFile = "xiosbase", Pseudocode = "\nvoid _Init(void)\n\n{\n  return;\n}\n",
    };

    /// <summary>A function of the C++ library that was made for this program and calls it.</summary>
    public static readonly NativeFunction Template = new()
    {
        Name = "for_each<char**,Panel>", FullName = "std::for_each<char**,Panel>", EntryAddress = "0x00401d00", Origin = CodeOrigin.Library, SourceFile = "algorithm",
        Callees = ["Send"], Pseudocode = "\nvoid std::for_each<char**,Panel>(char **param_1)\n\n{\n  Panel::Send(*param_1);\n  return;\n}\n",
    };

    public static readonly NativeFunction Stub = new() { Name = "Send", FullName = "Panel::Send", EntryAddress = "0x00401005", IsThunk = true, Callees = ["Send"] };

    public static readonly NativeFunction Unnamed = new()
    {
        Name = "FUN_00402000", EntryAddress = "0x00402000", IsGeneratedName = true, Signature = "undefined4 FUN_00402000(void)", Pseudocode = "\nundefined4 FUN_00402000(void)\n\n{\n  return 1;\n}\n",
    };

    /// <summary>"ready\n" and the name of a pipe.</summary>
    public static readonly byte[] Texts = [.. "ready\n"u8, .. new byte[10], .. Encoding.ASCII.GetBytes(@"\\.\pipe\ValvePanel"), 0];

    /// <summary>The program of the example in <c>agents/spec-writer.md</c>. It has a window that keeps a pressure when it is not above a limit.</summary>
    public static readonly IReadOnlyList<NativeFunction> WithWindow =
    [
        new()
        {
            Name = "WinMain", EntryAddress = "0x00401000", Signature = "int WinMain(HINSTANCE param_1, HINSTANCE param_2, LPSTR param_3, int param_4)", Origin = CodeOrigin.Own, SourceFile = "ValvePanel.cpp",
            Callees = ["DialogBoxParamA"], Callers = ["entry"],
            Pseudocode = "\nint WinMain(HINSTANCE param_1,HINSTANCE param_2,LPSTR param_3,int param_4)\n\n{\n  DialogBoxParamA(param_1,(LPCSTR)0x66,(HWND)0x0,Panel::OnMessage,0);\n  return 0;\n}\n",
        },
        new()
        {
            Name = "OnMessage", FullName = "Panel::OnMessage", EntryAddress = "0x00401100", Signature = "int Panel::OnMessage(HWND param_1, uint param_2, uint param_3, long param_4)", Origin = CodeOrigin.Own, SourceFile = "Panel.cpp",
            Callees = ["ReadLimit", "PostMessageA", "Keep"],
            Pseudocode = "\nint Panel::OnMessage(HWND param_1,uint param_2,uint param_3,long param_4)\n\n{\n  int iVar1;\n  \n  if ((param_2 == 0x111) && ((param_3 & 0xffff) == 0x9c42)) {\n    iVar1 = ReadLimit();\n    PostMessageA(param_1,0x401,iVar1,0);\n  }\n  if (param_2 == 0x401) {\n    Keep(param_1,param_3);\n  }\n  return 0;\n}\n",
        },
        new()
        {
            Name = "ReadLimit", FullName = "Panel::ReadLimit", EntryAddress = "0x00401200", Signature = "int Panel::ReadLimit(void)", Origin = CodeOrigin.Own, SourceFile = "Panel.cpp",
            Callees = ["GetPrivateProfileStringA", "sscanf"], Callers = ["OnMessage"],
            Pseudocode = "\nint Panel::ReadLimit(void)\n\n{\n  int iVar1;\n  int local_18;\n  char local_14 [16];\n  \n  GetPrivateProfileStringA(\"Panel\",\"Limit\",\"\",local_14,0x10,\"C:\\\\ValvePanel\\\\ValvePanel.ini\");\n  iVar1 = sscanf(local_14,\"%d\",&local_18);\n  if (iVar1 != 1) {\n    return -1;\n  }\n  return local_18;\n}\n",
        },
        new()
        {
            Name = "Keep", FullName = "Panel::Keep", EntryAddress = "0x00401300", Signature = "void Panel::Keep(HWND param_1, int param_2)", Origin = CodeOrigin.Own, SourceFile = "Panel.cpp",
            Callees = ["GetDlgItemInt", "MessageBoxA", "RegSetKeyValueA"], Callers = ["OnMessage"],
            Pseudocode = "\nvoid Panel::Keep(HWND param_1,int param_2)\n\n{\n  int local_8;\n  \n  local_8 = GetDlgItemInt(param_1,0x3e9,(BOOL *)0x0,0);\n  if (param_2 < local_8) {\n    MessageBoxA(param_1,\"The pressure is above the limit.\",\"ValvePanel\",0x30);\n    return;\n  }\n  RegSetKeyValueA((HKEY)0x80000001,\"Software\\\\ValvePanel\",\"Pressure\",4,&local_8,4);\n  return;\n}\n",
        },
    ];

    /// <summary>The menu and the window of <see cref="WithWindow"/>.</summary>
    public static readonly TestPe.Extras Window = new()
    {
        Resources = TestResources.Section(
        [
            new(4, 101, TestResources.Menu(new TestMenu("&Valve", Items: [new("&Keep pressure", 40002)]))),
            new(5, 102, TestResources.Dialog("ValvePanel", [new(0x82, "Pressure in bar:", 0xFFFF), new(0x81, "", 1001)], menu: 101)),
        ]),
    };

    public string Folder { get; } = Directory.CreateTempSubdirectory("prybar-valvepanel-").FullName;
    public string Evidence => Path.Combine(Folder, "spec", "evidence");
    public SpecStore Store => new(Folder);

    /// <summary>The libraries that the program needs.</summary>
    public string[] Imports { get; init; } = ["KERNEL32.dll"];

    public void Dispose() => Directory.Delete(Folder, recursive: true);

    public string TextOf(string file) => File.ReadAllText(Path.Combine(Evidence, file));

    /// <summary>Writes the program and the results of its analysis.</summary>
    /// <param name="functions">Those of the program; without them, the ones above.</param>
    /// <param name="extras">What the program holds; without it, <see cref="Texts"/>.</param>
    /// <param name="change">Changes the results.</param>
    /// <param name="library">Results for a library of the program.</param>
    /// <param name="libraryName">Its name.</param>
    /// <param name="libraryExtras">What it holds.</param>
    /// <param name="appFolder">Where the program came from.</param>
    public NativeKnowledge Write(IReadOnlyList<NativeFunction>? functions = null, TestPe.Extras? extras = null, Func<NativeBinaryInfo, NativeBinaryInfo>? change = null, IReadOnlyList<NativeFunction>? library = null, string libraryName = "ValveIo.dll", TestPe.Extras? libraryExtras = null, string appFolder = "C:/valves")
    {
        var program = Binary("ValvePanel.exe", extras ?? new TestPe.Extras { Data = Texts }, functions ?? [Main, Send, Unnamed, Library, Template, Stub]);
        NativeBinaryInfo[] binaries = [change is null ? program : change(program), .. library is null ? [] : (NativeBinaryInfo[])[Binary(libraryName, libraryExtras ?? new TestPe.Extras(), library)]];
        var inventory = new AppInventory
        {
            Folder = appFolder, Program = "ValvePanel.exe", TotalFiles = binaries.Length,
            Files = [.. binaries.Select(b => new AppFile { Path = Path.GetFileName(b.Path), Kind = b.Kind, IsMain = b == binaries[0], AnalyzedAs = b.Path })],
        };
        Put("knowledge/" + NativeKnowledge.BinariesFile, JsonSerializer.SerializeToUtf8Bytes(new { Binaries = binaries }, NativeBinaryAnalyzer.JsonOptions));
        Put("knowledge/" + NativeKnowledge.InventoryFile, JsonSerializer.SerializeToUtf8Bytes(inventory, NativeBinaryAnalyzer.JsonOptions));
        return new NativeKnowledge { Binaries = binaries, Inventory = inventory };
    }

    public void WriteUnknowns(params ResidualUnknown[] unknowns) =>
        Put("knowledge/" + NativeKnowledge.UnknownsFile, JsonSerializer.SerializeToUtf8Bytes(new { Unknowns = unknowns }, NativeBinaryAnalyzer.JsonOptions));

    /// <summary>Reads the facts and takes in a draft.</summary>
    /// <param name="draft">The draft.</param>
    /// <param name="functions">Those of the program; without them, the ones of <see cref="Write"/>.</param>
    /// <param name="extras">What the program holds.</param>
    /// <returns>What is wrong with the draft.</returns>
    public async Task<IReadOnlyList<string>> ApplyAsync(string draft, IReadOnlyList<NativeFunction>? functions = null, TestPe.Extras? extras = null)
    {
        Write(functions, extras);
        await ReadFactsAsync();
        var file = Path.Combine(Folder, "draft.json");
        await File.WriteAllTextAsync(file, draft);
        return (await DraftRun.ApplyAsync(Folder, file, new TrafficRedactor([]), TimeSpan.Zero)).Problems;
    }

    public Task<IReadOnlyList<EvidenceFile>> CopyAsync(IReadOnlyList<NativeFunction>? functions = null, TestPe.Extras? extras = null, Func<NativeBinaryInfo, NativeBinaryInfo>? change = null, IReadOnlyList<NativeFunction>? library = null) =>
        EvidenceCopies.WriteAsync(Folder, Write(functions, extras, change, library), new TrafficRedactor([]));

    public Task<FactsResult> ReadFactsAsync(bool acceptMissing = false) => FactsRun.WriteAsync(Folder, new TrafficRedactor([]), TimeSpan.Zero, acceptMissing);

    private NativeBinaryInfo Binary(string name, TestPe.Extras extras, IReadOnlyList<NativeFunction> functions)
    {
        var image = TestPe.Create(Imports, extras: extras);
        Put(NativeKnowledge.AppBinariesFolder + name, image);
        return new NativeBinaryInfo
        {
            Path = NativeKnowledge.AppBinariesFolder + name, Sha256 = HashOf(image), Format = BinaryFormat.Pe, Architecture = "x86", Bitness = 32, Providers = ["strings", "ghidra"],
            Functions = functions, FunctionTotal = functions.Count, DebugFile = new DebugFileInfo(Path.ChangeExtension(name, ".pdb"), DebugFileState.Used, null),
        };
    }

    private void Put(string path, byte[] bytes)
    {
        var full = Path.Combine(Folder, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllBytes(full, bytes);
    }

    public static string HashOf(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
}
