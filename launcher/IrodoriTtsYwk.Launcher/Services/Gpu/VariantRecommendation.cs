using System;
using System.Collections.Generic;
using IrodoriTtsYwk.Launcher.Contracts;

namespace IrodoriTtsYwk.Launcher.Services.Gpu;

/// <summary>ドライバの検分の結果（<see cref="VariantRecommendation"/> の入力）。</summary>
/// <param name="DriverVersion"><c>nvidia-smi</c> の <c>driver_version</c>（読めなければ null）。</param>
/// <param name="GpuCount">列挙で見えた GPU の台数（0＝1 台も見えなかった）。</param>
/// <param name="Probed">列挙を<b>実際に撃ったか</b>（偽＝まだ撃っていない・落ちた＝「判らない」）。</param>
/// <param name="FailureReason">
/// 列挙が<b>1 台も返せなかった理由</b> 1 行（<see cref="Contracts.GpuEnumerationResult.FailureReason"/> の写し・
/// 読めたなら null）。<b>要る理由</b>（是正・検分）＝「0 台」には
/// ⑴ 本当に GPU が無い ⑵ <c>nvidia-smi</c> が無い・落ちた・期限切れ、の 2 つが混ざる。
/// 区別せずに ⑵ を「GPU 無し」と読むと、NVIDIA の機体に CPU 版（数百分の一の速さ）を
/// 勧めてしまう。<b>理由が在る 0 台は「判らない」側</b>に倒す。
/// </param>
/// <param name="GpuName">
/// 1 台目の製品名（<c>NVIDIA GeForce RTX 3090</c>／読めなければ null）。
/// <b>判定には一切使わない</b>（v2.0 段 B）＝はじめの準備の「動かし方を選びました」の 1 行が
/// 名乗るためだけの欄である（`v2-copy.md` §2 段 2）。
/// </param>
/// <param name="HasNvidiaAdapter">
/// <b>OS のアダプタ一覧に NVIDIA の板が居たか</b>（null＝見ていない＝
/// <see cref="Contracts.GpuEnumerationResult.HasNvidiaAdapter"/> の写し）。
/// <b>勧める先の判定には一切使わない</b>（是正・段 G）＝これは
/// <c>FirstRunViewModel.DecisionLineFor</c> が<b>版を間違えて入れた機体</b>に
/// 嘘をつかないためだけの欄である。
/// </param>
/// <param name="HasAmdAdapter">同・AMD の板（null＝見ていない）。</param>
public sealed record DriverProbe(
    string? DriverVersion,
    int GpuCount,
    bool Probed,
    string? FailureReason = null,
    string? GpuName = null,
    bool? HasNvidiaAdapter = null,
    bool? HasAmdAdapter = null)
{
    /// <summary>まだ何も見ていない（ウィザードを開いた直後の値）。</summary>
    public static readonly DriverProbe Unknown = new(null, 0, false);
}

/// <summary>
/// <b>ドライバの帯から変種を勧め、下限に届かない変種を選ばせない</b>（裁定 126 の B・<b>純関数</b>）。
/// <para>
/// <b>なぜ要るか</b>（司令官の実射・2026-09-10＝RTX 3090・ドライバ 537.58・v1.0.2 の清潔導入）＝
/// ウィザードは <c>VariantChoices[0]</c>（＝<c>cu130</c>）を既定で選んだままにし、ドライバ検査は
/// <c>DriverText</c> の 1 行を書くだけだったので「この構成で取得を始める」がそのまま押せた。
/// 取得は最後まで通るのに、<see cref="VariantGate"/> は起動の時点で cu130 を断る＝
/// <b>起こせない実行系を数 GB 落とさせて終わる</b>。⇒ 選ばせる前に落とす。
/// </para>
/// <para>
/// <b>閾の定義は増やさない</b>＝下限は <see cref="DriverRequirement"/> の 1 箇所（cu130 ≥ 580.00・
/// cu126 ≥ 528.33）から読み、門（<see cref="VariantGate"/>）と同じ数字で判断する。
/// <c>cpu</c> は<b>いつでも選べる</b>（GPU を見ない）。
/// </para>
/// </summary>
public static class VariantRecommendation
{
    /// <summary>
    /// その変種が<b>このドライバでは動かない</b>か（<b>純関数</b>）。
    /// <para>
    /// 真になるのは⑴ 下限が定義された変種で ⑵ ドライバの版が<b>読めて</b> ⑶ 下限に届かないとき<b>だけ</b>。
    /// 版が読めない機体（AMD・<c>nvidia-smi</c> が無い）では<b>止めない</b>＝「見ていない」を
    /// 「駄目」の側に倒さない（読めなかったことは 1 行で名乗る＝<see cref="UnknownDriverNote"/>）。
    /// </para>
    /// </summary>
    public static bool IsBelowMinimum(string? variant, string? driverVersion)
    {
        var minimum = DriverRequirement.Minimum(variant);
        return minimum is not null
               && !string.IsNullOrWhiteSpace(driverVersion)
               && DriverRequirement.TryCompare(driverVersion, minimum, out var comparison)
               && comparison < 0;
    }

