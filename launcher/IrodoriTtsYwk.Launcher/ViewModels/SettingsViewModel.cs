using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using IrodoriTtsYwk.Launcher.Contracts;
using IrodoriTtsYwk.Launcher.Mvvm;
using IrodoriTtsYwk.Launcher.Services.Gpu;
using IrodoriTtsYwk.Launcher.Services.Ledger;

namespace IrodoriTtsYwk.Launcher.ViewModels;

/// <summary>
/// 設定（設計書 §3・§5・裁定 65・67・69）。
/// <para>
/// <b>編集は写しの上で行い、「適用」で初めて本物へ書く</b>（<see cref="LauncherSettings.Clone"/>）＝
/// 途中の半端な値（空のポート・綴り違いの変種）が走っているサーバの env に混ざらない。
/// 「取り消し」は写しを捨てるだけである。
/// </para>
/// <para>
/// <b>精度は Radeon 版では触らせない</b>（裁定 5・36＝<c>rocm-*</c> に fp32 を載せると
/// wrapper が exit 2 で止まる）。<b>変種の自動切替はしない</b>（裁定 4）＝ドライバが下限に
/// 届かないときも「勧める」だけで、選ぶのは利用者である。
/// </para>
/// </summary>
public sealed class SettingsViewModel : ObservableObject
{
    private readonly LauncherSettings _live;
    private readonly ISettingsStore _store;
    private readonly AppPaths _paths;
    private readonly IGpuEnumerator? _gpuEnumerator;
    private readonly IDriverCheck _driverCheck;

    private LauncherSettings _draft;
    private string _warmupStagesText;
    private string _warmupVoicesText;
    private string _message = string.Empty;
    private string _driverText = UiText.Missing;
    private string _gpuMessage = string.Empty;
    private GpuInfo? _selectedGpu;
    private string? _knownDriverVersion;
    private bool _dirty;
    private int _cacheFiles;
    private long _cacheBytes;
    private string _cacheMessage = string.Empty;
    private readonly Services.Security.SmartAppControlState _smartAppControl;

    /// <summary>OS のアダプタ一覧（1 度数えたら持つ＝名前と専用メモリは動かない・裁定 160）。</summary>
    private IReadOnlyList<GpuAdapterInfo>? _adapters;

    /// <param name="smartAppControl">
    /// この機体の Smart App Control（<c>decisions.md</c> 140・v2.0.2）＝
    /// 読むのは <see cref="AppServices"/> の側で、ここは<b>渡された事実を 1 行にするだけ</b>。
    /// 既定は「無効」＝<b>渡されない回に警告を出さない</b>。
    /// </param>
    public SettingsViewModel(
        LauncherSettings settings,
        ISettingsStore store,
        AppPaths paths,
        IGpuEnumerator? gpuEnumerator,
        IDriverCheck driverCheck,
        Services.Security.SmartAppControlState smartAppControl =
            Services.Security.SmartAppControlState.Off)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(driverCheck);

        _live = settings;
        _store = store;
        _paths = paths;
        _gpuEnumerator = gpuEnumerator;
        _driverCheck = driverCheck;
        _smartAppControl = smartAppControl;

        _draft = settings.Clone();
        _warmupStagesText = WarmupStagesText.Format(_draft.WarmupStages);
        _warmupVoicesText = string.Join(", ", _draft.WarmupVoices);

        Flavor = ReleaseFlavors.Detect(ReleaseFlavors.LedgerNames(paths.LedgerDir));
        VariantChoices = AppServices.RuntimeChoices(paths);

        RefreshGpusCommand = new AsyncRelayCommand(RefreshGpusAsync);
        GpuMemoryLimitAdviceCommand = new RelayCommand(
            UseRecommendedGpuMemoryLimit, () => GpuMemoryLimitAdviceVisible && !GpuMemoryLimitIsRecommended);
        ApplyCommand = new RelayCommand(Apply, () => IsDirty);
        RevertCommand = new RelayCommand(Revert, () => IsDirty);
        ClearCacheCommand = new RelayCommand(ClearCache, () => CacheBytes > 0);

        // 捕れなかった例外を握り潰さない（§20-5 ⑴）。
        RefreshGpusCommand.Faulted += (_, line) => GpuMessage = TryViewModel.Fold(UiStrings.SettingsGpuNotFound, line);

