using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Mongdock.Native;

namespace Mongdock.Services;

/// <summary>
/// 원격(StarDesk)에서 Win 단축키가 안 넘어가므로 로컬에서 SendInput 으로 대신 보냄.
/// + 로고 메뉴(맥 Apple 메뉴 대응) 동작. 전원 동작은 UI 가 확인 카드를 띄운 뒤에만 호출할 것.
/// </summary>
public sealed class ShellActions : IShellActions
{
    public void OpenStartMenu() => KeyChord.Send("Win", User32.VK_LWIN);

    public void OpenSearch() => KeyChord.Send("Win+S", User32.VK_LWIN, User32.VK_S);

    public void OpenQuickSettings() => KeyChord.Send("Win+A", User32.VK_LWIN, User32.VK_A);

    /// <summary>Win11 은 Win+N(알림 센터). 윈도우 10 은 Win+N 이 없고 알림이 관리 센터(Win+A) 안에 있다.</summary>
    public void OpenNotificationCenter()
    {
        if (Environment.OSVersion.Version.Build < 22000) KeyChord.Send("Win+A", User32.VK_LWIN, User32.VK_A);
        else KeyChord.Send("Win+N", User32.VK_LWIN, User32.VK_N);
    }

    public void OpenTaskView() => KeyChord.Send("Win+Tab", User32.VK_LWIN, User32.VK_TAB);

    public void ShowDesktop() => KeyChord.Send("Win+D", User32.VK_LWIN, User32.VK_D);

    public void OpenAbout() => ShellOpen("ms-settings:about");

    public void OpenSettings() => ShellOpen("ms-settings:");

    public void OpenStore() => ShellOpen("ms-windows-store:");

    public void OpenTaskManager() => ShellOpen("taskmgr.exe");

    /// <summary>절전 (최대 절전 아님). SetSuspendState(hibernate=false, force=false, wakeupEventsDisabled=false).</summary>
    public void Sleep()
    {
        try
        {
            Log.Info("절전 요청");
            if (!PowerApi.SetSuspendState(false, false, false))
                Log.Error($"SetSuspendState 실패 err={Marshal.GetLastWin32Error()}");
        }
        catch (Exception ex) { Log.Error("절전 실패", ex); }
    }

    /// <summary>
    /// 다시 시작 — 업데이트가 기다리고 있어도 설치하지 않음 (사용자 12-22: 로고 메뉴에 「업데이트 후 …」와 따로 있는 줄).
    /// shutdown.exe 는 어떤 플래그로 끄는지 문서에 없어서 InitiateShutdown 을 SHUTDOWN_INSTALL_UPDATES 없이 직접 부름. 안 되면 예전처럼 shutdown.exe.
    /// </summary>
    public void Restart()
    {
        if (!Initiate(restart: true, installUpdates: false)) RunShutdown("/r /t 0", "다시 시작 (InitiateShutdown 실패 — shutdown.exe 로)");
    }

    /// <summary>시스템 종료 (완전 종료, 업데이트 설치 안 함). 안 되면 shutdown.exe.</summary>
    public void Shutdown()
    {
        if (!Initiate(restart: false, installUpdates: false)) RunShutdown("/s /t 0", "시스템 종료 (InitiateShutdown 실패 — shutdown.exe 로)");
    }

    /// <summary>업데이트를 설치하고 다시 시작 (시작 메뉴 「업데이트 후 다시 시작」과 같게). 안 되면 보통 다시 시작.</summary>
    public void RestartWithUpdates()
    {
        if (!Initiate(restart: true, installUpdates: true)) RunShutdown("/r /t 0", "다시 시작 (업데이트 설치 요청 실패 — 보통으로)");
    }

    /// <summary>업데이트를 설치하고 시스템 종료. 안 되면 보통 종료.</summary>
    public void ShutdownWithUpdates()
    {
        if (!Initiate(restart: false, installUpdates: true)) RunShutdown("/s /t 0", "시스템 종료 (업데이트 설치 요청 실패 — 보통으로)");
    }

    private const uint ERROR_SHUTDOWN_USERS_LOGGED_ON = 1191;
    private const uint SHUTDOWN_RESTART = 0x4, SHUTDOWN_POWEROFF = 0x8, SHUTDOWN_INSTALL_UPDATES = 0x40;
    private const uint SHTDN_REASON_MAJOR_OPERATINGSYSTEM = 0x00020000, SHTDN_REASON_MINOR_UPGRADE = 0x00000003, SHTDN_REASON_FLAG_PLANNED = 0x80000000;
    private const uint SHTDN_REASON_MAJOR_OTHER = 0x00000000, SHTDN_REASON_MINOR_OTHER = 0x00000000;

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint InitiateShutdownW(string? machine, string? message, uint gracePeriod, uint flags, uint reason);

