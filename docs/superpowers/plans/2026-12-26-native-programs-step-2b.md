# Native Programs, Step 2b: The Specification. Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Write the PRD, design document, test plan and questions for one Windows program in C or C++, as step 1 does for a .NET program.

**Architecture:** `prybar native analyze --program` accepts native Windows programs. `EvidenceCopies` writes one file of pseudocode for each function that can hold the program's own code to `spec/evidence/pseudocode/`, apart from the C# in `source/`. New readers find facts in it, and quotes, new builds and documents get a path of their own for these files. Entries, answers and the commands `spec ...` stay as they are.

**Tech Stack:** .NET 10, `System.Reflection.PortableExecutable`, xUnit, FluentAssertions. No new package.

**Spec:** `docs/superpowers/specs/2026-12-23-app-specification-design.md`, section "Native programs"

## What was looked at before this plan

Real pseudocode of a 32-bit debug program with its debug file, and of `where.exe` in 32 and 64 bits.

| Seen | What the plan makes of it |
|---|---|
| Ghidra lists return addresses as extra arguments: `printf("...", x, 0x401234)` | A number inside the address range of the program is not shown as an argument (Tasks 2, 4), and both agents know it (Task 6) |
| Names such as `DAT_00408040`, `LAB_...`, `FUN_...` hold addresses, which change with each build | They are left out when two builds are compared (Task 5) |
| A few texts are only addresses (`DAT_...`, a plain number) | The head of the file gives the text at that address (Task 2) |
| `WARNING: ... replaced with injection` stands in many functions and means nothing | Only warnings about code that is missing or uncertain become a limitation (Task 4) |
| zword writes `/* unknown arguments */` | The fact says that the argument is not known (Task 4) |
| Most functions of a small debug program are library code or stubs | They are counted and named, not copied (Task 2) |
| Windows calls stand in the pseudocode with their arguments, also the name of a pipe and the error texts | Prybar finds them itself; conditions and the order of a message are the work of the agent (Tasks 4, 6) |

## Decisions

- **Windows programs only** (`.exe` and `.dll`, 32 and 64 bits). Programs for Linux and macOS are refused with the advice to use `--binary`: nothing of this was tried with them.
- **Nothing from pseudocode is `observed`**, not even a text that a call shows. The highest is `fromCode`. A decompiler can take a text for another one.
- **No field for confidence.** A fact from incomplete pseudocode says so in its `limitations`, which the documents show already.
- **A function without a real name has no subject of its own.** Prybar's facts have the subject `unnamed function`, because `FUN_00401000` is another function after the next build. The file and line say where it is.
- **Names of Windows constants** (such as error 0x5, "access is denied") are not in a table of Prybar. An agent may name one that Microsoft documents.
- **Not in this step:** settings from `.ini` files (they are named and asked about), windows and dialogs in resources, programs in Visual Basic 6 and Delphi beyond a note, own code found by its position in the call graph.

## Global Constraints

- Prybar never starts the analyzed program. Names, paths and texts from it are untrusted: `TerminalText.Escape` for the console, the escaping of `DocumentParts` for documents.
- Every file under `spec/evidence/` goes through `TrafficRedactor.RedactFound`, and each line keeps its number.
- This repository is public. Tests, docs and agent files use the invented program `ValvePanel.exe`, never a name, text or description from a real application.
- Existing .NET specifications keep all ids, facts and documents. `FactsRunTests`, `NewBuildTests` and `DocumentTests` pass unchanged.
- Warnings are errors. No test over 5 seconds. Tests need no zword, Ghidra, Java or network.
- `AppSpec.CurrentVersion` stays 1. New values of `FactKind` go to the end of the enum.

## Review Focus

1. Pseudocode was made without `--decompile`, or the engine failed: `spec facts` says what to do, and does not write a specification that looks complete (Task 3).
2. A name or text of the program holds a line break, `*/`, a quote or `// callers:`: it cannot make a second line in the head of a file, or a call that is not there (Tasks 2, 4).
3. No debug file: nearly all functions are "unknown" and have made-up names. Facts keep their ids after a new build (Task 5), and the notes say that library code can be among them (Task 2).
4. A second build with one changed function: only entries on that function are to be looked at again, although all addresses moved (Task 5).
5. The project was analyzed with `--binary` before: `--program` works in the same project (Task 1).

## Files

