using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;

namespace IrodoriTtsYwk.Launcher.Views;

/// <summary>
/// 窓の前後ろを Windows に頼む手だけ（<b>いつ頼むかは <see cref="Services.QuietLaunch"/></b>）。
/// </summary>
internal static class ForegroundWindows
{
    private const uint NoSize = 0x0001;
    private const uint NoMove = 0x0002;
    private const uint NoActivate = 0x0010;
    private const uint RootOwner = 3;
    private const int ExtendedStyle = -20;
    private const int TopMost = 0x0008;
    private static readonly IntPtr Bottom = new(1);

    /// <summary>
    /// 窓を、いま前に在る窓の<b>すぐ後ろ</b>へ置く（動かさない・動く窓にしない）。前に在る窓が無い・
    /// デスクトップやタスクバーの回・このアプリの窓が前の回は、何もしない。
    /// </summary>
    public static void SendBehind(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        var self = new WindowInteropHelper(window).Handle;
        var front = GetForegroundWindow();
        if (self == IntPtr.Zero || front == IntPtr.Zero || IsOurs(front) || IsShell(front))
        {
            return;
        }

        // 相手が小窓を出している最中なら、その持ち主の後ろ＝小窓と持ち主の間に割り込まない。
        var owner = GetAncestor(front, RootOwner);
        if (owner != IntPtr.Zero && IsWindowVisible(owner))
        {
            front = owner;
        }

        // 「常に手前」の窓のすぐ後ろへ置くと、こちらまで「常に手前」になる＝いちばん後ろへ置く。
        var after = (GetWindowLong(front, ExtendedStyle) & TopMost) != 0 ? Bottom : front;
        SetWindowPos(self, after, 0, 0, 0, 0, NoSize | NoMove | NoActivate);
    }

    /// <summary>画面のいちばん前に在るのが、このアプリの窓か。</summary>
    public static bool IsOursInFront() => IsOurs(GetForegroundWindow());

    private static bool IsOurs(IntPtr window)
    {
        if (window == IntPtr.Zero)
        {
            return false;
        }

        GetWindowThreadProcessId(window, out var process);
        return process == (uint)Environment.ProcessId;
    }

    private static bool IsShell(IntPtr window)
    {
        if (window == GetShellWindow())
        {
            return true;
        }

        var name = new StringBuilder(64);
        return GetClassName(window, name, name.Capacity) > 0
            && name.ToString() is "Progman" or "WorkerW" or "Shell_TrayWnd";
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr GetShellWindow();

    [DllImport("user32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr GetAncestor(IntPtr window, uint flags);

    [DllImport("user32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr window);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int GetWindowLong(IntPtr window, int index);

    [DllImport("user32.dll", EntryPoint = "GetClassNameW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int GetClassName(IntPtr window, StringBuilder name, int capacity);

    [DllImport("user32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);

    [DllImport("user32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(
        IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
}
