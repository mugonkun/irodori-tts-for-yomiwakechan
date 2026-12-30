using System;

namespace IrodoriTtsYwk.Launcher.Contracts;

/// <summary>
/// <b>変種の名前が 2 系統ある</b>ことを 1 箇所に閉じる（3 席が別々に綴らないため）。
/// <list type="number">
/// <item><b>取得台帳の変種名</b>＝<c>cu130</c>／<c>cu126</c>／<c>cpu</c>／<c>rocm-gfx1151</c>。
/// <c>ledger/runtime-&lt;変種&gt;.json</c> と <c>runtime\&lt;変種&gt;\</c> の綴り。設定に保存するのはこちら。</item>
/// <item><b>wrapper が名乗るラベル</b>（env <c>YWK_VARIANT</c>・<c>/ywk/status.variant</c>）＝
/// <c>cuda</c>／<c>cpu</c>／<c>rocm-gfx1151</c>。cu130 と cu126 は<b>どちらも <c>cuda</c></b>
/// （契約 ⑹＝「何で組んだか」の名前であって能力ではない。実際に載った device は
/// <c>device.actual</c>）。<c>rocm-*</c> だけは wrapper の分岐に使われる
/// （bf16 固定・fp32 は exit 2・MIOpen db を <c>YWK_DATA_DIR</c> 配下へ）。</item>
/// </list>
/// </summary>
public static class RuntimeVariants
{
    /// <summary>既定（裁定 4＝NVIDIA・ドライバ 580 以上）。</summary>
    public const string Cu130 = "cu130";

    /// <summary>ドライバ 528.33 以上（裁定 88 ⑵）。UI で選べる（自動切替はしない＝裁定 4）。</summary>
    public const string Cu126 = "cu126";

    /// <summary>上級者・「遅い」の注記つき（裁定 13）。</summary>
    public const string Cpu = "cpu";

    /// <summary>
    /// CPU（高速）＝C++ の読み上げ器（irodori-cpu・v5 PDD 4 ステップ・int8）を、torch 無しの小さい一式の
    /// python が子として使う動かし方（<c>docs/design/cpu-fast.md</c>）。<c>YWK_VARIANT</c> にもこの綴りのまま載る。
    /// </summary>
    public const string CpuFast = "cpu-fast";

    /// <summary>モデルの系統＝v4（従来の動かし方の全部）。契約の <c>model.family</c> と同じ綴り。</summary>
    public const string FamilyV4 = "v4";

    /// <summary>モデルの系統＝v5（<see cref="CpuFast"/> だけ）。</summary>
    public const string FamilyV5 = "v5";

    /// <summary>Radeon 版だけが持つ（裁定 5＝別リリース・CUDA 版の選択肢には出さない）。</summary>
    public const string RocmGfx1151 = "rocm-gfx1151";

    /// <summary>env <c>YWK_VARIANT</c> の値（wrapper の <c>DEFAULT_VARIANT</c> と同じ）。</summary>
    public const string CudaLabel = "cuda";

    /// <summary>
    /// CUDA 版のリリースが UI に出す 3 択（Radeon 版は別リリース＝裁定 5）。
    /// <see cref="CpuFast"/> はここに入れない＝台帳だけでなく実行ファイルも要るので、
    /// 出せる回だけ <c>ReleaseFlavors.RuntimeChoices</c> が <see cref="Cpu"/> の前へ差し込む
    /// （この表は「台帳が読めなかった回」の控えにも使われる）。
    /// </summary>
    public static readonly string[] CudaReleaseChoices = [Cu130, Cu126, Cpu];

    /// <summary>Radeon 版のリリースが UI に出す 2 択。</summary>
    public static readonly string[] RadeonReleaseChoices = [RocmGfx1151, Cpu];