| File | Change |
|---|---|
| `src/Prybar.Native/NativeProgramFiles.cs` | New: files of one native program |
| `src/Prybar.Native/PeImage.cs` | New: address range, text at an address, build data |
| `src/Prybar.Cli/Commands/{NativeProgram,NativeCommand}.cs` | `--program` for native programs |
| `src/Prybar.Specification/PseudocodeCopies.cs` | New: which functions are copied, and the form of the files |
| `src/Prybar.Specification/Facts/{PseudocodeFile,PseudocodeFacts,WindowsCalls}.cs` | New: tokens and calls, facts, known functions |
| `src/Prybar.Specification/NativeChanges.cs` | New: what a new build changed |
| `src/Prybar.Specification/{EvidenceCopies,EntryRules,LostSource,FactsRun,Models,FactNames}.cs`, `Facts/{CitedFile,AgentQuotes,MetadataFacts}.cs` | The new kind of file |
| `src/Prybar.Specification/Documents/{DesignDocument,DocumentParts}.cs` | Words for native programs |
| `agents/{spec-writer,spec-critic,lead-investigator}.md`, `docs/{user-guide,architecture}.md`, `README.md`, `AGENTS.md` | Instructions |

---

### Task 1: `--program` for a native Windows program

**Files:** Create `src/Prybar.Native/NativeProgramFiles.cs`, `tests/Prybar.Native.Tests/NativeProgramFilesTests.cs`. Modify `NativeProgram.cs`, `NativeCommand.cs`. Test: `tests/Prybar.Cli.Tests/NativeProgramCommandTests.cs`.

**Interfaces, produces:**

```csharp
/// <param name="Files">The program first, then the libraries next to it that it imports, directly or through others.</param>
/// <param name="RuntimeFiles">Imported and next to it, but part of Visual C++ or MFC; not analyzed.</param>
/// <param name="Missing">Imported, neither next to it nor part of Windows or Visual C++.</param>
/// <param name="SettingsLike">Files next to it with its name and the extension .ini, .cfg, .conf, .xml or .json; not read.</param>
public sealed record NativeProgramFileSet(string Program, IReadOnlyList<string> Files, IReadOnlyList<string> RuntimeFiles, IReadOnlyList<string> Missing, IReadOnlyList<string> SettingsLike);
public static class NativeProgramFiles { public static NativeProgramFileSet Of(string programPath); }  // InvalidDataException: no native Windows program
```

- Normal and delay-loaded imports both count. Names are compared without regard to capitals (`FileNames`).
- Part of Windows: `api-ms-*`, `ext-ms-*` and a list of system libraries in the class (kernel32, user32, advapi32, ws2_32, winhttp, ...). Part of Visual C++: `msvcr*`, `msvcp*`, `vcruntime*`, `concrt*`, `ucrtbase*`, `mfc*`, `atl*`, each also with `d` at the end.
- `NativeProgram.Find` tries `ProgramFiles.Of` first. So a native starter of a .NET program is still the .NET program.
- With a native program, `--program` always asks for pseudocode, as if `--decompile` was given. With `--no-ghidra` and no zword it goes on, and the output says that a specification needs one of them.
- A program that imports `MSVBVM50.DLL` or `MSVBVM60.DLL` gets the limitation `This is a Visual Basic program. Most of its rules are not in the pseudocode.`

- [ ] **Step 1:** Failing tests. Small PE files are made in the test, as in `DebugFilesTests`.
  - `Follows_imports_to_libraries_next_to_the_program`: `A.exe` → `B.dll` → `C.dll`, and an unrelated `D.dll`; `Files` is exactly A, B, C. Two libraries that import each other end.
  - `Delay_loaded_libraries_count_too`
  - `Libraries_of_Windows_and_Visual_Cpp_are_not_missing`: `KERNEL32.dll`, `api-ms-win-core-file-l1-1-0.dll`, `MSVCP100D.dll`; `ValveIo.dll` is missing.
  - `A_runtime_library_next_to_the_program_is_listed_and_not_analyzed`
  - `A_file_for_another_system_is_refused` with an ELF file: `--program reads programs for Windows. For this file use --binary.`
  - CLI: `Native_program_is_analyzed_alone_with_pseudocode`: `FakeGhidra` gets the request to decompile without `--decompile`; the other programs of the folder are only counted.
  - CLI: `Program_works_in_a_project_that_was_analyzed_with_binary`: exit 0, and both results are in knowledge.
  - CLI: `Settings_like_file_becomes_a_question`: `ValvePanel.ini` is in `unknowns.json`, and its content is nowhere in the project.
- [ ] **Step 2:** Run both test projects. Expected: FAIL, types missing.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run both. Expected: PASS.
- [ ] **Step 5:** Commit `feat(native): analyze one C or C++ program of a folder`.

### Task 2: Pseudocode as evidence

