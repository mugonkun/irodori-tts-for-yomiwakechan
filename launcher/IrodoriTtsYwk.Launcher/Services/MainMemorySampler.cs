using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using IrodoriTtsYwk.Launcher.Services.Server;

namespace IrodoriTtsYwk.Launcher.Services;

/// <summary>メインメモリの標本 1 回ぶん（CPU で動かす回のメーターの材料・司令官の指示 2026-12-29）。</summary>
/// <param name="AppBytes">読み上げの側（python と、その子の全部）が載せている量。null＝読めなかった。</param>
/// <param name="UsedBytes">このパソコン全体で使用中の量（ほかのプログラム込み）。</param>
/// <param name="TotalBytes">このパソコンのメインメモリの総量。</param>
public sealed record MainMemorySample(long? AppBytes, long UsedBytes, long TotalBytes)
{
    /// <summary>
    /// 読めなかった数を前の回から持ち越す（<b>純関数</b>）＝1 度読めないだけで棒を空にしない（ちらつき止め）。
    /// 止まった回に前の数を捨てるのは呼ぶ側である。
    /// </summary>
    public static MainMemorySample? Carry(MainMemorySample? previous, MainMemorySample? next) =>
        next is null ? previous
        : next.AppBytes is null && previous?.AppBytes is long app ? next with { AppBytes = app }
        : next;
}

/// <summary>1 つのプロセスと、それを起こした親。</summary>
public readonly record struct ProcessLink(int Pid, int ParentPid);

/// <summary>1 つのプロセスの、載せている量と始まった時刻。</summary>
/// <param name="WorkingSetBytes">載せている量。</param>
/// <param name="StartedAt">始まった時刻（壁の時計＝時刻合わせで戻ることが在る）。</param>
/// <param name="InJob">道連れの箱（<see cref="ChildProcessJob"/>）の中に居る＝時刻を見なくても、このアプリが起こした物。</param>
public readonly record struct ProcessMemory(long WorkingSetBytes, DateTime StartedAt, bool InJob = false);

/// <summary>OS から読む 3 つの口（<b>試験の継ぎ目</b>＝偽物を差せる）。読めない回は null。</summary>
public interface IMainMemorySource
{
    /// <summary>全体（使用中・総量）。</summary>
    (long UsedBytes, long TotalBytes)? Machine();

    /// <summary>いま居る全部のプロセスと、その親。</summary>
    IReadOnlyList<ProcessLink>? Processes();

    /// <summary>1 つのプロセスの量と始まった時刻。</summary>
    ProcessMemory? Read(int pid);
}

/// <summary>
/// メインメモリを 1 回計る。<b>GPU の口は 1 つも叩かない。</b>
/// <para>
/// 数える相手は wrapper の python と<b>その子の全部</b>＝CPU（高速）では、起こした
/// <c>irodori-cpu.exe</c> がほとんどを持っている。子は親の pid を辿って見つける。
/// pid は使い回されるので、<b>親より前から居る「子」は子ではない</b>（<c>ProcessParent</c> と同じ見分け）。
/// ただし<b>道連れの箱に居る物は時刻を問わない</b>＝python と irodori-cpu の間に Windows の時刻合わせが
/// 時計を戻すと、本物の子が「親より前」に見え、その回の終わりまで抜け落ちる。
/// </para>
/// <para>見張りの糸で走る（<c>ServerProcess</c> が標本の回に呼ぶ）＝UI の糸では 1 度も走らない。</para>
/// </summary>
public sealed class MainMemorySampler
{
    private readonly IMainMemorySource _source;

    public MainMemorySampler(IMainMemorySource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        _source = source;
    }

    /// <summary>1 回計る。全体が読めない回は null（棒が組めない）。</summary>
    public MainMemorySample? Sample(int rootPid) =>
        _source.Machine() is { TotalBytes: > 0 } machine
            ? new MainMemorySample(TreeBytes(rootPid), machine.UsedBytes, machine.TotalBytes)
            : null;