    /// <summary>
    /// <b>この配布物で勧める変種</b>（<b>純関数</b>）。
    /// <list type="number">
    /// <item>ROCm 版の配布樹（選択肢に <c>rocm-*</c> が在る）＝<c>rocm-*</c>。</item>
    /// <item>ドライバが読めた＝<c>580.00</c> 以上なら <c>cu130</c>・<c>528.33</c> 以上なら <c>cu126</c>・
    /// それ未満なら <c>cpu</c>（GPU では動かない）。</item>
    /// <item>ドライバが読めず、<b>列挙を撃って GPU が 1 台も見えず、しかも
    /// <see cref="DriverProbe.FailureReason"/> が無い</b>（＝「見た上で 0 台」）＝<c>cpu</c>。</item>
    /// <item>それ以外（まだ撃っていない・落ちた・<b>理由つきの 0 台</b>）＝<b>並びの先頭のまま</b>＝
    /// 判らないことを勝手に決めない。</item>
    /// </list>
    /// <para>
    /// 上の <c>cpu</c> は、<b>CPU（高速）が一覧に在り、CPU が AVX2 を持つなら <c>cpu-fast</c></b> と読む
    /// （<see cref="BestCpu"/>）。GPU が使える機体の勧めは動かない。
    /// </para>
    /// </summary>
    /// <param name="choices">選べる動かし方（一覧の並び）。</param>
    /// <param name="probe">ドライバの検分。</param>
    /// <param name="hasAvx2">CPU が AVX2 を持つか（null＝この機体を見る。試験は値を差す）。</param>
    public static string Recommend(IReadOnlyList<string> choices, DriverProbe probe, bool? hasAvx2 = null)
    {
        ArgumentNullException.ThrowIfNull(choices);
        ArgumentNullException.ThrowIfNull(probe);
        var cpu = BestCpu(choices, hasAvx2 ?? CpuFeatures.HasAvx2);
        if (choices.Count == 0)
        {
            return RuntimeVariants.Cpu;
        }

        // **Radeon 用しか選べない回は Radeon 用**（今までの Radeon 版・両対応版で AMD の板だけが在る機体）。
        // 両対応版で RTX と Radeon の両方が在る回（選択肢に cu* と rocm が並ぶ）は、ここで決めずに下へ進む
        // ＝ドライバの版が読めていれば RTX 用（速く、メインメモリを食わない）を初めの選びにする。
        // 〔どちらを初めの選びにするかは司令官の裁定待ち（2026-12-24）。利用者は、はじめの準備と設定で選べる。〕
        var hasCuda = Has(choices, RuntimeVariants.Cu130) || Has(choices, RuntimeVariants.Cu126);
        var rocm = FirstRocm(choices);
        if (rocm is not null && !hasCuda)
        {
            return rocm;
        }

        if (!string.IsNullOrWhiteSpace(probe.DriverVersion))
        {
            if (Has(choices, RuntimeVariants.Cu130)
                && !IsBelowMinimum(RuntimeVariants.Cu130, probe.DriverVersion))
            {
                return RuntimeVariants.Cu130;
            }

            if (Has(choices, RuntimeVariants.Cu126)
                && !IsBelowMinimum(RuntimeVariants.Cu126, probe.DriverVersion))
            {
                return RuntimeVariants.Cu126;
            }

            // RTX のドライバが下限に届かない回、Radeon も在るなら Radeon 用へ（CPU へ落とさない）。
            if (rocm is not null)
            {
                return rocm;
            }

            return cpu ?? choices[0];
        }

        // ドライバの版が読めない＝NVIDIA の道具が答えない。Radeon 用が選べるなら、そちらが確かな方。
        if (hasCuda && rocm is not null && probe.Probed)
        {
            return rocm;
        }

        // **「見た上で 0 台」だけを GPU 無しと読む**（是正・検分）＝初回取得の時点では実行系がまだ
        // 無く（`ResolvePythonExe` は null）、列挙は nvidia-smi しか試せない。それが無い・落ちた・
        // 期限切れの回も 0 台で返る（理由 1 行つき）ので、理由を見ずに cpu へ倒すと
        // **NVIDIA の機体が黙って CPU 版（数百分の一の速さ）を落とす**。
        if (probe.Probed && probe.GpuCount == 0 && probe.FailureReason is null && cpu is not null)
        {
            return cpu;
        }

        // 一覧が CPU だけの回（在る GPU に合う一式が無い機体）は、並びの先頭ではなく CPU の選び方で決める＝
        // cpu-fast が先頭に並ぶので、AVX2 の無い CPU に動かない方を勧めないため。
        return RuntimeVariants.IsCpu(choices[0]) && cpu is not null ? cpu : choices[0];
    }