**Files:** Create `PeImage.cs`, `PseudocodeCopies.cs`, `Facts/WindowsCalls.cs`, `tests/Prybar.Native.Tests/PeImageTests.cs`, `tests/Prybar.Specification.Tests/{PseudocodeCopiesTests,ValvePanelProject}.cs`. Modify `EvidenceCopies.cs`, `MetadataFacts.cs`.

**Interfaces, produces:**

```csharp
public sealed class PeImage { public static PeImage? Read(byte[] image); public ulong First { get; } public ulong Last { get; }
  public string? TextAt(ulong address);              // ASCII or UTF-16 up to a zero, 4 to 500 printable characters, else null
  public ProgramBuild Build { get; } }               // PDB path, processor; product, company, copyright, description from the version resource
internal const string EvidenceCopies.PseudocodeFolder = "pseudocode/";
internal const string EvidenceCopies.FunctionsFile = "functions.txt";
internal static class PseudocodeCopies { public static bool IsCopied(NativeFunction function, IReadOnlySet<string> ownNames); }
```

```csharp
internal enum SystemArea { File, Pipe, Registry, Network, Process, Service, Settings, Device, Database, Library, Synchronization, Memory }
internal static class WindowsCalls { public static WindowsCall? Find(string name); }  // record WindowsCall(SystemArea Area, string[] Parameters)
```

`WindowsCalls` holds names and parameter names as Microsoft documents them, with and without `A`/`W`/`Ex`: files (`CreateFile`, `ReadFile`, `WriteFile`, `DeleteFile`, `MoveFile`, `CopyFile`, `FindFirstFile`, `GetFileAttributes`, `fopen`, `_wfopen`), pipes (`CreateNamedPipe`, `ConnectNamedPipe`, `WaitNamedPipe`, `CallNamedPipe`, `SetNamedPipeHandleState`, `TransactNamedPipe`), registry (`RegOpenKey`, `RegCreateKey`, `RegQueryValue`, `RegSetValue`, `RegDeleteValue`, `RegDeleteKey`), network (`socket`, `connect`, `bind`, `listen`, `send`, `recv`, `getaddrinfo`, `gethostbyname`, `InternetOpenUrl`, `InternetConnect`, `HttpOpenRequest`, `WinHttpConnect`, `WinHttpOpenRequest`), processes (`CreateProcess`, `ShellExecute`, `WinExec`, `system`), services (`CreateService`, `OpenService`, `StartServiceCtrlDispatcher`), settings (`GetPrivateProfileString`, `GetPrivateProfileInt`, `WritePrivateProfileString`, `getenv`, `GetEnvironmentVariable`), devices (`DeviceIoControl`, `SetCommState`), databases (`SQLConnect`, `SQLDriverConnect`, `SQLExecDirect`, `SQLPrepare`), libraries (`LoadLibrary`, `GetProcAddress`), synchronization (`CreateMutex`, `CreateEvent`, `Sleep`, `WaitForSingleObject`), memory (`CreateFileMapping`, `MapViewOfFile`).

One file for each copied function: `pseudocode/<program>/<name>.c`, with `-2` and so on for equal names. Its head comes first, then an empty line, then the pseudocode unchanged:

```
// function: Panel::Send
// signature: int Panel::Send(char * param_1)
// name: from the debug file            (or: made up by the engine)
// origin: own                          (or: unknown, or: library, but it can hold own code)
// source file: Panel.cpp
// address: 0x00401A20
// engine: ghidra, complete             (or: partial, as the engine says)
// calls: CreateFileA, WriteFile, Panel::Close
// called by: main
// text at DAT_00416B30: "ready\n"
```

- **Copied:** functions with pseudocode of origin `Own` or `Unknown`. A `Library` function is copied when it calls a function of origin `Own`, or when its name has template arguments (`<`) and it calls a function of `WindowsCalls` or refers to a text. Stubs are not copied.
- **`functions.txt`:** every function that was not copied, one in each line: name, origin, source file, reason (`library`, `stub`, `no pseudocode`). Agents may read it, and it is no source of facts.
- **Notes** in `spec.json`: `<n> library functions were not copied; functions.txt names them. An optimized one can still hold code of the program.` Without debug names also: `The functions have no names of their own, so library code that was not recognized is among them.` With `FunctionTotal` above the stored number: how many are missing and `--max-functions`.
- **`program.txt`** gains the lines `address range: 0x400000 to 0x41F000` and `pseudocode: <engine>, <n> functions copied, <m> not`, and the build lines from `PeImage.Build`. The path of the PDB goes through `UserFolders.WithoutNames`. The version resource is parsed from the bytes, so that it works on every system.
- A value in the head is one line through `OneLine`, and at most 500 characters.

