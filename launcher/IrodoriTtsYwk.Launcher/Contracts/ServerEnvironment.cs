using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace IrodoriTtsYwk.Launcher.Contracts;

/// <summary>
/// wrapper に載せる env を組む（設計書 §2・<b>純関数</b>）。
/// <para>
/// <b>ランチャが載せるのは差分だけ</b>＝<c>server/ywk_server.py</c> の <c>apply_env_defaults</c> が
/// <c>setdefault</c> で焼いている物（<c>IRODORI_HF_CHECKPOINT</c>・<c>IRODORI_PRELOAD</c>・
/// <c>IRODORI_ALLOW_NO_REF_VOICE</c>・<c>IRODORI_DEFAULT_VOICE</c>・<c>IRODORI_DEFAULT_NUM_STEPS</c>
/// ・<c>IRODORI_DEFAULT_RESPONSE_FORMAT</c>）は<b>載せ直さない</b>。二重定義を作ると、
/// 上流の既定が動いた日にどちらが正か分からなくなる。
/// </para>
/// <para>
/// <b>載せる物</b>＝⑴ 場所（<c>YWK_DATA_DIR</c>・<c>HF_HOME</c>・<c>IRODORI_VOICES_DIR</c>・
/// <c>IRODORI_VOICE_ALIASES_FILE</c>）⑵ 変種と device（<c>YWK_VARIANT</c>・
/// <c>IRODORI_MODEL_DEVICE</c>／<c>IRODORI_CODEC_DEVICE</c>＝<b>2 本に同時に載る</b>＝受け入れ条件 D-2）
/// ⑶ 上級者設定（精度・<c>empty_cache_interval</c>）⑷ 暖機・事前計算 ⑸ Python の作法
/// ⑹ torch の allocator と ROCm ランタイムの溜め置き（裁定 160）
/// ⑺ CPU（高速）の子の在り処・スレッド数・復号器（<c>YWK_CPU_FAST_*</c>）。
/// </para>
/// <para>
/// <b>device は要求 JSON には載らない</b>（契約 ⑹）＝1 プロセス 1 デバイス。ここで決めた物が
/// 本体の読み上げにも暗黙に効く（裁定 15）。
/// </para>
/// </summary>
public static class ServerEnvironment
{
    public const string ModelDevice = "IRODORI_MODEL_DEVICE";
    public const string CodecDevice = "IRODORI_CODEC_DEVICE";
    public const string ModelPrecision = "IRODORI_MODEL_PRECISION";
    public const string CodecPrecision = "IRODORI_CODEC_PRECISION";
    public const string VoicesDir = "IRODORI_VOICES_DIR";
    public const string VoiceAliasesFile = "IRODORI_VOICE_ALIASES_FILE";
    public const string EmptyCacheInterval = "IRODORI_EMPTY_CACHE_INTERVAL";
    public const string Host = "IRODORI_HOST";
    public const string Port = "IRODORI_PORT";
    public const string Variant = "YWK_VARIANT";

    /// <summary>CPU（高速）＝読み上げ器（irodori-cpu）の実行ファイルの絶対パス。</summary>
    public const string CpuFastExe = "YWK_CPU_FAST_EXE";

    /// <summary>同・モデル（<c>.gguf</c>）の絶対パス。</summary>
    public const string CpuFastModel = "YWK_CPU_FAST_MODEL";

    /// <summary>同・使うスレッド数。自動（設定が 0）の回は<b>載せない</b>＝数の決め方は wrapper の側に 1 つだけ置く。</summary>
    public const string CpuFastThreads = "YWK_CPU_FAST_THREADS";

    /// <summary>同・復号器（<see cref="CpuFastOptions"/>）。</summary>
    public const string CpuFastDecoder = "YWK_CPU_FAST_DECODER";

    /// <summary>同・人物像（言葉）と seed だけの声を 1 度作って使い続けるか（<c>1</c>／<c>0</c>）。</summary>
    public const string CpuFastFixCaptionVoice = "YWK_CPU_FAST_FIX_CAPTION_VOICE";

    /// <summary>Radeon 用の実行系に、見せる板を絞る（HIP の番号）。</summary>
    public const string HipVisibleDevices = "HIP_VISIBLE_DEVICES";