    /// <summary>
    /// CPU で動かすなら、どちらか（<b>純関数</b>・一覧に CPU の動かし方が無ければ null）。
    /// <c>cpu-fast</c> が在って AVX2 を持つならそちら、でなければ従来の <c>cpu</c>。
    /// </summary>
    public static string? BestCpu(IReadOnlyList<string> choices, bool hasAvx2)
    {
        ArgumentNullException.ThrowIfNull(choices);
        if (hasAvx2 && Has(choices, RuntimeVariants.CpuFast))
        {
            return RuntimeVariants.CpuFast;
        }

        return Has(choices, RuntimeVariants.Cpu) ? RuntimeVariants.Cpu : null;
    }

    /// <summary>
    /// 選べない理由の 1 行（<b>純関数</b>・選べるなら null）。
    /// 例＝<c>このドライバ（537.58）では CUDA 13.0 は動きません。CUDA 12.6 を選んでください。</c>
    /// </summary>
    public static string? BlockReason(
        IReadOnlyList<string> choices,
        string? variant,
        string? driverVersion)
    {
        ArgumentNullException.ThrowIfNull(choices);
        if (!IsBelowMinimum(variant, driverVersion))
        {
            return null;
        }

        var alternative = Recommend(choices, new DriverProbe(driverVersion, 1, true));
        return string.Equals(alternative, variant?.Trim(), StringComparison.OrdinalIgnoreCase)
            // **「変種」を綴らない**（`v2-copy.md` §1-8 の `VariantGate.cs:382-387` の行と同じ文）＝
            // 勧める先が無い回のこの 1 行は、設定頁の錠の説明としてそのまま画面に出る。
            ? Head(variant!, driverVersion!) + "設定の「詳細」で動かし方を変えてください。"
            : Head(variant!, driverVersion!) + RuntimeVariants.ShortDisplayName(alternative)
              + " を選んでください。";
    }

    /// <summary>
    /// <b>起動を断って取得へ導く 1 行</b>（裁定 126 ⑽・<b>純関数</b>・断る理由が無ければ null）。
    /// 例＝<c>このドライバ（537.58）では CUDA 13.0 は動きません（下限 580.00）。CUDA 12.6 に切り替えて取得します。</c>
    /// <para>
    /// <see cref="BlockReason"/> と<b>同じ頭</b>で、末尾だけが違う＝ウィザードの中では
    /// 「選んでください」（選ぶのは利用者）、主窓では「切り替えて取得します」
    /// （<b>ランチャがこれから連れて行く</b>＝失敗の理由だけを見せて放り出さない）。
    /// 閾も勧める先も <see cref="IsBelowMinimum"/>／<see cref="Recommend"/> の 1 箇所から読む。
    /// </para>
    /// </summary>
    /// <param name="choices">その配布物で取得できる変種の並び（ウィザードの一覧と同じ物を渡す）。</param>
    /// <param name="variant">設定に保存されている変種。</param>
    /// <param name="driverVersion">列挙で読めたドライバの版（読めなければ null＝断らない）。</param>
    public static string? StartRefusalReason(
        IReadOnlyList<string> choices,
        string? variant,
        string? driverVersion)
    {
        ArgumentNullException.ThrowIfNull(choices);
        if (!IsBelowMinimum(variant, driverVersion))
        {
            return null;
        }

        var alternative = Recommend(choices, new DriverProbe(driverVersion, 1, true));
        return string.Equals(alternative, variant?.Trim(), StringComparison.OrdinalIgnoreCase)
            ? Head(variant!, driverVersion!) + ViewModels.UiStrings.SwitchInFirstRun + "。"
            : Head(variant!, driverVersion!) + RuntimeVariants.ShortDisplayName(alternative)
              + " に切り替えて取得します。";
    }