- [ ] **Step 1:** Failing tests. `ValvePanelProject` writes a project with invented knowledge: `main`, `Panel::Send`, a library function, a template that calls `Panel::Send`, a stub, and `FUN_00402000`.
  - `Own_and_unknown_functions_are_copied_and_library_functions_named`
  - `Template_that_calls_own_code_is_copied_with_a_warning_in_its_origin`
  - `Head_gives_the_text_behind_an_address`
  - `Name_with_a_line_break_makes_no_second_line`: the name `a\n// origin: own`.
  - `Credential_in_pseudocode_is_hidden_and_its_line_is_marked`, with a connection text that `EvidenceCopiesTests` uses already; `ChangedLines` holds the line, and the hash is that of the original.
  - `Two_functions_with_one_name_get_two_files`, and a name of 3000 characters gets a short file name.
  - `Nothing_is_copied_outside_the_folder`: the names `..`, `CON`, `a/../../b`.
  - `Build_data_of_a_native_program_is_read`, `Damaged_image_gives_no_text_and_no_error`
  - `Dotnet_program_has_the_same_copies_as_before`
- [ ] **Step 2:** Run both test projects. Expected: FAIL.
- [ ] **Step 3:** Implement. Check each parameter list of `WindowsCalls` against Microsoft's documentation, and note the date in the class as `PlatformNotes` does.
- [ ] **Step 4:** Run both. Expected: PASS.
- [ ] **Step 5:** Commit `feat(spec): copy pseudocode of native programs as evidence`.

### Task 3: Quotes from pseudocode, and nothing "observed"

**Files:** Create `Facts/PseudocodeFile.cs`. Modify `CitedFile.cs`, `AgentQuotes.cs`, `EntryRules.cs`, `LostSource.cs`, `FactsRun.cs`. Tests: `PseudocodeQuoteTests.cs` (new), `SpecCheckTests.cs`, `FactsRunTests.cs`.

**Interfaces, produces:**

```csharp
internal sealed class PseudocodeFile { public static PseudocodeFile Parse(EvidenceFile file, string text);
  public string Function { get; } public bool IsGeneratedName { get; } public CodeOrigin Origin { get; } public bool IsPartial { get; }
  public int FirstCodeLine { get; }
  public IReadOnlyList<PseudoToken> Tokens { get; }   // Text, Kind (Word, Number, Text, Sign), Line, Start; without comments
  public IReadOnlyList<PseudoCall> Calls { get; } }   // Name, Arguments (lists of tokens), Line; calls inside arguments too
```

Rules for a quote in `pseudocode/`:

- It is whole lines, compared like all quotes without the space around each line. A statement that Ghidra broke into several lines is quoted with all of them.
- It proves nothing when it holds only comments, lines of the head, braces, labels, `else`, `do`, `break`, declarations without a value, or a call without its end.
- Its subject is the function in the head. Another one is refused, and the message names the right one.
- After a new run, `FindAgain` looks in the file of the same function. For a generated name it looks in all files of that program, and exactly one place counts. The fact then gets the function name of today as its subject.

`IsObservation` is false for every file in `pseudocode/`, whatever the kind of the fact.

`FactsRun` refuses a native program without any pseudocode: `The project has no pseudocode of <name>, so no rule could be read. Install Ghidra or zword (see prybar doctor), then run prybar native analyze --program and this command again.` With earlier facts from pseudocode, `--accept-missing` goes on as it does for C#.

- [ ] **Step 1:** Failing tests.
  - `Quote_of_whole_lines_is_found_with_its_line`, `Statement_over_several_lines_can_be_quoted`
  - `Quote_that_proves_nothing_is_refused`: `}`, `LAB_00401b30:`, `int iVar1;`, `// origin: own`, `/* WARNING: ... */`
  - `Wrong_function_is_refused_and_the_right_one_named`
  - `Message_from_pseudocode_is_no_observation`: an entry `observed` on it has an error in `spec check`; the same entry on a C# message has none.
  - `Program_without_pseudocode_is_refused_and_nothing_changes`, compared as bytes
  - `Tokens_do_not_end_at_a_quote_inside_a_text`: `"a\"b"`, `'"'`, `L"x"`, and a text without an end stops at the end of its line.
- [ ] **Step 2:** Run the test project. Expected: FAIL.
- [ ] **Step 3:** Implement. The tokenizer reads each character once, so a hostile file cannot make it slow. Test 2 MB in under a second.
- [ ] **Step 4:** Run it. Expected: PASS, with the unchanged .NET tests.
- [ ] **Step 5:** Commit `feat(spec): accept quotes from pseudocode`.