    /// <summary>
    /// 音声の復号（コーデック）を CPU に置く動かし方か（<b>純関数</b>）＝「安全な動かし方」
    /// （<see cref="LauncherSettings.RadeonSafeMode"/>）を選んだ、gfx1151 以外の Radeon。
    /// </summary>
    public static bool CodecOnCpu(string? variant, bool safeMode = false) =>
        RadeonGenerations.ForVariant(variant) is { } generation
        && (generation.FastPath ? safeMode : !generation.Verified);

    /// <summary>
    /// 注意機構の速い道（AOTriton の mem-efficient attention）を開ける合図。torch 2.13 は RX 7000／9000 の
    /// 一部で「experimental」として切っていて、使うにはこの環境変数が要る（RX 7600 の実測 2026-12-30＝
    /// 同じ 31 件の合計 74.0 秒 → 44.8 秒・失敗 0・無音 0）。
    /// </summary>
    public const string AotritonExperimental = "TORCH_ROCM_AOTRITON_ENABLE_EXPERIMENTAL";

    /// <summary><c>1</c>＝開ける。</summary>
    public const string AotritonExperimentalOn = "1";

    /// <summary>
    /// 速い動かし方（復号も GPU・注意機構の速い道）で起こすか＝起こす時と、報告に「速い／安全」と書く時の両方がここを見る。
    /// 開発の確かめ用の env が立っている回は偽（その回は本当に安全な形で動く）。
    /// </summary>
    public static bool FastPathOn(string? variant, bool safeMode) =>
        RadeonGenerations.IsFastPath(variant) && !safeMode && !CodecCpuTrial(variant) && !LegacyTrial(variant);

    /// <summary>開発の確かめ用＝復号だけ CPU に置く（<c>YWK_LAUNCHER_CODEC_CPU=1</c>）。</summary>
    private static bool CodecCpuTrial(string? variant) =>
        RuntimeVariants.UsesGpu(variant)
        && System.Environment.GetEnvironmentVariable("YWK_LAUNCHER_CODEC_CPU") == "1";

    /// <summary>開発の確かめ用＝旧世代の安全な形（モデル fp32・復号 CPU）で起こす（<c>YWK_LAUNCHER_LEGACY_RADEON=1</c>）。</summary>
    private static bool LegacyTrial(string? variant) =>
        RuntimeVariants.IsRocm(variant)
        && System.Environment.GetEnvironmentVariable("YWK_LAUNCHER_LEGACY_RADEON") == "1";

    /// <summary>
    /// wrapper への合図＝Radeon 用でも、モデルだけ fp32 を許す（復号が CPU の回に限る）。
    /// </summary>
    public const string RocmFp32Model = "YWK_ROCM_FP32_MODEL";

    /// <summary>
    /// モデルを fp32 で動かすか（<b>純関数</b>）＝旧世代の試作（RX 6000／RX 5700）の、「安全な動かし方」の回だけ。
    /// <para>
    /// Radeon 用は bf16 に固定してきた（8060S で fp32 が 11 倍遅かった＝遅さの元は GPU での復号）。
    /// 旧世代は、bf16 が「使える」と答えるのに落ちた、という他の方の報告が複数在る。
    /// v2.2.1 まではそれを理由に、いつも fp32＋復号 CPU で起こしていたが、遅くて実用に耐えないので、既定は
    /// ほかの世代と同じ bf16 にした（司令官の指示 2026-12-30）。落ちる機体は「安全な動かし方」で前の形に戻せる＝
    /// その形では復号が CPU なので、fp32 の遅さの元（GPU での復号）は通らない。
    /// どちらの形も旧世代の実機では確かめていない。
    /// </para>
    /// </summary>
    public static bool ModelInFp32(string? variant, bool safeMode = false) =>
        safeMode && RadeonGenerations.IsLegacy(variant);

    /// <summary>契約 ⑽＝ランチャが実際に開いた制御の口の番号（開けなかった回は載せない）。</summary>
    public const string ControlPort = "YWK_CONTROL_PORT";

    /// <summary>契約 ⑽ 10-3＝この起動で使う GPU の id（一覧と同じ綴り・判らない回は載せない）。</summary>
    public const string GpuId = "YWK_GPU_ID";
    public const string DataDir = "YWK_DATA_DIR";
    public const string WarmupOnStart = "YWK_WARMUP_ON_START";
    public const string WarmupStages = "YWK_WARMUP_STAGES";
    public const string WarmupVoices = "YWK_WARMUP_VOICES";
    public const string WarmupText = "YWK_WARMUP_TEXT";
    public const string PrecomputeOnStart = "YWK_PRECOMPUTE_ON_START";
    public const string HfHome = "HF_HOME";
    public const string HfHubOffline = "HF_HUB_OFFLINE";

