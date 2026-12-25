using System;
using IrodoriTtsYwk.Launcher.Contracts;

namespace IrodoriTtsYwk.Launcher.Services.Control;

/// <summary>
/// wrapper の <c>gpu_pressure</c> を<b>子をまたいで</b>足し合わせる（契約 ⑽ 10-2・<c>decisions.md</c> 172）。
/// <para>
/// wrapper の数は起き直すたびに 0 から始まる。クライアントはこの申告を見て休止を頼むので、
/// 休止の後にも数が読めなければならない＝<b>通しの数はランチャが持つ</b>（ランチャの起動から）。
/// </para>
/// <para>
/// <b>いまの子の物</b>（<c>state</c>・<c>affected_consecutive</c>・<c>slow_since</c>）は子が居なくなれば消え、
/// <b>記録</b>（<c>cause</c> と <c>last_*</c>）は最後に知った値のまま残る。
/// </para>
/// </summary>
public sealed class GpuPressureHistory
{
    private readonly object _gate = new();
    private ControlGpuPressure _value = ControlGpuPressure.Neutral;
    private int? _pid;
    private int _seenAffected;
    private int _seenSlow;

    /// <summary>見張りの標本 1 つ。同じ標本を 2 度受けても増えない。</summary>
    public void Observe(StatusResponse status)
    {
        ArgumentNullException.ThrowIfNull(status);
        lock (_gate)
        {
            if (status.GpuPressure is not { } child)
            {
                // 欄の無い古い wrapper＝申告が無い。通しの数と記録はそのまま。
                _value = Idle(_value);
                return;
            }

            var affected = Math.Max(0, child.AffectedTotal ?? 0);
            var slow = Math.Max(0, child.SlowCount ?? 0);

            // 別の子（pid が違う・数が前より小さい）は 0 から数え始めている。
            if ((status.Pid is not null && status.Pid != _pid) || affected < _seenAffected || slow < _seenSlow)
            {
                _seenAffected = 0;
                _seenSlow = 0;
            }

            var everAffected = child.LastAffectedAt is not null;
            _value = new ControlGpuPressure(
                child.State ?? ControlGpuPressure.Neutral.State,
                everAffected ? child.Cause : _value.Cause,
                _value.AffectedTotal + affected - _seenAffected,
                Math.Max(0, child.AffectedConsecutive ?? 0),
                _value.SlowCount + slow - _seenSlow,
                child.SlowSince,
                everAffected ? child.LastAffectedAt : _value.LastAffectedAt,
                child.LastCheckedAt ?? _value.LastCheckedAt,
                everAffected ? child.LastRatio : _value.LastRatio);
            _pid = status.Pid ?? _pid;
            _seenAffected = affected;
            _seenSlow = slow;
        }
    }

    /// <summary>
    /// 子が居なくなった・起こし直した。<b>前に見た数は忘れない</b>＝入れ違いに届いた古い標本を
    /// 新しい子と読み違えて 2 度足さないため。
    /// </summary>
    public void ChildGone()
    {
        lock (_gate)
        {
            _value = Idle(_value);
        }
    }

    /// <param name="alive">いま子が居るか（居なければ、いまの子の物は出さない）。</param>
    public ControlGpuPressure Snapshot(bool alive)
    {
        lock (_gate)
        {
            return alive ? _value : Idle(_value);
        }
    }

    private static ControlGpuPressure Idle(ControlGpuPressure value) =>
        value with { State = ControlGpuPressure.Neutral.State, AffectedConsecutive = 0, SlowSince = null };
}