### Task 4: Facts from pseudocode

**Files:** Create `Facts/PseudocodeFacts.cs`, `tests/Prybar.Specification.Tests/PseudocodeFactsTests.cs`. Modify `Models.cs`, `FactNames.cs`, `FactsRun.cs`.

**Interfaces, consumes:** `PseudocodeFile` (Task 3), the address range, the `text at` lines and `WindowsCalls` (Task 2). **Produces:** `FactKind.SystemCall` ("uses of Windows") and `FactKind.Text` ("other texts in the code").

| Kind | From | Value |
|---|---|---|
| `SystemCall` | A call in `WindowsCalls` | `CreateFileA(lpFileName = "\\.\pipe\ValvePanel", dwDesiredAccess = 0xC0000000, ...)`. A variable or expression is written `(not a fixed value)`, and what zword did not find `(not known)` |
| `Message` | The text of `printf`, `wprintf`, `puts`, `fputs`, `fprintf`, `perror`, `MessageBoxA/W`, `OutputDebugStringA/W`, and `operator<<` on `cout`, `cerr`, `wcout` | The text. `printf` places such as `%s` stay as they are |
| `Failure` | `exit`, `_exit`, `ExitProcess`, `abort`, `TerminateProcess` | As for .NET, with the exit code when it is a fixed number |
| `Step` | `main`, `wmain`, `WinMain`, `wWinMain` | The calls to own and unknown functions and to `WindowsCalls`, in the order of the text |
| `Text` | Every other text in functions of origin `Own`, or in all copied ones when there are no debug names | The text, once for each function |

- Every fact is `Derivation`. The subject is the function, or `unnamed function`.
- One note for the whole specification: `The pseudocode was made from the program by a tool, and it can be wrong.` It is not repeated for each fact.
- Limitations: a fact in a function that is `partial`, or whose pseudocode warns of `Could not recover jumptable`, `Bad instruction`, `Control flow encountered bad instruction data`, `Removing unreachable block` or `Unknown calling convention`, has `The engine did not get all of this function, so what stands around it can be missing.` A `Step` always has `This is the order of the text. Loops and jumps can change it.`
- Without one of the four entry functions, the note is `The function with which the program starts was not found. "called by" in the head of each file leads upwards.`
- `TextAt` is used for an argument that is only an address. Another number inside the address range is left out of a `SystemCall` beyond its known parameters, and is `(an address in the program)` within them.
- More than 500 `Text` facts: the first 500 in the order of the files, and a note with the number of the others.

- [ ] **Step 1:** Failing tests, one for each row and each limitation, among them
  - `System_call_names_its_parameters`: value exactly `CreateFileA(lpFileName = "\\.\pipe\ValvePanel", dwDesiredAccess = 0xC0000000, dwShareMode = 0, lpSecurityAttributes = 0, dwCreationDisposition = 3, dwFlagsAndAttributes = 0, hTemplateFile = 0)`; casts such as `(HANDLE)0x0` are left out.
  - `Return_address_is_no_argument`: `WaitNamedPipeA("\\\\.\\pipe\\ValvePanel",5000,0x4117e0)` with the range 0x400000 to 0x41F000 has two parameters.
  - `Unknown_arguments_are_said_to_be_unknown`, `Text_behind_an_address_is_given`
  - `Call_inside_a_text_or_comment_is_none`: `printf("CreateFileA(x)")` gives one `Message` and no `SystemCall`.
  - `Harmless_warning_gives_no_limitation`: `replaced with injection`.
  - `Generated_names_are_not_in_subject_or_value`: also in `Step`, where such a call is `unnamed function`.
  - `Own_function_with_the_name_of_a_Windows_function_is_no_system_call`: a copied function `send` of origin `Own`.
  - `Hidden_value_gives_no_fact`
- [ ] **Step 2:** Run the test project. Expected: FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run it. Expected: PASS.
- [ ] **Step 5:** Commit `feat(spec): read facts from pseudocode`.

### Task 5: A new build

**Files:** Create `NativeChanges.cs`, `tests/Prybar.Specification.Tests/NativeBuildTests.cs`. Modify `FactsRun.cs`, `CodeChanges.cs`.

**Interfaces, produces:** `internal static CodeChanges NativeChanges.Between(AppSpec spec, IReadOnlyList<EvidenceFile> earlier, IReadOnlyDictionary<string, string> texts, IReadOnlyList<EvidenceFile> now, IReadOnlyDictionary<string, string> nowTexts)`. `FactsRun` calls it for `pseudocode/`, so `EntryReviews`, `LastBuild` and the output work without a change.

