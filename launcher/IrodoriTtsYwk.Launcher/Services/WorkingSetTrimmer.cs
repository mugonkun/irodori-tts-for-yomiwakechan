using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace IrodoriTtsYwk.Launcher.Services;

/// <summary>
/// <b>起動の時にだけ触ったメモリを、Windows に返す</b>（裁定 170・司令官「システムRAMも減らす努力もお願いしますねー」）。
/// <para>
/// このアプリの窓は、開いて「使えます」になるまでに 350 MB ほどを触るが、そのあと待っている間に使うのは
/// 20〜40 MB である（この PC の実測＝外から 1 度返させて 30 秒後 19 MB・制御の口に 2 度答えた後 37 MB）。
/// 触ったきりのページは、Windows がメモリに困るまで居座る。こちらから 1 度返しておけば、要るページだけが
/// 戻ってくる（戻るのは速い＝大半は待機リストから取り直すだけ）。
/// </para>
/// <para>
/// 確保そのもの（private bytes）は減らない。減るのは、物理メモリに居座る量である。
/// <c>YWK_TRIM_WORKING_SET=0</c> で止められる（子＝wrapper も同じ名を読む）。
/// </para>
/// </summary>
public static class WorkingSetTrimmer
{
    /// <summary>止める時の環境変数（<c>0</c> で止める）。wrapper と同じ名。</summary>
    public const string SwitchVariable = "YWK_TRIM_WORKING_SET";

    private static int _pending;

    /// <summary>止められていないか。</summary>
    public static bool Enabled =>
        !string.Equals(Environment.GetEnvironmentVariable(SwitchVariable)?.Trim(), "0", StringComparison.Ordinal);

    /// <summary>少し待ってから 1 度返す（画面の描き直しが落ち着いてから）。重ねて頼まれた分は 1 回にまとめる。</summary>
    public static void TrimSoon(TimeSpan? delay = null)
    {
        if (!Enabled || Interlocked.Exchange(ref _pending, 1) == 1)
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(delay ?? TimeSpan.FromSeconds(5)).ConfigureAwait(false);
                TrimNow();
            }
            finally
            {
                Interlocked.Exchange(ref _pending, 0);
            }
        });
    }

    /// <summary>いま 1 度返す。失敗しても何も起こさない（返せなかっただけ）。</summary>
    public static bool TrimNow()
    {
        if (!Enabled)
        {
            return false;
        }

        try
        {
            using var self = Process.GetCurrentProcess();
            return EmptyWorkingSet(self.Handle);
        }
        catch (Exception ex) when (ex is InvalidOperationException or DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
    }

    [DllImport("psapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EmptyWorkingSet(IntPtr process);
}
