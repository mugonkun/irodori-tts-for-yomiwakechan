using System;
using IrodoriTtsYwk.Launcher.Contracts;

namespace IrodoriTtsYwk.Launcher.Services.Control;

/// <summary>
/// <b>いま居る子</b>の <c>gpu_pressure</c>（契約 ⑽ 10-2・<c>decisions.md</c> 172）＝見張りの最新の標本の写し。
/// <para>
/// 足し合わせも記録もしない＝子が替われば何も判じていない形から始まり、子が居ない間もその形。
/// ここが守るのは 1 つだけ＝<b>もう居ない子の遅れて届いた標本を、次の子の物として見せない</b>。
/// </para>
/// </summary>
public sealed class LiveGpuPressure
{
    private readonly object _gate = new();
    private ControlGpuPressure _value = ControlGpuPressure.Neutral;
    private int? _pid;
    private int? _gonePid;

    /// <param name="status">見張りの標本 1 つ。</param>
    /// <param name="currentPid">いま居る子の pid（判らなければ null）。</param>
    public void Observe(StatusResponse status, int? currentPid)
    {
        ArgumentNullException.ThrowIfNull(status);
        lock (_gate)
        {
            if (status.Pid is int pid && (pid == _gonePid || (currentPid is not null && pid != currentPid)))
            {
                return;
            }

            _pid = status.Pid;
            _value = ControlGpuPressure.From(status.GpuPressure);
        }
    }

    /// <summary>子が居なくなった・起こし直した。</summary>
    public void ChildGone()
    {
        lock (_gate)
        {
            _gonePid = _pid ?? _gonePid;
            _pid = null;
            _value = ControlGpuPressure.Neutral;
        }
    }

    public ControlGpuPressure Snapshot()
    {
        lock (_gate)
        {
            return _value;
        }
    }
}