- Compared are the tokens without the head. `FUN_`, `sub_`, `DAT_`, `LAB_`, `PTR_`, `switchD_` and `caseD_` names lose their address, and so does each number inside the address range of its build.
- Where the head gives the text behind such an address, the text takes the place of the address. So another message is a change, although only its address stands in the code.
- Functions with a real name are matched by name and signature. The others are matched by equal compared text. What is left on both sides cannot be matched: the old one is "changed", with the name `unnamed function at <old address>`.
- `Perhaps` holds entries on functions that call a changed function by the head line `calls`.
- When the engine is another one than before (head line `engine`), nothing is compared, and `IsNotCompared` is true.

- [ ] **Step 1:** Failing tests.
  - `Moved_addresses_alone_change_nothing`: all addresses are 0x1000 higher; `Any` is false, all ids of facts stay, and no entry is in `review`.
  - `One_changed_function_flags_only_its_entries`, with and without debug names
  - `Another_text_behind_an_address_is_a_change`
  - `Message_in_an_unnamed_function_keeps_its_id`
  - `Quote_of_an_agent_in_an_unnamed_function_is_found_at_its_new_place`
  - `Another_engine_is_not_compared_and_says_so`
  - `Caller_of_a_changed_function_is_only_a_hint`
- [ ] **Step 2:** Run the test project. Expected: FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run it. Expected: PASS, with `NewBuildTests` unchanged.
- [ ] **Step 5:** Commit `feat(spec): compare builds of native programs`.

### Task 6: Documents, agents and guide

**Files:** Modify `Documents/{DesignDocument,DocumentParts}.cs`, `SpecCommand.cs`, `NativePromptSection.cs`, `agents/{spec-writer,spec-critic,lead-investigator,native-analyzer}.md`, `docs/{user-guide,architecture}.md`, `README.md`, `AGENTS.md`, `src/Prybar.Specification/README.md`, the design document. Tests: `DocumentTests.cs`, `AgentFileTests.cs`, `tests/Prybar.Cli.Tests/SpecCommandTests.cs`.

Documents of a native program:

- No sentence about .NET, C# or ilspycmd. Overview: `<Program> is a <32|64>-bit Windows program. Its files do not say which compiler made it.` The section "Platform" lists its libraries that are not part of Windows, and says when they need an installed Visual C++ runtime.
- `design.md` has a section "What it uses of Windows" with the `SystemCall` facts, grouped by `SystemArea`.
- "Coverage" gives the number of functions that were copied, not copied as library code, stubs, and without pseudocode; the engine; whether a debug file was used; and that the code was made by a tool and is not the original.

`spec-writer.md` and `spec-critic.md` get a section "Programs in C and C++", and their table of files the row `spec/evidence/pseudocode/`. The section says:

| Trap | Rule |
|---|---|
| A number that lies inside `address range` at the end of a call | It is a return address and no argument. Never write it into a statement |
| `0xcccccccc`, `_RTC_...`, `__security_...` | Checks that the compiler added. No requirement |
| `goto`, `do ... while` with a changed condition | Follow both ways out of each branch before you say what happens first or last |
| `local_...`, `extraout_...`, `in_stack_...`, `unaff_...` | The engine lost track there. What rests on such a value is `inferred` or a question |
| Numbers such as `0xffffffff`, `0x5`, `0xc0000000` | Name a Windows constant only where Microsoft documents it for this very parameter or error, and give the number too |
| A message made of parts | Quote every part in one fact, in the order of the code. When a branch or loop stands between them and the order is not certain, ask; do not state it |
| The size of a buffer and the length that is sent or read | Say both, and what happens with more. A text that is shown from a buffer without a visible end is a sign of a slip: ask |
| The value that `main` returns | It is the exit code. Follow it to each place that sets it |
| A function that is library or partial | Say in the report which one matters and was not read |
| `observed` | Not possible for anything from pseudocode, also not for a message |

- The writer's "Order of Work" for these programs starts at `main`, or where there is none at the functions with `SystemCall` and `Message` facts, and follows `called by` upwards.
- `lead-investigator.md`: the path "Starting from one old program" also covers Windows programs in C and C++; it needs Ghidra or zword, and names the debug file as the best help that the owner can give.
- `NativePromptSection` lists functions of origin `Own` first and leaves out `Library` ones, with their number.
- In the design document, replace "Still open for the specification" with what this step does.