        UpdateDriverText();
        RefreshCache();
    }

    /// <summary>このリリースが持つ変種（裁定 5＝Radeon 版に CUDA の選択肢は出さない）。</summary>
    public ReleaseFlavor Flavor { get; }

    /// <summary>変種の選択肢（台帳が在る物だけ）。</summary>
    public IReadOnlyList<string> VariantChoices { get; }

    /// <summary>列挙した GPU。</summary>
    public ObservableCollection<GpuInfo> Gpus { get; } = [];

    /// <summary>精度の選択肢（上級者・null＝device 連動に任せる＝裁定 7）。</summary>
    public static IReadOnlyList<string> PrecisionChoices => ["（おまかせ・既定）", "bf16", "fp16", "FP32"];

    public AsyncRelayCommand RefreshGpusCommand { get; }

    public RelayCommand ApplyCommand { get; }

    public RelayCommand RevertCommand { get; }

    /// <summary>編集中の写し（画面はこれに束縛する）。</summary>
    public LauncherSettings Draft => _draft;

    /// <summary>書いていない変更があるか。</summary>
    public bool IsDirty
    {
        get => _dirty;
        private set
        {
            if (SetProperty(ref _dirty, value))
            {
                ApplyCommand.RaiseCanExecuteChanged();
                RevertCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string Message
    {
        get => _message;
        private set => SetProperty(ref _message, value);
    }

    /// <summary>
    /// <b>Smart App Control の 1 行</b>（<c>decisions.md</c> 140・v2.0.2）＝
    /// 詳細（上級者向け）の中に<b>状態だけ</b>を出す。無効な機体では出さない（<c>false</c>）。
    /// <para>
    /// <b>帯には常時出さない</b>（憲章 原則 7・「no nagging」）＝有効でもサーバが立って音が出る
    /// 機体は在る（「デフォルト」の声だけを使う間は scipy の拡張が読まれない）。
    /// 出すのは<b>止められた回の帯</b>と、この 1 行の 2 面だけである。
    /// </para>
    /// </summary>
    public bool ShowSmartAppControl => SmartAppControlNotice.StatusLine(_smartAppControl) is not null;

    /// <summary>その 1 行（無効な機体では空）。</summary>
    public string SmartAppControlText =>
        SmartAppControlNotice.StatusLine(_smartAppControl) ?? string.Empty;

    /// <summary>
    /// その註（有効だと何が起きるかを 1 行で言う）。
    /// <b>状態で言い切りが変わる</b>（是正・検分 low 6）＝有効なら言い切り、評価中なら「ことがあります」。
    /// </summary>
    public string SmartAppControlNote =>
        SmartAppControlNotice.StatusNote(_smartAppControl) ?? string.Empty;

    /// <summary>ドライバ検査の 1 行（設計書 §3・受け入れ条件の「ドライバ」行）。</summary>
    public string DriverText
    {
        get => _driverText;
        private set => SetProperty(ref _driverText, value);
    }

    public string GpuMessage
    {
        get => _gpuMessage;
        private set => SetProperty(ref _gpuMessage, value);
    }

    public GpuInfo? SelectedGpu
    {
        get => _selectedGpu;
        set
        {
            if (!SetProperty(ref _selectedGpu, value))
            {
                return;
            }

            if (value is not null)
            {
                // 保存するのは UUID（裁定 34）。名前は見つからないときの告知にしか使わない。
                _draft.GpuUuid = value.Uuid;
                _draft.GpuName = value.Name;
                Touch();
                UpdateDriverText();
            }

            // 選んだ板が替われば専用メモリも替わる＝おすすめを引き直す（裁定 160）。
            RaiseGpuMemoryLimitAdvice();
        }
    }

    public string Variant
    {
        get => _draft.Variant;
        set
        {
            if (string.IsNullOrWhiteSpace(value) || string.Equals(_draft.Variant, value, StringComparison.Ordinal))
            {
                return;
            }

            // **変種を選んだ瞬間に既定を敷く**（裁定 65・設計書 §5・是正・検分）＝
            // 生の代入だと <see cref="Services.Settings.SettingsDefaults.ApplyVariant"/> が
            // どこからも呼ばれず、Radeon に替えても暖機の既定 ON が入らない・
            // cpu に替えても GPU の UUID／名が残る、という穴が開いたままになる。
            // 写しに敷くので、画面の錠（暖機・精度・事前計算）もその場で新しい既定を映す。
            Services.Settings.SettingsDefaults.ApplyVariant(_draft, value);

            // **選んだのは利用者である**（決裁 135 ⑵・是正・検分）＝この 1 箇所と
            // ウィザードの一覧だけが真を書く（アプリが勧めて決めた回は書かない）。
            _draft.VariantChosenByUser = true;

            RaisePropertyChanged();
            RaisePropertyChanged(nameof(VariantDisplayName));
            RaisePropertyChanged(nameof(WarmupOnStart));
            RaisePropertyChanged(nameof(PrecisionChoice));
            RaisePropertyChanged(nameof(PrecomputeOnStart));
            RaisePropertyChanged(nameof(VariantBlocked));
            RaisePropertyChanged(nameof(VariantBlockReason));
            RaisePropertyChanged(nameof(PrecisionEnabled));
            RaisePropertyChanged(nameof(PrecisionNote));
            RaisePropertyChanged(nameof(PrecomputeNote));
            RaisePropertyChanged(nameof(ReadyTimeoutNote));

            RaiseCpuFast();
            RaisePropertyChanged(nameof(IsRadeonFastPath));

            // CPU で動かす回はおすすめを出さない（上限そのものが env に載らない）＝裁定 160。
            RaiseGpuMemoryLimitAdvice();
            Touch();
            UpdateDriverText();
        }
    }

    public string VariantDisplayName => RuntimeVariants.DisplayName(_draft.Variant);

    /// <summary>
    /// <b>いま選んでいる変種はこのドライバでは動かない</b>（裁定 126 の B）＝
    /// 真の間は「適用」が断る（<see cref="Apply"/>）。ドライバの版は<b>選んでいる GPU</b>＝
    /// 「数え直す」を押した回の値、押していなければ<see cref="KnownDriverVersion"/>＝
    /// ウィザードの検分と起動時の列挙で読めた値から読む（<c>nvidia-smi</c> 経路でだけ埋まる＝
    /// AMD 機では読めず、<b>読めなければ止めない</b>）。
    /// </summary>
    public bool VariantBlocked => VariantBlockReason is not null;

    /// <summary>断る理由の 1 行（通るなら null）。</summary>
    public string? VariantBlockReason => VariantRecommendation.BlockReason(
        VariantChoices, _draft.Variant, _selectedGpu?.DriverVersion ?? KnownDriverVersion);

    /// <summary>
    /// <b>ランチャが既に知っているドライバの版</b>（<see cref="MainViewModel"/> が差す・
    /// 読めていなければ null）。
    /// <para>
    /// <b>なぜ要るか</b>（是正・検分）＝<see cref="Gpus"/>／<see cref="SelectedGpu"/> は
    /// 「数え直す」の釦を押した回にしか埋まらない。つまり<b>設定頁を開いただけの利用者には
    /// ドライバが 1 度も読まれず</b>、下限未満の変種（司令官の機体なら 537.58 の cu130）が
    /// そのまま「適用」できてしまい、次の「サーバ起動」で門に断られる＝裁定 126 の B が
    /// 塞いだはずの行き止まりが設定頁に残っていた。ウィザードの検分と起動時の列挙で読めた版を
    /// ここへ渡し、選んだ GPU が在ればそちらを優先する。
    /// </para>
    /// </summary>
    public string? KnownDriverVersion
    {
        get => _knownDriverVersion;
        set
        {
            if (string.Equals(_knownDriverVersion, value, StringComparison.Ordinal))
            {
                return;
            }

            _knownDriverVersion = value;
            UpdateDriverText();
        }
    }

    /// <summary>精度を触らせるか（Radeon 版は bf16 固定＝裁定 5・36）。</summary>
    public bool PrecisionEnabled => RuntimeVariants.AllowsPrecisionOverride(_draft.Variant);

    public string PrecisionNote => PrecisionEnabled
        ? UiStrings.SettingsPrecisionAuto
        : IsCpuFast ? UiStrings.SettingsPrecisionCpuFast : UiStrings.SettingsPrecisionFixed;

    // ---- CPU（高速）だけの欄（docs/design/cpu-fast.md §7） ------------------------

    /// <summary>
    /// 編集中の動かし方が CPU（高速）か＝真の間は、GPU・精度・声の下ごしらえの欄を畳み、
    /// スレッド数・音質・人物像の声の固定の 3 つを出す。
    /// </summary>
    public bool IsCpuFast => RuntimeVariants.IsCpuFast(_draft.Variant);

    /// <summary>GPU と torch の動かし方でだけ意味の在る欄を出すか。</summary>
    public bool GpuFieldsVisible => !IsCpuFast;

    /// <summary>動かし方の註＝変えると何をどれだけ落とすか。</summary>
    public string VariantCostNote =>
        IsCpuFast ? UiStrings.SettingsVariantNoteCpuFast : UiStrings.SettingsVariantNote;

    /// <summary>この機体の論理プロセッサの数（試験は差し替える）。</summary>
    public int LogicalProcessors { get; init; } = Environment.ProcessorCount;

    /// <summary>スレッド数の一覧（機体に在る分まで）。</summary>
    public IReadOnlyList<CpuFastChoice<int>> CpuFastThreadChoices =>
        CpuFastOptions.ThreadChoices(LogicalProcessors, _draft.CpuFastThreads);

    /// <summary>使うスレッド数（0＝自動）。</summary>
    public int CpuFastThreads
    {
        get => _draft.CpuFastThreads;
        set
        {
            if (_draft.CpuFastThreads == value)
            {
                return;
            }

            _draft.CpuFastThreads = value;
            RaisePropertyChanged();
            Touch();
        }
    }

    /// <summary>音質の 3 択。</summary>
    public static IReadOnlyList<CpuFastChoice<string>> CpuFastDecoderChoices => CpuFastOptions.DecoderChoices;

    /// <summary>復号器（保存する綴り）。</summary>
    public string CpuFastDecoder
    {
        get => CpuFastOptions.NormalizeDecoder(_draft.CpuFastDecoder);
        set
        {
            // 一覧が作り直される間に null が来る事が在る＝選び直しと読まない。
            if (string.IsNullOrWhiteSpace(value)
                || string.Equals(_draft.CpuFastDecoder, value, StringComparison.Ordinal))
            {
                return;
            }

            _draft.CpuFastDecoder = value;
            RaisePropertyChanged();
            Touch();
        }
    }

    /// <summary>人物像（言葉）と seed だけの声を 1 度作って使い続けるか（既定は切）。</summary>
    public bool CpuFastFixCaptionVoice
    {
        get => _draft.CpuFastFixCaptionVoice;
        set
        {
            if (_draft.CpuFastFixCaptionVoice == value)
            {
                return;
            }

            _draft.CpuFastFixCaptionVoice = value;
            RaisePropertyChanged();
            Touch();
        }
    }

    // ---- gfx1151 以外の Radeon だけの欄 ------------------------------------------------

    /// <summary>編集中の動かし方が、速い動かし方が既定の世代（gfx1151 以外の Radeon）か＝真の間だけ、戻す欄を出す。</summary>
    public bool IsRadeonFastPath => RadeonGenerations.IsFastPath(_draft.Variant);

    /// <summary>安全な動かし方（復号は CPU・注意機構の速い道なし）で起こすか（既定は切）。</summary>
    public bool RadeonSafeMode
    {
        get => _draft.RadeonSafeMode;
        set
        {
            if (_draft.RadeonSafeMode == value)
            {
                return;
            }

            _draft.RadeonSafeMode = value;
            RaisePropertyChanged();
            Touch();
        }
    }

    private void RaiseCpuFast()
    {
        RaisePropertyChanged(nameof(IsCpuFast));
        RaisePropertyChanged(nameof(GpuFieldsVisible));
        RaisePropertyChanged(nameof(VariantCostNote));
        RaisePropertyChanged(nameof(CpuFastThreadChoices));
        RaisePropertyChanged(nameof(CpuFastThreads));
        RaisePropertyChanged(nameof(CpuFastDecoder));
        RaisePropertyChanged(nameof(CpuFastFixCaptionVoice));
    }

    /// <summary>精度の選択（「（device 連動・既定）」＝載せない）。</summary>
    public string PrecisionChoice
    {
        get => string.IsNullOrWhiteSpace(_draft.Precision) ? PrecisionChoices[0] : _draft.Precision;
        set
        {
            var next = string.IsNullOrWhiteSpace(value) || value == PrecisionChoices[0] ? null : value;
            if (string.Equals(_draft.Precision, next, StringComparison.Ordinal))
            {
                return;
            }

            _draft.Precision = next;
            RaisePropertyChanged();
            Touch();
        }
    }

    public int Port
    {
        get => _draft.Port;
        set
        {
            if (_draft.Port == value)
            {
                return;
            }

            _draft.Port = value;
            RaisePropertyChanged();
            RaisePropertyChanged(nameof(PortNote));
            Touch();
        }
    }

    /// <summary>ポートの注記（裁定 2・52）。</summary>
    public string PortNote => _draft.Port == LauncherSettings.DefaultPort
        ? "ふつうは触りません（" + LauncherSettings.DefaultPort.ToString(CultureInfo.InvariantCulture) + "）。"
        : "ふつうと違う番号にしています。読み分けちゃん2 の側も同じ番号にしてください。";

    public bool WarmupOnStart
    {
        get => _draft.WarmupOnStart;
        set
        {
            if (_draft.WarmupOnStart == value)
            {
                return;
            }

            _draft.WarmupOnStart = value;
            RaisePropertyChanged();
            Touch();
        }
    }

    /// <summary>暖機の段（秒・カンマ区切り）。</summary>
    public string WarmupStagesInput
    {
        get => _warmupStagesText;
        set
        {
            if (SetProperty(ref _warmupStagesText, value))
            {
                Touch();
            }
        }
    }

    /// <summary>暖機で撃つ話者（カンマ区切り）。</summary>
    public string WarmupVoicesInput
    {
        get => _warmupVoicesText;
        set
        {
            if (SetProperty(ref _warmupVoicesText, value))
            {
                Touch();
            }
        }
    }

    /// <summary>参照潜在キャッシュ（裁定 65・67 ⑴）。null＝変種の既定。</summary>
    public bool? PrecomputeOnStart
    {
        get => _draft.PrecomputeOnStart;
        set
        {
            if (_draft.PrecomputeOnStart == value)
            {
                return;
            }

            _draft.PrecomputeOnStart = value;
            RaisePropertyChanged();
            RaisePropertyChanged(nameof(PrecomputeNote));
            Touch();
        }
    }

    public string PrecomputeNote
    {
        get
        {
            var effective = _draft.EffectivePrecomputeOnStart();
            var head = _draft.PrecomputeOnStart is null
                ? "おまかせ（いまは " + (RuntimeVariants.PrecomputeOnStartDefault(_draft.Variant) ? "ON" : "OFF") + "）。"
                : "自分で決めています。";
            return head + " いまは " + (effective ? "ON" : "OFF")
                + "。ON にすると、声を切り替えるときの待ちが減ります。";
        }
    }

    /// <summary>裁定 69＝設定項目・初期値 0。</summary>
    public int EmptyCacheInterval
    {
        get => _draft.EmptyCacheInterval;
        set
        {
            if (_draft.EmptyCacheInterval == value)
            {
                return;
            }

            _draft.EmptyCacheInterval = value;
            RaisePropertyChanged();
            RaisePropertyChanged(nameof(EmptyCacheNote));
            Touch();
        }
    }

    public string EmptyCacheNote => _draft.EmptyCacheInterval == 0
        ? "0＝合成のたびには解放しません（既定）。GPU メモリに上限を決めたいときは「GPU メモリの上限」を使います。"
        : "この回数ごとに GPU のキャッシュを解放します（合成のたびに少し遅くなります）。";

    /// <summary>GPU メモリの上限（GiB・0＝制限しない・裁定 160＝詳細の 7 行目）。</summary>
    public int GpuMemoryLimitGiB
    {
        get => _draft.GpuMemoryLimitGiB;
        set
        {
            if (_draft.GpuMemoryLimitGiB == value)
            {
                return;
            }

            _draft.GpuMemoryLimitGiB = value;
            RaisePropertyChanged();
            RaisePropertyChanged(nameof(GpuMemoryLimitNote));
            RaiseGpuMemoryLimitAdvice();
            Touch();
        }
    }

    /// <summary>9 行目の註＝0 なら「制限しません」、それ以外は量と代金（長い文が失敗しうる）を告げる。</summary>
    public string GpuMemoryLimitNote => _draft.GpuMemoryLimitGiB <= 0
        ? UiStrings.SettingsGpuMemoryLimitNoteOff
        : string.Format(CultureInfo.InvariantCulture, UiStrings.SettingsGpuMemoryLimitNoteOnFormat, _draft.GpuMemoryLimitGiB);

    // ---- 9 行目のおすすめ（裁定 160＝司令官の指示 2026-09-24） --------------------

    /// <summary>
    /// OS のアダプタ一覧を数える口（実機は <c>DxgiGpuAdapters</c>＝<see cref="MainViewModel"/> が差す。
    /// <b>差されていなければおすすめは出ない</b>＝試験は偽物を差す）。
    /// <para>
    /// <b>専用メモリしか見ない</b>（司令官の指示 2026-09-24＝「共有メモリは判定の材料に使わないでね。」）＝
    /// <c>GpuInfo.TotalMemoryBytes</c> は AMD 機では共有ぶんが混ざるので、この口が正本である。
    /// </para>
    /// </summary>
    public Services.Gpu.IGpuAdapterInfoSource? AdapterSource { get; set; }

    /// <summary>〔おすすめの値にする〕＝<b>写しに入れるだけ</b>（本物に届くのは〔適用〕である）。</summary>
    public RelayCommand GpuMemoryLimitAdviceCommand { get; }

    /// <summary>選んでいる GPU の<b>専用</b>メモリ（判らなければ null）。</summary>
    private long? DedicatedBytes =>
        Services.Gpu.GpuMemoryLimitAdvice.DedicatedBytes(_selectedGpu, _adapters);

    /// <summary>おすすめの上限（GiB・0＝要らない）。</summary>
    public int GpuMemoryLimitRecommendation =>
        Services.Gpu.GpuMemoryLimitAdvice.Recommend(DedicatedBytes, _draft.Variant);

    /// <summary>
    /// おすすめの 1 行と釦を出すか（GPU を選んでいない・専用メモリが判らない・CPU で動かす＝出さない）。
    /// </summary>
    public bool GpuMemoryLimitAdviceVisible => GpuMemoryLimitAdviceText.Length > 0;

    /// <summary>おすすめの 1 行（出さないときは空＝欄ごと隠れる）。</summary>
    public string GpuMemoryLimitAdviceText =>
        Services.Gpu.GpuMemoryLimitAdvice.Line(DedicatedBytes, _draft.Variant, _draft.GpuMemoryLimitGiB)
        ?? string.Empty;

    /// <summary>いまの写しの値が既におすすめか（＝釦は押せない）。</summary>
    public bool GpuMemoryLimitIsRecommended => _draft.GpuMemoryLimitGiB == GpuMemoryLimitRecommendation;

    /// <summary>おすすめの値を写しに入れる（<see cref="IsDirty"/> は立つ＝〔適用〕で初めて本物へ）。</summary>
    public void UseRecommendedGpuMemoryLimit() => GpuMemoryLimitGiB = GpuMemoryLimitRecommendation;

    /// <summary>おすすめの 1 行・釦の可否を引き直す（GPU・動かし方・上限のどれかが動いた回）。</summary>
    private void RaiseGpuMemoryLimitAdvice()
    {
        RaisePropertyChanged(nameof(GpuMemoryLimitRecommendation));
        RaisePropertyChanged(nameof(GpuMemoryLimitAdviceVisible));
        RaisePropertyChanged(nameof(GpuMemoryLimitAdviceText));
        RaisePropertyChanged(nameof(GpuMemoryLimitIsRecommended));
        GpuMemoryLimitAdviceCommand.RaiseCanExecuteChanged();
    }

    /// <summary>GPU メモリ欄の常時表示（裁定 67 ⑶）。</summary>
    public bool ShowMemoryPanel
    {
        get => _draft.ShowMemoryPanel;
        set
        {
            if (_draft.ShowMemoryPanel == value)
            {
                return;
            }

            _draft.ShowMemoryPanel = value;
            RaisePropertyChanged();
            Touch();
        }
    }

    public bool AutoStartServer
    {
        get => _draft.AutoStartServer;
        set
        {
            if (_draft.AutoStartServer == value)
            {
                return;
            }

            _draft.AutoStartServer = value;
            RaisePropertyChanged();
            Touch();
        }
    }

    /// <summary>
    /// 詳細 6 行目＝更新のとき、新しくなった分だけ取り直す（既定 ON・<c>v2-copy.md</c> §4 の 6 行目）。
    /// </summary>
    public bool DifferentialUpdate
    {
        get => _draft.DifferentialUpdate;
        set
        {
            if (_draft.DifferentialUpdate == value)
            {
                return;
            }

            _draft.DifferentialUpdate = value;
            RaisePropertyChanged();
            Touch();
        }
    }

    /// <summary>ready 待ち（秒）。0＝変種の既定。</summary>
    public int ReadyTimeoutSeconds
    {
        get => _draft.ReadyTimeoutSeconds;
        set
        {
            if (_draft.ReadyTimeoutSeconds == value)
            {
                return;
            }

            _draft.ReadyTimeoutSeconds = value;
            RaisePropertyChanged();
            RaisePropertyChanged(nameof(ReadyTimeoutNote));
            Touch();
        }
    }

    public string ReadyTimeoutNote => "いまの実効値＝"
        + _draft.EffectiveReadyTimeout().TotalSeconds.ToString("0", CultureInfo.InvariantCulture) + " 秒"
        + (_draft.ReadyTimeoutSeconds <= 0 ? "（変種の既定）" : string.Empty) + "。";

    // ---- 取得キャッシュ（裁定 90 Q-E2 ⑶ の ⒝＝手で消す口） ---------------------

    /// <summary>取得キャッシュを手で消す。</summary>
    public RelayCommand ClearCacheCommand { get; }

    /// <summary>いま cache に居る原檔のバイト（<see cref="CacheCleaner.Measure"/>）。</summary>
    public long CacheBytes => _cacheBytes;

    /// <summary>同・檔数。</summary>
    public int CacheFiles => _cacheFiles;

    /// <summary>
    /// ボタンの文言（裁定 90 Q-E2 ⑶ の逐語＝「取得キャッシュを消す（n GB）」）。
    /// <b>空なら押せない</b>ことが文言からも判るようにする。
    /// </summary>
    public string ClearCacheText => _cacheBytes > 0
        ? "一時ファイルを消す（" + FetchPlanner.FormatBytes(_cacheBytes) + "）"
        : UiStrings.SettingsCacheEmpty;

    /// <summary>消した結果・消せない理由の 1 行。</summary>
    public string CacheMessage
    {
        get => _cacheMessage;
        private set => SetProperty(ref _cacheMessage, value);
    }

    /// <summary>
    /// cache の量を数え直す（画面を開いたときと、消した後）。
    /// <para>
    /// <b>数えるのは置き場ごと</b>（入れ子も <c>.part</c> も＝裁定 95 ⑵ の追認）。ただし
    /// <b>まだ関門を通していない変種だけが名指す原檔</b>は数にも削除にも入れない
    /// （<see cref="CacheCleaner.ProtectedFileNames"/>）＝ボタンに出る量が、押したときに
    /// 実際に消える量と揃う。註が「台帳の item の檔だけ」と実装の逆を言っていたのを直した
    /// （是正・便 D（3）の 3 巡目・low）。
    /// </para>
    /// </summary>
    public void RefreshCache()
    {
        var measured = CacheCleaner.Measure(_paths.DownloadCacheDir, ProtectedCacheNames());

        _cacheFiles = measured.Files;
        _cacheBytes = measured.Bytes;
        RaisePropertyChanged(nameof(CacheBytes));
        RaisePropertyChanged(nameof(CacheFiles));
        RaisePropertyChanged(nameof(ClearCacheText));
        ClearCacheCommand.RaiseCanExecuteChanged();
    }

    /// <summary>
    /// 消す（<b>関門は <see cref="CacheCleaner.Blocked"/></b>＝実行系が組み上がっていて、
    /// 展開に使った台帳と配布樹の台帳が一致するときだけ）。
    /// </summary>
    public void ClearCache()
    {
        var result = CacheCleaner.Clean(
            _paths.DownloadCacheDir,
            _paths.ResolvePythonExe(_live.Variant) is not null,
            _live.RuntimeLedgerFor(_live.Variant),
            RuntimeStamp.LedgerSha256(_paths, _live.Variant),
            ProtectedCacheNames());

        CacheMessage = result.Message;
        RefreshCache();
    }

    /// <summary>
    /// 掃除で<b>残す</b>原檔の名＝まだ関門を通していない変種<b>だけ</b>が名指す檔
    /// （<see cref="CacheCleaner.ProtectedFileNames"/>）。
    /// </summary>
    private IReadOnlyCollection<string> ProtectedCacheNames() =>
        CacheCleaner.ProtectedFileNames(
            _paths,
            _live,
            CacheCleaner.LedgerVariants(ReleaseFlavors.LedgerNames(_paths.LedgerDir)),
            variant => FirstRunViewModel.TryPlan(_paths, variant, skipVcRedist: true));

    /// <summary>データの置き場（読むだけ・移動は未対応）。</summary>
    public string DataDirText => _paths.DataDir;

    public string ModelDirText => _paths.HfHomeDir;

    public string VoicesDirText => _paths.VoicesDir;

    public string AppDirText => _paths.AppDir;

    public string RuntimeRootText => _paths.RuntimeRoot;

    /// <summary>GPU を数え直す（受け入れ条件 D-2＝≤ 5 s）。</summary>
    public async Task RefreshGpusAsync()
    {
        if (_gpuEnumerator is null)
        {
            GpuMessage = UiStrings.SettingsNotYet;
            return;
        }

        // CPU（高速）では板を選ばない＝数えると、見つけた 1 枚目を写しに書いてしまう。
        if (IsCpuFast)
        {
            GpuMessage = UiStrings.SettingsGpuNotUsed;
            return;
        }

        GpuMessage = UiStrings.SettingsGpuSearching;
        var pythonExe = _paths.ResolvePythonExe(_draft.Variant);
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(6));
            var result = await _gpuEnumerator
                .EnumerateAsync(new GpuEnumerationRequest(pythonExe, TimeSpan.FromSeconds(5)), cts.Token)
                .ConfigureAwait(true);

            Gpus.Clear();
            foreach (var gpu in result.Gpus)
            {
                Gpus.Add(gpu);
            }

            // 告知は「**前回の** GPU が見つからない」なので、写しを書き換える前に控える。
            var previousUuid = _draft.GpuUuid;
            var previousName = _draft.GpuName;
            var wasMissing = !string.IsNullOrWhiteSpace(previousUuid)
                && GpuResolver.Find(result.Gpus, previousUuid) is null;

            var saved = GpuResolver.Find(result.Gpus, previousUuid);
            var pick = saved ?? result.Gpus.FirstOrDefault();

            // 画面に出ている GPU と settings.json の UUID を食い違わせない（裁定 34・受け入れ条件 D-2）。
            // 初回（UUID 未設定）と「前回の GPU が見つからない」場合は、ここで選び直したものとして
            // 写しに UUID を書き、**未保存**として印を付ける＝利用者が「適用」を押すまで確定しない。
            // 印を付けないと、選択が見えているのに保存された UUID が空のままになる（実測）。
            _selectedGpu = pick;
            if (pick is not null && !GpuResolver.SameUuid(previousUuid, pick.Uuid))
            {
                _draft.GpuUuid = pick.Uuid;
                _draft.GpuName = pick.Name;
                RaisePropertyChanged(nameof(SelectedGpu));
                IsDirty = true;
            }
            else
            {
                RaisePropertyChanged(nameof(SelectedGpu));
            }

            GpuMessage = result.Gpus.Count == 0
                ? result.FailureReason ?? UiStrings.SettingsGpuNotFound
                : (wasMissing
                    ? GpuResolver.NotFoundMessage(previousName, previousUuid)
                    : result.Gpus.Count.ToString(CultureInfo.InvariantCulture) + " 台見つかりました。");

            UpdateDriverText();

            // **おすすめは数え直しのたびに出す**（裁定 160＝司令官の指示 2026-09-24）。
            await LoadAdaptersAsync().ConfigureAwait(true);
            RaiseGpuMemoryLimitAdvice();
        }
        catch (OperationCanceledException)
        {
            GpuMessage = UiStrings.SettingsGpuTimedOut;
        }
    }

    /// <summary>
    /// OS のアダプタ一覧を<b>1 度だけ</b>数える（裁定 160）。
    /// <para>
    /// <b>UI の糸では回さない</b>＝DXGI は COM を叩く（<c>OsGpuMemorySampler</c> が見張りの糸へ
    /// 逃がしているのと同じ作法）。名前と専用メモリは動かないので、数えたら持ち続ける。
    /// <b>投げない</b>＝口が無い機体・落ちた機体は空のまま＝おすすめが出ないだけである。
    /// </para>
    /// </summary>
    private async Task LoadAdaptersAsync()
    {
        if (_adapters is not null || AdapterSource is not { } source)
        {
            return;
        }

        _adapters = await Task.Run(source.Adapters).ConfigureAwait(true);
    }

    /// <summary>
    /// 記録へ 1 行落とす口（窓が <c>Status.AppendLog</c> を差す。差されていなければ何もしない）。
    /// <para>
    /// <b>画面に出せない事情を捨てないため</b>に在る（是正・段 C の検分）＝
    /// 段 C で欄ごと消した設定（準備運転の段・使う声）の検分は、もう画面に出す先が無い。
    /// </para>
    /// </summary>
    public Action<string>? Log { get; set; }

    /// <summary>写しを本物へ書く（原子的保存）。</summary>
    public void Apply()
    {
        // **消えた欄の検分で〔適用〕を止めない**（是正・段 C の検分）。
        // 段 C は準備運転の段（SettingsWarmupStagesBox）と使う声（SettingsWarmupVoicesBox）を
        // 退役させたが、`settings.json` の鍵は残してある（手で書けば効く＝`v2-copy.md` §4 末尾）。
        // 1 巡目はここが読めない値で `Message` に「暖機の段が読めません。」を出して return していた＝
        // ⑴ 隠す語（暖機・話者）が画面に出る ⑵ **利用者に見えない欄のせいで〔適用〕が永久に失敗する**。
        // いまは読めた回だけ写しへ載せ、読めない回は**元の値をそのまま持ち越して**理由は記録へ落とす。
        var stagesOk = WarmupStagesText.TryParse(_warmupStagesText, out var stages, out var stageError);
        if (!stagesOk && stageError is not null)
        {
            Log?.Invoke(stageError);
        }

        var voicesOk = WarmupStagesText.TryParseVoices(_warmupVoicesText, out var voices, out var voiceError);
        if (!voicesOk && voiceError is not null)
        {
            Log?.Invoke(voiceError);
        }

        if (_draft.Port is < 1 or > 65535)
        {
            Message = UiStrings.SettingsPortRange;
            return;
        }

        // 裁定 160／163＝GPU メモリの上限は 0（制限しない）か 5〜1024 GiB の整数（JsonSettingsStore.Sanitize と同じ窓）。
        if (_draft.GpuMemoryLimitGiB is < 0 or > 1024
            || _draft.GpuMemoryLimitGiB is > 0 and < LauncherSettings.MinGpuMemoryLimitGiB)
        {
            Message = UiStrings.SettingsGpuMemoryLimitRange;
            return;
        }

        if (!VariantChoices.Contains(_draft.Variant, StringComparer.Ordinal))
        {
            Message = UiStrings.SettingsVariantUnsupported;
            return;
        }

        // **下限に届かない GPU 変種は書かせない**（裁定 126 の B）。書けてしまうと、次の
        // 「サーバ起動」で門（VariantGate）が断るだけの設定が settings.json に残る
        // （司令官の実射＝ドライバ 537.58 の機体に cu130 が刺さったまま）。cpu はいつでも通る。
        if (VariantBlockReason is string blocked)
        {
            Message = blocked;
            return;
        }

        if (stagesOk)
        {
            _draft.WarmupStages = [.. stages];
        }

        if (voicesOk)
        {
            _draft.WarmupVoices = [.. voices];
        }

        CopyInto(_draft, _live);
        _store.Save(_live);
        _draft = _live.Clone();
        IsDirty = false;
        Message = UiStrings.SettingsSaved;

        // 変種が変われば cache の勘定も変わる（消す対象はその変種の台帳の item）。
        RefreshCache();

        // 状態帯は設定から出す欄（GPU・変種・接続先）を持っている。ここで告げないと、
        // 「適用」した直後の状態帯が古い値（GPU＝未選択）を出したままになる（実測）。
        Applied?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// 設定が本物に書かれた（<see cref="Apply"/> が通った）。
    /// <para>
    /// <see cref="MainViewModel"/> が拾って状態帯を引き直す。<b>画面どうしは互いを知らない</b>ので、
    /// 横の繋がりは束ねる側が配る（話者一覧の <c>RowsChanged</c> と同じ形）。
    /// </para>
    /// </summary>
    public event EventHandler? Applied;

    /// <summary>写しを捨てる。</summary>
    public void Revert()
    {
        Resync();
        IsDirty = false;
        Message = UiStrings.SettingsReverted;
    }

    /// <summary>
    /// <b>本物が外で書き換わったので写しを取り直す</b>（是正・便 D（3）の 3 巡目・high の ⒜）。
    /// <para>
    /// 写しは <see cref="MainViewModel"/> の構築時に採るが、<b>初回取得ウィザードはその後に</b>
    /// 同じ <see cref="LauncherSettings"/> 個体（変種・同意・焼き印・完了の札）を書き換える。
    /// 取り直す口が無かったころは、設定頁で「適用」を 1 度押すだけでウィザードの成果が
    /// 構築時の値へ巻き戻った。<c>CopyInto</c> から外した欄（ウィザードと他画面の持ち物）に
    /// 加えて、<b>設定頁も編集する変種</b>を巻き戻さないために、ここで丸ごと合わせ直す。
    /// </para>
    /// <b>編集中（<see cref="IsDirty"/>）なら何もしない</b>＝利用者の入力を捨てない。
    /// </summary>
    public void SyncFromLive()
    {
        if (IsDirty)
        {
            return;
        }

        Resync();
    }

    private void Resync()
    {
        _draft = _live.Clone();
        _warmupStagesText = WarmupStagesText.Format(_draft.WarmupStages);
        _warmupVoicesText = string.Join(", ", _draft.WarmupVoices);
        RaiseAll();
    }

    private void Touch()
    {
        IsDirty = true;
        Message = string.Empty;
    }

    private void UpdateDriverText()
    {
        RaisePropertyChanged(nameof(VariantBlocked));
        RaisePropertyChanged(nameof(VariantBlockReason));

        // 選んだ GPU が在ればその版・無ければランチャが既に読めている版（是正・検分）。
        var driver = _selectedGpu?.DriverVersion ?? KnownDriverVersion;
        var verdict = _driverCheck.Check(_draft.Variant, driver);
        DriverText = verdict.Message
            + (verdict.SuggestedVariant is null
                ? string.Empty
                : "（このパソコンには " + RuntimeVariants.ShortDisplayName(verdict.SuggestedVariant) + " が合います）");
    }

    private void RaiseAll()
    {
        RaisePropertyChanged(nameof(Draft));
        RaisePropertyChanged(nameof(Variant));
        RaisePropertyChanged(nameof(VariantDisplayName));
        RaisePropertyChanged(nameof(VariantBlocked));
        RaisePropertyChanged(nameof(VariantBlockReason));
        RaisePropertyChanged(nameof(PrecisionChoice));
        RaisePropertyChanged(nameof(PrecisionEnabled));
        RaisePropertyChanged(nameof(PrecisionNote));
        RaisePropertyChanged(nameof(Port));
        RaisePropertyChanged(nameof(PortNote));
        RaisePropertyChanged(nameof(WarmupOnStart));
        RaisePropertyChanged(nameof(WarmupStagesInput));
        RaisePropertyChanged(nameof(WarmupVoicesInput));
        RaisePropertyChanged(nameof(PrecomputeOnStart));
        RaisePropertyChanged(nameof(PrecomputeNote));
        RaisePropertyChanged(nameof(EmptyCacheInterval));
        RaisePropertyChanged(nameof(EmptyCacheNote));
        RaisePropertyChanged(nameof(GpuMemoryLimitGiB));
        RaisePropertyChanged(nameof(GpuMemoryLimitNote));
        RaiseGpuMemoryLimitAdvice();
        RaiseCpuFast();
        RaisePropertyChanged(nameof(IsRadeonFastPath));
        RaisePropertyChanged(nameof(RadeonSafeMode));
        RaisePropertyChanged(nameof(ShowMemoryPanel));
        RaisePropertyChanged(nameof(AutoStartServer));
        RaisePropertyChanged(nameof(DifferentialUpdate));
        RaisePropertyChanged(nameof(ReadyTimeoutSeconds));
        RaisePropertyChanged(nameof(ReadyTimeoutNote));
    }

    /// <summary>
    /// 写しの中身を本物へ移す（<b>参照ごと差し替えない</b>＝他の画面が握っている個体を保つ）。
    /// <para>
    /// <b>移すのは設定頁が編集する欄だけ</b>（是正・便 D（3）の 3 巡目・high）。
    /// <c>_draft</c> は <see cref="MainViewModel"/> の構築時に採った写しで、そのあと
    /// <b>初回取得ウィザードが同じ <see cref="LauncherSettings"/> 個体を書き換える</b>のに、
    /// 写しを取り直す口がどこにも無い。だから「適用」を 1 度押すだけで
    /// <c>firstRunCompleted</c>（裁定 94）・<c>acceptedNoticesSha256</c>（裁定 46）・
    /// 焼き印の表（裁定 91）・変種が<b>構築時の値へ巻き戻り</b>、
    /// ⑴ 次の起動でウィザードがまた開く ⑵ 通知同意を撃ち直させる ⑶ 焼き印が消えて
    /// 裁定 90 の掃除と「実行系を組み直す」の検知が両方死ぬ、という壊れ方をした（実射で再現）。
    /// <b>設定頁はこれらの欄を 1 つも編集しないので、写しに載せる理由が無い</b>。
    /// 「試し撃ちの記憶」（<c>lastTestVoice</c>／<c>lastTestNumSteps</c>／<c>lastTestVoiceCaption</c>／
    /// <c>lastTestInstructions</c>＝<c>TryViewModel</c> が書く）と
    /// 話者の並びも同じ理由で外す。
    /// </para>
    /// </summary>
    public static void CopyInto(LauncherSettings from, LauncherSettings to)
    {
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(to);

        to.Schema = from.Schema;
        to.GpuUuid = from.GpuUuid;
        to.GpuName = from.GpuName;
        to.Variant = from.Variant;

        // **「選んだのは誰か」も設定頁が編集する欄である**（決裁 135 ⑵・是正・検分）＝
        // 変種と一緒に移さないと、一覧で選び直した事実が本物に届かず、次にウィザードが
        // 開いた回でアプリが勝手に勧め直す（＝RTX 機の段 H 射 10 の壊れ方が戻る）。
        to.VariantChosenByUser = from.VariantChosenByUser;
        to.Precision = from.Precision;
        to.Port = from.Port;
        to.DataDir = from.DataDir;
        to.HfHome = from.HfHome;
        to.WarmupOnStart = from.WarmupOnStart;
        to.WarmupStages = [.. from.WarmupStages];
        to.WarmupVoices = [.. from.WarmupVoices];
        to.WarmupText = from.WarmupText;
        to.PrecomputeOnStart = from.PrecomputeOnStart;
        to.EmptyCacheInterval = from.EmptyCacheInterval;
        to.GpuMemoryLimitGiB = from.GpuMemoryLimitGiB;
        to.RadeonSafeMode = from.RadeonSafeMode;
        to.CpuFastThreads = from.CpuFastThreads;
        to.CpuFastDecoder = from.CpuFastDecoder;
        to.CpuFastFixCaptionVoice = from.CpuFastFixCaptionVoice;
        to.UiScale = from.UiScale;
        to.ReadyTimeoutSeconds = from.ReadyTimeoutSeconds;
        to.AutoStartServer = from.AutoStartServer;
        to.AutoContinuePreparation = from.AutoContinuePreparation;
        to.ShowMemoryPanel = from.ShowMemoryPanel;
        to.DifferentialUpdate = from.DifferentialUpdate;

        // **ここから下は写さない**（上の註）＝ウィザード（firstRunCompleted・
        // acceptedNoticesSha256・runtimeLedgers・installedAppVersions）・話者一覧（voiceOrder）・
        // 試し撃ち（lastTestVoice・lastTestNumSteps・lastTestVoiceCaption・lastTestInstructions）が持ち主の欄である。
    }
}