    /// <summary>
    /// このアプリの pid（<b>親の見張り</b>＝裁定 2026-12-23）。wrapper はこの pid のプロセスを待ち、
    /// 消えたら自分で終わる（Job Object の道連れが効かなかった機体の 2 つ目の守り）。
    /// <b><see cref="Build"/> は載せない</b>＝あちらは純関数で、pid は起こす瞬間の事実である
    /// （<c>ServerProcess.BuildStartInfo</c> が載せる）。
    /// </summary>
    public const string ParentPid = "YWK_PARENT_PID";

    /// <summary>
    /// torch の device 番号の並べ方（<b>是正・2026-09-05</b>）。
    /// <para>
    /// <c>nvidia-smi</c> の <c>index</c> は <b>PCI バス順</b>だが、torch の既定は
    /// <c>CUDA_DEVICE_ORDER=FASTEST_FIRST</c> ＝<b>別の並び</b>である。ランチャは
    /// <c>nvidia-smi</c> の index をそのまま <c>cuda:N</c> に載せるので、2 台構成の NVIDIA 機では
    /// 同じ番号が別の個体を指しうる（この機体は Radeon 単騎なので実射では踏めない＝
    /// コードと CUDA の既定仕様からの是正）。
    /// </para>
    /// <para>
    /// <c>PCI_BUS_ID</c> を明示すれば 2 つの index 空間が揃う。<b>列挙の台本にも同じ物を載せる</b>
    /// （<c>Services/Gpu/GpuEnumerator</c>）＝torch 経路で数えた番号と起動時の番号も揃う。
    /// 揃ったことは <c>/ywk/status.device.uuid</c> と保存 UUID の突合で実測する
    /// （<c>ViewModels/StatusViewModel.DescribeGpuMismatch</c>）。
    /// </para>
    /// </summary>
    public const string CudaDeviceOrder = "CUDA_DEVICE_ORDER";

    /// <summary>
    /// torch に同梱のメモリ確保器（mimalloc）が、空いたページを OS に返すまでの猶予（ミリ秒）。
    /// <para>
    /// 上流の読み込みは、乱数で初期化した fp32 の重み（約 2.9 GiB）を一度作ってから捨てる。mimalloc はその領域を
    /// 握ったままにするので、子の working set が読み込み後も 2 GiB ほど太ったままになる（裁定 170 の実測＝RTX・
    /// 読み上げ 12 回の後で 4,233 MB → 2,098 MB）。<c>0</c>＝空いたらすぐ返す。
    /// mimalloc は c10.dll が読まれる時に環境変数を読むので、<b>子を起こす前に</b>載せる。
    /// </para>
    /// </summary>
    public const string MimallocPurgeDelay = "MIMALLOC_PURGE_DELAY";

    /// <summary><c>0</c>＝空いたページをすぐ OS に返す。</summary>
    public const string MimallocPurgeDelayNow = "0";

    /// <summary>
    /// numpy と scipy が同梱する行列計算（OpenBLAS）の、計算用スレッドの数。
    /// <para>
    /// OpenBLAS は読み込まれた時に、CPU のスレッド数ぶん（上限 24）の作業スレッドを起こし、1 本ごとに 32 MB の
    /// 作業域を確保する。numpy と scipy が別々に 1 組ずつ持つので、32 スレッドの機体では
    /// 32 MB × 23 本 × 2 組 ≒ 1.5 GB が、使われないまま子の確保（コミット）に載る（裁定 171 の実測＝
    /// 素の python で numpy と scipy を読むだけで 1,515 MB → <c>1</c> を置くと 36 MB）。
    /// 読み上げの計算は GPU の上で行うので、この行列計算は使っていない＝<c>1</c> にしても音はビット同一・所要も同じ。
    /// OpenBLAS は DLL が読まれる時に環境変数を読むので、<b>子を起こす前に</b>載せる。
    /// </para>
    /// </summary>
    public const string OpenBlasNumThreads = "OPENBLAS_NUM_THREADS";