    /// <summary>InitiateShutdown 플래그: 다시 시작/완전 종료(HYBRID 없음 = 빠른 시작 아님), 업데이트 설치는 「업데이트 후 …」 줄에서만. report-test --powermenu.</summary>
    internal static uint ShutdownFlags(bool restart, bool installUpdates) =>
        (restart ? SHUTDOWN_RESTART : SHUTDOWN_POWEROFF) | (installUpdates ? SHUTDOWN_INSTALL_UPDATES : 0);

    /// <summary>InitiateShutdown (관리자 권한 필요 없음, 종료 권한만 켬). 성공하면 true.</summary>
    private static bool Initiate(bool restart, bool installUpdates)
    {
        string what = (restart, installUpdates) switch
        {
            (true, true) => "업데이트 후 다시 시작",
            (false, true) => "업데이트 후 시스템 종료",
            (true, false) => "다시 시작",
            _ => "시스템 종료",
        };
        try
        {
            Log.Info($"{what} 요청");
            if (!EnableShutdownPrivilege()) Log.Warn("종료 권한 켜기 실패 — 그래도 시도");
            uint reason = installUpdates
                ? SHTDN_REASON_MAJOR_OPERATINGSYSTEM | SHTDN_REASON_MINOR_UPGRADE | SHTDN_REASON_FLAG_PLANNED
                : SHTDN_REASON_MAJOR_OTHER | SHTDN_REASON_MINOR_OTHER | SHTDN_REASON_FLAG_PLANNED;
            uint err = InitiateShutdownW(null, null, 0, ShutdownFlags(restart, installUpdates), reason);
            if (err == 0) return true;
            Log.Warn($"{what}: InitiateShutdown 실패 {err}");
            // 다른 사용자가 로그인해 있음(1191): shutdown.exe 도 같은 이유로 실패하고, 보통 줄이 업데이트를 설치할 수도 있으니 넘기지 않음 (리뷰 12-22)
            if (err == ERROR_SHUTDOWN_USERS_LOGGED_ON) return true;
            return false;
        }
        catch (Exception ex)
        {
            Log.Error($"{what} 실패", ex);
            return false;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Luid { public uint Low; public int High; }

    [StructLayout(LayoutKind.Sequential)]
    private struct TokenPrivileges { public uint Count; public Luid Luid; public uint Attributes; }

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool LookupPrivilegeValueW(string? system, string name, out Luid luid);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool AdjustTokenPrivileges(IntPtr token, bool disableAll, ref TokenPrivileges newState, uint length, IntPtr previous, IntPtr returnLength);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    private static bool EnableShutdownPrivilege()
    {
        const uint TOKEN_ADJUST_PRIVILEGES = 0x20, TOKEN_QUERY = 0x8, SE_PRIVILEGE_ENABLED = 0x2;
        if (!OpenProcessToken(Process.GetCurrentProcess().Handle, TOKEN_ADJUST_PRIVILEGES | TOKEN_QUERY, out var token)) return false;
        try
        {
            if (!LookupPrivilegeValueW(null, "SeShutdownPrivilege", out var luid)) return false;
            var tp = new TokenPrivileges { Count = 1, Luid = luid, Attributes = SE_PRIVILEGE_ENABLED };
            return AdjustTokenPrivileges(token, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero) && Marshal.GetLastWin32Error() == 0;
        }
        finally { CloseHandle(token); }
    }

    public void LockScreen()
    {
        try
        {
            if (!PowerApi.LockWorkStation()) Log.Error($"LockWorkStation 실패 err={Marshal.GetLastWin32Error()}");
        }
        catch (Exception ex) { Log.Error("화면 잠금 실패", ex); }
    }

    public void SignOut()
    {
        try
        {
            Log.Info("로그아웃 요청");
            if (!PowerApi.ExitWindowsEx(PowerApi.EWX_LOGOFF, PowerApi.SHTDN_REASON_FLAG_PLANNED))
                Log.Error($"ExitWindowsEx(LOGOFF) 실패 err={Marshal.GetLastWin32Error()}");
        }
        catch (Exception ex) { Log.Error("로그아웃 실패", ex); }
    }

    private static void RunShutdown(string args, string what)
    {
        try
        {
            Log.Info($"{what} 요청 (shutdown {args})");
            string exe = Path.Combine(Environment.SystemDirectory, "shutdown.exe");
            Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true })?.Dispose();
        }
        catch (Exception ex) { Log.Error($"{what} 실패", ex); }
    }

    private static void ShellOpen(string target)
    {
        try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true })?.Dispose(); }
        catch (Exception ex) { Log.Error($"열기 실패: {target}", ex); }
    }
}
