using FluentAssertions;
using Prybar.Export.Generators;

namespace Prybar.Export.Tests.Generators;

public sealed class WindowsCallsTests
{
    [Theory]
    [InlineData("CreateFile")]
    [InlineData("CreateFileA")]
    [InlineData("CreateFileW")]
    public void A_function_is_known_with_and_without_the_kind_of_its_texts(string name)
    {
        var call = WindowsCalls.Find(name)!;

        call.Area.Should().Be(SystemArea.File);
        call.Parameters.Should().Equal("lpFileName", "dwDesiredAccess", "dwShareMode", "lpSecurityAttributes", "dwCreationDisposition", "dwFlagsAndAttributes", "hTemplateFile");
    }

    [Fact]
    public void The_longer_form_has_parameters_of_its_own()
    {
        WindowsCalls.Find("RegOpenKeyA")!.Parameters.Should().Equal("hKey", "lpSubKey", "phkResult");
        WindowsCalls.Find("RegOpenKeyExA")!.Parameters.Should().Equal("hKey", "lpSubKey", "ulOptions", "samDesired", "phkResult");
        WindowsCalls.Find("CreateMutexExW")!.Parameters.Should().Equal("lpMutexAttributes", "lpName", "dwFlags", "dwDesiredAccess");
    }

    /// <summary>At the wrong place, the password would stay in the evidence.</summary>
    [Theory]
    [InlineData("LogonUser", 2)]
    [InlineData("LogonUserA", 2)]
    [InlineData("LogonUserW", 2)]
    [InlineData("CreateProcessWithLogonW", 2)]
    [InlineData("WinHttpSetCredentials", 4)]
    [InlineData("WNetAddConnectionA", 1)]
    [InlineData("WNetAddConnection2W", 1)]
    [InlineData("WNetAddConnection3", 2)]
    [InlineData("WNetAddConnection3A", 2)]
    [InlineData("WNetUseConnectionW", 2)]
    [InlineData("LogonUserExA", 2)]
    [InlineData("LogonUserExExW", 2)]
    [InlineData("ChangeServiceConfigW", 9)]
    [InlineData("NetJoinDomain", 4)]
    [InlineData("NetUnjoinDomain", 2)]
    [InlineData("NetRenameMachineInDomain", 3)]
    [InlineData("NetValidateName", 3)]
    [InlineData("NetGetJoinableOUs", 3)]
    [InlineData("PFXImportCertStore", 1)]
    [InlineData("PFXVerifyPassword", 1)]
    [InlineData("PFXExportCertStore", 2)]
    [InlineData("PFXExportCertStoreEx", 2)]
    [InlineData("CredPackAuthenticationBufferA", 2)]
    [InlineData("WTSConnectSessionA", 2)]
    [InlineData("ldap_simple_bind_s", 2)]
    [InlineData("ldap_simple_bindW", 2)]
    [InlineData("ldap_bind_sA", 2)]
    [InlineData("BCryptDeriveKeyPBKDF2", 1)]
    [InlineData("__imp_LogonUserA", 2)]
    [InlineData("_ldap_simple_bind_sA", 2)]
    public void The_place_of_the_password_is_known(string name, int place) => WindowsCalls.PasswordsOf(name).Should().Equal(place);

    [Fact]
    public void Both_passwords_of_a_change_are_known() => WindowsCalls.PasswordsOf("NetUserChangePassword").Should().Equal(2, 3);

    /// <summary>What engines and linkers write around the name of an imported function.</summary>
    [Theory]
    [InlineData("_CreateFileA")]
    [InlineData("_CreateFileA@28")]
    [InlineData("__imp_CreateFileA")]
    [InlineData("__imp__CreateFileA@28")]
    [InlineData("thunk_CreateFileA")]
    [InlineData("thunk_thunk_CreateFileA")]
    [InlineData("KERNEL32::CreateFileA")]
    [InlineData("KERNEL32.DLL::CreateFileA")]
    public void What_stands_around_the_name_of_an_imported_function_does_not_hide_it(string name)
    {
        WindowsCalls.Find(name).Should().NotBeNull().And.BeSameAs(WindowsCalls.Find("CreateFileA"));
        WindowsCalls.NameOf(name).Should().Be("CreateFileA");
    }

    [Theory]
    [InlineData("ReadFileA")] // It takes no text, so there is no such function
    [InlineData("createfilea")]
    [InlineData("Panel::CreateFileA")]
    [InlineData("PANEL::CreateFileA")]
    [InlineData("LogonUserExA")] // Only its password is known.
    [InlineData("_socket")]
    [InlineData("___wfopen")]
    [InlineData("")]
    public void Another_name_is_not_known(string name) => WindowsCalls.Find(name).Should().BeNull();

    /// <summary>The C library in a 32-bit program has one more, and Ghidra leaves one out.</summary>
    [Theory]
    [InlineData("_fopen", "fopen")]
    [InlineData("__wfopen", "_wfopen")]
    [InlineData("wfopen", "_wfopen")]
    [InlineData("_system", "system")]
    [InlineData("wsystem", "_wsystem")]
    [InlineData("_getenv", "getenv")]
    [InlineData("wgetenv", "_wgetenv")]
    public void A_function_of_the_C_library_is_known_with_one_underscore_more_or_less(string name, string known) =>
        WindowsCalls.Find(name).Should().NotBeNull().And.BeSameAs(WindowsCalls.Find(known));

    [Fact]
    public void Every_area_has_functions_and_every_function_has_parameters()
    {
        string[] names =
        [
            "ReadFile", "WriteFile", "DeleteFileA", "MoveFileW", "MoveFileExA", "CopyFileA", "CopyFileExW", "FindFirstFileA", "FindFirstFileExW", "GetFileAttributesA", "GetFileAttributesExW", "fopen", "_wfopen",
            "CreateNamedPipeA", "ConnectNamedPipe", "WaitNamedPipeW", "CallNamedPipeA", "SetNamedPipeHandleState", "TransactNamedPipe",
            "RegCreateKeyExA", "RegQueryValueExW", "RegSetValueExA", "RegSetKeyValueA", "RegDeleteValueW", "RegDeleteKeyExA",
            "socket", "connect", "bind", "listen", "send", "recv", "getaddrinfo", "GetAddrInfoW", "gethostbyname", "InternetOpenUrlA", "InternetConnectW", "HttpOpenRequestA", "WinHttpConnect", "WinHttpOpenRequest",
            "CreateProcessA", "ShellExecuteW", "ShellExecuteExA", "WinExec", "system", "CreateServiceA", "OpenServiceW", "StartServiceCtrlDispatcherA",
            "GetPrivateProfileStringA", "GetPrivateProfileIntW", "WritePrivateProfileStringA", "getenv", "GetEnvironmentVariableA", "DeviceIoControl", "SetCommState",
            "SQLConnect", "SQLDriverConnectW", "SQLExecDirectA", "SQLPrepare", "LoadLibraryA", "LoadLibraryExW", "GetProcAddress",
            "CreateMutexA", "CreateEventW", "CreateEventExA", "Sleep", "SleepEx", "WaitForSingleObject", "WaitForSingleObjectEx", "CreateFileMappingA", "MapViewOfFile", "MapViewOfFileEx",
        ];

        names.Where(n => WindowsCalls.Find(n) is not { Parameters.Length: > 0 }).Should().BeEmpty();
        names.Select(n => WindowsCalls.Find(n)!.Area).Distinct().Should().BeEquivalentTo(Enum.GetValues<SystemArea>());
    }
}