    /// <summary><c>1</c>＝作業スレッドを起こさない（呼んだスレッドだけで計算する）。</summary>
    public const string OpenBlasNumThreadsOne = "1";

    /// <summary>MIOpen の探索の様態（Radeon（ROCm）だけ・裁定 157）。</summary>
    public const string MiopenFindMode = "MIOPEN_FIND_MODE";

    /// <summary><c>2</c>＝FAST＝find-db に無ければ即時モード（探索しない）。</summary>
    public const string MiopenFindModeFast = "2";

    /// <summary>torch の caching allocator の設定（ROCm 版の torch が読む名・裁定 160）。</summary>
    public const string HipAllocConf = "PYTORCH_HIP_ALLOC_CONF";

    /// <summary>torch の caching allocator の設定（CUDA 版の torch が読む名・裁定 160）。</summary>
    public const string CudaAllocConf = "PYTORCH_CUDA_ALLOC_CONF";

    /// <summary>
    /// <c>expandable_segments:True</c>＝塊を切り直して使い回す allocator。出力の長さごとに違う大きさの塊を
    /// 抱え込んで <c>reserved</c> が太り続けるのを止める（裁定 160＝本機で 7.1 GiB → 4.3 GiB・所要は不変）。
    /// </summary>
    public const string AllocConfExpandableSegments = "expandable_segments:True";

    /// <summary>
    /// RTX（CUDA・torch 2.10）の既定＝<c>garbage_collection_threshold:0.6</c>＝GPU メモリの 6 割を超えたら使っていない塊を
    /// 手放す（wrapper が <c>set_per_process_memory_fraction(0.99)</c> で有効にする＝1.0 は torch では「上限なし」で
    /// 収集が止まる〔検分の是正 3〕）。Windows の torch 2.10 は
    /// expandable_segments を受け付けない（裁定 160・検分の是正）ので、断片化の伸びはこちらで頭打ちにする。
    /// </summary>
    public const string AllocConfCudaDefault = "garbage_collection_threshold:0.6";

    /// <summary>ROCm ランタイム（amdhip64）が解放済みの塊を溜め置く上限（MB）。Radeon 版だけ（裁定 160）。</summary>
    public const string GpuResourceCacheSize = "GPU_RESOURCE_CACHE_SIZE";

    /// <summary><c>0</c>＝溜め置かない＝hipFree した分はその場で OS へ返る。</summary>
    public const string GpuResourceCacheSizeOff = "0";

    /// <summary>GPU メモリの上限（MiB）＝設定 <c>gpuMemoryLimitGiB</c>×1024。0 のときは載せない（裁定 160）。</summary>
    public const string GpuMemoryLimitMib = "YWK_GPU_MEMORY_LIMIT_MIB";

    /// <summary>
    /// 上限があるときだけ allocator に足す＝上限の 8 割を超えたら使っていない塊を先に手放す
    /// （torch は <c>set_per_process_memory_fraction</c> が入っているときだけこれを見る）。
    /// </summary>
    public const string AllocConfGarbageCollection = "garbage_collection_threshold:0.8";

    /// <summary><see cref="CudaDeviceOrder"/> に載せる値。</summary>
    public const string PciBusIdOrder = "PCI_BUS_ID";

    /// <summary>参照なしの話者名（契約 ⑷ 4-2・裁定 16）。</summary>
    public const string DefaultVoiceId = "デフォルト";

    /// <summary>
    /// device 文字列を組む（<c>cuda:N</c>／<c>cpu</c>）。
    /// <b>UUID→index の解決は呼ぶ側</b>（<see cref="GpuResolver"/>）＝ここは形だけを作る。
    /// </summary>
    public static string DeviceString(string variant, int? gpuIndex)
    {
        if (RuntimeVariants.IsCpu(variant))
        {
            return "cpu";
        }

        var index = gpuIndex ?? 0;
        if (index < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(gpuIndex), gpuIndex, "GPU の index は 0 以上。");
        }

        // ROCm の torch も device type を cuda と名乗る（契約 ⑹）＝rocm 変種でも cuda:N。
        return "cuda:" + index.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// 差分の env を組む（**純関数**）。<paramref name="gpuIndex"/> は
    /// UUID を解決した結果（CPU 変種なら null でよい）。
    /// </summary>
    public static IReadOnlyDictionary<string, string> Build(
        LauncherSettings settings,
        AppPaths paths,
        int? gpuIndex,
        bool offlineHuggingFace = true)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(paths);