- [ ] **Step 1:** Failing tests.
  - `Design_of_a_native_program_does_not_speak_of_dotnet`: no `.NET`, `C#` or `ilspycmd` in the four documents.
  - `Design_lists_what_it_uses_of_Windows_by_area`
  - `Coverage_counts_functions_that_were_not_read`
  - `Agents_name_every_trap_of_pseudocode`: both files hold `address range`, `0xcccccccc`, `extraout_`, `functions.txt`.
  - `Example_for_native_programs_can_be_applied_and_checked`: a second, short draft in `spec-writer.md` about `ValvePanel`, run against `ValvePanelProject`.
  - `Prompt_puts_own_functions_first_and_counts_library_functions`
- [ ] **Step 2:** Run them. Expected: FAIL.
- [ ] **Step 3:** Implement. The guide's part "Programs in C and C++" shows the whole way: `--program`, `spec facts`, the agents, `spec questions`, `export spec`.
- [ ] **Step 4:** Run all 19 test projects, and `prybar` from the branch on a real 32-bit and a real 64-bit program up to `spec facts`. Expected: PASS and exit 0; the facts of `spec show --facts` are read by hand against the pseudocode, and none is wrong.
- [ ] **Step 5:** Commit `docs(spec): specifications for programs in C and C++`.

### Task 7: Trial

Nothing from it goes into this repository, a commit message or the pull request, except counts.

- [ ] **Step 1:** In a copy of the owner's program outside the repository, run the whole way twice, in two projects: with the debug file and without it. Old programs mostly have none.
- [ ] **Step 2:** For each project a new agent writes with `agents/spec-writer.md`, and another new one doubts with `agents/spec-critic.md`, at most three rounds. Neither is told that source exists.
- [ ] **Step 3:** One more agent, which wrote nothing, compares both specifications with the original source and counts wrong statements, missing behavior with the reason, and questions that the evidence answers. It reads only the program's own files, never third-party headers.
- [ ] **Step 4:** Zero wrong requirements in both is the condition for merging. A wrong one is followed to its cause: a fact, a rule of an agent, or the engine. Correct the cause, not the one sentence, and repeat that project with new agents.
- [ ] **Step 5:** Give the owner the documents of the run with the debug file, and the questions. Say what the run without it missed.

## Additions after the trial

The trial (Task 7) found no wrong requirement in three specifications. It showed the gaps below, which would appear with most old programs. Each rule must hold for any program: no name, text or number of a trial program goes into code, tests, instructions or documents.

### Task 8: Documents that say exactly what was read, and exit codes without a debug file

**Files:** `src/Prybar.Specification/Documents/*.cs`, `src/Prybar.Specification/PseudocodeCopies.cs`, `src/Prybar.Specification/Facts/PseudocodeFacts.cs`, `src/Prybar.Native/{PeImage,NativeProgramFiles}.cs`, their tests, `docs/user-guide.md` where it describes this.

- [ ] **Spaces.** An exported document gives every text of an entry with the same spaces as `spec.json`, also several in a row, at the start and at the end of a text between quotation marks or in code marks. Markdown shows one space where several stand in running text, so a quoted text with several spaces in a row is written as code. Test: an entry with `"%03d  %s  %5.1f bar\n"` has exactly these characters in `prd.md`, `design.md`, `test-plan.md` and `questions.md`. Documents of .NET programs change only where spaces were lost before.
- [ ] **The start of the program.** The start function of the C library is recognized by name even without a debug file (`___tmainCRTStartup`, `__scrt_common_main_seh`, `_mainCRTStartup`, `_WinMainCRTStartup`, `entry` and their variants with other underscores or a `FID_conflict:` mark). It is copied although it is library code, with an origin line that says so, and the function that it calls as `main`, `wmain`, `WinMain` or `wWinMain` is named in the notes as the start of the program. Only a call that is certain counts: the only called function that is not library code and gets the arguments of a main function, or whose result goes to `exit` or is returned. Otherwise the note stays that the start was not found.
- [ ] **What the program returns.** When the start function hands the result of the main function to `exit`, but the main function has the type `void` in the pseudocode, a note says that the engine lost the value that the program returns, and names both places. No fact states an exit code that no line shows.
- [ ] **A stored value that nothing reads.** In a copied function, a local variable that gets the result of `GetLastError` or a number and is never read afterwards is named in the notes: the engine can have lost its use, for example as the value that the function returns.
- [ ] **Compiler and kind.** The Overview no longer says that the files do not name the compiler when an import does (`MSVCRnn.dll`, `MSVCRnnD.dll`, `MSVCPnn.dll`, `VCRUNTIMEnnn.dll`, `MFCnn.dll`, `BORLNDMM.DLL`): it names the library and what follows from it, marked as a conclusion. Without such an import: "Which compiler made it was not looked for." The field Subsystem of the PE header gives a fact: console program or program with windows.
- [ ] **Errors and exit codes.** Those in functions not known to be the program's own stand apart from the others, under a sentence that says so. `prd.md` names in Coverage what `design.md` names as not read.

