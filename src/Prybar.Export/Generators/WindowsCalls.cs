using System.Globalization;
using System.Text.RegularExpressions;

namespace Prybar.Export.Generators;

/// <summary>What a function of Windows works with.</summary>
internal enum SystemArea
{
    File,
    Pipe,
    Registry,
    Network,
    Process,
    Service,
    Settings,
    Device,
    Database,
    Library,
    Synchronization,
    Memory,
}

/// <param name="Area">What it works with.</param>
/// <param name="Parameters">The names of its parameters, in their order.</param>
internal sealed record WindowsCall(SystemArea Area, string[] Parameters);

/// <summary>
/// Functions of Windows, of its C library and of ODBC that say what a program works with and where it hands over a
/// password, with the names of their parameters as Microsoft's documentation had them on 2026-12-26.
/// </summary>
internal static partial class WindowsCalls
{
    // Windows:   https://learn.microsoft.com/windows/win32/api/<header>/nf-<header>-<name>
    // C library: https://learn.microsoft.com/cpp/c-runtime-library/reference/<name>
    // ODBC:      https://learn.microsoft.com/sql/odbc/reference/syntax/<name>-function
    private static readonly Dictionary<string, WindowsCall> Calls = Create();

    /// <summary>
    /// The functions of the C library. A 32-bit program that holds the library has them with one more underscore, and Ghidra
    /// leaves one out. Functions of Windows are imported, so their names are exact.
    /// </summary>
    private static readonly HashSet<string> InCLibrary = ["fopen", "_wfopen", "system", "_wsystem", "getenv", "_wgetenv"];

    /// <summary>
    /// For each function that takes a password in the clear, the places of the arguments for it. Those that are not in
    /// <see cref="Calls"/> say nothing else about the program, so only their passwords are of interest. What a function
    /// takes in a structure is not found.
    /// </summary>
    private static readonly Dictionary<string, int[]> Passwords = CreatePasswords();

    /// <summary>
    /// INTERNET_OPTION_PASSWORD and INTERNET_OPTION_PROXY_PASSWORD, and the same of WinHTTP: with these numbers as the second
    /// argument, the third one is a password. The options for user names are 28 and 43, and 0x1000 and 0x1002.
    /// </summary>
    private static readonly Dictionary<string, ulong[]> PasswordOptions = new(StringComparer.Ordinal)
    {
        ["InternetSetOption"] = [29, 44], ["InternetSetOptionA"] = [29, 44], ["InternetSetOptionW"] = [29, 44],
        ["InternetSetOptionEx"] = [29, 44], ["InternetSetOptionExA"] = [29, 44], ["InternetSetOptionExW"] = [29, 44],
        ["WinHttpSetOption"] = [0x1001, 0x1003],
    };

    /// <summary>
    /// Programs make a key from a password with it, but they also hash other texts. So its text is hidden where it stands, and
    /// is no password at another place.
    /// </summary>
    private const string Hashes = "CryptHashData";

    /// <summary>Where a function that stores a value in the registry takes its name and its data. The name that is nearer to the data comes first.</summary>
    private static readonly Dictionary<string, (int[] Names, int Data)> Stores = new(StringComparer.Ordinal)
    {
        ["RegSetValue"] = ([1], 3), ["RegSetValueA"] = ([1], 3), ["RegSetValueW"] = ([1], 3),
        ["RegSetValueEx"] = ([1], 4), ["RegSetValueExA"] = ([1], 4), ["RegSetValueExW"] = ([1], 4),
        ["RegSetKeyValue"] = ([2, 1], 4), ["RegSetKeyValueA"] = ([2, 1], 4), ["RegSetKeyValueW"] = ([2, 1], 4),
        ["SHSetValue"] = ([2, 1], 4), ["SHSetValueA"] = ([2, 1], 4), ["SHSetValueW"] = ([2, 1], 4), // shlwapi
    };