        var variant = settings.Variant;

        // **Radeon 用は、選んだ板だけを子に見せる**（両対応版・2026-12-24）＝内蔵の Radeon と外付けの Radeon が
        // 両方在る機体で、使わない方の板が見えているだけで初期化が失敗した、という他人の機体の報告が複数在る。
        // `HIP_VISIBLE_DEVICES` に板の番号を渡すと、子からはその 1 枚だけが 0 番として見える
        // （この機体の Radeon 8060S で、=0 は今までどおり・=1 は 0 枚になる事を確かめた）。
        // だから device は必ず cuda:0。板が 1 枚の機体では、今までと同じ物が同じ番号で載る。
        var hideOthers = RuntimeVariants.IsRocm(variant) && gpuIndex is int;
        var device = hideOthers ? DeviceString(variant, 0) : DeviceString(variant, gpuIndex);

        // **gfx1151 以外の Radeon も、音声の復号を GPU に置く**（司令官の指示 2026-12-30＝「安全側に倒した箇所を速度に
        // 寄せる」）。v2.2.1 までは、画面が数秒おきに真っ暗になった・ドライバが時間切れになった、という他の方の
        // 報告を理由に CPU に置いていた（司令塔の判断 2026-12-24）。RX 7600 の実機では復号が 4〜10 秒 →
        // 0.1〜0.5 秒になり、暗転も時間切れも出なかった。問題が出た機体は、設定の「安全な動かし方」
        // （`RadeonSafeMode`）で v2.2.1 と同じ形へ戻せる。旧世代（RX 6000／5700）も同じ（戻した形はモデルも fp32）。
        // 開発の確かめ用＝env `YWK_LAUNCHER_CODEC_CPU=1` で、どの世代でも「復号だけ CPU」（＝v2.2.1 の形）を、
        // env `YWK_LAUNCHER_LEGACY_RADEON=1` で旧世代の安全な形（モデル fp32・復号 CPU）を試せる。
        var legacyTrial = LegacyTrial(variant);
        var fp32Model = ModelInFp32(variant, settings.RadeonSafeMode) || legacyTrial;
        var codecDevice = CodecOnCpu(variant, settings.RadeonSafeMode) || legacyTrial || CodecCpuTrial(variant)
            ? "cpu"
            : device;

        var env = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [Host] = "127.0.0.1",
            [Port] = settings.Port.ToString(CultureInfo.InvariantCulture),

            // 1 プロセス 1 デバイス。model と codec の 2 本に同時に載せる（受け入れ条件 D-2）。
            [ModelDevice] = device,
            [CodecDevice] = codecDevice,

            [Variant] = RuntimeVariants.ServerLabel(variant),
            [DataDir] = paths.DataDir,
            [VoicesDir] = paths.VoicesDir,
            [VoiceAliasesFile] = paths.VoicesJsonPath,
            [EmptyCacheInterval] = settings.EmptyCacheInterval.ToString(CultureInfo.InvariantCulture),
            [HfHome] = string.IsNullOrWhiteSpace(settings.HfHome) ? paths.HfHomeDir : settings.HfHome.Trim(),

            // 取得が済んだ後は必ずオフライン（裁定 8＝取得は台帳の路 1 本）。
            [HfHubOffline] = offlineHuggingFace ? "1" : "0",