### Task 9: Code and values that the engine lost

**Files:** `src/Prybar.Native/Ghidra/PrybarGhidraExport.java` (raise `SCRIPT_VERSION`), its reader and tests, `src/Prybar.Specification/PseudocodeCopies.cs`, `Facts/`.

- [ ] **Functions that are only handed over.** Where the address of code in an executable block is stored or handed over as an argument and no function begins there, the script makes a function in its own temporary project and exports it like any other. Never inside of another function, and only where valid instructions stand. `called by` names the function that hands it over, as "handed over by".
- [ ] **Short texts.** For an address in read-only data that a copied function uses (`DAT_…`) and that holds 1 to 3 printable characters and a zero, one byte or two bytes per character, the copy has a comment with the text at the end of the line, in the form of the existing comments. Line numbers and facts of the other lines do not change.
- [ ] **Values of a formatted text.** When calls hand a function a text with `%` places, the function has the calling convention of C (the caller cleans the stack), and it reads its arguments through the address of its last named one, the script marks it as having a variable number of arguments before the pseudocode is made, so that the values stand in the calls. Prove with compiled test programs (32 and 64 bits, optimized and not) that no value appears that the source does not hand over. When this cannot be certain, leave this point out and say so in the report.
- [ ] **Calls through a stub.** `called by` of a function also names callers that reach it through a stub that only jumps.

### Task 10: Menus, dialogs, shortcut keys and texts of a program with windows

**Files:** create `src/Prybar.Native/PeResources.cs`; `src/Prybar.Specification/Facts/`, `Documents/`, `docs/user-guide.md`, their tests.

- [ ] Read from the resources of the program and of its own libraries: menus (text, number, position under which menu, disabled, checked), dialogs (title, controls with kind, text and number, order), shortcut keys (key, Ctrl, Alt, Shift, number) and string tables (number, text). Both menu formats and both dialog formats. All languages, with the language named when there are several.
- [ ] A copy in `spec/evidence/resources/<program>/{menus,dialogs,shortcuts,texts}.txt`, one item per line, after redaction, so that facts can quote it. Facts of the kinds that exist: a text of a menu, dialog or string table is `text`; a menu command and a shortcut name their number, so that it can be found in the window procedure.
- [ ] A program without resources, with damaged ones (offsets outside of the file, loops in the tree, sizes that do not fit), and with very many: no crash, no endless loop, a limit with a note, never a silent loss.
- [ ] What is in the resources and is not read (pictures, icons, own data) is named with its number in the notes.

### Task 11: What the agents learn from the trial

**Files:** `agents/spec-writer.md`, `agents/spec-critic.md`, `agents/lead-investigator.md`, `tests/Prybar.Specification.Tests/AgentFileTests.cs`, `docs/user-guide.md`.

- [ ] Writer: a kept error or exit code is followed to every end, also the ones without an error. Bytes per character of text that is sent or received; ask when the other side is not known. Settings: missing, empty, not a number, outside of the limits, for each function that reads them. When each lasting store is written and what happens when that fails, also when Windows ends the program. Whole numbers: where it is cut in the middle of a rule. A helper's effect counts for all its callers. What is read and not used. An exported function of an own library is an interface: results, values that the program never hands over, and the question who else uses it. A list with a gap says so in the requirement itself. Two values of the same kind treated differently are a sign of a defect. The meaning of a number of a message or constant of Windows is `inferred`.
- [ ] Writer: a text in a buffer without an end is `looksLikeDefect`; `unknown` functions without facts and an own function without visible behavior go into the report, not into entries; a way through library code does not count, also when no function is `own`; a test covers what one run shows, and `spec check` warns above its limit (name the number); expected output line by line in `then` too; the other side of a connection: how long it stays and how it ends; a test whose result rests on values of the program need not name a question about the shop's own values; a whole draft sent again needs the real ids; `export spec` is in the list of commands.
- [ ] Critic: the same points as questions to the specification; reads the exported documents too, at least every text between quotation marks; obvious run-time code may be named as ranges of addresses; the start through `entry`; reports and drafts of other rounds are not read, except its own; kinds for a wrong title and for a question that leaves out a case; an error number that Microsoft does not document for the case is `inferred`.
- [ ] Both files stay free of contradictions: read them once as a whole, for a program with and without functions that are `own`.

### Task 12: The trial again

- [ ] New agents write, doubt and compare for the program without a debug file and for the invented program, with the tool and the instructions of Task 11. Zero wrong requirements in both. Compare the numbers with the first trial; name what got worse.