    private static readonly HashSet<string> Known = [.. Calls.Keys, .. Passwords.Keys, .. PasswordOptions.Keys, .. Stores.Keys, Hashes];

    /// <summary>The libraries of these functions, which Ghidra can write before the name.</summary>
    private static readonly HashSet<string> Libraries = new(["KERNEL32", "KERNELBASE", "ADVAPI32", "USER32", "SHELL32", "SHLWAPI", "WININET", "WINHTTP", "WS2_32", "WSOCK32", "MPR", "ODBC32", "NETAPI32", "CRYPT32", "BCRYPT", "CREDUI", "WTSAPI32", "WLDAP32"], StringComparer.OrdinalIgnoreCase);

    /// <summary>The names of the functions that take a password.</summary>
    public static IReadOnlyCollection<string> TakePasswords { get; } = [.. Passwords.Keys, .. PasswordOptions.Keys, Hashes];

    /// <summary>The places of the arguments of a function that are passwords.</summary>
    /// <param name="name">The name as in the code.</param>
    /// <param name="argument">The code of the argument at a place. Without it, a function that takes a password only for some values of another argument has none.</param>
    public static IReadOnlyList<int> PasswordsOf(string name, Func<int, string>? argument = null)
    {
        name = NameOf(name);
        return PasswordOptions.TryGetValue(name, out var options) ? argument is not null && NumberOf(argument(1)) is { } option && options.Contains(option) ? [2] : []
            : name == Hashes ? [1] : Passwords.GetValueOrDefault(name, []);
    }

    /// <summary>Whether <see cref="PasswordsOf"/> has to know another argument.</summary>
    public static bool HasPasswordOption(string name) => PasswordOptions.ContainsKey(NameOf(name));

    /// <summary>Whether the text at the place of the password can also be something else.</summary>
    public static bool CanBeOther(string name) => NameOf(name) == Hashes;

    /// <summary>The places of the name and the data when the function stores a value in the registry.</summary>
    public static (IReadOnlyList<int> Names, int Data)? StoreOf(string name) => Stores.TryGetValue(NameOf(name), out var store) ? store : null;

    /// <summary>
    /// Null when it is not in the list. The name counts exactly as it is, with the capitals, but for what <see cref="NameOf"/>
    /// takes away and for an underscore in front of a function of the C library.
    /// </summary>
    public static WindowsCall? Find(string name)
    {
        if (Calls.TryGetValue(name, out var call))
            return call;
        var known = name.StartsWith('_') && InCLibrary.Contains(name[1..]) ? name[1..] : "_" + name;
        return InCLibrary.Contains(known) ? Calls[known] : Calls.GetValueOrDefault(NameOf(name));
    }

    /// <summary>
    /// The name of a function in the lists, without what engines and linkers write around the one of an import:
    /// <c>__imp__CreateFileA@28</c>, <c>thunk_CreateFileA</c> or <c>KERNEL32.DLL::CreateFileA</c>. Every other name stays as it is.
    /// </summary>
    public static string NameOf(string name)
    {
        if (Known.Contains(name))
            return name;
        var (rest, isImport) = (name, false);
        while (true)
        {
            if (Array.Find(Prefixes, p => rest.StartsWith(p, StringComparison.Ordinal)) is { } prefix)
                (rest, isImport) = (rest[prefix.Length..], true);
            else if (rest.IndexOf("::", StringComparison.Ordinal) is > 0 and var end && Libraries.Contains(rest[..end].EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ? rest[..(end - 4)] : rest[..end]))
                (rest, isImport) = (rest[(end + 2)..], true);
            else
                break;
        }
        if (Decoration().Match(rest) is { Success: true } decoration)
            (rest, isImport) = (rest[..decoration.Index], true);
        // A function of a program can have the name of one for the network with a "_". The others are too long for that.
        rest = rest.StartsWith('_') && (isImport || rest.Length > 8 && !InCLibrary.Contains(rest[1..])) ? rest.TrimStart('_') : rest;
        return Known.Contains(rest) ? rest : name;
    }

