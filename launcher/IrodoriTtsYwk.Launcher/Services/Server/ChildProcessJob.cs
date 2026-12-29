using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace IrodoriTtsYwk.Launcher.Services.Server;

/// <summary>
/// <b>道連れ</b>（裁定 2026-12-23＝司令官「道連れで、その後は代替エンジンに。」）＝
/// このアプリが<b>どう終わっても</b>、起こした子を Windows に終わらせてもらう箱。
/// <para>
/// <b>なぜ要るか</b>（2026-12-22 の事故）＝子を畳む路は <c>App.OnExit</c> → ツリー kill の 1 本だけで、
/// このアプリが<b>落ちた</b>回は誰も畳まなかった。残った <c>python.exe</c> は読み手の居ない
/// パイプへ書けずに合成だけが 500 になり、<c>/health</c> は 200 のまま＝本体は「起動済み」と読んで
/// 投げ続けた。司令官の軸＝「潰れたことを認識できずに投げ続ける方が問題だ。」
/// </para>
/// <para>
/// <b>仕組み</b>＝Job Object に <c>JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE</c> を立て、ハンドルは
/// <b>このプロセスだけ</b>が持つ（継承させない）。プロセスが消えれば──正常終了でも、未処理の例外でも、
/// タスク マネージャーの強制終了でも──最後のハンドルが閉じ、Job の中の全プロセスを OS が終わらせる。
/// 子が後から起こす孫は自動で同じ Job に入る。
/// </para>
/// <para>
/// <b>このアプリ自身は入れない</b>＝入れると、アプリ内更新で <c>App.OnExit</c> が起こす setup
/// （裁定 160・164）まで道連れになり、更新が壊れる。
/// </para>
/// <para>
/// <b>普通に閉じた回の畳み方は変えない</b>＝<c>ShutdownSequence.StopServerTree</c> が今までどおり
/// ツリー kill して待つ。この箱はその下の網で、正常な回には出番が無い（裁定 124 の
/// 「閉じたら VRAM を返す」が「どう終わっても返す」へ強まるだけ）。
/// </para>
/// <para><b>投げない</b>＝入れられなかった回は理由 1 行を返すだけで、起動は止めない。</para>
/// </summary>
public sealed class ChildProcessJob : IDisposable
{
    private const int JobObjectExtendedLimitInformation = 9;
    private const uint JobObjectLimitKillOnJobClose = 0x00002000;

    private readonly object _gate = new();
    private SafeJobHandle? _handle;
    private string? _createFailure;
    private bool _disposed;

    /// <summary>
    /// このアプリの 1 個（<b>畳まない</b>＝プロセスが消えるときに OS がハンドルを閉じる。それが合図）。
    /// </summary>
    public static ChildProcessJob Shared { get; } = new();

    /// <summary>
    /// 起きた子を Job に入れる。<b>戻り＝入れられなかった理由 1 行</b>（入った・もう入っている・
    /// もう終わっている回は null）。
    /// </summary>
    public string? Assign(Process process)
    {
        ArgumentNullException.ThrowIfNull(process);

        try
        {
            SafeJobHandle job;
            lock (_gate)
            {
                if (_disposed)
                {
                    return "道連れの箱はもう畳まれています。";
                }

                if (_handle is null && _createFailure is null)
                {
                    _handle = Create(out _createFailure);
                }

                if (_handle is null)
                {
                    return _createFailure;
                }

                job = _handle;
            }

            if (process.HasExited)
            {
                return null; // もう居ない＝残りようが無い
            }

            var child = process.SafeHandle;
            if (IsProcessInJob(child, job, out var already) && already)
            {
                return null; // 2 度目の呼び出し（起こす口と ServerProcess の両方が呼ぶ）
            }

            if (AssignProcessToJobObject(job, child))
            {
                return null;
            }

            var error = Marshal.GetLastWin32Error();
            if (process.HasExited)
            {
                return null; // 入れる前に終わった子（ERROR_ACCESS_DENIED が返る）
            }

            return Describe("AssignProcessToJobObject", error);
        }
        catch (InvalidOperationException ex)
        {
            return ex.Message; // 起きていない Process を渡された
        }
        catch (Win32Exception ex)
        {
            return ex.Message;
        }
        catch (EntryPointNotFoundException ex)
        {
            return ex.Message;
        }
        catch (DllNotFoundException ex)
        {
            return ex.Message;
        }
    }

    /// <summary>
    /// その子がこの箱に入っているか（メインメモリの計りと、配線が外れていないかを実物で見る試験が使う）。
    /// 箱がまだ無い・調べられない回は false。
    /// </summary>
    public bool Contains(Process process)
    {
        ArgumentNullException.ThrowIfNull(process);

        try
        {
            SafeJobHandle? job;
            lock (_gate)
            {
                job = _handle;
            }

            return job is not null
                && !process.HasExited
                && IsProcessInJob(process.SafeHandle, job, out var inside)
                && inside;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
        catch (Win32Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// ハンドルを閉じる＝<b>中の子が全部終わる</b>。<see cref="Shared"/> には呼ばない（試験が自前の箱で使う）。
    /// </summary>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _handle?.Dispose();
            _handle = null;
        }
    }

    private static SafeJobHandle? Create(out string? failure)
    {
        failure = null;

        // 名前なし・セキュリティ属性なし＝**継承されない**ハンドル。子が写しを持つと、
        // このアプリが消えても Job が閉じない（＝道連れにならない）。
        var handle = CreateJobObjectW(IntPtr.Zero, null);
        if (handle.IsInvalid)
        {
            failure = Describe("CreateJobObject", Marshal.GetLastWin32Error());
            handle.Dispose();
            return null;
        }

        var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION
        {
            BasicLimitInformation = new JOBOBJECT_BASIC_LIMIT_INFORMATION
            {
                LimitFlags = JobObjectLimitKillOnJobClose,
            },
        };

        if (!SetInformationJobObject(
                handle,
                JobObjectExtendedLimitInformation,
                ref info,
                (uint)Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>()))
        {
            failure = Describe("SetInformationJobObject", Marshal.GetLastWin32Error());
            handle.Dispose();
            return null;
        }

        return handle;
    }

    private static string Describe(string api, int error) =>
        api + " が失敗しました（" + error.ToString(CultureInfo.InvariantCulture) + "＝"
        + new Win32Exception(error).Message + "）。";

    private sealed class SafeJobHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public SafeJobHandle()
            : base(ownsHandle: true)
        {
        }

        protected override bool ReleaseHandle() => CloseHandle(handle);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize;
        public UIntPtr MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IO_COUNTERS
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
        public IO_COUNTERS IoInfo;
        public UIntPtr ProcessMemoryLimit;
        public UIntPtr JobMemoryLimit;
        public UIntPtr PeakProcessMemoryUsed;
        public UIntPtr PeakJobMemoryUsed;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern SafeJobHandle CreateJobObjectW(IntPtr lpJobAttributes, string? lpName);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetInformationJobObject(
        SafeJobHandle hJob,
        int jobObjectInfoClass,
        ref JOBOBJECT_EXTENDED_LIMIT_INFORMATION lpJobObjectInfo,
        uint cbJobObjectInfoLength);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AssignProcessToJobObject(SafeJobHandle hJob, SafeProcessHandle hProcess);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsProcessInJob(
        SafeProcessHandle hProcess,
        SafeJobHandle hJob,
        [MarshalAs(UnmanagedType.Bool)] out bool result);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);
}