    /// <summary>取得台帳の檔名（拡張子なし）＝<c>runtime-&lt;変種&gt;</c>。</summary>
    public static string LedgerName(string variant)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(variant);
        return "runtime-" + variant;
    }

    /// <summary>env <c>YWK_VARIANT</c> に載せる値。cu130／cu126 は <c>cuda</c> に畳む。</summary>
    public static string ServerLabel(string variant)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(variant);
        return IsCuda(variant) ? CudaLabel : variant.Trim();
    }

    public static bool IsCuda(string? variant) =>
        string.Equals(variant, Cu130, StringComparison.OrdinalIgnoreCase)
        || string.Equals(variant, Cu126, StringComparison.OrdinalIgnoreCase)
        || string.Equals(variant, CudaLabel, StringComparison.OrdinalIgnoreCase);

    public static bool IsRocm(string? variant) =>
        variant is not null && variant.TrimStart().StartsWith("rocm", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// <b>CPU で動く</b>動かし方か（従来の <see cref="Cpu"/> と <see cref="CpuFast"/> の両方）。
    /// 従来の遅い方だけを指したい所は、<see cref="IsCpuFast"/> と組にして見分ける。
    /// </summary>
    public static bool IsCpu(string? variant) =>
        string.Equals(variant?.Trim(), Cpu, StringComparison.OrdinalIgnoreCase) || IsCpuFast(variant);

    /// <summary>CPU（高速）か。</summary>
    public static bool IsCpuFast(string? variant) =>
        string.Equals(variant?.Trim(), CpuFast, StringComparison.OrdinalIgnoreCase);

    /// <summary>一式に torch が入る動かし方か（<see cref="CpuFast"/> だけが持たない）。</summary>
    public static bool UsesTorch(string? variant) => !IsCpuFast(variant);

    /// <summary>
    /// Microsoft の部品（<c>vc_redist</c>）が要る動かし方か。要るのは torch だけ（<c>msvcp140.dll</c>）。
    /// CPU（高速）は要らない＝組んだ一式の全 <c>.pyd</c>／<c>.dll</c> と実行ファイルの import を調べた
    /// （2026-12-29・<c>ledger/README.md</c> §4-7）。<c>vcruntime140</c> は埋め込み Python が、numpy の
    /// <c>msvcp140</c> は numpy の wheel 自身が、それぞれ自分の分を持っている。
    /// </summary>
    public static bool NeedsVcRedist(string? variant) => UsesTorch(variant);

    /// <summary>その動かし方が読むモデルの系統（<c>v4</c>／<c>v5</c>）。</summary>
    public static string ModelFamily(string? variant) => IsCpuFast(variant) ? FamilyV5 : FamilyV4;

    /// <summary>GPU で動く変種か（＝device に <c>cuda:N</c> を載せる変種か）。</summary>
    public static bool UsesGpu(string? variant) => !IsCpu(variant);

    /// <summary>
    /// 精度の既定（裁定 7＝device 連動。GPU→bf16・CPU→fp32）。
    /// <c>rocm-*</c> は bf16 固定（裁定 5・36＝fp32 を載せると wrapper が exit 2）。
    /// <c>cpu-fast</c> は int8 固定（重みの檔がその形で配られている）。
    /// </summary>
    public static string DefaultPrecision(string variant) =>
        IsCpuFast(variant) ? "int8" : IsCpu(variant) ? "fp32" : "bf16";

    /// <summary>利用者が精度を選べる変種か（Radeon 版は bf16 固定・CPU（高速）は int8 固定）。</summary>
    public static bool AllowsPrecisionOverride(string variant) => !IsRocm(variant) && !IsCpuFast(variant);

    /// <summary>
    /// 参照潜在の事前計算の既定（裁定 65＝<c>rocm-*</c> だけ ON・CUDA 版は設定で ON にできる）。
    /// wrapper の <c>YWK_PRECOMPUTE_ON_START</c> 未設定時の解決と同じ規則。
    /// </summary>
    public static bool PrecomputeOnStartDefault(string variant) => IsRocm(variant);

    /// <summary>
    /// ready 待ちの既定（契約 ⑵＝120 s。従来の CPU 変種だけ 300 s＝設計書 §2）。
    /// <c>cpu-fast</c> は読み込みが 0.4 秒なので長い方は要らない。
    /// </summary>
    public static TimeSpan ReadyTimeoutDefault(string variant) =>
        IsCpu(variant) && !IsCpuFast(variant) ? TimeSpan.FromSeconds(300) : TimeSpan.FromSeconds(120);

    /// <summary>UI の表示名（日本語のみ＝裁定 52）。</summary>
    public static string DisplayName(string variant) => variant switch
    {
        // 「既定」は落とした（裁定 126 の B）＝どれを最初に選ぶかはドライバの帯が決めるので、
        // 一覧の札が cu130 を既定と名乗ると、門が断る側へ利用者を呼び戻すことになる。
        Cu130 => "CUDA 13.0（ドライバ 580.00 以上）",
        Cu126 => "CUDA 12.6（ドライバ 528.33 以上）",
        CpuFast => "CPU（高速・GPU を使いません）",
        Cpu => "CPU（とても遅い・配信には向きません）",
        RocmGfx1151 => "ROCm（Radeon 向け・bf16 固定）",

        // ほかの世代＝板の呼び名で言う。実機で確かめた世代（RX 7600）には「試作」を付けない。
        _ when RadeonGenerations.ForVariant(variant) is { Verified: true } generation =>
            "ROCm（" + generation.Cards + " 向け）",
        _ when RadeonGenerations.ForVariant(variant) is { } generation =>
            "ROCm（" + generation.Cards + " 向け・試作・動作未確認）",
        _ => variant,
    };

    /// <summary>
    /// <b>文中に差す短い名</b>（括弧の註を落とした形＝裁定 126 の B）。
    /// <see cref="DisplayName"/> は括弧に下限や注記を抱えているので、
    /// 「このドライバ（537.58）では <b>CUDA 13.0</b> は動きません」のような 1 行にはそのまま置けない。
    /// <b>名は 1 箇所で綴る</b>ので、短い形もここに置く。
    /// </summary>
    public static string ShortDisplayName(string variant) => variant switch
    {
        Cu130 => "CUDA 13.0",
        Cu126 => "CUDA 12.6",
        CpuFast => "CPU（高速）",
        Cpu => "CPU",
        RocmGfx1151 => "ROCm",
        CudaLabel => "CUDA（版を指定しない既定）",
        _ when IsRocm(variant) => "ROCm",
        _ => variant,
    };
}