    /// <summary>根とその子孫の合計。根か一覧が読めない回は null（子を落とした小さい数を名乗らない）。</summary>
    private long? TreeBytes(int rootPid)
    {
        if (_source.Read(rootPid) is not { } root || _source.Processes() is not { } processes)
        {
            return null;
        }

        var children = processes.ToLookup(static p => p.ParentPid, static p => p.Pid);
        var seen = new HashSet<int> { rootPid };
        var queue = new Queue<(int Pid, DateTime StartedAt)>();
        queue.Enqueue((rootPid, root.StartedAt));
        var sum = root.WorkingSetBytes;
        while (queue.Count > 0)
        {
            var parent = queue.Dequeue();
            foreach (var pid in children[parent.Pid])
            {
                // 読めない「子」は落とすだけ＝一覧を採った後に消えた物か、権限が違って開けない他人
                // （このアプリの子は同じ利用者なので開ける）。ここで「読めない回」にすると、
                // 使い回された pid の他人が 1 つ居るだけで、このアプリの数が出なくなる。
                if (seen.Add(pid) && _source.Read(pid) is { } child
                    && (child.InJob || child.StartedAt >= parent.StartedAt))
                {
                    sum += child.WorkingSetBytes;
                    queue.Enqueue((pid, child.StartedAt));
                }
            }
        }

        return sum;
    }
}

/// <summary>実機の口（<c>GlobalMemoryStatusEx</c>・Toolhelp の一覧・<see cref="Process"/>）。<b>読むだけ・投げない。</b></summary>
public sealed class WindowsMemorySource : IMainMemorySource
{
    private const uint SnapshotProcesses = 0x00000002;

    private readonly ChildProcessJob _job;

    /// <param name="job">起こした子が入っている箱（null＝<see cref="ChildProcessJob.Shared"/>）。</param>
    public WindowsMemorySource(ChildProcessJob? job = null) => _job = job ?? ChildProcessJob.Shared;

    public (long UsedBytes, long TotalBytes)? Machine()
    {
        var status = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        return GlobalMemoryStatusEx(ref status)
            ? ((long)(status.TotalPhys - status.AvailPhys), (long)status.TotalPhys)
            : null;
    }

    public IReadOnlyList<ProcessLink>? Processes()
    {
        var snapshot = CreateToolhelp32Snapshot(SnapshotProcesses, 0);
        if (snapshot == new IntPtr(-1))
        {
            return null;
        }

        try
        {
            var found = new List<ProcessLink>(512);
            var entry = new ProcessEntry { Size = (uint)Marshal.SizeOf<ProcessEntry>() };
            for (var more = Process32FirstW(snapshot, ref entry); more; more = Process32NextW(snapshot, ref entry))
            {
                found.Add(new ProcessLink((int)entry.ProcessId, (int)entry.ParentProcessId));
            }

            return found.Count == 0 ? null : found;
        }
        finally
        {
            CloseHandle(snapshot);
        }
    }

    public ProcessMemory? Read(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return new ProcessMemory(process.WorkingSet64, process.StartTime, _job.Contains(process));
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception)
        {
            return null; // もう居ない・開く権限が無い
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhys;
        public ulong AvailPhys;
        public ulong TotalPageFile;
        public ulong AvailPageFile;
        public ulong TotalVirtual;
        public ulong AvailVirtual;
        public ulong AvailExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry
    {
        public uint Size;
        public uint Usage;
        public uint ProcessId;
        public IntPtr DefaultHeapId;
        public uint ModuleId;
        public uint Threads;
        public uint ParentProcessId;
        public int BasePriority;
        public uint Flags;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string ExeFile;
    }

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx status);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint processId);

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32FirstW(IntPtr snapshot, ref ProcessEntry entry);

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32NextW(IntPtr snapshot, ref ProcessEntry entry);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);
}