    /// <summary>断りの 1 行の頭（<b>純関数</b>）＝ドライバの版・断る変種・その下限。</summary>
    private static string Head(string variant, string driverVersion) =>
        "このドライバ（" + driverVersion.Trim() + "）では "
        + RuntimeVariants.ShortDisplayName(variant) + " は動きません（下限 "
        + DriverRequirement.Minimum(variant) + "）。";

    /// <summary>ドライバの版が読めなかったときの 1 行（<b>止めはしない</b>＝そう名乗るだけ）。</summary>
    public const string UnknownDriverNote =
        "グラフィックスドライバの版が読めませんでした。このまま進められますが、"
        + "動かないときは" + ViewModels.UiStrings.SwitchInSettings + "。";

    /// <summary>
    /// <b>見た上で GPU が 0 台だった</b>ときの 1 行（＝<see cref="Recommend"/> が <c>cpu</c> を選ぶ回）。
    /// 「CPU を選べ」と勧めない＝もう選んでいる（是正・検分）。
    /// </summary>
    public const string NoGpuNote =
        "このパソコンには対応する GPU が見つかりませんでした。"
        + "とても遅い方法（CPU）で試すこともできますが、配信には使えません。";

    /// <summary>同・CPU（高速）を選んでいる回（遅いとも、配信に使えないとも言わない）。</summary>
    public const string NoGpuNoteCpuFast =
        "このパソコンには対応する GPU が見つかりませんでした。CPU（高速）は GPU を使わずに動きます。";

    /// <summary>
    /// 検分の結果を 1 行で名乗る（<b>純関数</b>・名乗る物が無ければ null）。
    /// <para>
    /// ドライバの版が読めた回は黙る（<see cref="Contracts.DriverRequirement"/> の検分が語る）。
    /// 読めなかった回は⑴ 見た上で 0 台＝<see cref="NoGpuNote"/> ⑵ それ以外＝
    /// <see cref="UnknownDriverNote"/>（<b>列挙が返した理由も添える</b>＝捨てない）。
    /// </para>
    /// </summary>
    /// <param name="probe">検分の結果。</param>
    /// <param name="variant">いま選んでいる動かし方（CPU（高速）の回だけ字が変わる）。</param>
    public static string? ProbeNote(DriverProbe? probe, string? variant = null)
    {
        if (probe is null || !probe.Probed || !string.IsNullOrWhiteSpace(probe.DriverVersion))
        {
            return null;
        }

        if (probe.FailureReason is null && probe.GpuCount == 0)
        {
            return RuntimeVariants.IsCpuFast(variant) ? NoGpuNoteCpuFast : NoGpuNote;
        }

        // CPU（高速）はドライバを使わない＝版が読めなかった事を告げても、することが無い。
        if (RuntimeVariants.IsCpuFast(variant))
        {
            return null;
        }

        if (probe.FailureReason is null)
        {
            return UnknownDriverNote;
        }

        return UnknownDriverNote + "（検分＝" + probe.FailureReason.Trim() + "）";
    }

    /// <summary>一覧の中の最初の Radeon 用（確かめた世代が先に並ぶ）。無ければ null。</summary>
    private static string? FirstRocm(IReadOnlyList<string> choices)
    {
        foreach (var item in choices)
        {
            if (RuntimeVariants.IsRocm(item))
            {
                return item;
            }
        }

        return null;
    }

    private static bool Has(IReadOnlyList<string> choices, string candidate)
    {
        foreach (var item in choices)
        {
            if (string.Equals(item, candidate, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