    private static readonly string[] Prefixes = ["thunk_", "__imp_", "_imp_"];

    /// <summary>The number of bytes of the arguments, which 32-bit programs have behind the name.</summary>
    [GeneratedRegex("@[0-9]{1,3}$", RegexOptions.CultureInvariant)]
    private static partial Regex Decoration();

    /// <summary>The number that an argument is, also behind a cast.</summary>
    private static ulong? NumberOf(string argument)
    {
        var digits = argument.AsSpan(argument.LastIndexOf(')') + 1).Trim().TrimEnd("uUlL");
        return digits.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            ? ulong.TryParse(digits[2..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var hex) ? hex : null
            : ulong.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : null;
    }

    private static Dictionary<string, int[]> CreatePasswords()
    {
        var passwords = Calls
            .Select(c => (c.Key, Places: Enumerable.Range(0, c.Value.Parameters.Length).Where(i => c.Value.Parameters[i] is var p && (p.Contains("Password", StringComparison.Ordinal) || p == "Authentication")).ToArray()))
            .Where(c => c.Places.Length > 0).ToDictionary(c => c.Key, c => c.Places, StringComparer.Ordinal);

        // winbase, secauthn, winsvc, winnetwk, wincred, wtsapi32
        WithTexts("LogonUserEx", 2);
        Add("LogonUserExExW", 2);
        WithTexts("ChangeServiceConfig", 9);
        WithTexts("WNetUseConnection", 2);
        WithTexts("CredPackAuthenticationBuffer", 2);
        WithTexts("WTSConnectSession", 2);

        // lmaccess, lmjoin
        Add("NetUserChangePassword", 2, 3);
        Add("NetJoinDomain", 4);
        Add("NetUnjoinDomain", 2);
        Add("NetRenameMachineInDomain", 3);
        Add("NetValidateName", 3);
        Add("NetGetJoinableOUs", 3);

        // wincrypt, bcrypt
        Add("PFXImportCertStore", 1);
        Add("PFXVerifyPassword", 1);
        Add("PFXExportCertStore", 2);
        Add("PFXExportCertStoreEx", 2);
        Add("BCryptDeriveKeyPBKDF2", 1);

        // winldap
        WithTexts("ldap_simple_bind", 2);
        WithTexts("ldap_simple_bind_s", 2);
        WithTexts("ldap_bind", 2);
        WithTexts("ldap_bind_s", 2);
        return passwords;

        void Add(string name, params int[] places) => passwords.Add(name, places);

        void WithTexts(string name, int place)
        {
            foreach (var kind in (string[])["", "A", "W"])
                Add(name + kind, place);
        }
    }

    private static Dictionary<string, WindowsCall> Create()
    {
        var calls = new Dictionary<string, WindowsCall>(StringComparer.Ordinal);

        // fileapi, winbase
        WithTexts(SystemArea.File, "CreateFile", "lpFileName dwDesiredAccess dwShareMode lpSecurityAttributes dwCreationDisposition dwFlagsAndAttributes hTemplateFile");
        Add(SystemArea.File, "ReadFile", "hFile lpBuffer nNumberOfBytesToRead lpNumberOfBytesRead lpOverlapped");
        Add(SystemArea.File, "ReadFileEx", "hFile lpBuffer nNumberOfBytesToRead lpOverlapped lpCompletionRoutine");
        Add(SystemArea.File, "WriteFile", "hFile lpBuffer nNumberOfBytesToWrite lpNumberOfBytesWritten lpOverlapped");
        Add(SystemArea.File, "WriteFileEx", "hFile lpBuffer nNumberOfBytesToWrite lpOverlapped lpCompletionRoutine");
        WithTexts(SystemArea.File, "DeleteFile", "lpFileName");
        WithTexts(SystemArea.File, "MoveFile", "lpExistingFileName lpNewFileName");
        WithTexts(SystemArea.File, "MoveFileEx", "lpExistingFileName lpNewFileName dwFlags");
        WithTexts(SystemArea.File, "CopyFile", "lpExistingFileName lpNewFileName bFailIfExists");
        WithTexts(SystemArea.File, "CopyFileEx", "lpExistingFileName lpNewFileName lpProgressRoutine lpData pbCancel dwCopyFlags");
        WithTexts(SystemArea.File, "FindFirstFile", "lpFileName lpFindFileData");
        WithTexts(SystemArea.File, "FindFirstFileEx", "lpFileName fInfoLevelId lpFindFileData fSearchOp lpSearchFilter dwAdditionalFlags");
        WithTexts(SystemArea.File, "GetFileAttributes", "lpFileName");
        WithTexts(SystemArea.File, "GetFileAttributesEx", "lpFileName fInfoLevelId lpFileInformation");
        Add(SystemArea.File, "fopen", "filename mode");
        Add(SystemArea.File, "_wfopen", "filename mode");

        // namedpipeapi, winbase
        WithTexts(SystemArea.Pipe, "CreateNamedPipe", "lpName dwOpenMode dwPipeMode nMaxInstances nOutBufferSize nInBufferSize nDefaultTimeOut lpSecurityAttributes");
        Add(SystemArea.Pipe, "ConnectNamedPipe", "hNamedPipe lpOverlapped");
        WithTexts(SystemArea.Pipe, "WaitNamedPipe", "lpNamedPipeName nTimeOut");
        WithTexts(SystemArea.Pipe, "CallNamedPipe", "lpNamedPipeName lpInBuffer nInBufferSize lpOutBuffer nOutBufferSize lpBytesRead nTimeOut");
        Add(SystemArea.Pipe, "SetNamedPipeHandleState", "hNamedPipe lpMode lpMaxCollectionCount lpCollectDataTimeout");
        Add(SystemArea.Pipe, "TransactNamedPipe", "hNamedPipe lpInBuffer nInBufferSize lpOutBuffer nOutBufferSize lpBytesRead lpOverlapped");

        // winreg
        WithTexts(SystemArea.Registry, "RegOpenKey", "hKey lpSubKey phkResult");
        WithTexts(SystemArea.Registry, "RegOpenKeyEx", "hKey lpSubKey ulOptions samDesired phkResult");
        WithTexts(SystemArea.Registry, "RegCreateKey", "hKey lpSubKey phkResult");
        WithTexts(SystemArea.Registry, "RegCreateKeyEx", "hKey lpSubKey Reserved lpClass dwOptions samDesired lpSecurityAttributes phkResult lpdwDisposition");
        WithTexts(SystemArea.Registry, "RegQueryValue", "hKey lpSubKey lpData lpcbData");
        WithTexts(SystemArea.Registry, "RegQueryValueEx", "hKey lpValueName lpReserved lpType lpData lpcbData");
        WithTexts(SystemArea.Registry, "RegSetValue", "hKey lpSubKey dwType lpData cbData");
        WithTexts(SystemArea.Registry, "RegSetValueEx", "hKey lpValueName Reserved dwType lpData cbData");
        WithTexts(SystemArea.Registry, "RegSetKeyValue", "hKey lpSubKey lpValueName dwType lpData cbData");
        WithTexts(SystemArea.Registry, "RegDeleteValue", "hKey lpValueName");
        WithTexts(SystemArea.Registry, "RegDeleteKey", "hKey lpSubKey");
        WithTexts(SystemArea.Registry, "RegDeleteKeyEx", "hKey lpSubKey samDesired Reserved");

        // winsock2, ws2tcpip, wininet, winhttp, winnetwk
        Add(SystemArea.Network, "socket", "af type protocol");
        Add(SystemArea.Network, "connect", "s name namelen");
        Add(SystemArea.Network, "bind", "s name namelen");
        Add(SystemArea.Network, "listen", "s backlog");
        Add(SystemArea.Network, "send", "s buf len flags");
        Add(SystemArea.Network, "recv", "s buf len flags");
        Add(SystemArea.Network, "getaddrinfo", "pNodeName pServiceName pHints ppResult");
        Add(SystemArea.Network, "GetAddrInfoW", "pNodeName pServiceName pHints ppResult");
        Add(SystemArea.Network, "GetAddrInfoExA", "pName pServiceName dwNameSpace lpNspId hints ppResult timeout lpOverlapped lpCompletionRoutine lpNameHandle");
        Add(SystemArea.Network, "GetAddrInfoExW", "pName pServiceName dwNameSpace lpNspId hints ppResult timeout lpOverlapped lpCompletionRoutine lpHandle");
        Add(SystemArea.Network, "gethostbyname", "name");
        WithTexts(SystemArea.Network, "InternetOpenUrl", "hInternet lpszUrl lpszHeaders dwHeadersLength dwFlags dwContext");
        WithTexts(SystemArea.Network, "InternetConnect", "hInternet lpszServerName nServerPort lpszUserName lpszPassword dwService dwFlags dwContext");
        WithTexts(SystemArea.Network, "HttpOpenRequest", "hConnect lpszVerb lpszObjectName lpszVersion lpszReferrer lplpszAcceptTypes dwFlags dwContext");
        Add(SystemArea.Network, "WinHttpConnect", "hSession pswzServerName nServerPort dwReserved");
        Add(SystemArea.Network, "WinHttpOpenRequest", "hConnect pwszVerb pwszObjectName pwszVersion pwszReferrer ppwszAcceptTypes dwFlags");
        Add(SystemArea.Network, "WinHttpSetCredentials", "hRequest AuthTargets AuthScheme pwszUserName pwszPassword pAuthParams");
        WithTexts(SystemArea.Network, "WNetAddConnection", "lpRemoteName lpPassword lpLocalName");
        WithTexts(SystemArea.Network, "WNetAddConnection2", "lpNetResource lpPassword lpUserName dwFlags");
        WithTexts(SystemArea.Network, "WNetAddConnection3", "hwndOwner lpNetResource lpPassword lpUserName dwFlags");

        // processthreadsapi, shellapi, winbase
        WithTexts(SystemArea.Process, "CreateProcess", "lpApplicationName lpCommandLine lpProcessAttributes lpThreadAttributes bInheritHandles dwCreationFlags lpEnvironment lpCurrentDirectory lpStartupInfo lpProcessInformation");
        Add(SystemArea.Process, "CreateProcessWithLogonW", "lpUsername lpDomain lpPassword dwLogonFlags lpApplicationName lpCommandLine dwCreationFlags lpEnvironment lpCurrentDirectory lpStartupInfo lpProcessInformation");
        WithTexts(SystemArea.Process, "LogonUser", "lpszUsername lpszDomain lpszPassword dwLogonType dwLogonProvider phToken");
        WithTexts(SystemArea.Process, "ShellExecute", "hwnd lpOperation lpFile lpParameters lpDirectory nShowCmd");
        WithTexts(SystemArea.Process, "ShellExecuteEx", "pExecInfo");
        Add(SystemArea.Process, "WinExec", "lpCmdLine uCmdShow");
        Add(SystemArea.Process, "system", "command");
        Add(SystemArea.Process, "_wsystem", "command");

        // winsvc
        WithTexts(SystemArea.Service, "CreateService", "hSCManager lpServiceName lpDisplayName dwDesiredAccess dwServiceType dwStartType dwErrorControl lpBinaryPathName lpLoadOrderGroup lpdwTagId lpDependencies lpServiceStartName lpPassword");
        WithTexts(SystemArea.Service, "OpenService", "hSCManager lpServiceName dwDesiredAccess");
        WithTexts(SystemArea.Service, "StartServiceCtrlDispatcher", "lpServiceStartTable");

        // winbase, processenv
        WithTexts(SystemArea.Settings, "GetPrivateProfileString", "lpAppName lpKeyName lpDefault lpReturnedString nSize lpFileName");
        WithTexts(SystemArea.Settings, "GetPrivateProfileInt", "lpAppName lpKeyName nDefault lpFileName");
        WithTexts(SystemArea.Settings, "WritePrivateProfileString", "lpAppName lpKeyName lpString lpFileName");
        WithTexts(SystemArea.Settings, "GetEnvironmentVariable", "lpName lpBuffer nSize");
        Add(SystemArea.Settings, "getenv", "varname");
        Add(SystemArea.Settings, "_wgetenv", "varname");

        // ioapiset, winbase
        Add(SystemArea.Device, "DeviceIoControl", "hDevice dwIoControlCode lpInBuffer nInBufferSize lpOutBuffer nOutBufferSize lpBytesReturned lpOverlapped");
        Add(SystemArea.Device, "SetCommState", "hFile lpDCB");

        // ODBC
        WithTexts(SystemArea.Database, "SQLConnect", "ConnectionHandle ServerName NameLength1 UserName NameLength2 Authentication NameLength3");
        WithTexts(SystemArea.Database, "SQLDriverConnect", "ConnectionHandle WindowHandle InConnectionString StringLength1 OutConnectionString BufferLength StringLength2Ptr DriverCompletion");
        WithTexts(SystemArea.Database, "SQLExecDirect", "StatementHandle StatementText TextLength");
        WithTexts(SystemArea.Database, "SQLPrepare", "StatementHandle StatementText TextLength");

        // libloaderapi
        WithTexts(SystemArea.Library, "LoadLibrary", "lpLibFileName");
        WithTexts(SystemArea.Library, "LoadLibraryEx", "lpLibFileName hFile dwFlags");
        Add(SystemArea.Library, "GetProcAddress", "hModule lpProcName");

        // synchapi
        WithTexts(SystemArea.Synchronization, "CreateMutex", "lpMutexAttributes bInitialOwner lpName");
        WithTexts(SystemArea.Synchronization, "CreateMutexEx", "lpMutexAttributes lpName dwFlags dwDesiredAccess");
        WithTexts(SystemArea.Synchronization, "CreateEvent", "lpEventAttributes bManualReset bInitialState lpName");
        WithTexts(SystemArea.Synchronization, "CreateEventEx", "lpEventAttributes lpName dwFlags dwDesiredAccess");
        Add(SystemArea.Synchronization, "Sleep", "dwMilliseconds");
        Add(SystemArea.Synchronization, "SleepEx", "dwMilliseconds bAlertable");
        Add(SystemArea.Synchronization, "WaitForSingleObject", "hHandle dwMilliseconds");
        Add(SystemArea.Synchronization, "WaitForSingleObjectEx", "hHandle dwMilliseconds bAlertable");

        // winbase, memoryapi
        WithTexts(SystemArea.Memory, "CreateFileMapping", "hFile lpFileMappingAttributes flProtect dwMaximumSizeHigh dwMaximumSizeLow lpName");
        Add(SystemArea.Memory, "MapViewOfFile", "hFileMappingObject dwDesiredAccess dwFileOffsetHigh dwFileOffsetLow dwNumberOfBytesToMap");
        Add(SystemArea.Memory, "MapViewOfFileEx", "hFileMappingObject dwDesiredAccess dwFileOffsetHigh dwFileOffsetLow dwNumberOfBytesToMap lpBaseAddress");
        return calls;

        void Add(SystemArea area, string name, string parameters) => calls.Add(name, new WindowsCall(area, parameters.Split(' ')));

        // One for ANSI and one for Unicode, and the name that stands in the source.
        void WithTexts(SystemArea area, string name, string parameters)
        {
            foreach (var kind in (string[])["", "A", "W"])
                Add(area, name + kind, parameters);
        }
    }
}
