namespace Prybar.Native.Tests.Ghidra;

/// <summary>
/// Stands in for Ghidra's analyzeHeadless: records its arguments, then writes an export with one function or fails
/// and waits for a key press, as the real launcher does on Windows.
/// </summary>
internal sealed class FakeGhidra : IDisposable
{
    private const string Error = "ERROR Abort due to Headless analyzer error: the project folder is not permitted (HeadlessAnalyzer)";

    private const string Export = """{"scriptVersion":"8","program":{"pdbLoaded":LOADED},"functionCount":1,"functions":[FUNCTION]}""";

    /// <param name="succeeds">Whether it writes an export.</param>
    /// <param name="loadsDebugFile">What the export says about the debug file.</param>
    /// <param name="withDebugFile">What it does when a debug file lies beside the program: "fail", "time out", "hang", or null for the same as without one.</param>
    /// <param name="timesOut">Whether its analysis always reaches the time limit.</param>
    /// <param name="error">What it says when it fails.</param>
    /// <param name="findsFunction">Whether the export has a function.</param>
    public FakeGhidra(bool succeeds, bool loadsDebugFile = false, string? withDebugFile = null, bool timesOut = false, string error = Error, bool findsFunction = true)
    {
        const string timedOut = "ERROR REPORT: Analysis timed out at 600 seconds. Processing not completed for file: program.bin (HeadlessAnalyzer)";
        var export = Export.Replace("LOADED", loadsDebugFile ? "true" : "false", StringComparison.Ordinal)
            .Replace("FUNCTION]", findsFunction ? """{"name":"FUN_1","entry":"0x1000"}]""" : "]", StringComparison.Ordinal);
        Root = Directory.CreateTempSubdirectory("prybar-fake-ghidra-").FullName;
        Launcher = Path.Combine(Root, OperatingSystem.IsWindows() ? "analyzeHeadless.bat" : "analyzeHeadless");
        var script = OperatingSystem.IsWindows()
            ? $"""
              @echo off
              :next
              if "%~1"=="" goto done
              >>"%~dp0args.txt" echo %~1
              if "%~1"=="PrybarGhidraExport.java" set "OUT=%~2"
              if "%~1"=="-import" dir /b "%~dp2">"%~dp0files.txt"
              if "%~1"=="-import" if exist "%~dp2*.pdb" set PDB=1
              shift /1
              goto next
              :done
              >>"%~dp0runs.txt" echo run
              {(withDebugFile switch
              {
                  "fail" => $"if defined PDB echo {Error}\nif defined PDB exit /b 1",
                  "time out" => $"if defined PDB echo {timedOut}",
                  "hang" => "if defined PDB ping -n 60 127.0.0.1 >nul",
                  _ => string.Empty,
              })}
              {(timesOut ? $"echo {timedOut}" : string.Empty)}
              {(succeeds
                  ? $"echo {export}>\"%OUT%\"\nexit /b 0"
                  : $"echo {error}\npause\nexit /b 1")}
              """
            : $"""
              #!/bin/sh
              printf '%s\n' "$@" > "$(dirname "$0")/args.txt"
              while [ $# -gt 0 ]; do
                [ "$1" = PrybarGhidraExport.java ] && out="$2"
                [ "$1" = -import ] && ls "$(dirname "$2")" > "$(dirname "$0")/files.txt"
                shift
              done
              echo run >> "$(dirname "$0")/runs.txt"
              grep -q 'pdb$' "$(dirname "$0")/files.txt" && {(withDebugFile switch
              {
                  "fail" => $"{{ echo '{Error}'; exit 1; }}",
                  "time out" => $"echo '{timedOut}'",
                  "hang" => "sleep 60",
                  _ => "true",
              })}
              {(timesOut ? $"echo '{timedOut}'" : string.Empty)}
              {(succeeds
                  ? $"echo '{export}' > \"$out\"; exit 0"
                  : $"echo \"{error}\"; read -r key; exit 1")}
              """;
        File.WriteAllText(Launcher, OperatingSystem.IsWindows() ? script.ReplaceLineEndings("\r\n") : script.ReplaceLineEndings("\n"));
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(Launcher, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    public string Root { get; }

    public string Launcher { get; }

    public string[] Arguments() => LinesOf("args.txt");

    public bool WasStarted => File.Exists(Path.Combine(Root, "args.txt"));

    public int Runs => File.Exists(Path.Combine(Root, "runs.txt")) ? LinesOf("runs.txt").Length : 0;

    /// <summary>Waits until the script says that it runs, or until <paramref name="ct"/> is cancelled, which is no error here.</summary>
    public async Task FirstRunAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && !HasRun())
            await Task.Delay(20, CancellationToken.None);

        bool HasRun()
        {
            try
            {
                return Runs > 0;
            }
            catch (IOException)
            {
                return false; // Another program has the file for itself at this moment, so it is not known yet.
            }
        }
    }

    /// <summary>The script can be writing the file. File.ReadAllLines fails then, and while it reads, the script could not write.</summary>
    private string[] LinesOf(string file)
    {
        using var stream = new FileStream(Path.Combine(Root, file), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        var lines = new List<string>();
        while (reader.ReadLine() is { } line)
            lines.Add(line);
        return [.. lines];
    }

    /// <summary>What lay in the folder of the program while the launcher ran.</summary>
    public string[] FilesBesideProgram() => LinesOf("files.txt");

    public string AddProgram(string name)
    {
        var path = Path.Combine(Root, name);
        File.WriteAllBytes(path, [0x4D, 0x5A]);
        return path;
    }

    public void Dispose() => Directory.Delete(Root, recursive: true);
}
