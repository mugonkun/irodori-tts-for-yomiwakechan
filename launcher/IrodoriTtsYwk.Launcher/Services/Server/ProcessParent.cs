using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace IrodoriTtsYwk.Launcher.Services.Server;

/// <summary>あるプロセスを起こした親が、いまも居るか。</summary>
public enum ParentState
{
    /// <summary>親は生きている＝その個体には持ち主が居る。</summary>
    Alive,

    /// <summary>親はもう居ない（または pid が別人に使い回された）＝残りである。</summary>
    Gone,

    /// <summary>調べられなかった（相手が消えた・権限が無い・別の利用者の個体）。</summary>
    Unknown,
}

/// <summary>
/// <b>つなぎ口を塞いでいる個体に、持ち主が居るかを見る</b>（v2.0.12・検分の是正）。
/// <para>
/// 塞いでいる相手が「このアプリのサーバ」と名乗っただけでは、<b>前の回の残りとは言えない</b>＝
/// もう一方の版（RTX（CUDA）／Radeon（ROCm））を開いたままの回も、別の利用者の個体も、
/// 手で起こしたサーバも同じ名乗りを返す。そこで「python.exe を終了して」と勧めると、
/// <b>生きているアプリが持つ健全なサーバを落とさせる</b>ことになる。
/// 残りと言ってよいのは、<b>親がもう居ない</b>ときだけである。
/// </para>
/// <para>
/// <b>pid の使い回し</b>＝親の pid が別のプロセスに渡っていることがある。親の開始時刻が
/// 子より<b>後</b>なら、それは親ではない（＝親は居ない）。
/// </para>
/// <para><b>投げない・殺さない</b>＝読むだけ。調べられなければ <see cref="ParentState.Unknown"/>。</para>
/// </summary>
public static class ProcessParent
{
    public static ParentState Inspect(int pid)
    {
        if (pid <= 0)
        {
            return ParentState.Unknown;
        }

        try
        {
            using var child = Process.GetProcessById(pid);
            var parentPid = QueryParentPid(child.Handle);
            if (parentPid is not int id || id <= 0)
            {
                return ParentState.Unknown;
            }

            var childStarted = child.StartTime;

            Process parent;
            try
            {
                parent = Process.GetProcessById(id);
            }
            catch (ArgumentException)
            {
                return ParentState.Gone; // その pid のプロセスはもう無い
            }

            using (parent)
            {
                try
                {
                    if (parent.HasExited || parent.StartTime > childStarted)
                    {
                        return ParentState.Gone;
                    }

                    return ParentState.Alive;
                }
                catch (InvalidOperationException)
                {
                    return ParentState.Gone; // 読んでいる間に消えた
                }
                catch (Win32Exception)
                {
                    return ParentState.Unknown; // 居るが、開始時刻を読む権限が無い
                }
            }
        }
        catch (ArgumentException)
        {
            return ParentState.Unknown; // 塞いでいた相手がもう居ない
        }
        catch (InvalidOperationException)
        {
            return ParentState.Unknown;
        }
        catch (Win32Exception)
        {
            return ParentState.Unknown; // 別の利用者・昇格した個体
        }
        catch (NotSupportedException)
        {
            return ParentState.Unknown;
        }
        catch (EntryPointNotFoundException)
        {
            return ParentState.Unknown;
        }
        catch (DllNotFoundException)
        {
            return ParentState.Unknown;
        }
    }

    private static int? QueryParentPid(IntPtr processHandle)
    {
        var info = default(ProcessBasicInformation);
        var status = NtQueryInformationProcess(
            processHandle, 0, ref info, Marshal.SizeOf<ProcessBasicInformation>(), out _);
        return status == 0 ? (int)info.InheritedFromUniqueProcessId : null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessBasicInformation
    {
        public IntPtr ExitStatus;
        public IntPtr PebBaseAddress;
        public IntPtr AffinityMask;
        public IntPtr BasePriority;
        public IntPtr UniqueProcessId;
        public IntPtr InheritedFromUniqueProcessId;
    }

    [DllImport("ntdll.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int NtQueryInformationProcess(
        IntPtr processHandle,
        int processInformationClass,
        ref ProcessBasicInformation processInformation,
        int processInformationLength,
        out int returnLength);
}
