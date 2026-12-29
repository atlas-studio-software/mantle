using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Files;

/// <summary>
/// Starts the app under test as an ordinary user's process (medium integrity, no administrator group), the way the shell
/// runs at sign-in. A build runner is elevated, and Windows gives an elevated WinUI 3 window no drag and drop at all, so a
/// drop there would say nothing about the app.
/// </summary>
internal static class FilesPlainStart
{
    /// <summary><see cref="BarApp.Launch"/>, plain: same arguments, same wait for the bar.</summary>
    public static BarApp Bar(string profile, string theme, string sandbox)
    {
        Host.Guard();
        string ud = Path.Combine(Path.GetTempPath(), "mantle-native-uitest-" + profile);
        Directory.CreateDirectory(ud);
        var psi = new ProcessStartInfo(Host.ExePath) { UseShellExecute = false };
        foreach (var a in new[] { "--test", $"--profile-name={profile}", $"--user-data={ud}", $"--theme={theme}" }) psi.ArgumentList.Add(a);
        psi.Environment["MANTLE_TEST_VISIBLE"] = "1";
        psi.Environment["MANTLE_FILES_SANDBOX"] = sandbox;
        var make = typeof(BarApp).GetConstructor(BindingFlags.NonPublic | BindingFlags.Instance, new[] { typeof(Process), typeof(string) })!;
        long before = BarApp.LogLength(profile);
        var app = (BarApp)make.Invoke(new object[] { Host.Track(Start(psi)), profile });
        try { app.WaitWindow(30000); Host.Started(() => BarApp.LogSince(profile, before)); }
        catch { app.Dispose(); throw; }
        return app;
    }

    public static Process Start(ProcessStartInfo psi)
    {
        if (!Environment.IsPrivilegedProcess) return Process.Start(psi)!;
        IntPtr level = IntPtr.Zero, token = IntPtr.Zero, sid = IntPtr.Zero, env = IntPtr.Zero;
        try
        {
            Ok(SaferCreateLevel(2, 0x20000, 1, out level, IntPtr.Zero), "SaferCreateLevel");                    // the user, as a normal user
            Ok(SaferComputeTokenFromLevel(level, IntPtr.Zero, out token, 0, IntPtr.Zero), "SaferComputeTokenFromLevel");
            Ok(ConvertStringSidToSidW("S-1-16-8192", out sid), "ConvertStringSidToSid");                          // medium integrity
            var label = new Label { Sid = sid, Attributes = 0x20 };
            Ok(SetTokenInformation(token, 25, in label, Marshal.SizeOf<Label>() + GetLengthSid(sid)), "SetTokenInformation");
            var block = new StringBuilder();
            foreach (var kv in psi.Environment.OrderBy(x => x.Key, StringComparer.OrdinalIgnoreCase)) block.Append(kv.Key).Append('=').Append(kv.Value).Append('\0');
            env = Marshal.StringToHGlobalUni(block.Append('\0').ToString());
            var line = new StringBuilder("\"" + psi.FileName + "\"");
            foreach (string a in psi.ArgumentList) line.Append(" \"").Append(a).Append('"');                       // none of them has a quote in it
            var si = new Startup { cb = Marshal.SizeOf<Startup>(), lpDesktop = "winsta0\\default" };
            Ok(CreateProcessAsUserW(token, null, line, IntPtr.Zero, IntPtr.Zero, false, 0x400, env, null, ref si, out var pi), "CreateProcessAsUser");
            var p = Process.GetProcessById(pi.dwProcessId);
            _ = p.SafeHandle;                                                   // held, so its exit code can still be read later
            CloseHandle(pi.hThread); CloseHandle(pi.hProcess);
            Console.WriteLine($"started without administrator rights: pid {p.Id}");
            return p;
        }
        finally
        {
            if (level != IntPtr.Zero) SaferCloseLevel(level);
            if (token != IntPtr.Zero) CloseHandle(token);
            if (sid != IntPtr.Zero) LocalFree(sid);
            if (env != IntPtr.Zero) Marshal.FreeHGlobal(env);
        }
    }

    /// Whether Windows says this process holds administrator rights: the same question the app asks about itself. A "normal
    /// user" token made from an administrator's still says yes on a runner where UAC is off.
    public static bool Elevated(Process p)
    {
        if (!OpenProcessToken(p.Handle, 0x8, out var token)) throw new AssertFailedException("the app's rights could not be read: OpenProcessToken: " + new Win32Exception(Marshal.GetLastWin32Error()).Message);
        try
        {
            if (!GetTokenInformation(token, 20, out int on, 4, out _)) throw new AssertFailedException("the app's rights could not be read: GetTokenInformation: " + new Win32Exception(Marshal.GetLastWin32Error()).Message);
            return on != 0;
        }
        finally { CloseHandle(token); }
    }

    static void Ok(bool ok, string what)
    {
        if (!ok) throw new AssertFailedException($"the app could not be started without administrator rights: {what}: {new Win32Exception(Marshal.GetLastWin32Error()).Message}");
    }

    [StructLayout(LayoutKind.Sequential)] struct Label { public IntPtr Sid; public int Attributes; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct Startup
    {
        public int cb; public string? lpReserved, lpDesktop, lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2; public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }
    [StructLayout(LayoutKind.Sequential)] struct Started { public IntPtr hProcess, hThread; public int dwProcessId, dwThreadId; }
    [DllImport("advapi32.dll", SetLastError = true)] static extern bool SaferCreateLevel(uint scope, uint level, uint open, out IntPtr handle, IntPtr reserved);
    [DllImport("advapi32.dll", SetLastError = true)] static extern bool SaferComputeTokenFromLevel(IntPtr level, IntPtr from, out IntPtr token, uint flags, IntPtr reserved);
    [DllImport("advapi32.dll")] static extern bool SaferCloseLevel(IntPtr level);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool ConvertStringSidToSidW(string s, out IntPtr sid);
    [DllImport("advapi32.dll")] static extern int GetLengthSid(IntPtr sid);
    [DllImport("advapi32.dll", SetLastError = true)] static extern bool SetTokenInformation(IntPtr token, int what, in Label info, int length);
    [DllImport("advapi32.dll", SetLastError = true)] static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
    [DllImport("advapi32.dll", SetLastError = true)] static extern bool GetTokenInformation(IntPtr token, int what, out int value, int length, out int needed);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CreateProcessAsUserW(IntPtr token, string? app, StringBuilder line, IntPtr pa, IntPtr ta, bool inherit, uint flags, IntPtr env, string? dir, ref Startup si, out Started pi);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll")] static extern IntPtr LocalFree(IntPtr p);
}