            // これらは ._pth 環境の子にも効かせる（verify-runtime.ps1 と同じ 4 本）。
            ["PYTHONUTF8"] = "1",
            ["PYTHONDONTWRITEBYTECODE"] = "1",
            ["PYTHONUNBUFFERED"] = "1",
            ["PYTHONIOENCODING"] = "utf-8",
        };

        // 子のメインメモリ＝捨てた重みの領域をすぐ OS に返させる（裁定 170）。親の環境に同じ名が在れば、そちらを通す
        // （試す時に値を変えられるように）。mimalloc は torch の同梱物なので、torch の無い一式には載せない。
        if (RuntimeVariants.UsesTorch(variant)
            && string.IsNullOrEmpty(Environment.GetEnvironmentVariable(MimallocPurgeDelay)))
        {
            env[MimallocPurgeDelay] = MimallocPurgeDelayNow;
        }

        // 子の確保（コミット）＝numpy と scipy の行列計算の作業スレッドを起こさせない（裁定 171）。
        // モデルも復号も GPU に載る形だけ＝そこでは、この行列計算を使っていない事を確かめてある。
        // 復号を CPU に置く形（「安全な動かし方」の Radeon）と CPU 変種は、確かめていないので今のまま。
        // CPU（高速）は載せる＝計算するのは C++ の子で、python の側の numpy は波形の並べ替えにしか使わない。
        // 親の環境に同じ名が在れば、そちらを通す（試す時に値を変えられるように）。
        if (((RuntimeVariants.UsesGpu(variant) && codecDevice != "cpu") || RuntimeVariants.IsCpuFast(variant))
            && string.IsNullOrEmpty(Environment.GetEnvironmentVariable(OpenBlasNumThreads)))
        {
            env[OpenBlasNumThreads] = OpenBlasNumThreadsOne;
        }

        if (hideOthers)
        {
            env[HipVisibleDevices] = gpuIndex!.Value.ToString(CultureInfo.InvariantCulture);
        }

        // GPU を使う変種は index の並べ方を明示する（nvidia-smi の PCI バス順に揃える）。
        // CPU 変種には要らない（device を数えない）。
        if (RuntimeVariants.UsesGpu(variant))
        {
            env[CudaDeviceOrder] = PciBusIdOrder;
        }

        // Radeon（ROCm）だけ＝MIOpen の「初見の形ごとのカーネル探索」を止める（裁定 157・司令官の指示 2026-09-13）。
        // 探索は decode_latent＋透かしで 1 発 6〜8 秒（出力の長さが初めての回ごと）で、FAST（即時モード）にすると
        // 初回 0.55〜2.89 秒・定常は同等（本機の実測）。CUDA 変種には効かない環境変数なので載せない。
        if (RuntimeVariants.IsRocm(variant))
        {
            env[MiopenFindMode] = MiopenFindModeFast;
        }

        // gfx1151 以外の Radeon＝注意機構の速い道を開ける（司令官の指示 2026-12-30）。「安全な動かし方」の回と、
        // 確かめ用の env で復号を CPU に置く回は載せない＝v2.2.1 と同じ形になる。gfx1151 にも載せない。
        // 親の環境に同じ名が在れば、そちらを通す（試す時に値を変えられるように）。
        if (FastPathOn(variant, settings.RadeonSafeMode)
            && string.IsNullOrEmpty(Environment.GetEnvironmentVariable(AotritonExperimental)))
        {
            env[AotritonExperimental] = AotritonExperimentalOn;
        }

        // torch の caching allocator の設定（裁定 160・司令官の指示 2026-09-24・検分の是正）。
        // ⑴ torch は PYTORCH_CUDA_ALLOC_CONF → PYTORCH_HIP_ALLOC_CONF → PYTORCH_ALLOC_CONF の順に**最初に在る名**を読むので、
        //    両方に同じ値を載せる（片方だけだと、親の環境から継いだ CUDA の名が Radeon で勝つ）。
        // ⑵ Radeon（ROCm・torch 2.13）＝expandable_segments:True＝塊を切り直して使い回す＝出力の長さごとに違う大きさの
        //    塊で reserved が太り続けるのを止める（本機の実測＝7.1 GiB → 4.3 GiB・所要不変）。
        // ⑶ RTX（CUDA・torch 2.10）＝Windows では expandable_segments を受け付けない（PYTORCH_C10_DRIVER_API_SUPPORTED が
        //    非 Windows 限定＝警告 1 行を出して無視する）ので載せない。代わりに garbage_collection_threshold:0.6＝
        //    GPU メモリの 6 割を超えたら使っていない塊を手放す（wrapper が set_per_process_memory_fraction(0.99) で有効化＝
        //    1.0 は torch では「上限なし」で収集が止まる〔検分の是正 3〕）。
        //    8 GB で 8 時間級の配信の「99 %」を頭打ちにする見込み＝RTX 機では未計測。CPU 変種には要らない。
        // ⑷ 上限（gpuMemoryLimitGiB・0＝制限しない）が在れば MiB で渡し、閾値を 0.8（上限比）に上げる。閾値が効くのは
        //    CUDA の道だけ＝ROCm の expandable segments は収集の対象外で、上限は塊の unmap と OOM で守られる。
        if (RuntimeVariants.UsesGpu(variant))
        {
            var allocConf = RuntimeVariants.IsRocm(variant) ? AllocConfExpandableSegments : AllocConfCudaDefault;
            if (settings.GpuMemoryLimitGiB > 0)
            {
                env[GpuMemoryLimitMib] = (settings.GpuMemoryLimitGiB * 1024L).ToString(CultureInfo.InvariantCulture);
                allocConf = RuntimeVariants.IsRocm(variant)
                    ? AllocConfExpandableSegments + "," + AllocConfGarbageCollection
                    : AllocConfGarbageCollection;
            }

            env[CudaAllocConf] = allocConf;
            env[HipAllocConf] = allocConf;

            if (RuntimeVariants.IsRocm(variant))
            {
                // Radeon（ROCm）だけ＝Windows の ROCm ランタイムは hipFree された塊をプロセス内に溜め置き、同じ大きさの
                // 要求にしか使い回さない（上限 ≈10 GiB・本機の実測）。torch が塊を手放すたびに OS 側の占有は増える一方
                // になる（裁定 110 で「原因不明」だった 13〜15 GiB の伸び）。0 で溜め置きを止める。
                env[GpuResourceCacheSize] = GpuResourceCacheSizeOff;
            }
        }

        // 精度＝既定は device 連動（裁定 7）に任せて<b>載せない</b>。
        // rocm 変種は載せてはいけない（fp32 なら wrapper が exit 2＝裁定 5・36）。
        var precision = settings.EffectivePrecision();
        if (precision is not null)
        {
            env[ModelPrecision] = precision;
            env[CodecPrecision] = precision;
        }

        // 旧世代（RX 6000／RX 5700）の安全な形＝モデルだけ fp32。復号は CPU（上）なので精度は載せない。
        if (fp32Model)
        {
            env[ModelPrecision] = "fp32";
            env[RocmFp32Model] = "1";
        }

        // 起動時暖機。ランチャは原則 POST /ywk/warmup を明示で叩くが（契約 ⑺ 7-2）、
        // 設定で ON のときは env でも撃てるようにしておく（ready 直後に 1 回）。
        if (settings.WarmupOnStart)
        {
            env[WarmupOnStart] = "1";
            if (settings.WarmupStages.Count > 0)
            {
                env[WarmupStages] = string.Join(
                    ",",
                    settings.WarmupStages.Select(s => s.ToString("0.###", CultureInfo.InvariantCulture)));
            }

            if (settings.WarmupVoices.Count > 0)
            {
                env[WarmupVoices] = string.Join(",", settings.WarmupVoices);
            }

            if (!string.IsNullOrWhiteSpace(settings.WarmupText))
            {
                env[WarmupText] = settings.WarmupText.Trim();
            }
        }

        // 事前計算＝未設定なら wrapper が変種で決める（rocm-* は 1）。明示すれば両方向に上書き。
        // CPU（高速）には参照潜在が無いので載せない。
        if (settings.PrecomputeOnStart is bool precompute && !RuntimeVariants.IsCpuFast(variant))
        {
            env[PrecomputeOnStart] = precompute ? "1" : "0";
        }

        // CPU（高速）だけ＝子（irodori-cpu）の在り処と動かし方（docs/design/cpu-fast.md §3）。
        // 檔が在るかはここでは見ない（純関数）＝無ければ wrapper が 1 行を出して終了コード 2 で止まる。
        if (RuntimeVariants.IsCpuFast(variant))
        {
            env[CpuFastExe] = paths.CpuFastExePath;
            env[CpuFastModel] = paths.CpuFastModelPath;
            env[CpuFastDecoder] = CpuFastOptions.NormalizeDecoder(settings.CpuFastDecoder);

            // 切の回も 0 を書く＝親の環境に残っている値を引き継がせない（画面の印と動きを食い違わせない）。
            env[CpuFastFixCaptionVoice] = settings.CpuFastFixCaptionVoice ? "1" : "0";

            var threads = CpuFastOptions.NormalizeThreads(settings.CpuFastThreads);
            if (threads > 0)
            {
                env[CpuFastThreads] = threads.ToString(CultureInfo.InvariantCulture);
            }
        }

        return env;
    }
}
