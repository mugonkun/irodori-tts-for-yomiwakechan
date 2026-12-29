using System;
using System.Collections.Generic;
using System.Linq;
using IrodoriTtsYwk.Launcher.Services.Control;

namespace IrodoriTtsYwk.Launcher.Services;

/// <summary>
/// <b>読み分けちゃん2 に起こされた回は、利用者の手が要るまで前に出ない</b>（本体の席の要求・2026-12-30・
/// <c>docs/design/preparation-status.md</c> §6）。
/// <para>
/// 本体のはじめの設定は、このアプリを起こして「待っています」の頁を出す。その数秒後にこちらの窓が前へ出て、
/// 待ちの頁を丸ごと覆っていた。引数 <see cref="Argument"/> が付いた回だけ、窓を<b>いま前に在る窓の後ろ</b>へ出し、
/// 利用者の手が要る時と失敗した時にだけ前へ出る。引数が無ければ、何も変わらない。
/// </para>
/// <para>
/// ここが持つのは<b>決まりだけ</b>（窓も Win32 も知らない＝<c>Views/ForegroundWindows.cs</c>）。画面の糸だけで使う。
/// </para>
/// </summary>
public sealed class QuietLaunch
{
    /// <summary>本体が付ける引数（古い版は引数を読まない＝付けても害は無い）。</summary>
    public const string Argument = "--from-host";

    /// <summary>いま前へ出ている（出ようとした）用件。同じ用件で 2 度は出ない。</summary>
    private string? _raisedFor;

    /// <param name="fromHost">読み分けちゃん2 に起こされたか（<see cref="Requested"/>）。</param>
    public QuietLaunch(bool fromHost) => Active = fromHost;

    /// <summary>引数に <see cref="Argument"/> が在るか（<b>純関数</b>・大文字小文字は問わない）。</summary>
    public static bool Requested(IEnumerable<string>? arguments) =>
        arguments?.Any(static a => string.Equals(a?.Trim(), Argument, StringComparison.OrdinalIgnoreCase)) == true;

    /// <summary>
    /// 2 個目として起きた回に、1 個目の窓を前へ出させるか（<b>純関数</b>）＝利用者がアイコンを押した回だけ。
    /// </summary>
    public static bool RaisesExisting(bool fromHost) => !fromHost;

    /// <summary>控えている間か。<b>1 度終われば、その起動の間は戻らない。</b></summary>
    public bool Active { get; private set; }

    /// <summary>自分で前へ出している最中（この間の「窓が前に来た」は、利用者の手ではない）。</summary>
    public bool ActivatingOurselves { get; private set; }

    /// <summary>利用者の手が要る、または失敗した（<b>純関数</b>）。</summary>
    public static bool NeedsAttention(ControlPreparation preparation)
    {
        ArgumentNullException.ThrowIfNull(preparation);
        return preparation.NeedsUser is not null || preparation.Failure is not null;
    }

    /// <summary>これから出す窓を、前に出さずに後ろへ置くか。</summary>
    public bool OpensBehind(ControlPreparation preparation) => Active && !NeedsAttention(preparation);

    /// <summary>
    /// 準備の姿が変わった。<b>用件が新しく立った時だけ真</b>＝前へ出る（利用者がほかの窓へ移った後に、
    /// 同じ用件で何度も割り込まない）。
    /// </summary>
    public bool ShouldComeForward(ControlPreparation preparation)
    {
        var why = NeedsAttention(preparation)
            ? preparation.NeedsUser?.Kind + "/" + preparation.Failure?.Code
            : null;
        var changed = why != _raisedFor;
        _raisedFor = why;
        return Active && changed && why is not null;
    }

    public void BeginOwnActivation() => ActivatingOurselves = true;

    public void EndOwnActivation() => ActivatingOurselves = false;

    /// <summary>
    /// このアプリの窓が動く窓になった。
    /// </summary>
    /// <param name="foreground">
    /// <b>本当に画面のいちばん前に来たか</b>＝準備の窓が閉じた後などは、後ろに居るまま内輪の印だけが移る。
    /// </param>
    public void WindowActivated(bool foreground)
    {
        if (foreground && !ActivatingOurselves)
        {
            Active = false;
        }
    }

    /// <summary>利用者がこのアプリの窓に触った・アイコンから開いた＝もう控えない。</summary>
    public void UserCame() => Active = false;
}
