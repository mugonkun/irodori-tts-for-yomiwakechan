using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using IrodoriTtsYwk.Launcher.Contracts;
using IrodoriTtsYwk.Launcher.Mvvm;
using IrodoriTtsYwk.Launcher.Services.Control;
using IrodoriTtsYwk.Launcher.Services.Gpu;
using IrodoriTtsYwk.Launcher.Services.Ledger;

namespace IrodoriTtsYwk.Launcher.ViewModels;

/// <summary>初回取得の段（設計書 §6・受け入れ条件 D-5）。列挙の順＝進行の順。</summary>
public enum FirstRunStep
{
    /// <summary>通知（<c>licenses/first-run-notices.md</c> をそのまま出す＝裁定 46）。</summary>
    Notices,

    /// <summary>変種の選択（ドライバ検出で勧める・<b>自動切替はしない</b>＝裁定 4）。</summary>
    Variant,

    /// <summary>取得（台帳順・並列 2 本まで・進捗・中断／再開）。</summary>
    Download,

    /// <summary>展開（wheel＝zip・sdist＝tar・<c>._pth</c>）。</summary>
    Install,

    /// <summary>モデル（v4＝<c>ywk_fetch_models.py</c> の進捗 JSON 行・v5＝<c>CpuFastModelFetcher</c>）。</summary>
    Models,

    /// <summary>
    /// <b>新しく書いた檔を 1 度ずつ読む</b>（決裁 136 ⒜・137 ⒜・v2.0.1（2））。
    /// パソコンの安全機能の初回確認を<b>バーの下で</b>済ませてもらう段で、
    /// 檔は 1 つも書き換えない（<see cref="Services.Ledger.NewFileScan"/>）。
    /// </summary>
    Warmup,

    /// <summary>起こして <c>/health</c> まで。</summary>
    Start,

    /// <summary>完了（「発話テスト」へ誘導）。</summary>
    Done,
}

/// <summary>
/// モデルの取得の報せ 1 通（決裁 137 の是正・検分）。
/// <para>
/// <b>数を捨てないための継ぎ目である</b>＝以前は 1 行の文字列だけを渡していたので、
/// <c>server/ywk_fetch_models.py</c> が 0.5 秒ごとに配る <c>overall_downloaded</c>／
/// <c>overall_bytes</c>（＝<c>ModelFetchEvent.Fraction</c>）が窓に着く前に落ちていた。
/// そのせいで数 GB を落とす数分の間、バーも割合の 1 行も 1 度も動かなかった。
/// </para>
/// </summary>
/// <param name="Line">詳細（畳みの中）に出す 1 行。</param>
/// <param name="Fraction">その段の進み（0〜1）。分母が判らない通は null。</param>
/// <param name="Eta">残りの見積り（判る取得系だけ＝v5 の 1 檔）。判らなければ null。</param>
public sealed record ModelFetchProgress(string Line, double? Fraction = null, TimeSpan? Eta = null)
{
    /// <summary>済んだバイト（v4 の取り手が配る全体の数。分からない通は null）。</summary>
    public long? DoneBytes { get; init; }

    /// <summary>全体のバイト（同上）。</summary>
    public long? TotalBytes { get; init; }

    /// <summary>1 檔の取り手（v5）の報せそのもの。</summary>
    public DownloadProgress? Download { get; init; }
}

/// <summary>モデルの取得の結末（通ったか・通らなかった訳の種類）。</summary>
public sealed record ModelFetchOutcome(bool Ok, DownloadFailureKind Failure = DownloadFailureKind.None)
{
    public static implicit operator ModelFetchOutcome(bool ok) => new(ok);
}

/// <summary>
/// 初回取得ウィザード（設計書 §6・受け入れ条件 D-5＝利用者操作 ≤ 6）。
/// <para>
/// <b>取得の順は台帳が決める</b>＝vc_redist → python-embed → runtime-&lt;変種&gt; → models
/// （設計書 §6）。sha256 は全檔・不一致は破棄して最大 5 回・<c>url</c> で落ちたら
/// <c>fallback_url</c>（<see cref="IDownloader"/> の約束）。ここはその段を<b>並べて見せる</b>
/// だけで、取り方そのものは持たない。
/// </para>
/// <para>
/// <b>実装がまだ差さっていなくても進める</b>＝<see cref="IDownloader"/>／
/// <see cref="IRuntimeInstaller"/> が null の段は「実装待ち」と告げて止まる（黙って成功した
/// ことにしない）。
/// </para>
/// </summary>
public sealed class FirstRunViewModel : ObservableObject
{
    private readonly AppPaths _paths;
    private readonly LauncherSettings _settings;
    private readonly ISettingsStore _store;
    private readonly IDriverCheck _driverCheck;
    private readonly Func<IDownloader?> _downloader;
    private readonly Func<IRuntimeInstaller?> _installer;
    private readonly Func<CancellationToken, Task<bool>> _startServer;

    private CancellationTokenSource? _cancel;
    private FirstRunStep _step = FirstRunStep.Notices;
    private Services.Security.SmartAppControlState _smartAppControl =
        Services.Security.SmartAppControlState.Off;
    private string _noticesText = string.Empty;
    private string? _noticesSha256;
    private bool _accepted;
    private string _variant;
    private string _message = string.Empty;
    private string _progressText = UiText.Missing;
    private string _progressDetailText = string.Empty;
    private string _phaseText = string.Empty;
    private bool _uacNoticeVisible;
    private double _progressFraction;
    private double _stepFraction;
    private TimeSpan? _eta;
    private bool _noticesSkipped;
    private bool _isBusy;
    private string _sizeText = UiText.Missing;
    private string _driverText = UiText.Missing;
    private bool _lastStepOk = true;
    private bool _skipVcRedist;

    /// <summary>この回に実際に落とす物（<b>null＝調べられなかった</b>）。始めた後は、始めた時の答えのまま。</summary>
    private AcquisitionNeed? _need;

    /// <summary>始めた後で、在るはずの声のデータを本当に落とし始めた（壊れていた回）。</summary>
    private bool _modelsFetched;

    /// <summary>いま落としている物を名乗る題（落としていない間は null）。</summary>
    private string? _downloadTitle;

    /// <summary>Windows の板の一覧（まだ見ていない・読めない回は null）。</summary>
    private IReadOnlyList<GpuAdapterInfo>? _adapters;

    /// <summary>ダウンロードの段の数え役（2 檔を並べて落とす報せを 1 本に足す）。</summary>
    private TransferMeter? _meter;

    /// <summary>制御の口へ見せる準備の段階（差さっていなければ書かない）。</summary>
    private PreparationTracker? _preparation;

    /// <summary>窓が閉じた＝残っていた仕事が、次の段へ進まない。</summary>
    private bool _closed;

    /// <summary>取得のために開いた回か（〔はじめの準備をやり直す〕は偽）。</summary>
    private readonly bool _openedForAcquisition;

    /// <summary>開いた時の、設定の板の名（動かし方だけを替えた設定では、前の板の名のことが在る）。</summary>
    private readonly string? _openedBoard;

    /// <summary>いま Microsoft の部品を通している間か（題と 1 行を、GPU の部品と取り違えない）。</summary>
    private bool _windowsPartsPhase;

    /// <summary>
    /// 押さずに始めるかを、まだ決めていない（<see cref="TryAutoContinueAsync"/> が決める）。この間は口へ
    /// 「押してください」と言わない＝自動で始まる回に、一瞬だけ見えてしまう。
    /// </summary>
    private bool _autoUndecided;

    /// <summary>
    /// グラフィックスを見終えて、押さずに始めるかを決めるまで（<see cref="BeginChecking"/>）＝画面は「確かめています」
    /// だけを言う。<b>窓だけが立てる</b>＝見終える手を必ず呼ぶのは窓なので、立てたまま残さない。
    /// </summary>
    private bool _checking;

    /// <summary>
    /// 〔準備を始める〕を押させない間。<see cref="_checking"/> と分けてあるのは、自動で始める回に、
    /// 画面の字は「確かめています」のまま始めるため（決まる前の量を一瞬だけ見せない）。
    /// </summary>
    private bool _startHeld;

    /// <summary>〔準備を始める〕の後、最初の段に入るまで（この回の仕事を見積もっている間）。</summary>
    private bool _planningRun;

    /// <summary>この回の棒の取り分（飛ばす段は 0）。null＝まだ始めていない。</summary>
    private FirstRunProgress.Shares? _shares;

    /// <summary>モデルの段で、落としておらず、揃っている物を確かめているだけか。</summary>
    private bool _modelsChecking;

    /// <summary>
    /// 口が開いた後か（＝「起動しています」から「声を読み込んでいます」へ替わった後）。
    /// <b>刻みは止めない</b>ので、替わっても秒は続く（決裁 137 ⒝の是正・検分）。
    /// </summary>
    private bool _loadingVoices;

    /// <summary>
    /// 確認の段の最後の報せ（<b>秒を刻むたびに同じ数で 1 行を組み直す</b>ため）。
    /// 3 GB の 1 檔を読んでいる間は <c>Done</c> が動かないので、動くのは秒だけになる。
    /// </summary>
    private Services.Ledger.NewFileScanProgress? _warmupSeen;

    /// <summary>ドライバの検分（裁定 126 の B）。既定＝まだ何も見ていない。</summary>
    private DriverProbe _probe = DriverProbe.Unknown;

    /// <summary>初期設定で敷いた GPU メモリの上限（GB・0＝敷いていない＝裁定 160）。</summary>
    private int _gpuMemoryLimitGiB;

    /// <summary>利用者が変種を<b>自分で選んだ</b>か（真なら勧めで上書きしない）。</summary>
    private bool _variantChosen;

    /// <summary>
    /// いまの動かし方が<b>設定で選ばれた物</b>か（決裁 135 ⑵・v2.0.1）。
    /// <para>
    /// 真の間は段 2 の 1 行が「設定で選んだ … で動かします。」になる＝
    /// <b>アプリが決めたと名乗らない</b>。畳みの中で選び直した回・勧めで上書きした回・
    /// 主窓が <see cref="Preselect"/> で初期値を入れた回は偽に戻す。
    /// </para>
    /// </summary>
    private bool _variantFromSettings;

    /// <summary>
    /// <b>檔に書く真偽</b>＝<see cref="LauncherSettings.VariantChosenByUser"/>（是正・検分）。
    /// <para>
    /// <see cref="_variantFromSettings"/> と分けてある＝あちらは
    /// <b>この回の名乗り方</b>（古い檔では推測が混じる）で、こちらは
    /// <b>利用者が実際に一覧を動かしたか</b>だけを持つ。推測を焼き付けないための分けである。
    /// </para>
    /// </summary>
    private bool _variantChosenByUser;

    /// <param name="openedForAcquisition">
    /// 取得のために開いた回（状態帯の〔取得へ進む〕・起動時の自動・裁定 126 ⑽ の求め）＝真。
    /// 設定 › 詳細 の〔はじめの準備をやり直す〕＝<b>偽</b>（アプリに決め直させる回）。
    /// </param>
    public FirstRunViewModel(
        AppPaths paths,
        LauncherSettings settings,
        ISettingsStore store,
        IDriverCheck driverCheck,
        Func<IDownloader?> downloader,
        Func<IRuntimeInstaller?> installer,
        Func<CancellationToken, Task<bool>> startServer,
        bool openedForAcquisition = true)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(driverCheck);
        ArgumentNullException.ThrowIfNull(downloader);
        ArgumentNullException.ThrowIfNull(installer);
        ArgumentNullException.ThrowIfNull(startServer);

        _paths = paths;
        _settings = settings;
        _store = store;
        _driverCheck = driverCheck;
        _downloader = downloader;
        _installer = installer;
        _startServer = startServer;
        _openedForAcquisition = openedForAcquisition;

        var ledgerNames = ReleaseFlavors.LedgerNames(paths.LedgerDir);
        Flavor = ReleaseFlavors.Detect(ledgerNames);
        VariantChoices = AppServices.RuntimeChoices(paths);
        _openedBoard = settings.GpuName;
        _variant = VariantChoices.Contains(settings.Variant, StringComparer.Ordinal)
            ? settings.Variant
            : VariantChoices[0];

        // **設定に残っている動かし方は「利用者が選んだ物」である**（決裁 135 ⑵・v2.0.1）。
        // RTX 機の段 H 射 10＝設定 › 詳細 で CUDA 12.6 に替えた機体で、次の起動が
        // （cu126 の一式がまだ無いので正しく）ウィザードを開いた。そこで
        // `RefreshDriverAsync` の勧め（ドライバ 616.92 ⇒ cu130）が**黙って上書き**し、
        // 1 行は「…CUDA 13.0 で動かします。」・保存も cu130 に戻り、cu126 は 1 度も落ちなかった。
        // ⇒ 設定に**利用者が選んだ**綴りが入っていれば、それが**明示の選択**である。
        // 勧めで決めてよいのは⑴ 本当の初回（まだ 1 度も通しておらず、配られたままの既定）
        // ⑵ その選択がドライバの下限に届かないとき（理由を添えて言い換える＝下の
        // <see cref="RefreshDriverAsync"/>）⑶ **〔はじめの準備をやり直す〕で開いた回**
        // （＝利用者はアプリに決め直させたくて押している・是正・検分）の 3 つ。
        //
        // **「アプリが焼いた値」と「利用者が選んだ値」を取り違えない**（是正・検分）＝
        // <see cref="LauncherSettings.Variant"/> は前の回に**アプリ自身が**書いた値でもあるので、
        // それだけを見て「設定で選んだ」と名乗ると、一度も選んでいない利用者に嘘をつく
        // （Radeon 版では GPU の選択肢が ROCm 1 つしか無いのに「設定で選んだ ROCm」と言う）。
        // 真偽は <see cref="LauncherSettings.VariantChosenByUser"/> が持つ＝この欄が無い
        // 古い檔（v2.0.0 まで）だけ、従来どおりの推測に落ちる。
        _variantFromSettings = IsExplicitChoice(VariantChoices, settings, openedForAcquisition);
        _variantChosen = _variantFromSettings;

        // **推測は焼き付けない**＝檔へ書き戻す真偽は「利用者が実際に選んだ」回だけ真にする。
        _variantChosenByUser = settings.VariantChosenByUser == true
            && VariantChoices.Contains(settings.Variant, StringComparer.Ordinal);

        // 刻むたびに 1 行を書き直す（<b>組むのは純関数</b>＝ここは配るだけ・決裁 137 ⒝⒞）。
        // **3 つの働く段が同じ刻みを使う**（同時には走らない）＝
        // ⑴ モデル ⑵ 新しいファイルの確認 ⑶ 起動の確認。文言だけが段で替わる。
        LoadingTicker.Ticked += (_, _) => ApplyTick(LoadingTicker.Seconds);

        NextCommand = new AsyncRelayCommand(NextAsync, CanGoNext);
        BackCommand = new RelayCommand(Back, () => Step > FirstStep && !IsBusy);
        CancelCommand = new RelayCommand(CancelRunning, () => IsBusy);

        // 捕れなかった例外を握り潰さない（§20-5 ⑴）＝黙って止まったウィザードを作らない。
        NextCommand.Faulted += (_, line) =>
        {
            SetStepOk(false);

            // W11（`v2-spec.md` §3）＝画面は 2 部品の平語・**生の 1 行はログへ**。
            Fail(
                UnexpectedFailureLine, "この段で予期しない失敗が起きました：" + line,
                PreparationFailures.Unexpected);
        };

        LoadNotices();

        // **同じ版のお知らせは二度と訊かない**（決裁 130 Q3・`v2-spec.md` §3 段 1 の ⑶）＝
        // 読み込んだ全文の sha256 が既に同意済みの物と一致する回は、**通知の段を出さずに**
        // 確認の段から始める。**acceptedNoticesSha256 は読むだけで上書きしない**
        // （`v2-plan.md` 段 B の危険 ⑵）。錠（CanAcceptNotices・:606 の CanGoNext）は 1 行も触らない。
        if (NoticesAlreadyAccepted)
        {
            _noticesSkipped = true;
            _accepted = true;
            _step = FirstRunStep.Variant;
        }

        _autoUndecided = openedForAcquisition && MayAutoContinue(paths, settings);
        UpdateVariantNotes();
    }

    // ---- 準備の段階を制御の口へ写す（docs/design/preparation-status.md） --------------

    /// <summary>
    /// 書き先を差す（<b>窓を出す前に</b>呼ぶ＝読み分けちゃん2 の最初の 1 回の問い合わせから、利用者待ちが見える）。
    /// </summary>
    public void AttachPreparation(PreparationTracker preparation)
    {
        ArgumentNullException.ThrowIfNull(preparation);
        _preparation = preparation;
        preparation.WizardOpened();
        PublishWaiting();
    }

    /// <summary>
    /// 窓が閉じた。後から届く「中断しました」などで、閉じた後の言い分（まだ準備が要る）を書き換えない。
    /// </summary>
    public void DetachPreparation()
    {
        _closed = true;
        var preparation = _preparation;
        _preparation = null;
        preparation?.WizardClosed();
    }

    /// <summary>配られている文面のお知らせに、もう同意してあるか（窓を作る前に見る）。</summary>
    public static bool NoticesAccepted(AppPaths paths, LauncherSettings settings)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(settings);
        try
        {
            return !string.IsNullOrWhiteSpace(settings.AcceptedNoticesSha256)
                && File.Exists(paths.FirstRunNoticesPath)
                && string.Equals(
                    Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(paths.FirstRunNoticesPath))),
                    settings.AcceptedNoticesSha256, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// 押さずに始めることが<b>ありうる</b>か（窓を作る前に見る・檔の在否だけ）。偽なら、押されるのを待つと決まっている
    /// ＝設定が切・同じ文面に未同意・動かすための一式が無い。
    /// </summary>
    public static bool MayAutoContinue(AppPaths paths, LauncherSettings settings)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(settings);
        return settings.AutoContinuePreparation
            && NoticesAccepted(paths, settings)
            && paths.ResolvePythonExe(settings.Variant) is not null;
    }

    /// <summary>利用者の操作を待つ段（お知らせ・これからすること）の姿を写す。働く段と失敗の間は何もしない。</summary>
    private void PublishWaiting()
    {
        if (_preparation is null || !_lastStepOk || IsBusy || _planningRun)
        {
            return;
        }

        if (Step is FirstRunStep.Notices)
        {
            if (CanAcceptNotices)
            {
                _preparation.WaitForUser(PreparationNeeds.Consent);
            }
            else
            {
                PublishFailure(PreparationFailures.Of(PreparationFailures.NoticesMissing));
            }
        }
        else if (Step is FirstRunStep.Variant)
        {
            if (VariantBlocked)
            {
                _preparation.WaitForUser(PreparationNeeds.ChooseOtherRuntime);
            }
            else if (_autoUndecided && string.Equals(_settings.Variant, _variant, StringComparison.Ordinal))
            {
                _preparation.CheckNeeds();
            }
            else
            {
                _preparation.WaitForUser(PreparationNeeds.ConfirmStart);
            }
        }
    }

    /// <summary>働く段に入った（全体の進みは、画面の棒と同じ重み）。</summary>
    private void PublishStage(
        string stage, FirstRunStep step, TransferMeter? meter = null, string? label = null, int? stallSeconds = null,
        string? stageLabel = null)
    {
        var shares = RunShares;
        _preparation?.BeginStage(
            stage, fraction => shares.Overall(step, fraction), meter, label, stallSeconds, stageLabel);
    }

    private FirstRunProgress.Shares RunShares => _shares ?? FirstRunProgress.Shares.For(_variant);

    /// <summary>
    /// ダウンロードの段階は、<b>本当に落とす物が在る時だけ</b>名乗る。落とす物が見当たらない回は「確かめている」と
    /// 言っておき、壊れていて取り直しになった時に、ここで名乗り直す。返り＝その 1 手（何度呼んでも 1 回だけ効く）。
    /// </summary>
    private Action DownloadStage(
        string stage, FirstRunStep step, TransferMeter meter, Func<string> label, int? stallSeconds, bool hasWork,
        CancellationToken cancellationToken, Func<string>? stageLabel = null)
    {
        var entered = false;
        var gate = new object();
        void Enter()
        {
            lock (gate)
            {
                // 中断した後に着いた報せで、「中断しました」を書き換えない。
                if (!entered && !cancellationToken.IsCancellationRequested)
                {
                    entered = true;
                    PublishStage(stage, step, meter, label(), stallSeconds, stageLabel?.Invoke());
                }
            }
        }

        if (hasWork)
        {
            Enter();
        }
        else
        {
            _preparation?.CheckNeeds(stallSeconds);
        }

        return Enter;
    }

    /// <summary>
    /// 落とし終えた数（済んだ量＝全体）を、口を数秒おきに読む側が 1 度は見られるだけ見せておく長さ。
    /// 最後の檔はまとめて書かれるので、これが無いと「3.07／3.50 GB」のまま次の段階へ移って見える。
    /// </summary>
    public static readonly TimeSpan DefaultSettleTime = TimeSpan.FromSeconds(2);

    /// <summary><see cref="DefaultSettleTime"/>（本番は作る側が差す・既定は待たない）。</summary>
    public TimeSpan SettleTime { get; set; }

    /// <summary>数え役の時計（試験の継ぎ目・null＝いまの時刻）。</summary>
    public Func<DateTimeOffset>? TransferClock { get; set; }

    /// <summary>ダウンロードの段を閉じる＝全体まで数え切り、それが見えるだけ待つ（落とす物が無かった回は待たない）。</summary>
    private async Task SettleDownloadAsync(TransferMeter meter, CancellationToken cancellationToken)
    {
        _preparation?.Transfer(meter, meter.CompleteAll());
        if (meter.SinceCompleted is not { } shown)
        {
            return;
        }

        _stepFraction = 1;
        _eta = null;
        ApplyProgress();
        if (SettleTime > shown)
        {
            await Task.Delay(SettleTime - shown, cancellationToken).ConfigureAwait(true);
        }
    }

    private void PublishFailure(ControlPreparationFailure failure) =>
        _preparation?.Fail(failure, failure.Retryable ? PreparationNeeds.Retry() : null);

    /// <summary>
    /// 起こせなかった理由を口の形にした物（起こす側が差す）。null＝<c>start_failed</c>。
    /// </summary>
    public Func<ControlPreparationFailure>? StartFailure { get; set; }

    /// <summary>
    /// <b>押されるのを待たずに準備を始める</b>（<see cref="LauncherSettings.AutoContinuePreparation"/>・既定は入）。
    /// 窓が、ドライバを見終えた後に 1 度だけ呼ぶ。
    /// </summary>
    /// <returns>始めたか（始めなければ、今までどおり〔準備を始める〕を待つ）。</returns>
    public async Task<bool> TryAutoContinueAsync()
    {
        var go = false;
        try
        {
            // 台帳とモデルの置き場を見る＝UI の綱の外。
            // **一式が揃っていて、声のデータだけが無い**回に限る（設計書 §2）＝一式の取り直しは数 GB あり、
            // Windows の確認の窓が出ることもあるので、押してもらう。揃っているかは、ダウンロードの段が
            // 飛ばす判断と同じ物で見る（組みかけ・古くなった一式は「揃っている」と読まない）。
            // 見ている間に、利用者が自分で押した・閉じた回は手を出さない（2 度目の判定）。
            go = CanAutoContinue()
                && await Task.Run(() =>
                        RuntimeLooksSound() && !Services.Models.AcquisitionCheck.Check(_paths, _settings).ModelsReady)
                    .ConfigureAwait(true)
                && CanAutoContinue();
        }
        finally
        {
            // **決まった**＝始めないなら、ここで初めて「押してください」と言う。
            _autoUndecided = false;
            if (!go)
            {
                EndChecking();
                PublishWaiting();
            }
        }

        if (!go)
        {
            return false;
        }

        Record("声のデータの取得を、自動で始めます。");
        _startHeld = false;
        try
        {
            await NextCommand.ExecuteAsync().ConfigureAwait(true);
        }
        finally
        {
            EndChecking();
        }

        // **押さずに始めた回は、押さずに終える**（本体の席の実機での気づき・2026-12-30）＝最後の画面
        // 「使えます。」で窓が開いたままだと、主窓は使えないままで（この窓は主窓の上に重なる）、
        // 誰も押していないのに、押すまで主窓を閉じることもできない。通った回だけ自分で閉じる＝
        // 〔読み上げてみる〕を押したのと同じ道。途中で止まった回は、理由を見せたまま残す。
        if (Step is FirstRunStep.Done && !_closed)
        {
            Record("声のデータが揃ったので、この窓を閉じます。");
            Completed?.Invoke(this, EventArgs.Empty);
        }

        return true;
    }

    /// <summary>
    /// 自動で始めてよいか＝設定が入・取得のために開いた・同じ文面に同意済み・
    /// <b>動かし方が保存されている物のまま</b>（勧めで替わった回は、量も中身も変わるので利用者に見せる）・
    /// その動かし方が使える。<b>最後まで通した札（<c>firstRunCompleted</c>）は見ない</b>＝声のデータの途中で
    /// 途切れた初回も続ける。
    /// </summary>
    private bool CanAutoContinue() =>
        _settings.AutoContinuePreparation
        && _openedForAcquisition
        && !_closed
        && Step is FirstRunStep.Variant
        && _lastStepOk
        && NoticesAlreadyAccepted
        && string.Equals(_settings.Variant, _variant, StringComparison.Ordinal)
        && !NextCommand.IsRunning
        && CanGoNextOnceChecked();

    /// <summary>
    /// 「確かめています」を始める＝<b>窓が、出る前に</b>呼ぶ。続けて <see cref="CheckAndDecideAsync"/> を必ず呼ぶこと。
    /// </summary>
    public void BeginChecking()
    {
        _checking = true;
        _startHeld = true;
        RaiseCheckingChanged();
    }

    private void EndChecking()
    {
        _startHeld = false;
        if (_checking)
        {
            _checking = false;
            RaiseCheckingChanged();
        }
    }

    private void RaiseCheckingChanged()
    {
        RaisePropertyChanged(nameof(NoticesSummaryText));
        RaisePropertyChanged(nameof(DecisionLine));
        RaisePropertyChanged(nameof(PlanText));
        RaisePropertyChanged(nameof(PlanVisible));
        RaisePropertyChanged(nameof(FirstGpuVisible));
        RaisePropertyChanged(nameof(FirstGpuWhyVisible));
        RaisePropertyChanged(nameof(DecisionVisible));
        RaisePropertyChanged(nameof(HasAdvanced));
        NextCommand.RaiseCanExecuteChanged();
    }

    /// <summary>
    /// 「確かめています」のまま待たせる上限。見る手は 1 つずつ期限を持つが、Windows に板の一覧を聞く所だけは
    /// 期限が無い＝返ってこない機体でも、〔準備を始める〕を押せるようにする。
    /// </summary>
    public TimeSpan CheckingLimit { get; set; } = TimeSpan.FromSeconds(20);

    /// <summary>
    /// ドライバを見て動かし方を決め、設定が入の回だけ、そのまま続きを始める（窓が開いた時の 1 手）。
    /// 上限を過ぎた回は、押せる画面に戻してから、見終えるのを待ち続ける。
    /// </summary>
    public async Task CheckAndDecideAsync()
    {
        try
        {
            var refresh = RefreshDriverAsync();
            if (await Task.WhenAny(refresh, Task.Delay(CheckingLimit)).ConfigureAwait(true) != refresh)
            {
                EndChecking();
            }

            await refresh.ConfigureAwait(true);
        }
        finally
        {
            // ドライバを見られなかった回も必ず決める＝決めるまでは「確かめています」のままなので。
            await TryAutoContinueAsync().ConfigureAwait(true);
        }
    }

    /// <summary>
    /// <b>ドライバの検分の手</b>（裁定 126 の B）＝<c>nvidia-smi</c>／torch 列挙を 1 度撃って
    /// <see cref="DriverProbe"/> を返す。null＝撃たない（試験・列挙系が差さっていない配布）。
    /// <para>
    /// 窓が <see cref="RefreshDriverAsync"/> を呼ぶ。ここが <see cref="IGpuEnumerator"/> を
    /// 名前で持たないのは、ViewModel を起動席の檔に縛らないため（<see cref="ModelFetcher"/> と同じ形）。
    /// </para>
    /// </summary>
    public Func<CancellationToken, Task<DriverProbe>>? DriverProbeAsync { get; set; }

    /// <summary>
    /// ドライバを見て、<b>勧める変種を選び直す</b>（裁定 126 の B）。
    /// <para>
    /// <b>投げない</b>＝列挙が落ちても「判らない」（<see cref="DriverProbe.Unknown"/> のまま）で進む。
    /// <b>利用者が既に自分で選んでいれば上書きしない</b>（裁定 4＝自動切替はしない。勧めるのは
    /// <b>まだ選んでいない初期値</b>だけで、選び直す口は常に開いている）。
    /// </para>
    /// </summary>
    public async Task RefreshDriverAsync(CancellationToken cancellationToken = default)
    {
        if (GpuAdapters is { } adapters && _adapters is null)
        {
            try
            {
                _adapters = await Task.Run(adapters, cancellationToken).ConfigureAwait(true);
                RaisePropertyChanged(nameof(PlanText));
            }
            catch (OperationCanceledException)
            {
                return;
            }
#pragma warning disable CA1031 // 名を言えないだけ＝準備は止めない
            catch (Exception)
#pragma warning restore CA1031
            {
            }
        }

        if (DriverProbeAsync is not { } probe)
        {
            return;
        }

        // 主窓が渡した版（裁定 126 ⑽の Preselect）。こちらが読めなかった回に残す。
        var seeded = _probe.DriverVersion;

        try
        {
            _probe = await probe(cancellationToken).ConfigureAwait(true) ?? DriverProbe.Unknown;
        }
        catch (OperationCanceledException)
        {
            return;
        }
#pragma warning disable CA1031 // 列挙の失敗でウィザードを止めない（理由は下の 1 行に出る）
        catch (Exception)
#pragma warning restore CA1031
        {
            _probe = DriverProbe.Unknown;
        }

        // **渡された版を捨てない**（裁定 126 ⑽・是正・検分）＝ここの検分は主窓のより弱い
        // （実行系がまだ無い変種の python.exe しか渡せないので nvidia-smi の 1 本だけ）。
        // 期限切れ・nvidia-smi の一時の失敗で版が消えると <see cref="VariantRecommendation.Recommend"/>
        // は「判らない」に落ちて<b>並びの先頭＝断られた変種</b>を勧め直し、Trail の
        // 「CUDA 12.6 に切り替えて取得します。」と選びが食い違う（＝また数 GB 落として、
        // 次の起動でまた断られる）。**新しく読めた回はそちらが勝つ**＝上書きはしない。
        if (string.IsNullOrWhiteSpace(_probe.DriverVersion) && !string.IsNullOrWhiteSpace(seeded))
        {
            _probe = _probe with { DriverVersion = seeded };
        }

        // **明示の選択は勧めで上書きしない**（決裁 135 ⑵）＝上書きしてよいのは
        // ⑴ まだ誰も選んでいない（本当の初回）⑵ その選択がこのドライバの下限に届かない、
        // の 2 つだけである。⑵ で替えた回は「アプリが決めた」に戻す（＝理由つきの 1 行が出る
        // ＝<see cref="DecisionLineFor"/> の cu126 の枝が「ドライバの版が 580.00 未満のため」と名乗る）。
        // **はじめに選んでおく GPU**（両対応版・司令官の裁定 2026-12-24）＝RTX 用と Radeon 用の両方が
        // 選べる機体でだけ、板の決まり（<see cref="Services.Control.GpuCatalog.DefaultChoice"/>）を聞く。
        // 片方しか選べない機体は、今までどおり（聞かない）。
        _defaultGpu = null;
        _gpuCandidates = 0;
        if (!_variantChosen && GpuEntriesAsync is { } listGpus)
        {
            try
            {
                var entries = await listGpus(cancellationToken).ConfigureAwait(true);
                _gpuCandidates = entries.Count(static e =>
                    e.Usable || e.ReasonCode == Services.Control.ControlContract.GpuRuntimeNotInstalled);
                _defaultGpu = Services.Control.GpuCatalog.DefaultChoice(entries);
            }
            catch (OperationCanceledException)
            {
                return;
            }
#pragma warning disable CA1031 // 板を数えられなくても、はじめの準備は止めない（今までの勧めに落ちる）
            catch (Exception)
#pragma warning restore CA1031
            {
                _defaultGpu = null;
            }
        }

        // 検分が版を読めず、板が名乗っている回は、その版を以後の判断ぜんぶに使う＝板の動かし方を断った版と、
        // 下の勧め・錠が見る版を食い違わせない。
        if (_defaultGpu is not null)
        {
            _probe = WithBoardDriver(_probe, _defaultGpu);
        }

        var belowMinimum = VariantRecommendation.IsBelowMinimum(_variant, _probe.DriverVersion);
        if (!_variantChosen || belowMinimum)
        {
            var recommended = VariantForGpu(_defaultGpu, VariantChoices, _probe)
                ?? VariantRecommendation.Recommend(VariantChoices, _probe);
            if (VariantChoices.Contains(recommended, StringComparer.Ordinal)
                && !string.Equals(recommended, _variant, StringComparison.Ordinal))
            {
                SetProperty(ref _variant, recommended, nameof(Variant));
                _variantChosen = false;
                _variantFromSettings = false;

                // **決めたのはアプリである**＝檔にもそう書く（是正・検分）。
                _variantChosenByUser = false;
            }
        }

        UpdateVariantNotes();
    }

    /// <summary>
    /// はじめに選んでおく板を決める手（主窓が差す・両対応版）。null＝聞かない（今までの勧めだけ）。
    /// </summary>
    public Func<CancellationToken, Task<IReadOnlyList<Services.Control.GpuEntry>>>? GpuEntriesAsync { get; set; }

    /// <summary>決まりで選ばれた板（聞いていない・決まらなかった回は null）。</summary>
    private Services.Control.GpuEntry? _defaultGpu;

    /// <summary>選べる板（使える板＋取得すれば使える板）の数。理由の 1 行は 2 枚以上のときだけ出す。</summary>
    private int _gpuCandidates;

    /// <summary>
    /// 2 枚目に「最初に使う GPU」を見出しで出すか＝決まりの板が決まっていて、いまの動かし方がその板の物。
    /// 利用者が詳細で動かし方を選び直した回・板を数えられなかった回は、今までの 1 行（<see cref="DecisionLine"/>）。
    /// </summary>
    public bool FirstGpuVisible => !_checking && DefaultGpuMatchesVariant();

    /// <summary>今までの 1 行を本文に出すか（「最初に使う GPU」を出した回は詳細の中へ移る）。</summary>
    public bool DecisionVisible => !FirstGpuVisible;

    /// <summary>「最初に使う GPU　NVIDIA GeForce RTX 3090」。</summary>
    public string FirstGpuLine => _defaultGpu is null
        ? string.Empty
        : string.Format(
            System.Globalization.CultureInfo.InvariantCulture, UiStrings.WizardFirstGpuFormat, _defaultGpu.Name);

    /// <summary>自動で決めた理由を出すか＝選べる GPU が 2 枚以上（1 枚だけの人には、名前だけ）。</summary>
    public bool FirstGpuWhyVisible => FirstGpuVisible && _gpuCandidates >= 2;

    /// <summary>RTX 用（cu130／cu126）と Radeon 用（rocm-*）の両方が選べるか（<b>純関数</b>）。</summary>
    public static bool OffersBothFamilies(IReadOnlyList<string> choices)
    {
        ArgumentNullException.ThrowIfNull(choices);
        return choices.Any(static v => RuntimeVariants.IsCuda(v)) && choices.Any(static v => RuntimeVariants.IsRocm(v));
    }

    /// <summary>
    /// その板を動かす動かし方（<b>純関数</b>）。板が無い・一覧に合う物が無い回は null（＝今までの勧めへ）。
    /// NVIDIA の板＝ドライバの版で cu130／cu126 を選ぶ（<b>どちらの下限にも届かない回は null</b>＝動かない物を
    /// 選んでおかず、一覧ぜんぶからの勧めに任せる）。AMD の板＝Radeon 用。
    /// </summary>
    public static string? VariantForGpu(
        Services.Control.GpuEntry? gpu, IReadOnlyList<string> choices, DriverProbe probe)
    {
        ArgumentNullException.ThrowIfNull(choices);
        ArgumentNullException.ThrowIfNull(probe);
        if (gpu is null)
        {
            return null;
        }

        if (gpu.Vendor == "amd")
        {
            // その板の世代の一式（表に在り、台帳も在る回）。無ければ、選べる最初の Radeon 用。
            var own = RadeonGenerations.ForArch(gpu.Arch)?.Variant;
            return own is not null && choices.Contains(own, StringComparer.Ordinal)
                ? own
                : choices.FirstOrDefault(static v => RuntimeVariants.IsRocm(v));
        }

        if (gpu.Vendor != "nvidia")
        {
            return null;
        }

        var cuda = choices.Where(static v => RuntimeVariants.IsCuda(v)).ToArray();
        if (cuda.Length == 0)
        {
            return null;
        }

        var withDriver = WithBoardDriver(probe, gpu);
        var chosen = VariantRecommendation.Recommend(cuda, withDriver);
        return VariantRecommendation.IsBelowMinimum(chosen, withDriver.DriverVersion) ? null : chosen;
    }

    /// <summary>ドライバの版が読めていない回は、NVIDIA の板が名乗る版（NVIDIA の道具が読んだ物）を足す。</summary>
    private static DriverProbe WithBoardDriver(DriverProbe probe, Services.Control.GpuEntry gpu) =>
        gpu.Vendor == "nvidia"
        && string.IsNullOrWhiteSpace(probe.DriverVersion)
        && !string.IsNullOrWhiteSpace(gpu.DriverVersion)
            ? probe with { DriverVersion = gpu.DriverVersion }
            : probe;

    /// <summary>
    /// 決まりで選ばれた板が、いま選んである動かし方の板か（＝その板を設定に覚えてよいか）。
    /// </summary>
    private bool DefaultGpuMatchesVariant() =>
        _defaultGpu is { } gpu
        && (gpu.Vendor == "amd"
            ? RuntimeVariants.IsRocm(_variant)
            : gpu.Vendor == "nvidia" && RuntimeVariants.IsCuda(_variant));

    /// <summary>
    /// <b>設定に残っている動かし方が「利用者の明示の選択」か</b>（<b>純関数</b>・決裁 135 ⑵）。
    /// <para>
    /// 見るのは 3 つ＝⑴ この配布物が出せる一覧に在る綴りか
    /// ⑵ <b>取得のために開いた回か</b>（偽＝〔はじめの準備をやり直す〕＝アプリに決め直させる回・
    /// 是正・検分）⑶ <see cref="LauncherSettings.VariantChosenByUser"/>。
    /// </para>
    /// <para>
    /// ⑶ が <c>null</c>（この欄より古い <c>settings.json</c>＝v2.0.0 まで）の回だけ、
    /// <b>従来どおりの推測</b>に落ちる＝「まだ 1 度も通しておらず
    /// （<see cref="LauncherSettings.FirstRunCompleted"/> が偽）、綴りが配られたままの既定
    /// （<see cref="LauncherSettings.DefaultVariant"/>）」でなければ選ばれた物とみなす。
    /// <b>この推測は檔へ書き戻さない</b>（<c>_variantChosenByUser</c> の註）＝
    /// 次の保存から本当の真偽が入る。
    /// </para>
    /// <para>
    /// <b>下限の判定はここでしない</b>＝ドライバの版はこの時点ではまだ読めていない
    /// （<see cref="RefreshDriverAsync"/> が読む）。下限未満だった回はそちらが勧めで言い換える。
    /// </para>
    /// </summary>
    public static bool IsExplicitChoice(
        IReadOnlyList<string> choices, LauncherSettings settings, bool openedForAcquisition = true)
    {
        ArgumentNullException.ThrowIfNull(choices);
        ArgumentNullException.ThrowIfNull(settings);

        if (!choices.Contains(settings.Variant, StringComparer.Ordinal))
        {
            return false;
        }

        // 〔はじめの準備をやり直す〕＝**アプリが決め直す**回である（勧めを殺さない）。
        if (!openedForAcquisition)
        {
            return false;
        }

        if (settings.VariantChosenByUser is bool chosen)
        {
            return chosen;
        }

        var untouched = !settings.FirstRunCompleted
            && string.Equals(
                settings.Variant, LauncherSettings.DefaultVariant, StringComparison.Ordinal);
        return !untouched;
    }

    /// <summary>いま見えているドライバの版（読めていなければ null）。</summary>
    public string? DriverVersion => _probe.DriverVersion;

    public ReleaseFlavor Flavor { get; }

    public IReadOnlyList<string> VariantChoices { get; }

    /// <summary>いま済んだ段の記録（画面の左に並べる）。</summary>
    public ObservableCollection<string> Trail { get; } = [];

    public AsyncRelayCommand NextCommand { get; }

    public RelayCommand BackCommand { get; }

    public RelayCommand CancelCommand { get; }

    public FirstRunStep Step
    {
        get => _step;
        private set
        {
            if (!SetProperty(ref _step, value))
            {
                return;
            }

            RaisePropertyChanged(nameof(StepTitle));
            RaisePropertyChanged(nameof(StepNumberText));
            RaisePropertyChanged(nameof(NextButtonText));
            RaisePropertyChanged(nameof(IsNoticesStep));
            RaisePropertyChanged(nameof(IsVariantStep));
            RaisePropertyChanged(nameof(IsWorkStep));
            RaisePropertyChanged(nameof(IsDoneStep));
            RaisePropertyChanged(nameof(HasAdvanced));
            RaisePropertyChanged(nameof(BackVisible));
            RaisePropertyChanged(nameof(SmartAppControlNoticeVisible));
            NextCommand.RaiseCanExecuteChanged();
            BackCommand.RaiseCanExecuteChanged();

            // 題は段ごとに決め直す。始める前の画面へ戻った回は、落とす物も見直す（途中まで落とした分を引く）。
            SetDownloadTitle(null);
            RaisePropertyChanged(nameof(ModelsReusedVisible));
            if (_step is FirstRunStep.Variant)
            {
                RefreshNeed();
                RefreshSizeText();
            }

            // 段を出たら秒は刻まない（決裁 137 ⒞）＝止まった画面に古い秒が居座らない。
            // 刻みを持つのは<b>待たせる 3 段</b>だけ（モデル・確認・起動の確認）。
            if (_step is not (FirstRunStep.Models or FirstRunStep.Warmup or FirstRunStep.Start))
            {
                LoadingTicker.Stop();
                _loadingVoices = false;
            }

            // 「いま何をしているか」は段に従う（働く段以外は空＝出す物が無い）。
            PhaseText = PhaseLine(_step);
            UacNoticeVisible = false;

            // 1 本のバーは**段が変わった瞬間にも**組み直す（段ごとに 0 へ戻さない＝段 B-3）。
            _stepFraction = 0;
            _eta = null;
            ApplyProgress();
            PublishWaiting();
        }
    }

    /// <summary>段 1 の題（`v2-copy.md` §2）。</summary>
    public const string TitleNotices = "お知らせ";

    /// <summary>段 2 の題（`v2-copy.md` §2）。</summary>
    public const string TitleVariant = "これからすること";

    /// <summary>段 3 の題＝<b>働く 4 段で同じ 1 つ</b>（`v2-copy.md` §2）。</summary>
    public const string TitlePreparing = "準備しています";

    /// <summary>完了の題（`v2-copy.md` §2）。</summary>
    public const string TitleDone = "使えます。";

    /// <summary>
    /// 見せる段の題（`v2-copy.md` §2＝<b>4 つ</b>）。
    /// <para>
    /// <b>内部の段は 1 つも言い替えない</b>（<see cref="FirstRunStep"/>＝v2.0.1（2）で
    /// 「新しいファイルの確認」を足して 8 段になった）＝ここは<b>表示用の対応表</b>である。
    /// 働く 4 段（取得・展開・モデル・起動）は利用者からは 1 つの「準備しています」に見え、
    /// いま何をしているかは <see cref="PhaseText"/> の 1 行が名乗る。
    /// </para>
    /// </summary>
    public static string Title(FirstRunStep step) => step switch
    {
        FirstRunStep.Notices => TitleNotices,
        FirstRunStep.Variant => TitleVariant,
        FirstRunStep.Download or FirstRunStep.Install or FirstRunStep.Models
            or FirstRunStep.Warmup or FirstRunStep.Start => TitlePreparing,
        FirstRunStep.Done => TitleDone,
        _ => step.ToString(),
    };

    /// <summary>
    /// 記録（<see cref="Trail"/>・ログ）に残す段の名（<b>内輪の 7 つのまま</b>）。
    /// 画面の題（<see cref="Title"/>）が 4 つに畳まれても、詳細の中の記録は
    /// どの段で何が起きたかを段ごとに残す（`v2-copy.md` §1-8＝記録の字は据え置き）。
    /// </summary>
    public static string TrailTitle(FirstRunStep step) => step switch
    {
        FirstRunStep.Notices => "通知",
        FirstRunStep.Variant => "動かし方",
        FirstRunStep.Download => "動かすための部品",
        FirstRunStep.Install => "展開",
        FirstRunStep.Models => "声のデータ",
        FirstRunStep.Warmup => "新しいファイルの確認",
        FirstRunStep.Start => "起動の確認",
        FirstRunStep.Done => "完了",
        _ => step.ToString(),
    };

    /// <summary>画面の題。<b>落としている間は、落としている物を名乗る</b>（v2.2.3）。</summary>
    public string StepTitle => _downloadTitle ?? Title(Step);

    private void SetDownloadTitle(string? title)
    {
        if (!string.Equals(_downloadTitle, title, StringComparison.Ordinal))
        {
            _downloadTitle = title;
            RaisePropertyChanged(nameof(StepTitle));
        }
    }

    // ---- この回に何を落とすか（v2.2.3・字は AcquisitionText） ----------------------

    /// <summary>Windows の板の一覧を読む手（主窓が差す・UI の綱の外で呼ぶ）。</summary>
    public Func<IReadOnlyList<GpuAdapterInfo>>? GpuAdapters { get; set; }

    /// <summary>これから使う板の名（決められない回は null）。</summary>
    private string? Board => AcquisitionText.BoardFor(
        _variant, _adapters,
        DefaultGpuMatchesVariant() ? _defaultGpu!.Name : null,

        // 設定に残っている名は、板の一覧と突き合わせられる回だけ使う（前の板の名のことが在る）。
        _adapters is { Count: > 0 } ? _openedBoard : null,
        _probe.GpuName);

    /// <summary>働いている間の「声のデータは今ある物を使います」を出すか（落とし始めたら引っ込める）。</summary>
    public bool ModelsReusedVisible => IsWorkStep && _need is { Models: false } && !_modelsFetched;

    private AcquisitionNeed? ComputeNeed() => NeedFor(_paths, _settings, _variant);

    /// <summary>
    /// その動かし方で、この回に落とす物と、これから要る空きを檔の在否から決める（一覧が読めない回は null・
    /// <b>檔を見に行く</b>）。
    /// </summary>
    public static AcquisitionNeed? NeedFor(AppPaths paths, LauncherSettings settings, string variant)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (TryPlan(paths, variant, skipVcRedist: true, out _) is not { } plan)
        {
            return null;
        }

        var runtime = !RuntimeLooksSound(paths, settings, variant);
        long runtimeBytes = 0, runtimeDisk = 0;
        if (runtime)
        {
            var requests = FetchPlanner.ToDownloadRequests(plan, paths.DownloadCacheDir);
            var meter = new TransferMeter();
            meter.Expect(requests);
            runtimeBytes = meter.HasWork ? meter.Read().TotalBytes ?? plan.CacheBytes : 0;
            runtimeDisk = plan.CacheBytes + plan.EstimatedRuntimeBytes
                - requests.Sum(static r => HeldBytes(r.DestinationPath, r.ExpectedSize ?? 0, r.ExpectedSize ?? 0));
        }

        var models = Services.Models.AcquisitionCheck.NeedsModelDownload(paths, variant);
        var modelBytes = !models ? 0
            : RuntimeVariants.IsCpuFast(variant) ? Services.Models.CpuFastModelFetcher.MissingBytes(paths)
            : Services.Models.AcquisitionCheck.ModelFiles(paths, variant)?
                .Where(static f => !f.Present).Sum(static f => f.Size) ?? plan.ModelBytes;
        return new AcquisitionNeed(
            runtime, runtimeBytes, models, modelBytes,
            Everything: runtimeBytes >= plan.CacheBytes && modelBytes >= plan.ModelBytes && runtime && models)
        {
            RuntimeDiskBytes = Math.Max(0, runtimeDisk),
            ModelDiskBytes = !models ? 0 : Math.Max(0, modelBytes - PartialModelBytes(paths, variant, modelBytes)),
        };
    }

    /// <summary>もう円盤に在る分（出来上がった檔か、途中まで落ちた <c>.part</c>）。</summary>
    /// <param name="path">着地先。</param>
    /// <param name="whole">出来上がった檔の長さ（負＝本名の檔は見ない）。</param>
    /// <param name="limit">数える上限。</param>
    private static long HeldBytes(string path, long whole, long limit)
    {
        try
        {
            var file = new FileInfo(path);
            if (file.Exists && file.Length == whole)
            {
                return whole;
            }

            var part = new FileInfo(path + ".part");
            return part.Exists ? Math.Min(part.Length, limit) : 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    /// <summary>
    /// 途中まで落ちた声のデータの長さ（v5＝<c>.part</c>・v4＝<c>huggingface_hub</c> の <c>*.incomplete</c>）。
    /// </summary>
    private static long PartialModelBytes(AppPaths paths, string variant, long missing)
    {
        if (RuntimeVariants.IsCpuFast(variant))
        {
            // 本名の檔は、足りないと判った物（中身が古い回も在る）＝当てにしない。
            return HeldBytes(paths.CpuFastModelPath, -1, missing);
        }

        try
        {
            var hub = new DirectoryInfo(
                Path.Combine(paths.HfHomeDir, Services.Models.AcquisitionCheck.HubSubdirectory));
            return hub.Exists
                ? Math.Min(missing, hub.EnumerateFiles("*.incomplete", SearchOption.AllDirectories).Sum(static f => f.Length))
                : 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    /// <summary>空きを読む手（試験の継ぎ目・既定＝<see cref="FreeBytes"/>）。</summary>
    public Func<string, long?> FreeBytesReader { get; set; } = FreeBytes;

    /// <summary>始める前の画面の間だけ見直す（始めた後は、始めた時の答えを最後まで使う）。</summary>
    private void RefreshNeed()
    {
        if (Step is not (FirstRunStep.Notices or FirstRunStep.Variant) || _planningRun)
        {
            return;
        }

        _need = ComputeNeed();
        RaisePropertyChanged(nameof(PlanText));
        RaisePropertyChanged(nameof(NoticesSummaryText));
    }

    /// <summary>働く段に入った時の 1 行。落とすと決まっていない間は「ダウンロードしています」と言わない。</summary>
    private string WorkLine(FirstRunStep step) => step is not FirstRunStep.Download
        ? PhaseLine(step)
        : _need is null or { FetchesRuntime: true }
            ? AcquisitionText.Downloading(_variant, Board)
            : AcquisitionText.Checking;

    /// <summary>
    /// 見せる段の番号（1 起点・<b>完了は番号を持たない</b>＝0）。
    /// <paramref name="noticesSkipped"/>＝同じ版のお知らせに同意済みで段 1 を飛ばした回。
    /// </summary>
    public static int VisibleStepNumber(FirstRunStep step, bool noticesSkipped) => step switch
    {
        FirstRunStep.Notices => 1,
        FirstRunStep.Variant => noticesSkipped ? 1 : 2,
        FirstRunStep.Done => 0,
        _ => noticesSkipped ? 2 : 3,
    };

    /// <summary>見せる段の数（ふだん 3・お知らせを飛ばした回は 2）。</summary>
    public int VisibleStepCount => _noticesSkipped ? 2 : 3;

    /// <summary>お知らせの段を飛ばしたか（同じ版に同意済み＝決裁 130 Q3）。</summary>
    public bool NoticesSkipped => _noticesSkipped;

    /// <summary>段番号の綴り（<c>3 / 3</c>・完了は空＝番号を出さない）。</summary>
    public string StepNumberText =>
        VisibleStepNumber(Step, _noticesSkipped) is int number and > 0
            ? number.ToString(CultureInfo.InvariantCulture) + " / "
              + VisibleStepCount.ToString(CultureInfo.InvariantCulture)
            : string.Empty;

    /// <summary>
    /// 「次へ」の文言（`v2-copy.md` §2・§1-8）。
    /// <para>
    /// <b>働く段には「次へ」が無い</b>（裁定 94 ⑴）＝取得→展開→モデル→起動は自動で繋がるので、
    /// この文言が出るのは⑴ お知らせ ⑵ 確認 ⑶ 完了 ⑷ <b>失敗した段（「もう一度」）</b>の 4 つだけである。
    /// </para>
    /// </summary>
    public string NextButtonText => !_lastStepOk
        ? UiStrings.WizardRetryButton
        : Step switch
        {
            FirstRunStep.Notices => UiStrings.WizardNextButton,
            FirstRunStep.Variant => UiStrings.WizardStartButton,
            FirstRunStep.Done => "読み上げてみる",
            _ => UiStrings.WizardNextButton,
        };

    /// <summary>直前の段が成功したか（偽なら「次へ」は「やり直す」になる）。</summary>
    public bool LastStepOk => _lastStepOk;

    /// <summary>
    /// 通知文を実際に読み込めたか（＝同意の証跡 <c>acceptedNoticesSha256</c> を残せるか）。
    /// <b>偽の間は同意できない</b>（裁定 46＝ランチャは初回取得前にこの檔を表示する）。
    /// </summary>
    public bool CanAcceptNotices => _noticesSha256 is not null;

    public bool IsNoticesStep => Step is FirstRunStep.Notices;

    public bool IsVariantStep => Step is FirstRunStep.Variant;

    public bool IsWorkStep => Step is FirstRunStep.Download or FirstRunStep.Install
        or FirstRunStep.Models or FirstRunStep.Warmup or FirstRunStep.Start;

    public bool IsDoneStep => Step is FirstRunStep.Done;

    /// <summary>
    /// 詳細の畳み（<c>FirstRunAdvancedExpander</c>）を出す段か。
    /// お知らせの段には別の畳み（全文＝<c>FirstRunNoticesExpander</c>）が在るので出さない。
    /// グラフィックスを見終えるまでも出さない＝決まっていない量と、動かし方の選びが中に在る。
    /// </summary>
    public bool HasAdvanced => !IsNoticesStep && !(_checking && IsVariantStep);

    /// <summary>
    /// この機体の Smart App Control（<c>decisions.md</c> 140・v2.0.2）。
    /// 束ねる側（<see cref="MainViewModel.CreateFirstRun"/>）が <see cref="AppServices"/> から渡す＝
    /// <b>ウィザードは登録簿を自分で読まない</b>（試験は値を直に置く）。
    /// </summary>
    public Services.Security.SmartAppControlState SmartAppControl
    {
        get => _smartAppControl;
        set
        {
            if (SetProperty(ref _smartAppControl, value))
            {
                RaisePropertyChanged(nameof(SmartAppControlNoticeVisible));
                RaisePropertyChanged(nameof(SmartAppControlNoticeText));
            }
        }
    }

    /// <summary>
    /// <b>これからすることの段に告知を出すか</b>＝<b>有効な機体だけ</b>。
    /// <para>
    /// 出す場所がここなのは憲章 原則 3（押す前に正直に言う）である＝この段の次の 1 手が
    /// 〔準備を始める〕＝<b>5 GB のダウンロードの開始</b>であり、Smart App Control が有効な機体では
    /// <b>落とし終えてもしゃべらせられない</b>。落とさせてから告げるのは嘘に近い。
    /// </para>
    /// </summary>
    public bool SmartAppControlNoticeVisible =>
        IsVariantStep && SmartAppControlNotice.WizardNotice(SmartAppControl) is not null;

    /// <summary>その 1 行（出さない回は空＝束縛が null を掴まない）。</summary>
    public string SmartAppControlNoticeText =>
        SmartAppControlNotice.WizardNotice(SmartAppControl) ?? string.Empty;

    /// <summary>
    /// この画面が始まる段（＝<see cref="Back"/> がこれより手前へは戻らない）。
    /// お知らせを飛ばした回は確認の段が最初になる。
    /// </summary>
    private FirstRunStep FirstStep => _noticesSkipped ? FirstRunStep.Variant : FirstRunStep.Notices;

    /// <summary>
    /// <b>同じ版のお知らせに既に同意している</b>か（決裁 130 Q3・<c>v2-spec.md</c> §3 段 1 の ⑶）。
    /// <para>
    /// 読み込んだ全文の sha256 と <c>settings.acceptedNoticesSha256</c> の突き合わせだけで決まる
    /// ＝<b>新しい判定も新しい鍵も足していない</b>。文面が別の版になった回は偽に戻り、
    /// もう 1 度お知らせの段から始まる。
    /// </para>
    /// </summary>
    public bool NoticesAlreadyAccepted =>
        _noticesSha256 is not null
        && string.Equals(_settings.AcceptedNoticesSha256, _noticesSha256, StringComparison.OrdinalIgnoreCase);

    /// <summary>通知文（<b>そのまま出す</b>＝席が要約しない＝裁定 46）。</summary>
    public string NoticesText
    {
        get => _noticesText;
        private set => SetProperty(ref _noticesText, value);
    }

    /// <summary>同意した通知文の sha256（設定に残す＝文面が変わったら取り直す）。</summary>
    public string? NoticesSha256 => _noticesSha256;

    public bool Accepted
    {
        get => _accepted;
        set
        {
            if (SetProperty(ref _accepted, value))
            {
                NextCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string Variant
    {
        get => _variant;
        set
        {
            if (string.IsNullOrWhiteSpace(value) || !SetProperty(ref _variant, value))
            {
                return;
            }

            // 利用者が自分で選んだ＝以後は勧めで上書きしない（裁定 4・126 の B）。
            _variantChosen = true;

            // **檔にもそう書く**（是正・検分）＝次に開いたときアプリが決め直さない。
            _variantChosenByUser = true;

            // **この画面で選び直した**＝もう「設定で選んだ」ではない（決裁 135 ⑵）。
            _variantFromSettings = false;
            UpdateVariantNotes();
        }
    }

    /// <summary>
    /// <b>いま選んでいる変種はこのドライバでは動かない</b>（裁定 126 の B）＝
    /// 真の間は「この構成で取得を始める」を押せない（<see cref="CanGoNext"/>）。
    /// <c>cpu</c> はいつでも偽（GPU を見ない）。ドライバの版が読めない機体も偽＝止めない。
    /// </summary>
    public bool VariantBlocked => VariantBlockReason is not null;

    /// <summary>
    /// 押せない理由の 1 行（押せるなら null）。
    /// 例＝<c>このドライバ（537.58）では CUDA 13.0 は動きません（下限 580.00）。CUDA 12.6 を選んでください。</c>
    /// </summary>
    public string? VariantBlockReason =>
        VariantRecommendation.BlockReason(VariantChoices, _variant, _probe.DriverVersion);

    public string VariantDisplayName => RuntimeVariants.DisplayName(_variant);

    /// <summary>
    /// CPU 変種の注記（裁定 13＝「遅い」を明記する）。
    /// <para>
    /// <b>版の名は 2 つだけ</b>（`v2-copy.md` §0＝<c>RTX（CUDA）</c>／<c>Radeon（ROCm）</c>）＝
    /// ここで「ROCm 版」という<b>3 つ目の名</b>を綴らない。「未保障」は帳面の語なので、
    /// 憲章 根 6 の平語（どこまで試したか・どこは試していないか）に言い直す。
    /// 技術語（bf16・製品名）は詳細の中なので出してよい（`v2-spec.md` §6-2）。
    /// </para>
    /// </summary>
    public string VariantNote => RuntimeVariants.IsCpuFast(_variant)
        ? CpuFastNote
        : RuntimeVariants.IsCpu(_variant)
        ? "CPU は GPU の数百分の一の速さです。配信用途では勧めません（試すためだけの選択肢です）。"
        : RuntimeVariants.IsRocm(_variant)
            ? "Radeon（ROCm）で動かします。精度は bf16 に固定されます"
              + "（Radeon 8060S と Radeon RX 7600 で確認済み。ほかの Radeon では試していません）。"
            : "NVIDIA の GPU で動きます。ドライバの版が下限に届いているか下の行を確かめてください。";

    /// <summary>CPU（高速）の注記（<see cref="VariantNote"/>）。</summary>
    public const string CpuFastNote =
        "GPU を使わずに、CPU だけで読み上げます。GPU の無いパソコンや、GPU でうまく動かないときに向いています。";

    /// <summary>
    /// <b>アプリが決めた動かし方を告げる 1 行</b>（決裁 130 Q1・`v2-copy.md` §2 段 2・<b>純関数</b>）。
    /// <para>
    /// <b>選ばせない</b>＝判定は <see cref="VariantRecommendation.Recommend"/> そのままで、
    /// ここは<b>その結果を名乗るだけ</b>である（新しい判定は 1 行も書かない）。
    /// 動かし方の名は <see cref="BandText.VariantName"/> の 4 語（CUDA 13.0／CUDA 12.6／ROCm／CPU）＝
    /// 帯と同じ綴りを使う（同じ画面に 2 通りの名を並べない）。
    /// </para>
    /// <para>
    /// <b>CPU は GPU が在る機体では一切見せない</b>（憲章 §7 既定）＝ここが CPU を名乗るのは
    /// <see cref="VariantRecommendation.Recommend"/> が「見た上で 0 台」と決めた回だけである。
    /// </para>
    /// </summary>
    /// <param name="variant">決まった動かし方（台帳の綴り）。</param>
    /// <param name="gpuName">1 台目の製品名（読めなければ null＝括弧ごと落とす）。</param>
    /// <param name="probe">
    /// その判定の<b>もと</b>（null＝渡さない＝従来どおり結果だけを名乗る）。
    /// <b>要る理由</b>（是正・検分）＝<see cref="VariantRecommendation.Recommend"/> の戻りは
    /// 3 通りの事情を 1 つの綴りに畳む。⑴ <c>cpu</c> は「見た上で 0 台」だけでなく
    /// <b>版が読めていて下限未満</b>（＝GPU は在る）でも返る ⑵ <c>cu130</c> は
    /// <b>まだ何も見ていない・列挙が落ちた</b>回の<b>並びの先頭</b>としても返る。
    /// 事情を見ずに名乗ると、GeForce の機体に「GPU が見つかりませんでした」と告げたり、
    /// 何も見ていないのに「このパソコンは CUDA 13.0 です」と言い切ったりする。
    /// </param>
    /// <param name="chosenInSettings">
    /// <b>設定で選ばれた動かし方をそのまま使う回</b>（決裁 135 ⑵・v2.0.1）＝
    /// この 1 行は「アプリが決めました」ではなく<b>「設定で選んだ … で動かします。」</b>になる。
    /// <b>先に言う枝が 2 つある</b>＝⑶ 版を間違えて入れた回（E-06b）と
    /// ⑵ グラフィックスを検められなかった回（<see cref="UnknownDecisionLine"/>・是正・検分）＝
    /// どちらも設定より重い事実で、消すと画面が知らない事を言い切ることになる。
    /// </param>
    /// <param name="boardName">
    /// 使う板の名（一覧から決まった回だけ・null＝<paramref name="gpuName"/> で見る）。<b>名乗りには使わない</b>＝
    /// 確かめていない板の断りを付けるかを決めるだけ。
    /// </param>
    public static string DecisionLineFor(
        string? variant, string? gpuName, DriverProbe? probe = null, bool chosenInSettings = false,
        string? boardName = null)
    {
        var name = string.IsNullOrWhiteSpace(gpuName) ? null : "（" + gpuName.Trim() + "）";
        var chosen = variant?.Trim();
        var driver = probe?.DriverVersion;

        // ⑶ **版を間違えて入れた回**＝いちばん先に言う（E-06b・是正・段 G・high 8／medium 12）。
        // 公式ページ（site/index.html）が「まちがえて入れても、開いたときにアプリが教えます」と
        // 約束している 1 行はここである。**片方の会社の板しか居ないとき**にだけ言う＝
        // NVIDIA と AMD が同居した機体（ノートの内蔵 Radeon ＋ GeForce）で誤爆しない。
        if (WrongEditionFor(chosen, probe) is { } wrongEdition)
        {
            return wrongEdition;
        }

        // ⑵ **判らないまま並びの先頭に落ちた回**＝決めたふりをしない（`v2-spec.md` §1-2）。
        // **⑷ より先に言う**（是正・検分）＝この枝が持っている 2 つの事実
        // （グラフィックスを検められなかった・うまく動かないときは 詳細 で替えられる）は、
        // 設定に何が入っていようと消えない。順を逆にすると、検分が落ちた機体に
        // 「設定で選んだ CUDA 13.0 で動かします。」とだけ告げて、知らない事を 2 つ言い切ることになる。
        if (probe is not null
            && string.IsNullOrWhiteSpace(driver)
            && (!probe.Probed || probe.FailureReason is not null)
            && chosen is RuntimeVariants.Cu130 or RuntimeVariants.Cu126)
        {
            return UnknownDecisionLine(chosen);
        }

        // ⑷ **設定で選んだ物をそのまま使う回**（決裁 135 ⑵）＝決めたのはアプリではない。
        if (chosenInSettings)
        {
            return ChosenInSettingsLine(chosen);
        }

        return chosen switch
        {
            // CPU（高速）＝遅いとも配信に使えないとも言わない。GPU が在るのに自分で選んだ人も来るので、
            // 「見つかりませんでした」は**見た上で 0 台だった回だけ**言う。
            RuntimeVariants.CpuFast =>
                VariantRecommendation.IsBelowMinimum(RuntimeVariants.Cu126, driver)
                    ? DriverTooOldHead(name, driver) + CpuFastDecisionTail + DriverTooOldTail
                    : probe is { Probed: true, GpuCount: 0, FailureReason: null } && string.IsNullOrWhiteSpace(driver)
                        ? NoGpuDecisionHead + CpuFastDecisionTail
                        : CpuFastDecisionTail,

            // ⑴ **版が読めていて下限未満**の cpu＝GPU は在る（A4）＝数字ごと名乗る。
            RuntimeVariants.Cpu =>
                VariantRecommendation.IsBelowMinimum(RuntimeVariants.Cu126, driver)
                    ? DriverTooOldDecisionLine(name, driver)
                    : NoGpuDecisionLine,
            // **「AMD の Radeon」の後ろに NVIDIA の製品名を置かない**（是正・段 G・high 8）＝
            // 上の E-06b が拾いきれない回（両社の板が同居していて、名前だけが NVIDIA だった回）
            // でも、名乗る名前と会社が食い違わないようにする。
            var verified when RadeonGenerations.ForVariant(verified) is { Verified: true } =>
                DecisionLead + "AMD の Radeon"
                + (Services.Gpu.GpuVendors.IsNvidia(gpuName) ? null : name) + "・ROCm で動かします。"
                + (IsUnverifiedFastBoard(verified, boardName ?? gpuName) ? UiStrings.UnverifiedBoardNote : null),

            // **試作の世代**＝選ぶ前に、確かめていない事と頼みを読めるようにする
            // （司令官の裁定 2026-12-24・司令塔の頼み 1）。
            var experimental when RadeonGenerations.IsExperimental(experimental) =>
                DecisionLead + "AMD の Radeon"
                + (Services.Gpu.GpuVendors.IsNvidia(gpuName) ? null : name) + "・ROCm で動かします。"
                + UiStrings.WizardExperimentalNote,
            RuntimeVariants.Cu126 =>
                DecisionLead + "NVIDIA の GPU" + name + "・CUDA 12.6 で動かします"
                + "（グラフィックスドライバの版が " + DriverRequirement.Minimum(RuntimeVariants.Cu130)
                + " 未満のためです）。",
            RuntimeVariants.Cu130 =>
                DecisionLead + "NVIDIA の GPU" + name + "・CUDA 13.0 で動かします。",
            _ => DecisionLead + BandText.VariantName(chosen) + " で動かします。",
        };
    }

    /// <summary>
    /// 確かめた世代の、確かめていない板か（<b>純関数</b>）。板の名が読めない・ほかの会社の板の名しか無い回は偽＝
    /// 判らない物を「確かめていない」と言い切らない。8050S（gfx1151）も偽＝字を変えない。
    /// </summary>
    private static bool IsUnverifiedFastBoard(string? variant, string? boardName) =>
        RadeonGenerations.ForVariant(variant) is { Verified: true, FastPath: true } generation
        && !string.IsNullOrWhiteSpace(boardName)
        && !Services.Gpu.GpuVendors.IsNvidia(boardName)
        && !Services.Control.GpuCatalog.IsVerifiedBoard(generation.Arch, boardName);

    /// <summary>
    /// 段 2 の本文の<b>頭の 1 文</b>（`v2-copy.md` §2 段 2 の逐語）＝
    /// <b>アプリが決めた</b>ことを告げる 1 文（決裁 130 Q1 が届けたい 1 文はこれである）。
    /// </summary>
    public const string DecisionLead = "このパソコンに合わせて、動かし方を選びました。";

    /// <summary>
    /// 設定で選ばれた動かし方をそのまま使う回の頭（決裁 135 ⑵・v2.0.1）。
    /// <b>「選びました」と名乗らない</b>＝選んだのは利用者である。
    /// </summary>
    public const string ChosenInSettingsLead = "設定で選んだ ";

    /// <summary>
    /// 同・1 行まるごと（<b>純関数</b>）＝<c>設定で選んだ CUDA 12.6 で動かします。</c>。
    /// 名は <see cref="BandText.VariantName"/> の 4 語（CUDA 13.0／CUDA 12.6／ROCm／CPU）＝
    /// 帯・設定・ウィザードで同じ綴りを使う。
    /// </summary>
    public static string ChosenInSettingsLine(string? variant) =>
        ChosenInSettingsLead + BandText.VariantName(variant) + " で動かします。";

    /// <summary>
    /// 決まった動かし方を<b>記録</b>（<see cref="Trail"/>・檔）に残す 1 行（<b>純関数</b>・決裁 135 ⑵）。
    /// <para>
    /// 旧＝<c>変種＝CUDA 12.6（ドライバ 528.33 以上） を選びました。</c>＝
    /// 憲章 §6-1 の隠す語「変種」が畳みの中とはいえ画面（<c>FirstRunTrailList</c>）に出ていた。
    /// 新＝<c>動かし方＝CUDA 12.6（cu126）に決まりました。</c>＝<b>内輪の id は括弧に残す</b>
    /// （報告のときに要る・技術語は出してよい＝憲章 §6-2）。
    /// </para>
    /// </summary>
    public static string ChosenVariantLogLine(string? variant, bool chosenInSettings = false) =>
        "動かし方＝" + BandText.VariantName(variant)
        + "（" + (variant?.Trim() ?? UiText.Missing) + "）"
        + (chosenInSettings ? "を設定のまま使います。" : "に決まりました。");

    /// <summary>
    /// <b>版を間違えて入れた機体の 1 行</b>（`v2-copy.md` §3-2 の <b>E-06b</b>・
    /// 是正・段 G・high 8／medium 12）＝null＝間違えていない／判らない。
    /// <para>
    /// <b>言うのは片方の会社の板しか居ないときだけ</b>である。
    /// ⑴ Radeon（ROCm）版なのに NVIDIA しか居ない＝<c>nvidia-smi</c> が答えた
    /// （＝ドライバの版か製品名が読めた）か、OS のアダプタ一覧が NVIDIA だけを返した。
    /// ⑵ RTX（CUDA）版なのに AMD しか居ない＝OS のアダプタ一覧が AMD だけを返した
    /// （素の機体では実行系がまだ無いので、torch も <c>nvidia-smi</c> も答えられない）。
    /// </para>
    /// <para>
    /// <b>ROCm の枝にこれが要る理由</b>＝<see cref="VariantRecommendation.Recommend"/> は
    /// 選択肢に <c>rocm-*</c> が在れば<b>ドライバも GPU も見ずに</b> <c>rocm-gfx1151</c> を返す。
    /// それを受けた ⑴ の枝は「AMD の Radeon（NVIDIA GeForce RTX 3090）・ROCm で動かします。」と
    /// <b>見ていない事実を、しかも相手の製品名つきで</b>名乗っていた。
    /// </para>
    /// </summary>
    public static string? WrongEditionFor(string? variant, DriverProbe? probe)
    {
        if (probe is null || !probe.Probed)
        {
            return null;
        }

        var nvidia = Services.Gpu.GpuVendors.IsNvidia(probe.GpuName)
                     || !string.IsNullOrWhiteSpace(probe.DriverVersion)
                     || probe.HasNvidiaAdapter == true;
        var amd = Services.Gpu.GpuVendors.IsAmd(probe.GpuName) || probe.HasAmdAdapter == true;

        if (RuntimeVariants.IsRocm(variant))
        {
            return nvidia && !amd ? WrongEditionNeedsCuda : null;
        }

        if (variant?.Trim() is RuntimeVariants.Cu130 or RuntimeVariants.Cu126)
        {
            return amd && !nvidia ? WrongEditionNeedsRocm : null;
        }

        return null;
    }

    /// <summary>
    /// E-06b＝Radeon（ROCm）版を NVIDIA の機体に入れた回（⑴⑵⑶ の 3 部品・憲章 原則 6）。
    /// <b>⑶ は釦ではなく公式ページの案内</b>である＝版を入れ替える手はこのアプリの外に在る
    /// （`v2-plan.md` 段 G の記帳・`v2-spec.md` §9 ⒅）。
    /// </summary>
    public const string WrongEditionNeedsCuda =
        "このパソコンのグラフィックスは、この版では使えません。"
        + "このパソコンに入っているのは NVIDIA のグラフィックスですが、"
        + "いま入れてあるのは Radeon（ROCm）版です。"
        + "公式ページから RTX（CUDA）版をダウンロードして入れ直してください。";

    /// <summary>E-06b＝RTX（CUDA）版を AMD の機体に入れた回。</summary>
    public const string WrongEditionNeedsRocm =
        "このパソコンのグラフィックスは、この版では使えません。"
        + "このパソコンに入っているのは AMD の Radeon ですが、"
        + "いま入れてあるのは RTX（CUDA）版です。"
        + "公式ページから Radeon（ROCm）版をダウンロードして入れ直してください。";

    /// <summary>GPU が見つからなかった機体の 1 行の頭。</summary>
    private const string NoGpuDecisionHead = "このパソコンには対応する GPU が見つかりませんでした。";

    /// <summary>CPU（高速）で動かすことを告げる 1 文（頭に事情が付く回と、付かない回が在る）。</summary>
    public const string CpuFastDecisionTail = "CPU（高速）で動かします。GPU は使いません。";

    /// <summary>GPU が見つからなかった機体の 1 行（憲章 §7・`v2-copy.md` §2 段 2）。</summary>
    public const string NoGpuDecisionLine =
        NoGpuDecisionHead
        + "とても遅い方法（CPU）で試すこともできますが、配信には使えません。";

    /// <summary>
    /// <b>GPU は在るが、ドライバが古くて使えない</b>機体の 1 行（A4・`v2-spec.md` §3 段 2 の
    /// 「下限未満で断られた回は、本文の 1 行にドライバのいまの版と必要な版の数字を入れ」）。
    /// ⑵ の綴りは帯の E-02 と同じ形（`v2-copy.md` §3-2）にする。
    /// </summary>
    private static string DriverTooOldDecisionLine(string? name, string? driverVersion) =>
        DriverTooOldHead(name, driverVersion)
        + "とても遅い方法（CPU）で試すこともできますが、配信には使えません。"
        + DriverTooOldTail;

    private const string DriverTooOldTail =
        "グラフィックスドライバを新しくしてから、はじめの準備をやり直すこともできます。";

    private static string DriverTooOldHead(string? name, string? driverVersion) =>
        "このパソコンの GPU" + name + "は、いまのグラフィックスドライバでは使えません"
        + "（いまの版 " + (driverVersion?.Trim() ?? UiText.Missing)
        + "・必要なのは " + DriverRequirement.Minimum(RuntimeVariants.Cu126) + " 以上です）。";

    /// <summary>
    /// <b>グラフィックスを確かめられなかった</b>回の 1 行（<see cref="VariantRecommendation.Recommend"/>
    /// が「判らないことを勝手に決めない」で並びの先頭に落ちた回）＝
    /// <b>決めたとは言わない</b>・既定で進むことと、あとから変えられることを告げる。
    /// </summary>
    public static string UnknownDecisionLine(string? variant) =>
        "このパソコンのグラフィックスを確かめられませんでした。"
        + "ひとまず " + BandText.VariantName(variant) + " で準備します。"
        + "うまく動かないときは、設定の「詳細」で動かし方を変えてください。";

    /// <summary>
    /// いま決まっている動かし方を告げる 1 行（<see cref="DecisionLineFor"/>）。まだ見終えていない間は、そう言う。
    /// </summary>
    public string DecisionLine => _checking
        ? UiStrings.WizardCheckingRuntime
        : DecisionLineFor(_variant, _probe.GpuName ?? _settings.GpuName, _probe, _variantFromSettings,
            DefaultGpuMatchesVariant() ? _defaultGpu!.Name : null);

    /// <summary>
    /// いまの動かし方が<b>設定で選ばれた物</b>か（決裁 135 ⑵・試験と窓が読む）。
    /// </summary>
    public bool VariantFromSettings => _variantFromSettings;

    /// <summary>
    /// はじめの準備で落とす量の合計（動かし方ごと・<b>純関数</b>）。
    /// <b>丸めた散文の定数</b>である（`v2-spec.md` §1-3＝実数は詳細の中に <c>GiB</c> のまま残す）。
    /// 綴りは「全文を見る」で開く一覧（`licenses/first-run-notices.md` §D の表）と同じにし、
    /// 取得の一覧（`ledger/*.json`）の合計との一致は試験（<c>FirstRunSizeTests</c>）が見張る。
    /// </summary>
    public static string DownloadSizeFor(string? variant)
    {
        if (RuntimeVariants.IsCpuFast(variant))
        {
            return "約 1.8 GB";
        }

        if (RuntimeVariants.IsRocm(variant))
        {
            // GPU の世代で変わる（ほかは 1 つに決まる）。
            return "約 4.8〜5.3 GB";
        }

        return variant?.Trim() switch
        {
            RuntimeVariants.Cpu => "約 3.8 GB",
            RuntimeVariants.Cu126 => "約 6.3 GB",
            _ => "約 5.6 GB",
        };
    }

    /// <summary>これから落とす量と時間の 1 行（`v2-copy.md` §2 段 2・<b>純関数</b>）。</summary>
    public static string PlanLineFor(string? variant, string? board = null, AcquisitionNeed? need = null) =>
        AcquisitionText.Plan(variant, board, need);

    /// <summary>
    /// <b>なぜ落とすのか</b>の 1 行（`v2-copy.md` §2 段 1 の 3 行目と<b>同じ 1 文</b>）。
    /// <para>
    /// <b>段 2 にも要る</b>（憲章 原則 3 の机上の検分＝<b>釦を押す前の 1 画面</b>に
    /// ⑴ 量 ⑵ 時間 ⑶ なぜ が全部載っていること・`v2-spec.md`:1172 の「§3 段 1 と段 2 も同じ 3 つを持つ」）。
    /// お知らせに同意済みの回は段 1 を飛ばすので（決裁 130 Q3）、この 1 文が段 2 に無いと
    /// 〔はじめの準備をやり直す〕から入った利用者は<b>なぜを 1 度も読まない</b>。
    /// </para>
    /// </summary>
    public const string WhyLine = "ほかの方が作った物を勝手に配って回らない方針だからです。";

    /// <summary>
    /// お知らせの要約の前半（動かし方で変わるのは、間に入る量と時間だけ）。
    /// <b>「入っていない」と言い切らない</b>＝読み上げのプログラムの写しと <c>irodori-cpu.exe</c> は
    /// アプリに入っている（`licenses/first-run-notices.md` の冒頭）。
    /// </summary>
    private const string NoticesSummaryHead =
        "このアプリは、ほかの方が作ったプログラムと音声モデルを使って動きます。\n"
        + "その大部分はこのアプリには入っていないので、これからこのパソコンへダウンロードします";

    private const string NoticesSummaryTail =
        "\nほかの方が作った物を勝手に配って回らない方針だからです。\n"
        + "それぞれに作者と利用条件があり、その全文はダウンロードのあと、このパソコンにも残ります。";

    /// <summary>CPU（高速）の回だけ足す 1 文＝計算に使うプログラムは、はじめからアプリに入っている。</summary>
    private const string NoticesSummaryCpuFastTail =
        "\n計算に使う irodori-cpu は、公開されている元のプログラムに手を入れた物を、"
        + "許諾文を添えてこのアプリに入れてあります。";

    /// <summary>途中でやめられることを告げる 1 行（`v2-copy.md` §2 段 2）。</summary>
    public const string ResumeLine = "途中でやめられます。次に開いたときは、続きから始めます。";

    /// <summary>
    /// お知らせの段の要約（`v2-copy.md` §2 段 1＝全文は〔全文を見る〕で開く・<b>純関数</b>）。
    /// この段でも、勧めが決まれば量は判っている。
    /// </summary>
    public static string NoticesSummaryFor(string? variant, AcquisitionNeed? need = null)
    {
        var fast = RuntimeVariants.IsCpuFast(variant);

        // もう揃っている機体（お知らせの文面だけが新しくなった回）には、量を言わない。
        var amount = need is { Models: false, FetchesRuntime: false }
            ? "（このパソコンでは、もう揃っています）"
            : "（" + AcquisitionText.SizeFor(variant, need) + "・" + AcquisitionText.DurationFor(variant, need) + "）";
        return NoticesSummaryHead + amount + "。"
            + NoticesSummaryTail + (fast ? NoticesSummaryCpuFastTail : string.Empty);
    }

    /// <summary>準備中に常設で出す 1 行（`v2-copy.md` §2 段 3）。</summary>
    public const string WaitLine =
        "このままお待ちください。ネットにつないだままにしてください。ほかの作業をしていてかまいません。";

    /// <summary>Windows の許可の窓が出る直前の 1 行（憲章 §4-9・`v2-copy.md` §2 段 3）。</summary>
    public const string UacNoticeLine =
        "Microsoft の部品を入れます。Windows の許可の窓が 1 度出るので「はい」を押してください。";

    /// <summary>完了の本文（`v2-copy.md` §2 完了）。</summary>
    public const string DoneLine =
        "さっそく、ひとこと読み上げてみましょう。\n"
        + "読み分けちゃん2 で使うときは、このアプリを開いたままにしてください"
        + "（閉じると読み上げも止まります）。";

    // ---- 画面が束縛する口（XAML から定数を直に引かない＝綴りが 2 つに割れない）----

    /// <summary>お知らせの要約（<see cref="NoticesSummaryFor"/>）。動かし方が決まるまでは、量と時間を言わない。</summary>
    public string NoticesSummaryText => _checking
        ? NoticesSummaryHead + "。" + NoticesSummaryTail
        : NoticesSummaryFor(_variant, _need);

    /// <summary>これから落とす量と時間の 1 行（<see cref="PlanLineFor"/>）。決まるまでは空。</summary>
    public string PlanText => _checking ? string.Empty : PlanLineFor(_variant, Board, _need);

    /// <summary>量と、それに続く行（なぜ・途中でやめられる）を出すか。</summary>
    public bool PlanVisible => !_checking;

    /// <summary>なぜ落とすのかの 1 行（<see cref="WhyLine"/>）。</summary>
    public string WhyText => WhyLine;

    /// <summary>お知らせの全文が読めない（＝要約もチェックも出さない・`v2-copy.md` §2 段 1）。</summary>
    public bool NoticesUnreadable => !CanAcceptNotices;

    /// <summary>お知らせの全文が読めた（＝ふだんの段 1 を出す）。</summary>
    public bool NoticesReadable => CanAcceptNotices;

    /// <summary>全文が読めないときに<b>本文の代わりに出す</b> 1 行（`v2-copy.md` §2 段 1）。</summary>
    public string NoticesUnreadableText => NoticesMissingLine;

    /// <summary>
    /// 〔戻る〕を<b>画面に出すか</b>（`v2-spec.md` §3 段 3＝働いている間の釦は〔やめる〕だけ・
    /// `v2-copy.md` §2 完了＝完了の釦は〔しゃべらせてみる〕だけ）。
    /// <b>押せる条件（<see cref="BackCommand"/>）と同じ式</b>に、完了の段を足しただけである
    /// ＝要素も id も残る（灰色の釦を並べない）。
    /// </summary>
    public bool BackVisible => Step > FirstStep && !IsBusy && !IsDoneStep;

    /// <summary>途中でやめられることを告げる 1 行（<see cref="ResumeLine"/>）。</summary>
    public string ResumeText => ResumeLine;

    /// <summary>準備中の常設 1 行（<see cref="WaitLine"/>）。</summary>
    public string WaitText => WaitLine;

    /// <summary>Windows の許可の予告（<see cref="UacNoticeLine"/>）。</summary>
    public string UacNoticeText => UacNoticeLine;

    /// <summary>完了の本文（<see cref="DoneLineWith"/>）。</summary>
    public string DoneText => DoneLineWith(_gpuMemoryLimitGiB);

    /// <summary>
    /// 完了の本文＋<b>おすすめの上限を敷いた回だけ</b>の 1 文（<b>純関数</b>・裁定 160＝
    /// 司令官の指示 2026-09-24「vram は初期設定と再スキャンで最適な占有メモリを提示していいかもね。」）。
    /// <para>
    /// 敷かなかった回（0）は<b>1 文字も足さない</b>＝上限が要らない板の利用者に、
    /// 要らない話を読ませない（憲章 原則 7）。
    /// </para>
    /// </summary>
    /// <param name="gpuMemoryLimitGiB">敷いた上限（GB・0＝敷いていない）。</param>
    public static string DoneLineWith(int gpuMemoryLimitGiB) =>
        gpuMemoryLimitGiB > 0
            ? DoneLine + "\n" + string.Format(
                CultureInfo.InvariantCulture,
                UiStrings.WizardGpuMemoryLimitAppliedFormat,
                gpuMemoryLimitGiB)
            : DoneLine;

    /// <summary>
    /// <b>初期設定で GPU メモリの上限を敷いた</b>と報せる口（裁定 160）＝
    /// <see cref="MainViewModel"/> が「起動の確認」の段で敷いた値を渡す
    /// （規則は <c>SettingsDefaults.GpuMemoryLimitFor</c>＝この画面は数を持たない）。
    /// <b>0 以下は何も起きない。</b>
    /// </summary>
    public void NoteGpuMemoryLimit(int gpuMemoryLimitGiB)
    {
        if (gpuMemoryLimitGiB <= 0 || _gpuMemoryLimitGiB == gpuMemoryLimitGiB)
        {
            return;
        }

        _gpuMemoryLimitGiB = gpuMemoryLimitGiB;
        RaisePropertyChanged(nameof(DoneText));
    }

    // ---- 失敗の 1 行（`v2-spec.md` §3 段 3 の W 群＝⑴ 何が起きたか ＋ ⑵ なぜか）----
    // ⑶ 次にやること は釦（`NextButtonText` が「もう一度」に変わる）が受け持つ。
    // **元の内輪の 1 行は捨てない**＝`Fail` が檔へ落とす。

    /// <summary>W1＝お知らせの全文が読めない（`v2-copy.md` §1-8 の :452）。</summary>
    public const string NoticesUnreadableLine =
        "お知らせの全文が読めないので、先へ進めません。アプリを入れ直してください。";

    /// <summary>W1＝お知らせの全文が見つからない（`v2-copy.md` §1-8 の :700-716）。</summary>
    public const string NoticesMissingLine =
        "お知らせの全文が見つかりません。この状態でははじめの準備を始められません。"
        + "アプリを入れ直してください。";

    /// <summary>W2＝取得台帳が読めない（`v2-spec.md` §3 W2）。</summary>
    public const string LedgerBrokenLine = "準備を始められません。アプリのファイルが壊れているようです";

    /// <summary>
    /// W2 の ⑵（`v2-copy.md` §3-2 E-03）＝<b>理由は平語 1 文に畳む</b>。
    /// <b>台帳の檔名は画面に出さない</b>（`v2-copy.md` §3-2 の書き方の規則＝生の記録は画面に出さない・
    /// 檔には残る）＝<c>runtime-cu130.json が読めません</c> は <see cref="Fail"/> の第 2 引数でログへ落ちる。
    /// </summary>
    public const string LedgerBrokenWhyLine = "必要なファイルの一覧が読めませんでした。";

    /// <summary>
    /// W3＝ディスクの空きが足りない（`v2-copy.md` §3-2 E-09 の 3 部品・<b>逐語</b>）。
    /// <b>実数（GiB）は画面に出さない</b>（憲章 §6-1＝画面は「GB」で通す・詳細と帳面は GiB のまま）＝
    /// 要る量は憲章 §4 の「数字の 1 枚表」の<b>約 12 GB</b> 1 つだけを綴る。
    /// 実数の 3 つ組は <see cref="FreeSpaceShortfall"/> がログと <see cref="SizeText"/>（詳細の中）に残す。
    /// </summary>
    public const string FreeSpaceLine =
        "ディスクの空きが足りません。準備には空き 約 12 GB が要ります。"
        + "要らないファイルを消してから〔もう一度〕を押してください。";

    /// <summary>同・CPU（高速）＝落とす分 1.79 GB と展開した一式 0.08 GB で、いちばん多いときが 1.87 GB。</summary>
    public const string FreeSpaceLineCpuFast =
        "ディスクの空きが足りません。準備には空き 約 2 GB が要ります。"
        + "要らないファイルを消してから〔もう一度〕を押してください。";

    /// <summary>
    /// 空きが足りない回の 1 行（<b>純関数</b>）＝これから要る量（GB に切り上げ）で言う。量が判らない回だけ、決まった字。
    /// </summary>
    public static string FreeSpaceLineFor(string? variant, long? neededBytes) => neededBytes is not long bytes
        ? FreeSpaceLineFor(variant)
        : "ディスクの空きが足りません。準備には空き 約 "
          + Math.Max(1, Math.Ceiling(bytes / 1e9)).ToString("0", CultureInfo.InvariantCulture)
          + " GB が要ります。要らないファイルを消してから〔もう一度〕を押してください。";

    /// <summary>空きが足りない回の 1 行を選ぶ（<b>純関数</b>）。</summary>
    public static string FreeSpaceLineFor(string? variant) =>
        RuntimeVariants.IsCpuFast(variant) ? FreeSpaceLineCpuFast : FreeSpaceLine;

    /// <summary>W4＝ダウンロードできなかった（`v2-spec.md` §3 W4・E-10 の ⑶ を 1 文で添える）。</summary>
    public const string DownloadFailedLine = "ダウンロードできませんでした。";

    /// <summary>
    /// W4 の ⑵（`v2-copy.md` §3-2 E-10 の<b>逐語</b>）。
    /// <b>取り手が返した生の理由（<c>HTTP 404</c>・<c>sha256 が台帳と合わない</c>・例外の文）は
    /// 画面に出さない</b>＝<see cref="Fail"/> の第 2 引数でログへ落ちる。
    /// </summary>
    public const string DownloadFailedWhyLine =
        "ネットにつながらなくなったか、配布元が応答しませんでした。";

    /// <summary>W4 の ⑶＝続きから始まることを告げる 1 文。</summary>
    public const string ResumeHintLine = "〔もう一度〕を押すと、続きから始めます。最初からにはなりません。";

    /// <summary>W5＝組み立てに失敗した（`v2-spec.md` §3 W5）。</summary>
    public const string InstallFailedLine = "組み立てに失敗しました。";

    /// <summary>
    /// W5 の ⑵。<b>展開系の生の理由</b>（<c>変種ディレクトリに檔が 1 つも入っていない。</c>・
    /// <c>展開の件数が台帳と合わない（*.dist-info N 件・台帳は M 件）。</c>）は画面に出さない
    /// ＝<b>変種・台帳・配布樹</b>は憲章 §6-1 の隠す語である。生の 1 行はログに残る。
    /// </summary>
    public const string InstallFailedWhyLine =
        "ダウンロードしたファイルが壊れているかもしれません。";

    /// <summary>
    /// <b>まだ組み込まれていない段</b>の 1 行（`v2-copy.md` §1-8 の :1000／:1083／:1189／:1251）。
    /// 便・台帳・展開・実行系は憲章 §6-1 の隠す語なので、<b>内輪の 1 行はログだけ</b>に残す。
    /// </summary>
    public const string NotYetLine = "まだできません。";

    /// <summary>W6＝声のデータを落とせなかった（`v2-spec.md` §3 W6）。</summary>
    public const string ModelsFailedLine =
        "声のデータをダウンロードできませんでした。途中で止まりました。";

    /// <summary>W8＝Microsoft の部品を入れられなかった（`v2-spec.md` §3 W8）。</summary>
    public const string VcRedistFailedLine =
        "Microsoft の部品を入れられませんでした。Windows の確認が出なかったか、閉じられました。";

    /// <summary>W9＝やめた（<b>失敗ではない</b>＝`v2-copy.md` §1-8 の :589）。</summary>
    public const string CancelledLine = "やめました。次に開いたときは、続きから始めます。";

    /// <summary>W10＝止める物が無い（`v2-copy.md` §1-8 の :584）。</summary>
    public const string NothingToCancelLine = "いまはやめられません。";

    /// <summary>W11＝予期しない失敗（`v2-spec.md` §3 W11）。</summary>
    public const string UnexpectedFailureLine = "うまくいきませんでした。予期しない失敗です。";

    /// <summary>
    /// E-12＝<b>時間内に終わらなかった</b>回の 1 行（`v2-copy.md` §3-2 E-12）。
    /// <b>これは「理由が判らない回」の文ではない</b>（是正・検分）＝口が埋まっている・
    /// ドライバが下限未満・子が exit 2 で落ちた回は<b>別の理由</b>なので、
    /// 起こす側が持っている 1 行を <see cref="StartFailureLine"/> から受けて
    /// <see cref="BandText.For"/> の ⑴＋⑵ を出す。ここはその 1 行が無い回だけの文である。
    /// </summary>
    public const string StartFailedLine =
        "準備に時間がかかりすぎました。時間内に、読み上げの準備が終わりませんでした"
        + "（ほかのソフトが重いときに起きやすくなります）。";

    /// <summary>
    /// <b>下限に届かない動かし方を選んでいる</b>間の画面の 1 行（`v2-copy.md` §3-2 E-02・<b>純関数</b>）。
    /// <para>
    /// <b>内輪の 1 行をそのまま出さない</b>（是正・検分）＝<see cref="VariantRecommendation.BlockReason"/>
    /// は「変種」を綴る（憲章 §6-1 の隠す語）。数字（いまの版・下限）は ⑵ に出してよい
    /// （`v2-copy.md` §3-2 の書き方の規則）。⑶ は<b>この画面の畳み</b>を開く 1 手である。
    /// </para>
    /// </summary>
    public static string VariantBlockedLine(string? variant, string? driverVersion) =>
        "この GPU では、いまの動かし方が使えません。"
        + "グラフィックスドライバが古いためです（いまの版 "
        + (string.IsNullOrWhiteSpace(driverVersion) ? UiText.Missing : driverVersion.Trim())
        + "・" + BandText.VariantName(variant) + " には "
        + (DriverRequirement.Minimum(variant) ?? UiText.Missing) + " 以上が必要です）。"
        + "〔詳細（上級者向け）〕を開いて、動かし方を変えてください。";

    /// <summary>取得の見積り（台帳の <c>size</c> の総和＋モデル）。</summary>
    public string SizeText
    {
        get => _sizeText;
        private set => SetProperty(ref _sizeText, value);
    }

    /// <summary>ドライバ検査の 1 行（勧めるだけ・自動切替はしない＝裁定 4）。</summary>
    public string DriverText
    {
        get => _driverText;
        private set => SetProperty(ref _driverText, value);
    }

    /// <summary>
    /// いま画面に出ている 1 行。<b>変わった行はそのまま檔へも落ちる</b>
    /// （裁定 126 の C（1）＝<see cref="LogSink"/>）。<see cref="Record"/> もここを通る。
    /// 進捗（<see cref="ProgressText"/>）は 1 秒に何度も動くので落とさない。
    /// </summary>
    public string Message
    {
        get => _message;
        private set
        {
            if (SetProperty(ref _message, value))
            {
                Log(value);
            }
        }
    }

    /// <summary>
    /// <b>画面に出す文と、檔に残す文を分ける</b>（`v2-spec.md` §3 段 3 の失敗表＝
    /// 「内部の 1 行（ログはこのまま）」・憲章 §5「ログの綴りは変えない」）。
    /// <para>
    /// 画面には 3 部品（⑴ 何が起きたか ⑵ なぜか）に言い直した 1 行を出し、
    /// <b>元の 1 行は捨てずに</b>ログへ落とす。⑶ 次にやること＝〔もう一度〕は
    /// <see cref="NextButtonText"/> が出す（失敗した段では札がそう変わる）。
    /// </para>
    /// </summary>
    /// <param name="display">画面の 1 行。</param>
    /// <param name="internalLine">記録の 1 行。</param>
    /// <param name="code">
    /// 制御の口へ出す失敗の名（<see cref="PreparationFailures"/>）。null＝段の失敗ではない（押せない理由など）。
    /// </param>
    /// <param name="failure">口へ出す形が決まっている回（起こせなかった回）。null＝<paramref name="code"/> から作る。</param>
    private void Fail(
        string display, string internalLine, string? code = null, ControlPreparationFailure? failure = null)
    {
        // 口へ出すのは短い別の 1 行（読み分けちゃん2 の窓に出る＝設計書 §2-2）。画面の文は渡さない。
        failure ??= code is null ? null : PreparationFailures.Of(code);

        // 中断した後に、走っていた仕事が残した失敗では、「中断しました」を書き換えない。
        if (failure is not null && _cancel?.IsCancellationRequested != true)
        {
            PublishFailure(failure);
        }

        // 記録が先＝画面の文だけが残って原因が消える、という順にしない。
        if (!string.Equals(display, internalLine, StringComparison.Ordinal))
        {
            Log(internalLine);
        }

        Message = display;
    }

    /// <summary>利用者が中断した（<b>失敗ではない</b>）。</summary>
    private void FailCancelled(string internalLine)
    {
        _preparation?.Cancel(PreparationNeeds.Retry());
        Fail(CancelledLine, internalLine);
    }

    /// <summary>
    /// 進捗の 1 行（`v2-copy.md` §2 段 3＝<c>42 %　あと 6 分ほど</c>）。
    /// <b>速さ・件数・バイト数の内訳は <see cref="ProgressDetailText"/>（詳細の中）へ</b>。
    /// </summary>
    public string ProgressText
    {
        get => _progressText;
        private set => SetProperty(ref _progressText, value);
    }

    /// <summary>
    /// 進捗の内訳 1 行（<b>詳細の畳みの中だけ</b>＝速さ・件数・バイト数・回数）。
    /// 受け入れ条件 D-5 の「bytes／ETA」はこの行が引き続き満たす。
    /// </summary>
    public string ProgressDetailText
    {
        get => _progressDetailText;
        private set => SetProperty(ref _progressDetailText, value);
    }

    /// <summary>
    /// <b>いま何をしているか</b>の 1 行（憲章 §4-8・`v2-copy.md` §2 段 3）＝
    /// 働く 4 段のうち 1 つだけを平語で名乗り、量が読める段は「（3.2 GB / 5.3 GB・残り 4 分）」を添える。
    /// </summary>
    public string PhaseText
    {
        get => _phaseText;
        private set => SetProperty(ref _phaseText, value);
    }

    /// <summary>
    /// <b>声を読み込んでいる最中だと告げる</b>（決裁 135 ⑴・v2.0.1）。
    /// <para>
    /// 主窓（<c>MainViewModel.ApplyServerState</c>）が、起こした個体の口が開いて
    /// まだ載っていない状態（<see cref="ServerState.Listening"/>）を見たときに呼ぶ。
    /// <b>「起動の確認」の段の間だけ</b> 1 行を差し替える＝ほかの段の文言は 1 字も動かない。
    /// 取得の直後の 1 回目は読み込みが数分に延びうるので、ここで黙っていると
    /// 「動くか確かめています。」のまま固まったように見える（段 H 射 2＝実測 約 2 分の静止）。
    /// 毎秒動かす経過秒は決裁 137 ⒝ の持ち場（別の工事）である。
    /// </para>
    /// </summary>
    public void ReportLoadingVoices()
    {
        if (Step is not FirstRunStep.Start)
        {
            return;
        }

        // **1 行を替えるだけでは足りない**（決裁 137 ⒝⒞）＝ここから先は数分動かない回が在るので、
        // 秒を刻み始める（刻みは <see cref="ElapsedTicker"/>＝UI の綱を 1 度も塞がない）。
        // **刻みは既に走っている**（段の頭で始めてある＝是正・検分）＝ここは<b>文言だけ</b>を替える。
        // <see cref="ElapsedTicker.Start"/> は冪等なので、秒は 0 へ戻らず続く。
        _loadingVoices = true;
        LoadingTicker.Start();
        PhaseText = LoadingVoicesLine(LoadingTicker.Seconds);
    }

    /// <summary>
    /// 1 秒ごとに「いま何をしているか」の 1 行を組み直す（<b>組むのは純関数</b>＝ここは配るだけ）。
    /// <para>
    /// <b>3 つの段が刻みを共有する</b>（決裁 137 の是正・検分）＝
    /// ⑴ <see cref="FirstRunStep.Models"/>（数 GB の取得＝バーは動くが遅い回線では 1 % が 5 秒を越える）
    /// ⑵ <see cref="FirstRunStep.Warmup"/>（<b>1 檔が 3 GB</b> の間は檔の数が動かない）
    /// ⑶ <see cref="FirstRunStep.Start"/>（口が開くまでも、開いてからも待つ）。
    /// </para>
    /// </summary>
    private void ApplyTick(int seconds)
    {
        switch (Step)
        {
            case FirstRunStep.Models:
                PhaseText = ModelsPhaseLine(seconds, _modelsChecking);
                break;
            case FirstRunStep.Warmup:
                PhaseText = WarmupPhaseLine(
                    _warmupSeen?.Done ?? 0,
                    _warmupSeen?.Total ?? 0,
                    _warmupSeen?.Counting ?? false,
                    seconds);
                break;
            case FirstRunStep.Start:
                PhaseText = _loadingVoices ? LoadingVoicesLine(seconds) : StartingLine(seconds);
                break;
            default:
                break;
        }
    }

    /// <summary>
    /// <b>読み込みを待っている秒</b>（決裁 137 ⒞）。刻んでいない間は 0。
    /// <para>
    /// 試験は <see cref="ElapsedTicker.Delay"/> を差し替えて 1 秒も待たずに刻める
    /// （＝この継ぎ目が公開されている理由）。
    /// </para>
    /// </summary>
    public ElapsedTicker LoadingTicker { get; } = new();

    /// <summary>
    /// 待っている間の 1 行（<b>純関数</b>・決裁 137 ⒝＝<c>v2-copy.md</c> §2 段 3）。
    /// 「声を読み込んでいます（12 秒）… 初めてのときは、パソコンの安全機能が
    /// 新しいファイルを確認するので数分かかります。」
    /// </summary>
    public static string LoadingVoicesLine(int seconds) =>
        UiStrings.WizardLoadingVoicesHead
        + Math.Max(seconds, 0).ToString(CultureInfo.InvariantCulture)
        + UiStrings.WizardLoadingVoicesTail;

    /// <summary>
    /// 口が開くまでの 1 行（<b>純関数</b>・決裁 137 ⒝の是正・検分）＝「起動しています（12 秒）…」。
    /// <para>
    /// ここは python.exe が起きて読み込みを始めるまでの窓で、実測で 12 秒以上ある。
    /// 秒が無いころは <c>WizardVerifyingRun</c> のまま 1 行も数も動かなかった。
    /// </para>
    /// </summary>
    public static string StartingLine(int seconds) =>
        UiStrings.WizardStartingHead
        + Math.Max(seconds, 0).ToString(CultureInfo.InvariantCulture)
        + UiStrings.WizardStartingTail;

    /// <summary>
    /// モデルを落としている間の 1 行（<b>純関数</b>）＝「声のデータをダウンロードしています（63 秒）」。
    /// <paramref name="checking"/>＝もう揃っていて、確かめているだけの回。
    /// </summary>
    public static string ModelsPhaseLine(int seconds, bool checking = false) =>
        (checking ? UiStrings.WizardModelsCheckHead : UiStrings.WizardModelsHead)
        + Math.Max(seconds, 0).ToString(CultureInfo.InvariantCulture)
        + UiStrings.WizardModelsTail;

    /// <summary>
    /// 新しいファイルを確認している段の 1 行（<b>純関数</b>・決裁 137 ⒜）。
    /// <para>
    /// 数え上げの最中（<paramref name="counting"/>）は<b>見つかった数だけ</b>を出す＝
    /// 総数がまだ増えるのに「n / 総数」と書くと、その分数が嘘になる。
    /// どちらの形でも<b>数は必ず動く</b>（決裁 137 の測り方 ⑶）。
    /// </para>
    /// </summary>
    /// <param name="done">読み終えた檔の数。</param>
    /// <param name="total">読む檔の総数。</param>
    /// <param name="counting">まだ数えている最中か。</param>
    /// <param name="seconds">
    /// 経過秒（<b>0 より大きい回だけ括弧の中に添える</b>＝決裁 137 ⒜の是正・検分）。
    /// <b>これが無いと、3 GB の 1 檔を読んでいる間は何も動かない</b>＝檔の数は
    /// <c>25,299 / 25,300</c> のまま数十秒止まり、この段が消したかった静止をこの段が作る。
    /// </param>
    public static string WarmupPhaseLine(int done, int total, bool counting = false, int seconds = 0)
    {
        var elapsed = seconds > 0
            ? UiStrings.WizardSecondsJoin + seconds.ToString(CultureInfo.InvariantCulture)
              + UiStrings.WizardSecondsTail
            : string.Empty;

        if (counting)
        {
            return UiStrings.WizardWarmupCountingHead + Count(Math.Max(total, done))
                + elapsed + UiStrings.WizardWarmupCountingTail;
        }

        if (total <= 0)
        {
            return elapsed.Length == 0
                ? PhaseLine(FirstRunStep.Warmup)
                : UiStrings.WizardWarmupHead + seconds.ToString(CultureInfo.InvariantCulture)
                  + UiStrings.WizardSecondsTail + UiStrings.WizardWarmupTail;
        }

        return UiStrings.WizardWarmupHead + Count(Math.Clamp(done, 0, total))
            + UiStrings.WizardWarmupSeparator + Count(total) + elapsed + UiStrings.WizardWarmupTail;
    }

    /// <summary>件数の綴り（<c>25,300</c>＝3 桁ごとに区切る）。</summary>
    private static string Count(int value) =>
        value.ToString("N0", CultureInfo.InvariantCulture);

    /// <summary>Windows の許可の窓の予告を出しているか（憲章 §4-9）。</summary>
    public bool UacNoticeVisible
    {
        get => _uacNoticeVisible;
        private set => SetProperty(ref _uacNoticeVisible, value);
    }

    /// <summary>
    /// <b>1 本のバー</b>（0〜1）＝働く 4 段を <see cref="FirstRunProgress.Overall"/> で合成した値。
    /// 段が変わっても 0 へ戻らない（`v2-plan.md` 段 B-3）。
    /// </summary>
    public double ProgressFraction
    {
        get => _progressFraction;
        private set => SetProperty(ref _progressFraction, value);
    }

    /// <summary>
    /// その段の進み（0〜1）を受けて、1 本のバーと進捗の 1 行を組み直す。
    /// <b>合成は純関数に任せる</b>（<see cref="FirstRunProgress"/>）＝ここは値を配るだけ。
    /// </summary>
    private void ApplyProgress()
    {
        ProgressFraction = RunShares.Overall(Step, _stepFraction);
        ProgressText = FirstRunProgress.Line(ProgressFraction, _eta);
    }

    /// <summary>
    /// 「いま何をしているか」の 1 行を組む（<b>純関数</b>・`v2-copy.md` §2 段 3＝<b>5 文のどれか 1 つ</b>）。
    /// <para>
    /// <b>数を添えない</b>（是正・検分＝`v2-spec.md` §1-3）＝利用者向けの面に出す数は
    /// ⑴ 割合（<c>42 %</c>）⑵ 丸めた残り（<c>あと 6 分ほど</c>）⑶ 散文の総量（<see cref="DownloadSizeFor"/>）の
    /// 3 つだけで、<b>この 3 つ以外の数を利用者向けの面に書かない</b>。実測の内訳は
    /// <see cref="ProgressDetailText"/>／<see cref="SizeText"/>（＝詳細の中）に <c>GiB</c> のまま残る。
    /// </para>
    /// </summary>
    /// <param name="step">いまの段。</param>
    public static string PhaseLine(FirstRunStep step)
    {
        var head = step switch
        {
            FirstRunStep.Download => "必要な部品をダウンロードしています",
            FirstRunStep.Install => "ダウンロードしたファイルを使えるようにしています",
            FirstRunStep.Models => "声のデータをダウンロードしています",
            FirstRunStep.Warmup => "新しいファイルを確認しています",
            FirstRunStep.Start => "動くか確かめています",
            _ => string.Empty,
        };

        return head.Length == 0 ? string.Empty : head + "。";
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                RaisePropertyChanged(nameof(BackVisible));
                NextCommand.RaiseCanExecuteChanged();
                BackCommand.RaiseCanExecuteChanged();
                CancelCommand.RaiseCanExecuteChanged();
            }
        }
    }

    /// <summary>
    /// 「次へ」の 1 手。
    /// <para>
    /// <b>成功した段は自動で次へ進む</b>（裁定 94 ⑴）。押下は<b>4</b> だけになる＝
    /// 同意チェック・次へ・準備を始める・しゃべらせてみる（v2.0 段 B-1／B-4＝<b>動かし方を選ぶ 1 押しは
    /// 無くなった</b>＝アプリが決める）。取得→展開→モデル→起動は
    /// <see cref="AdvanceAsync"/> が繋ぎ、<b>失敗した段でだけ止まる</b>（そこで「もう一度」と理由 1 行）。
    /// 便 E（2）の E2E は 9 押下で、受け入れ条件の「利用者操作 ≤ 6」を落としていた
    /// （<c>docs/acceptance.md</c> 導入行・裁定 94 ⑴）。
    /// </para>
    /// <para>
    /// <b>失敗した段からは進まない</b>（是正・便 D（2））。以前は段の遷移を先に行い、
    /// <c>RunXxxAsync</c> の結果を 1 度も見なかったので、1 檔も落とせていない機体でも
    /// 「次へ」を押し続ければ最後まで通り、<c>FirstRunCompleted=true</c> が無条件に焼かれた。
    /// </para>
    /// </summary>
    public async Task NextAsync()
    {
        // **変種の門は何より先に見る**（是正・検分）＝下の「失敗した段をやり直す」枝は
        // `AdvanceAsync(Step)` へ直に入るので、変種の段で `NextCommand.Faulted` が立った状態
        // （例＝`_store.Save` が投げた）だと、下限未満の変種のまま取得へ抜けられた。
        if (Step is FirstRunStep.Variant && VariantBlockReason is string blockedFirst)
        {
            // 画面は E-02 の 3 部品・**内輪の 1 行（「変種」を綴る）はログへ**（是正・検分）。
            Fail(VariantBlockedLine(_variant, _probe.DriverVersion), blockedFirst);
            return;
        }

        // 失敗した段は、同じ段からもう 1 度走らせる（通れば続きも自動で進む）。
        if (!_lastStepOk)
        {
            await AdvanceAsync(Step).ConfigureAwait(true);
            return;
        }

        switch (Step)
        {
            case FirstRunStep.Notices:
                if (_noticesSha256 is null)
                {
                    Fail(
                        NoticesUnreadableLine,
                        "通知文を読み込めていないので同意できません（配布物を確かめてください）。");
                    return;
                }

                _settings.AcceptedNoticesSha256 = _noticesSha256;
                Record("通知に同意しました。");         // 記録は畳みの中＋檔（画面には出さない）
                Step = FirstRunStep.Variant;
                break;

            case FirstRunStep.Variant:
                // 門はこの手の頭でもう見た（束縛の外＝試験・台本から呼ばれても通さない＝裁定 126 の B）。
                // **変種の既定はここで敷く**（裁定 65・設計書 §5・是正・検分）＝
                // 生の代入だと <see cref="Services.Settings.SettingsDefaults.ApplyVariant"/> が
                // 1 度も走らず、Radeon 版に暖機の既定 ON が届かない・cpu に替えても GPU の
                // UUID／名が残る、という穴が開く（綴りが同じ回は何もしない＝利用者の意思を消さない）。
                Services.Settings.SettingsDefaults.ApplyVariant(_settings, _variant);

                // **決まりで選んだ板を覚える**（両対応版）＝同じ実行系で動く板が 2 枚在る機体でも、
                // 決まりの板を掴む。利用者が動かし方を選び直した回は、その動かし方の板に任せる。
                if (DefaultGpuMatchesVariant())
                {
                    _settings.GpuUuid = _defaultGpu!.Uuid;
                    _settings.GpuName = _defaultGpu.Name;
                    Record(string.Format(
                        System.Globalization.CultureInfo.InvariantCulture,
                        UiStrings.WizardDefaultGpuFormat,
                        _defaultGpu.Name));
                }

                // **選んだのが誰かも檔に残す**（是正・検分）＝古い檔の推測は書き戻さない。
                _settings.VariantChosenByUser = _variantChosenByUser;
                _store.Save(_settings);

                // **記録の 1 行にも「変種」を綴らない**（決裁 135 ⑵・憲章 §6-1）＝
                // Trail（FirstRunTrailList）は畳みの中とはいえ画面に出る。内輪の id（cu126）は
                // 記録に残してよい（＝報告のときに要る）ので括弧で添える。
                Record(ChosenVariantLogLine(_variant, _variantFromSettings));
                if (await PlanRunAsync().ConfigureAwait(true))
                {
                    await AdvanceAsync(FirstRunStep.Download).ConfigureAwait(true);
                }

                break;

            case FirstRunStep.Done:
                Completed?.Invoke(this, EventArgs.Empty);
                break;

            default:
                // 働く段に「次へ」は無い（自動で進む）。押せてしまったら続きを繋ぐだけ。
                await AdvanceAsync(Step).ConfigureAwait(true);
                break;
        }
    }

    /// <summary>
    /// <b>この回に何をするか</b>を先に見て、棒の取り分を決める（飛ばす段は 0＝<see cref="FirstRunProgress.Shares"/>）。
    /// 〔もう一度〕では決め直さない＝棒が戻らないように、始めた時の取り分を最後まで使う。
    /// </summary>
    /// <returns>進んでよいか（見ている間に閉じた・前の画面へ戻った回は偽）。</returns>
    private async Task<bool> PlanRunAsync()
    {
        _autoUndecided = false;
        _planningRun = true;
        try
        {
            _preparation?.BeginRun();
            _preparation?.CheckNeeds();
            _modelsFetched = false;
            (_need, _shares) = await Task.Run(() =>
                {
                    // 一覧が読めない回は、丸ごと落とす前提で進む（断るのは本番の計画）。
                    var need = ComputeNeed();
                    return (need, FirstRunProgress.Shares.For(
                        _variant,
                        download: need?.FetchesRuntime ?? true,
                        install: need?.Runtime ?? true,
                        models: need?.Models
                            ?? Services.Models.AcquisitionCheck.NeedsModelDownload(_paths, _variant)));
                })
                .ConfigureAwait(true);
        }
        finally
        {
            _planningRun = false;
        }

        if (_closed)
        {
            return false;
        }

        if (Step is not FirstRunStep.Variant)
        {
            PublishWaiting(); // 見ている間に〔戻る〕を押した
            return false;
        }

        return true;
    }

    /// <summary>
    /// <paramref name="from"/> の段から<b>成功する限り自動で</b>進める（裁定 94 ⑴）。
    /// <para>
    /// 失敗（中断を含む）した段でそのまま止まる＝<see cref="LastStepOk"/> が偽になり、
    /// 「次へ」は「もう一度」に変わる。段の出入りは <see cref="Trail"/> に残すので、
    /// どこまで進んだかは自動でも画面から読める。
    /// </para>
    /// </summary>
    private async Task AdvanceAsync(FirstRunStep from)
    {
        var step = from;
        while (true)
        {
            Step = step;

            if (IsWorkStep)
            {
                // 「いま何をしているか」の 1 行は段ごとに言い直す（`v2-copy.md` §2 段 3）。
                PhaseText = WorkLine(step);

                // 同じ段を「もう一度」で撃ち直しても行は重ねない（是正・便 D（3）の 3 巡目）。
                // **記録は内輪の 8 段の名のまま**（画面の題は 4 つに畳んだ＝`Title`）。
                var head = "― " + TrailTitle(step);
                if (Trail.Count == 0 || !string.Equals(Trail[^1], head, StringComparison.Ordinal))
                {
                    Trail.Add(head);
                }
            }

            if (!await RunStepAsync(step).ConfigureAwait(true))
            {
                return;
            }

            if (step is FirstRunStep.Start)
            {
                // 起動の確認まで通った＝初回取得は終わり（ここで初めて焼く）。
                _settings.FirstRunCompleted = true;
                _store.Save(_settings);
                Record("準備が終わりました。");

                // **うまく行った後に、前の失敗の字を残さない**（実機で見つけた・2026-12-24）＝
                // 起動の確認をやり直して通った回、最後の「使えます。」の画面に、やり直す前の
                // 「止まりました…」の 1 行が残っていた。
                Message = string.Empty;
                _preparation?.Complete();
                Step = FirstRunStep.Done;
                return;
            }

            if (step >= FirstRunStep.Done || _closed)
            {
                return;
            }

            step = (FirstRunStep)((int)step + 1);
        }
    }

    /// <summary>その段の仕事を 1 回走らせ、成否を <see cref="LastStepOk"/> に立てて返す。</summary>
    private async Task<bool> RunStepAsync(FirstRunStep step)
    {
        var ok = step switch
        {
            FirstRunStep.Download => await RunDownloadAsync().ConfigureAwait(true),
            FirstRunStep.Install => await RunInstallAsync().ConfigureAwait(true),
            FirstRunStep.Models => await RunModelsAsync().ConfigureAwait(true),
            FirstRunStep.Warmup => await RunWarmupAsync().ConfigureAwait(true),
            FirstRunStep.Start => await RunStartAsync().ConfigureAwait(true),
            _ => true,
        };

        SetStepOk(ok);
        return ok;
    }

    private void SetStepOk(bool ok)
    {
        if (_lastStepOk == ok)
        {
            return;
        }

        _lastStepOk = ok;
        RaisePropertyChanged(nameof(LastStepOk));
        RaisePropertyChanged(nameof(NextButtonText));
    }

    /// <summary>ウィザードを閉じてよい合図（窓が受ける）。</summary>
    public event EventHandler? Completed;

    public void Back()
    {
        if (Step <= FirstStep || IsBusy)
        {
            return;
        }

        // 戻った＝失敗の札は下ろす（「もう一度」ではなく普通の「次へ」に戻す）。
        SetStepOk(true);

        // **働く段からの「戻る」は変種の段へ戻す**（是正・便 D（3）の 3 巡目）。
        // 1 つ前の働く段へ戻していたころは、次の「次へ」が<b>失敗した段ではなく前の段</b>を
        // やり直した（展開で失敗して「戻る」を押すと、取得の段からやり直しになる）。
        Step = IsWorkStep ? FirstRunStep.Variant : (FirstRunStep)((int)Step - 1);
    }

    /// <summary>
    /// 走っている仕事を止める（<c>.part</c> は残るので次回は続きから）。
    /// <b>止める物が無いときは「中断しました」と名乗らない</b>（是正・便 D（3）の 3 巡目）。
    /// </summary>
    public void CancelRunning()
    {
        if (_cancel is null)
        {
            Fail(NothingToCancelLine, "いま中断できる仕事はありません。");
            return;
        }

        _cancel.Cancel();
        FailCancelled("中断しました（続きから取り直せます）。");
    }

    /// <summary>
    /// 「次へ」を押せるか。通知の段は<b>通知文を読み込めていて</b>、かつ同意に印が要る
    /// （裁定 46＝檔が無ければ先へ進めない・<c>acceptedNoticesSha256</c> に null を残さない）。
    /// </summary>
    /// <summary>
    /// 「次へ」を押せるか。
    /// <para>
    /// 通知の段＝同意の印と、読めた通知文の sha256 が要る（裁定 46）。
    /// <b>変種の段＝下限に届かないドライバの GPU 変種は押せない</b>（裁定 126 の B）＝
    /// 数 GB 落としてから <see cref="Services.Gpu.VariantGate"/> に断られる形を作らない。
    /// </para>
    /// </summary>
    private bool CanGoNext() =>
        CanGoNextOnceChecked() && !(_startHeld && Step is FirstRunStep.Variant);

    /// <summary>「確かめています」の間かどうかを除いた可否（自動で始めてよいかの判定も、これを見る）。</summary>
    private bool CanGoNextOnceChecked() =>
        !IsBusy
        && (Step is not FirstRunStep.Notices || (Accepted && CanAcceptNotices))
        && (Step is not FirstRunStep.Variant || !VariantBlocked);

    /// <summary>
    /// <b>ウィザードの 1 行を檔にも残す口</b>（裁定 126 の C（1）・是正・検分）。
    /// <para>
    /// <b>なぜ要るか</b>＝切符の元になった実射は<b>清潔導入</b>で、そこで詰まる回（取得・展開・
    /// モデル）は主窓の状態帯を 1 度も通らない＝<c>StatusViewModel.LogSink</c> だけを差した形では
    /// <c>logs\</c> が<b>まさにその場合に空のまま</b>だった。ここも同じ檔へ落とす。
    /// null＝檔には残さない（試験の既定）。<b>投げても止めない</b>（下で包む）。
    /// </para>
    /// </summary>
    public Action<string>? LogSink { get; set; }

    /// <summary>
    /// 済んだ事実を<b>詳細の中の記録</b>（<see cref="Trail"/>）と檔に残す。
    /// <para>
    /// <b>画面の 1 行（<see cref="Message"/>）には出さない</b>（是正・検分＝憲章 §6-1）。
    /// ここを通る字は内輪の綴りのまま（変種・初回取得・実行系・展開・GiB）で、
    /// <see cref="Message"/> は畳みの<b>外</b>（<c>FirstRunMessageText</c>）に出るので、
    /// 通していたころは隠す語がそのまま利用者の目に入っていた。
    /// <paramref name="show"/>＝<b>文言表が画面に出すと決めた行</b>だけ真で呼ぶ。
    /// </para>
    /// </summary>
    private void Record(string line, bool show = false)
    {
        Trail.Add(line);

        if (show)
        {
            Message = line;      // setter が檔にも落とす
            return;
        }

        Log(line);
    }

    /// <summary>檔に 1 行落とす（<b>ウィザードを止めない</b>＝IO の失敗は握り潰す）。</summary>
    private void Log(string? line)
    {
        if (LogSink is not { } sink || string.IsNullOrWhiteSpace(line))
        {
            return;
        }

        try
        {
            sink(line);
        }
#pragma warning disable CA1031 // ログが書けないことでウィザードを止めない
        catch (Exception)
#pragma warning restore CA1031
        {
            // 画面には出ている（Trail／Message は上で足し終えている）
        }
    }

    /// <summary>
    /// ウィザードの外で起きた事実を <see cref="Trail"/> に足す口（裁定 90 Q-E2 ⑶）。
    /// <para>
    /// 使うのは<b>取得キャッシュの削除</b>＝「起動の確認」が通り「発話テスト」で 1 射 200 が
    /// 返ったところで消すので、消したのはウィザードの完了の段より<b>後</b>である。
    /// 消したバイトはログと、まだ開いていればこの Trail の両方に残す。
    /// </para>
    /// </summary>
    public void Note(string line)
    {
        if (!string.IsNullOrWhiteSpace(line))
        {
            Record(line.Trim());
        }
    }

    /// <summary>
    /// <b>主窓が自動で開いた回の初期値を入れる</b>（裁定 126 ⑽）＝勧める変種と、
    /// 主窓の列挙が読んだドライバの版。
    /// <para>
    /// <b>「利用者が選んだ」ことにはしない</b>（<c>_variantChosen</c> は立てない）＝
    /// 窓が続けて撃つ <see cref="RefreshDriverAsync"/> の結果で勧め直せる。どちらも
    /// <see cref="VariantRecommendation.Recommend"/> の同じ判断なので<b>食い違わない</b>。
    /// 利用者が自分で選び直せば（<see cref="Variant"/> の setter）そちらが正本になる。
    /// </para>
    /// <para>
    /// ドライバの版は<b>まだ読めていないときだけ</b>入れる＝この画面自身の検分が
    /// 済んでいれば、そちらの方が新しい。
    /// </para>
    /// </summary>
    /// <param name="variant">初期値にする変種（一覧に無い名は無視する）。</param>
    /// <param name="driverVersion">主窓の列挙が読んだドライバの版（null＝渡さない）。</param>
    public void Preselect(string? variant, string? driverVersion = null)
    {
        if (!string.IsNullOrWhiteSpace(driverVersion) && string.IsNullOrWhiteSpace(_probe.DriverVersion))
        {
            _probe = new DriverProbe(driverVersion.Trim(), GpuCount: 1, Probed: true);
        }

        if (!string.IsNullOrWhiteSpace(variant)
            && VariantChoices.Contains(variant, StringComparer.Ordinal)
            && !string.Equals(variant, _variant, StringComparison.Ordinal))
        {
            SetProperty(ref _variant, variant, nameof(Variant));

            // **主窓の勧めで替えた＝もう「設定で選んだ」ではない**（決裁 135 ⑵）。
            // ここへ来るのは下限未満で断った回だけ（裁定 126 ⑽）＝理由は帯と Trail に在る。
            _variantFromSettings = false;

            // 決めたのはアプリである＝檔にもそう書く（是正・検分）。
            _variantChosenByUser = false;
        }

        UpdateVariantNotes();
    }

    private void LoadNotices()
    {
        try
        {
            if (!File.Exists(_paths.FirstRunNoticesPath))
            {
                // W1（`v2-spec.md` §3）＝画面は平語・**内輪の 1 行は檔へ**（路を捨てない）。
                Log("通知文（licenses/first-run-notices.md）が配布物に見つかりません。"
                    + "この状態では初回取得を始められません。");
                NoticesText = NoticesMissingLine;
                return;
            }

            var bytes = File.ReadAllBytes(_paths.FirstRunNoticesPath);
            NoticesText = new UTF8Encoding(false).GetString(bytes);
            _noticesSha256 = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
            RaisePropertyChanged(nameof(NoticesSha256));
        }
        catch (IOException ex)
        {
            Log("通知文が読めませんでした：" + ex.Message);
            NoticesText = NoticesMissingLine;
        }
        catch (UnauthorizedAccessException ex)
        {
            Log("通知文が読めませんでした：" + ex.Message);
            NoticesText = NoticesMissingLine;
        }
        finally
        {
            RaisePropertyChanged(nameof(CanAcceptNotices));
            RaisePropertyChanged(nameof(NoticesReadable));
            RaisePropertyChanged(nameof(NoticesUnreadable));
            NextCommand.RaiseCanExecuteChanged();

            // **W1 は 1 度も押させずに着地させる**（是正・検分）＝要約もチェックも出さない
            // （`v2-copy.md` §2 段 1）代わりに、この 1 行を画面の 1 行にも置く。
            // 置かなかったころは「押せないチェックと効かない〔次へ〕」だけが残り、
            // 差し替えの文は畳み（`FirstRunNoticesExpander`・既定は閉）の中で見えなかった。
            if (!CanAcceptNotices)
            {
                Message = NoticesMissingLine;
            }
        }
    }

    private void UpdateVariantNotes()
    {
        RefreshNeed();
        PublishWaiting();
        RaisePropertyChanged(nameof(VariantDisplayName));
        RaisePropertyChanged(nameof(VariantNote));
        RaisePropertyChanged(nameof(PlanText));
        RaisePropertyChanged(nameof(NoticesSummaryText));
        RaisePropertyChanged(nameof(VariantFromSettings));
        RaisePropertyChanged(nameof(DecisionLine));
        RaisePropertyChanged(nameof(FirstGpuVisible));
        RaisePropertyChanged(nameof(DecisionVisible));
        RaisePropertyChanged(nameof(FirstGpuLine));
        RaisePropertyChanged(nameof(FirstGpuWhyVisible));
        RaisePropertyChanged(nameof(DriverVersion));
        RaisePropertyChanged(nameof(VariantBlocked));
        RaisePropertyChanged(nameof(VariantBlockReason));
        NextCommand.RaiseCanExecuteChanged();

        // ドライバの版は**検分で読めた物**を渡す（裁定 126 の B）。1 巡目はここが常に null で、
        // 検査は「読めませんでした」しか言えず、下限に届かない変種でも「始める」が押せた
        // （司令官の実射＝RTX 3090・537.58・cu130 のまま取得が最後まで通り、起動で門に断られた）。
        // 検分の 1 行は**結果ごとに言い分ける**（是正・検分）＝見た上で 0 台なら「CPU を選んでいる」、
        // 列挙が落ちた回は「読めなかった」＋**列挙が返した理由**（捨てない）。
        var verdict = _driverCheck.Check(_variant, _probe.DriverVersion);
        DriverText = VariantRecommendation.ProbeNote(_probe, _variant) is string note
            ? verdict.Message + " " + note
            : verdict.Message;

        RefreshSizeText();
    }

    /// <summary>「詳細」の中の量の 1 行（今ある物は数えない）。</summary>
    private void RefreshSizeText()
    {
        // 「必要な空き」は**実際の空きと突き合わせて**から出す（是正・便 D（3）の 3 巡目）。
        // 突き合わせていなかったころは、空きが足りない機体が 4.8 GiB を落とし切ってから
        // 展開の段で落ちた（インストーラ側の門＝裁定 89 は導入の時点の話で、初回取得は別の日である）。
        var text = EstimateSizeText(_paths, _variant, _skipVcRedist, _need);
        var plan = TryPlan(_paths, _variant, _skipVcRedist, out var planReason);

        // 見積りが立たなかった理由は**記録にだけ**残す（是正・段 C の検分）＝
        // 画面の 1 行は「必要な大きさが分かりませんでした。」で、工学の綴りは檔へ落ちる。
        if (plan is null && !string.IsNullOrWhiteSpace(planReason))
        {
            Log(planReason);
        }

        var shortfall = plan is null
            ? null
            : FreeSpaceShortfall(
                _need is { } need ? need.DiskBytes + VcBytes(plan) : plan.EstimatedPeakDiskBytes,
                FreeBytesReader(_paths.DataDir));
        SizeText = shortfall is null ? text : text + "　" + shortfall;
    }

    /// <summary>
    /// 空きが足りないときの 1 行（足りている・読めないなら null＝<b>純関数</b>）。
    /// <para>
    /// W3（`v2-spec.md` §3）の 3 部品＝⑴ 空き容量が足りません。 ⑵ あと &lt;c&gt; 足りません
    /// （必要 &lt;a&gt;・いまの空き &lt;b&gt;）。 ⑶〔もう一度〕（空けてから押す）。
    /// <b>実数はここだけ残す</b>＝どれだけ空ければよいかは、数が無いと利用者が動けない。
    /// </para>
    /// </summary>
    public static string? FreeSpaceShortfall(long neededBytes, long? freeBytes)
    {
        if (freeBytes is not long free || neededBytes <= 0 || free >= neededBytes)
        {
            return null;
        }

        return "空き容量が足りません。あと " + FetchPlanner.FormatBytes(neededBytes - free)
            + " 足りません（必要 " + FetchPlanner.FormatBytes(neededBytes)
            + "・いまの空き " + FetchPlanner.FormatBytes(free) + "）。";
    }

    /// <summary>その場所が乗っているドライブの空き（読めなければ null＝黙る）。</summary>
    public static long? FreeBytes(string path)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(path));
            return string.IsNullOrWhiteSpace(root) ? null : new DriveInfo(root).AvailableFreeSpace;
        }
        catch (ArgumentException)
        {
            return null;
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// 取得の見積り（<b><see cref="FetchPlanner"/> の計画そのもの</b>＝席が数字を作らない）。
    /// <para>
    /// <b>見せる数と落とす物を同じ 1 つの計画から作る</b>（是正・2026-09-05）。以前は
    /// 台帳 2 檔の <c>TotalBytes</c> を足すだけで、実際に注文へ足す vc_redist と
    /// python-embed（合わせて 35 MiB）が数に入っておらず、<b>必要な空き容量は 1 度も出なかった</b>
    /// （rocm 版で 9.55 GiB）。展開の途中で容量切れに当たる利用者を作らない。
    /// </para>
    /// 台帳が読めなければ「不明」と名乗る（推測の数字を出さない）。
    /// </summary>
    public static string EstimateSizeText(
        AppPaths paths, string variant, bool skipVcRedist = false, AcquisitionNeed? need = null)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentException.ThrowIfNullOrWhiteSpace(variant);

        var plan = TryPlan(paths, variant, skipVcRedist, out var reason);
        if (plan is null)
        {
            // **理由を添える**（是正・便 D（2））＝low 6 で `FetchPlanner` が sha256 の無い item を
            // 投げて弾くようになったのに、ここは「読めない」としか言えなかった（実際は
            // 例外がそのまま UI スレッドへ抜けていた＝下の TryPlan の註）。
            // **読めなかった理由は画面に出さない**（是正・段 C の検分）＝「取得台帳」は
            // 憲章 §6-1 の隠す語で、`sha256 の無い item …` のような工学の 1 行が
            // FirstRunSizeText（はじめの準備 段 2）にそのまま載っていた。
            // 理由は呼ぶ側が `TryPlan(… out reason)` で取り、記録へ落とす。
            _ = reason;
            return UiStrings.WizardSizeUnknown;
        }

        var runtime = plan.Steps
            .Where(static s => s.Stage is FetchStage.PythonEmbed or FetchStage.Runtime)
            .Sum(static s => s.Bytes);
        var models = plan.ModelBytes;
        var vc = VcBytes(plan);

        // この回に落とす物が判っている回は、今ある物を引いた数で言う（空きの判定・断りの字と同じ数）。
        var summary = need is null
            ? plan.Summary()
            : "取得 " + FetchPlanner.FormatBytes(need.Bytes + vc)
              + "・必要な空き " + FetchPlanner.FormatBytes(need.DiskBytes + vc)
              + "（展開は" + plan.Expansion.Describe() + "）";

        // 内訳の札は利用者の語で綴る（`v2-copy.md` §1-8 の :814-832＝実数は詳細の中に `GiB` のまま）。
        var text = summary
            + "（" + UiStrings.WizardSizeRuntime + (need is { FetchesRuntime: false }
                ? UiStrings.WizardSizeReused : FetchPlanner.FormatBytes(need?.RuntimeBytes ?? runtime))
            + UiStrings.WizardSizeModels + (need is { Models: false }
                ? UiStrings.WizardSizeReused : FetchPlanner.FormatBytes(need?.ModelBytes ?? models));
        if (vc > 0)
        {
            text += UiStrings.WizardSizeVcRedist + FetchPlanner.FormatBytes(vc);
        }

        return text + "）";
    }

    private static long VcBytes(FetchPlan plan) =>
        plan.Steps.Where(static s => s.Stage is FetchStage.VcRedist).Sum(static s => s.Bytes);

    /// <summary>
    /// 台帳 4 種から計画を組む（読めない台帳が 1 つでもあれば null）。
    /// <b>ここが唯一の計画の作り口</b>＝見積りも注文もこれを通す。
    /// </summary>
    public static FetchPlan? TryPlan(AppPaths paths, string variant, bool skipVcRedist) =>
        TryPlan(paths, variant, skipVcRedist, out _);

    /// <summary>
    /// 同上＋読めなかった理由 1 行（読めたなら null）。
    /// <para>
    /// <b>投げない</b>（是正・便 D（2））＝檔頭の約束は「読めない台帳が 1 つでもあれば null」だが、
    /// low 6 の直し（<c>FetchPlanner.RejectItemsWithoutSha256</c> が <see cref="LedgerException"/> を
    /// 投げる）を素通しにしていた。ここは <see cref="UpdateVariantNotes"/> → 構築時と
    /// <see cref="Variant"/> の setter＝<b>UI スレッドの束縛経路</b>から呼ばれ、
    /// <c>App.xaml.cs</c> に <c>DispatcherUnhandledException</c> の受け口は無く、
    /// <c>AsyncRelayCommand</c> も <see cref="LedgerException"/> を捕らない
    /// ＝台帳が 1 件でも欠けた日に<b>窓ごと落ちる</b>（実射＝sha256 の無い item 1 件で再現）。
    /// </para>
    /// </summary>
    public static FetchPlan? TryPlan(
        AppPaths paths, string variant, bool skipVcRedist, out string? failureReason)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentException.ThrowIfNullOrWhiteSpace(variant);

        failureReason = null;

        var embed = ReadLedgerFile<LedgerFile>(paths.LedgerPath(LedgerFileNames.PythonEmbed));
        var runtime = ReadLedgerFile<LedgerFile>(paths.LedgerPath(RuntimeVariants.LedgerName(variant)));
        if (embed is null || runtime is null)
        {
            failureReason = embed is null
                ? LedgerFileNames.PythonEmbed + ".json が読めません"
                : RuntimeVariants.LedgerName(variant) + ".json が読めません";
            return null;
        }

        try
        {
            return FetchPlanner.Plan(
                variant,
                embed,
                runtime,
                ReadLedgerFile<VcRedistLedger>(paths.LedgerPath(LedgerFileNames.VcRedist)),
                ReadLedgerFile<ModelsLedger>(paths.LedgerPath(LedgerFileNames.ModelsFor(variant))),
                new FetchPlanOptions(SkipVcRedist: skipVcRedist));
        }
        catch (LedgerException ex)
        {
            failureReason = ex.Message;
            return null;
        }
    }

    /// <summary>台帳 1 檔を読む（無い・壊れているなら null＝黙って既定に落ちない）。</summary>
    public static T? ReadLedgerFile<T>(string path)
        where T : class
    {
        try
        {
            return File.Exists(path)
                ? JsonSerializer.Deserialize<T>(File.ReadAllText(path), JsonSettingsStore.JsonOptions)
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// vc_redist を通す手（判定 → 要れば取得 → sha256 → UAC 昇格で silent 実行）。
    /// 差さっていなければ<b>飛ばさずに告げる</b>（<c>msvcp140.dll</c> が無い機体で
    /// <c>torch/lib/c10.dll</c> が読めなくなるのを黙って見過ごさない）。
    /// <para>
    /// 第 1 引数＝<b>「判らない」でも入れる</b>（利用者が下の <see cref="AskVcRedist"/> で
    /// 「入れる」と答えた）。既定の 1 巡目は必ず偽で撃つ＝勝手に UAC を出さない（裁定 87 ⑷）。
    /// </para>
    /// </summary>
    public Func<bool, IProgress<DownloadProgress>, CancellationToken, Task<VcRedistResult?>>? VcRedistRunner
    {
        get;
        set;
    }

    /// <summary>
    /// <b>「入れる／飛ばす」を利用者に問う手</b>（裁定 87 ⑷・是正・便 D（2））。
    /// <para>
    /// 真＝入れる・偽＝飛ばす・<c>null</c>＝答えなかった（＝先へ進めない）。
    /// 窓（<c>Views/FirstRunWizard</c>）が差す＝ViewModel は WPF の型に触れない（§12-2 ⑴）。
    /// <b>差さっていなければ問わずに止まる</b>（1 巡目の挙動）＝
    /// <see cref="VcRedistResult.NeedsUserDecision"/> は定義されていたのに
    /// <b>launcher/ の中でどこからも読まれておらず</b>、System32 が読めない機体では
    /// 初回取得が先へ進めなかった（飛ばす口も入れる口も無かった）。
    /// </para>
    /// </summary>
    public Func<string, bool?>? AskVcRedist { get; set; }

    /// <summary>
    /// 選んだ変種の実行系が<b>もう出来上がっている</b>か（是正・検分＝裁定 121 の自動再開）。
    /// <para>
    /// <b>要る理由</b>＝取得キャッシュは 1 射目が通った時点で空にする（裁定 90 Q-E2 ⑶＝
    /// <c>MainViewModel.ClearCacheAfterFirstShot</c>）ので、初回取得を通した機体では
    /// <b>原檔が 1 檔も残っていないのが常態</b>である。そこへ「モデルだけ無い」機体で
    /// ウィザードを自動で開くと（裁定 121）、取得の段が 2.77 GiB（cu126）を丸ごと落とし直し、
    /// 展開の段は健全な実行系の置き場を消してから入れ直す（<c>WheelInstaller</c> の
    /// <c>CleanBeforeInstall</c>）＝<b>足りていない物は 1 つも無かった</b>のに、である。
    /// </para>
    /// <para>
    /// 見る物は主窓の焼き印の検査（<c>MainViewModel.CheckRuntimeStamp</c>）と同じ 3 つ＝
    /// <c>python.exe</c> が在る・展開の件数が台帳と合う（<see cref="RuntimeStamp.LooksComplete"/>）・
    /// 展開に使った台帳が配布樹の台帳と同じ（<see cref="RuntimeStamp.Compare"/> の
    /// <c>LedgerChanged</c> が偽）。1 つでも欠ければ<b>飛ばさない</b>＝いつも通り取得から通す。
    /// </para>
    /// </summary>
    public bool RuntimeLooksSound() => RuntimeLooksSound(_paths, _settings, _variant);

    /// <summary>同・動かし方を名指して見る（「使う GPU」の、まだ選んでいない行のため）。</summary>
    public static bool RuntimeLooksSound(AppPaths paths, LauncherSettings settings, string variant)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(settings);
        if (paths.ResolvePythonExe(variant) is null)
        {
            return false;
        }

        var ledger = ReadLedgerFile<LedgerFile>(paths.LedgerPath(RuntimeVariants.LedgerName(variant)));
        if (!RuntimeStamp.LooksComplete(paths, ledger, variant))
        {
            return false;
        }

        return !RuntimeStamp.Compare(
            settings.RuntimeLedgerFor(variant),
            settings.InstalledAppVersionFor(variant),
            RuntimeStamp.LedgerSha256(paths, variant),
            AppVersion.Display,
            runtimeInstalled: true,
            variant).LedgerChanged;
    }

    /// <summary>飛ばしたことを告げる 1 行（<b>逐語</b>＝Trail に残る・`v2-copy.md` §1-8 の :982）。</summary>
    public const string RuntimeSoundSkipLine =
        "必要な部品は揃っています。声のデータだけをダウンロードします。";

    /// <summary>展開の段を飛ばしたときの 1 行（<b>逐語</b>・`v2-copy.md` §1-8 の :985）。</summary>
    public const string InstallSkipLine = "必要な部品は揃っています。";

    private async Task<bool> RunDownloadAsync()
    {
        // **揃っている実行系を落とし直さない**（是正・検分）＝裁定 90 で cache は空なのが
        // 常態なので、ここを素通りさせると数 GiB の再取得と健全な樹の作り直しになる。
        // **檔を読むのは UI の綱の外**（決裁 137 ⒞・v2.0.1（2））＝この判定は台帳を読んで
        // sha256 を取るので、円盤が初回スキャンで詰まっている最中は窓が応答しなくなる。
        if (await Task.Run(RuntimeLooksSound).ConfigureAwait(true))
        {
            // 声のデータも揃っている回に「声のデータだけをダウンロードします」と言わない。
            var models = await Task
                .Run(() => Services.Models.AcquisitionCheck.NeedsModelDownload(_paths, _variant))
                .ConfigureAwait(true);
            Record(models ? RuntimeSoundSkipLine : InstallSkipLine, show: true); // 文言表が画面に出すと決めた行
            return true;
        }

        var downloader = _downloader();
        if (downloader is null)
        {
            Fail(
                NotYetLine, "取得系がまだ組み込まれていません（便 D・取得席の実装待ち）。",
                PreparationFailures.Unexpected);
            return false;
        }

        IsBusy = true;
        _cancel = new CancellationTokenSource();
        try
        {
            // **数えるのは報せが来た糸・見せるのは画面の糸**＝2 檔を並べて落とす報せを 1 本に足してから、
            // 制御の口と画面の両方へ配る（画面が塞がっていても、口の数は止まらない）。
            var meter = _meter = new TransferMeter(TransferClock);

            // 分母は最初から全部の合計にする＝Microsoft の部品だけで棒が端まで行かないように、先に並べる
            // （もう在る檔は数え役が外す＝檔を見に行くので綱の外）。
            // 読めない回は黙って進む（断るのは、下の本番の計画）。
            await Task.Run(() =>
                {
                    if (TryPlan(_paths, _variant, skipVcRedist: true, out _) is { } ahead)
                    {
                        meter.Expect(FetchPlanner.ToDownloadRequests(ahead, _paths.DownloadCacheDir));
                    }
                })
                .ConfigureAwait(true);

            var parts = AcquisitionText.Parts(_variant, Board);

            // **GPU の部品に落とす物が在るか**は、ここで決めておく（この後、数え役には Microsoft の部品も入る）。
            var fetchesRuntime = meter.HasWork;
            SetDownloadTitle(fetchesRuntime ? AcquisitionText.DownloadTitle(_variant) : null);
            PhaseText = fetchesRuntime ? AcquisitionText.Downloading(_variant, Board) : AcquisitionText.Checking;
            var item = parts;
            var stageLabel = AcquisitionText.StageLabel(_variant, Board);
            var enter = DownloadStage(
                PreparationStages.DownloadingRuntime, FirstRunStep.Download, meter, () => item, null, fetchesRuntime,
                _cancel.Token, () => stageLabel);
            IProgress<DownloadProgress> ui = new Progress<DownloadProgress>(p => OnDownloadProgress(p, windowsParts: false));
            IProgress<DownloadProgress> windowsUi = new Progress<DownloadProgress>(OnWindowsPartsProgress);
            void Report(DownloadProgress p, IProgress<DownloadProgress> show)
            {
                if (p.Phase is DownloadPhase.Downloading)
                {
                    enter();
                }

                _preparation?.Transfer(meter, meter.Report(p));
                show.Report(p);
            }

            var progress = new SyncProgress<DownloadProgress>(p => Report(p, ui));

            // ⑴ vc_redist＝**判定が先**（在る機体では 1 バイトも落とさない）。
            //    落とした exe を走らせるのもここ＝取得だけして放置しない。
            var windowsParts = new SyncProgress<DownloadProgress>(p =>
            {
                if (p.Phase is DownloadPhase.Downloading)
                {
                    item = UiStrings.PreparationItemWindowsParts;
                    stageLabel = AcquisitionText.WindowsPartsTitle;
                    _preparation?.SetDownloadLabel(item, stageLabel);
                }

                Report(p, windowsUi);
            });
            _windowsPartsPhase = true;
            bool windowsPartsReady;
            try
            {
                windowsPartsReady = await RunVcRedistAsync(windowsParts, _cancel.Token).ConfigureAwait(true);
            }
            finally
            {
                _windowsPartsPhase = false;
            }

            if (!windowsPartsReady)
            {
                return false;
            }

            // Microsoft の部品が済んだ＝名を GPU の部品へ戻す。落とす物が無い回は、もう「落としています」と言わない。
            item = parts;
            stageLabel = AcquisitionText.StageLabel(_variant, Board);
            SetDownloadTitle(fetchesRuntime ? AcquisitionText.DownloadTitle(_variant) : null);
            if (fetchesRuntime)
            {
                _preparation?.SetDownloadLabel(item, stageLabel);
            }
            else
            {
                enter = DownloadStage(
                    PreparationStages.DownloadingRuntime, FirstRunStep.Download, meter, () => item, null, hasWork: false,
                    _cancel.Token, () => stageLabel);
            }

            // ⑵ python-embed → runtime-<変種>（vc_redist は判定の結果で計画から外れる）。
            // **台帳を読むのも UI の綱の外**（決裁 137 ⒞）。
            var planned = await Task
                .Run(() =>
                {
                    var value = TryPlan(_paths, _variant, _skipVcRedist, out var why);

                    // 要る空きは**いま手元に在る物を引いて**見直す（やり直しの回に、もう落とした分まで空けさせない）。
                    return (Plan: value, Reason: why, Disk: ComputeNeed()?.DiskBytes);
                })
                .ConfigureAwait(true);
            var plan = planned.Plan;
            var planReason = planned.Reason;
            if (plan is null)
            {
                // W2＝⑴ 準備を始められません。 ⑵ アプリのファイルが壊れているようです。
                // **檔名（runtime-cu130.json …）は画面に出さない**＝ログにだけ残す。
                Fail(
                    LedgerBrokenLine + "。" + LedgerBrokenWhyLine,
                    "取得台帳が読めないので取得を始められません"
                        + (planReason is null ? "。" : "（" + planReason + "）。"),
                    PreparationFailures.LedgerUnreadable);
                return false;
            }

            UpdateVariantNotes();

            // **落とし始める前に空きを見る**（是正・便 D（3）の 3 巡目）。
            // 円盤への問い合わせも UI の綱の外（決裁 137 ⒞）。
            var free = await Task.Run(() => FreeBytesReader(_paths.DataDir)).ConfigureAwait(true);
            var needed = planned.Disk ?? plan.EstimatedPeakDiskBytes;
            if (FreeSpaceShortfall(needed, free) is string shortfall)
            {
                // W3＝E-09 の 3 部品（`v2-copy.md` §3-2）。**実数（GiB）はログと詳細の中だけ**。
                Fail(
                    FreeSpaceLineFor(_variant, needed), shortfall + "空けてから「もう一度」を押してください。",
                    PreparationFailures.DiskFull);
                return false;
            }

            var requests = FetchPlanner.ToDownloadRequests(plan, _paths.DownloadCacheDir);
            if (requests.Count == 0)
            {
                Fail(
                    LedgerBrokenLine + "。" + LedgerBrokenWhyLine,
                    "取得台帳が読めないので取得を始められません。",
                    PreparationFailures.LedgerUnreadable);
                return false;
            }

            Record(fetchesRuntime
                ? AcquisitionText.StartedLog(_variant, Board)
                : AcquisitionText.RuntimeAlreadyFetched);
            var results = await downloader
                .DownloadAllAsync(requests, progress, _cancel.Token)
                .ConfigureAwait(true);

            var failed = results.FirstOrDefault(static r => !r.Ok);
            if (failed is not null)
            {
                // W4＝⑴ ダウンロードできませんでした。 ⑵ E-10 の 1 文 ⑶〔もう一度〕（続きから）。
                // **取り手の生の 1 行（HTTP 404・sha256・例外）はログへ**（`v2-copy.md` §3-2 の規則）。
                Fail(
                    DownloadFailureLine(
                        failed.Failure, _variant,
                        failed.Failure is DownloadFailureKind.DiskFull
                            ? await Task.Run(() => ComputeNeed()?.DiskBytes).ConfigureAwait(true)
                            : null),
                    "取得に失敗しました：" + (failed.FailureReason ?? "理由が分かりません。"),
                    PreparationFailures.For(failed.Failure, PreparationFailures.DownloadFailed));
                return false;
            }

            await SettleDownloadAsync(meter, _cancel.Token).ConfigureAwait(true);
            if (results.Count(static r => !r.FromCache) is var fetched and > 0)
            {
                Record(AcquisitionText.FetchedLog(_variant, fetched));
            }

            return true;
        }
        catch (OperationCanceledException)
        {
            FailCancelled("中断しました（続きから取り直せます）。");
            return false;
        }
        finally
        {
            _cancel?.Dispose();
            _cancel = null;
            IsBusy = false;
        }
    }

    /// <summary>
    /// 一式を落とせなかった回の 1 行（<b>純関数</b>）。空き切れと壊れた檔を「ネットが切れた」と名乗らない。
    /// </summary>
    /// <param name="failure">訳の種類。</param>
    /// <param name="variant">動かし方。</param>
    /// <param name="neededBytes">空き切れの回に、残りに要る空き（判らなければ null）。</param>
    public static string DownloadFailureLine(
        DownloadFailureKind failure, string? variant, long? neededBytes = null) => failure switch
    {
        DownloadFailureKind.DiskFull => FreeSpaceLineFor(variant, neededBytes),
        DownloadFailureKind.HashMismatch => DownloadFailedLine + InstallFailedWhyLine + ResumeHintLine,
        _ => DownloadFailedLine + DownloadFailedWhyLine + ResumeHintLine,
    };

    private async Task<bool> RunVcRedistAsync(
        IProgress<DownloadProgress> progress, CancellationToken cancellationToken)
    {
        // CPU（高速）は Microsoft の部品を使わない＝Windows の許可の窓を出さない。
        // **_skipVcRedist は立てない**＝同じ画面で GPU の動かし方へ選び直した回は、そこで判定する。
        if (!RuntimeVariants.NeedsVcRedist(_variant))
        {
            return true;
        }

        if (VcRedistRunner is null)
        {
            // 台帳が無い配布（Radeon 版の一部）なら黙って飛ばしてよいが、
            // 台帳が在るのに手が差さっていないのは実装の穴なので告げる。
            if (ReadLedgerFile<VcRedistLedger>(_paths.LedgerPath(LedgerFileNames.VcRedist))?.Installer is null)
            {
                _skipVcRedist = true;
                return true;
            }

            Fail(
                VcRedistFailedLine,
                "vc_redist の導入系がまだ組み込まれていません（便 D・取得席の実装待ち）。",
                PreparationFailures.WindowsPartsFailed);
            return false;
        }

        // 憲章 §4-9＝Windows の許可の窓が出る**直前に**予告する。
        // **この 1 行は借り物である**（是正・検分）＝出入りで必ず段の 1 行へ戻す。戻していなかった
        // ころは、vc_redist の台帳が無い機体（Radeon 版・清潔導入の台本）でこの 1 行が居座り、
        // 続く W2／W3 の失敗が「Microsoft の部品を確かめています…」の脇に出た（次に書くのは
        // OnDownloadProgress だけで、1 件も注文していない回はそれが 1 度も撃たれない）。
        PhaseText = "Microsoft の部品を確かめています…";
        UacNoticeVisible = true;
        var result = await VcRedistRunner(false, progress, cancellationToken).ConfigureAwait(true);
        if (result is null)
        {
            _skipVcRedist = true;
            UacNoticeVisible = false;
            PhaseText = WorkLine(FirstRunStep.Download);
            return true; // 台帳が無い＝この段は無い
        }

        // 入った・飛ばした、のどちらでも「もう落とさなくてよい」＝計画から外す。
        _skipVcRedist = true;

        // **判らないときは利用者に問う**（裁定 87 ⑷）＝勝手に入れない・黙って止まらない。
        if (result.NeedsUserDecision)
        {
            Record(result.Message);
            bool? answer = null;
            if (AskVcRedist is { } ask)
            {
                using (_preparation?.Prompt(PreparationNeeds.AnswerDialog))
                {
                    answer = ask(result.Message);
                }
            }

            if (answer == false)
            {
                UacNoticeVisible = false;
                PhaseText = WorkLine(FirstRunStep.Download);
                Record(
                    "Microsoft の部品を入れずに進みました。"
                    + "うまく動かないときは、はじめの準備をやり直してください。",
                    show: true);   // 文言表が画面に出すと決めた行（`v2-copy.md` §1-8 の :1105-1107）
                return true;
            }

            if (answer is null)
            {
                // 問う口が無い（または利用者が答えなかった）＝1 巡目と同じ「止まる」。
                UacNoticeVisible = false;
                Fail(VcRedistFailedLine, result.Message, PreparationFailures.WindowsPartsFailed);
                return false;
            }

            PhaseText = "Microsoft の部品を入れています…";
            result = await VcRedistRunner(true, progress, cancellationToken).ConfigureAwait(true)
                     ?? result;
        }

        UacNoticeVisible = false;
        PhaseText = WorkLine(FirstRunStep.Download);
        Record(result.Message);

        if (!result.Ok)
        {
            Fail(VcRedistFailedLine, result.Message, PreparationFailures.WindowsPartsFailed);
        }

        return result.Ok;
    }

    /// <summary>Microsoft の部品の報せ＝棒の進みは同じ数え役・名乗る物だけがちがう。</summary>
    private void OnWindowsPartsProgress(DownloadProgress progress)
    {
        OnDownloadProgress(progress, windowsParts: true);
        if (progress.Phase is DownloadPhase.Downloading && _windowsPartsPhase)
        {
            SetDownloadTitle(AcquisitionText.WindowsPartsTitle);
            PhaseText = AcquisitionText.WindowsPartsTitle + "。";
        }
    }

    private void OnDownloadProgress(DownloadProgress progress, bool windowsParts)
    {
        // 段の中の進みは 1 本のバーへ合成する（段ごとに 0 へ戻さない＝段 B-3）。
        // **2 檔を足した数で進める**＝報せ 1 通の割合のままだと、棒が檔の間を行き来して戻った。
        var reading = _meter?.Read();
        _stepFraction = Math.Max(_stepFraction, reading?.Fraction ?? progress.Fraction ?? 0);
        _eta = reading?.Eta ?? progress.Eta;
        ApplyProgress();

        // 画面の 1 行＝いま何をしているか（数は添えない＝`v2-spec.md` §1-3）。
        // 揃っていると見た原檔が壊れていて、落とし直しになった回も、ここで名乗り直す。
        if (!windowsParts && progress.Phase is DownloadPhase.Downloading && Step is FirstRunStep.Download)
        {
            SetDownloadTitle(AcquisitionText.DownloadTitle(_variant));
            PhaseText = AcquisitionText.Downloading(_variant, Board);
        }

        // 速さ・件数・バイト数・回数は詳細の中だけ（`v2-spec.md` §3 段 3）。
        ProgressDetailText = Describe(progress);
    }

    /// <summary>進捗の 1 行（<b>純関数</b>＝受け入れ条件 D-5 の「bytes／ETA」）。</summary>
    public static string Describe(DownloadProgress progress)
    {
        ArgumentNullException.ThrowIfNull(progress);

        var phase = progress.Phase switch
        {
            DownloadPhase.Pending => "待機",
            DownloadPhase.Connecting => "接続",
            DownloadPhase.Downloading => "取得",
            DownloadPhase.Verifying => "検証",
            DownloadPhase.Committing => "着地",
            DownloadPhase.CacheHit => "取得済み",
            DownloadPhase.Done => "完了",
            DownloadPhase.Failed => "失敗",
            _ => progress.Phase.ToString(),
        };

        var text = phase + "：" + progress.DisplayName
            + "　" + UiText.Bytes(progress.BytesReceived)
            + " / " + UiText.Bytes(progress.TotalBytes);

        if (progress.Phase is DownloadPhase.Downloading)
        {
            text += "　" + UiText.Rate(progress.BytesPerSecond) + "　残り " + UiText.Eta(progress.Eta);
        }

        if (progress.Attempt > 1)
        {
            text += "　（" + progress.Attempt.ToString(CultureInfo.InvariantCulture) + " 回目）";
        }

        return text;
    }

    private async Task<bool> RunInstallAsync()
    {
        // 取得の段と同じ判断（是正・検分）＝展開は置き場を消してから入れ直すので、
        // 揃っている樹をここへ通してはいけない。**檔読みは UI の綱の外**（決裁 137 ⒞）。
        if (await Task.Run(RuntimeLooksSound).ConfigureAwait(true))
        {
            // 画面の 1 行は書き換えない＝直前の段が「揃っています。声のデータだけをダウンロードします。」と
            // 言ったまま、次のダウンロードの段へ入る（ここで短い方に替えると、上の「ダウンロードしています」と
            // 食い違って読めた＝本体の席の要求・2026-12-30）。
            Record(InstallSkipLine);
            return true;
        }

        var installer = _installer();
        var ledger = await Task
            .Run(() => ReadLedgerFile<LedgerFile>(_paths.LedgerPath(RuntimeVariants.LedgerName(_variant))))
            .ConfigureAwait(true);
        if (installer is null || ledger is null)
        {
            // 台帳が読めない方は W2（`v2-spec.md` §3 の 2 本目の内部の 1 行そのもの）＝
            // 実装がまだの方だけ「まだできません。」に落とす。**どちらも内輪の 1 行はログへ**。
            if (installer is null)
            {
                Fail(
                    NotYetLine, "展開系がまだ組み込まれていません（便 D・取得席の実装待ち）。",
                    PreparationFailures.Unexpected);
            }
            else
            {
                Fail(
                    LedgerBrokenLine + "。" + LedgerBrokenWhyLine,
                    "取得台帳が読めないので展開できません。",
                    PreparationFailures.LedgerUnreadable);
            }

            return false;
        }

        var runtimeDir = Path.Combine(_paths.RuntimeRoot, _variant);
        IsBusy = true;
        _cancel = new CancellationTokenSource();
        try
        {
            PublishStage(PreparationStages.Installing, FirstRunStep.Install);
            IProgress<InstallProgress> ui = new Progress<InstallProgress>(p =>
            {
                _stepFraction = p.Total > 0 ? Math.Clamp((double)p.Done / p.Total, 0, 1) : 0;
                _eta = null;
                ApplyProgress();
                PhaseText = PhaseLine(FirstRunStep.Install);
                ProgressDetailText = p.Phase + "：" + (p.ItemName ?? string.Empty)
                    + "　" + UiText.Progress(p.Done, p.Total);
            });
            var progress = new SyncProgress<InstallProgress>(p =>
            {
                _preparation?.SetItems(p.Done, p.Total, UiStrings.PreparationCountParts);
                ui.Report(p);
            });

            var result = await installer
                .InstallAsync(
                    new InstallRequest(ledger, _paths.DownloadCacheDir, runtimeDir, _paths.AppDir, _paths.PthTemplatePath),
                    progress,
                    _cancel.Token)
                .ConfigureAwait(true);

            if (!result.Ok)
            {
                // W5＝⑴ 組み立てに失敗しました。 ⑵ 平語 1 文（**展開系の生の理由はログへ**）。
                Fail(
                    InstallFailedLine + InstallFailedWhyLine,
                    "展開に失敗しました：" + (result.FailureReason ?? "理由が分かりません。"),
                    PreparationFailures.InstallFailed);
                return false;
            }

            // **展開に使った台帳を焼く**（裁定 91）＝次の起動で配布樹と突き合わせ、
            // 食い違えば状態帯に「実行系を組み直す」1 手を出す。
            RuntimeStamp.Burn(_settings, _paths, _variant);
            _store.Save(_settings);

            Record("展開しました（" + Count(result.Files) + " 個・"
                + UiText.Bytes(result.Bytes) + "）。");
            return true;
        }
        catch (OperationCanceledException)
        {
            FailCancelled("中断しました。");
            return false;
        }
        finally
        {
            _cancel?.Dispose();
            _cancel = null;
            IsBusy = false;
        }
    }

    /// <summary>
    /// モデルの取得（v4＝<c>server/ywk_fetch_models.py</c> を変種の python で走らせる＝設計書 §6・
    /// v5＝<c>CpuFastModelFetcher</c> が 1 檔だけ取る）。どちらを使うかは差す側が決める。
    /// 差し替えの口を開けてあるのは、子プロセスの扱いが取得席の管掌だからである。
    /// </summary>
    public Func<IProgress<ModelFetchProgress>, CancellationToken, Task<ModelFetchOutcome>>? ModelFetcher { get; set; }

    /// <summary>声のデータを落としている間の題。</summary>
    public const string ModelsTitle = "声のデータをダウンロードしています";

    private async Task<bool> RunModelsAsync()
    {
        if (ModelFetcher is null)
        {
            Fail(
                NotYetLine, "モデルの取得系がまだ組み込まれていません（便 D・取得席の実装待ち）。",
                PreparationFailures.Unexpected);
            return false;
        }

        IsBusy = true;
        _cancel = new CancellationTokenSource();
        try
        {
            // **この段にも動く物を 2 つ置く**（決裁 137 の是正・検分）＝
            // ⑴ バー（取得系が配る <c>overall_downloaded</c> の割合）⑵ 経過秒（1 秒ごと）。
            // 以前は画面の 1 行が段の名乗りのまま、内訳だけが<b>畳みの中</b>で入れ替わっていた＝
            // 数 GB を落とす数分の間、利用者に見える面では何一つ動かなかった。
            _stepFraction = 0;
            _eta = null;
            ApplyProgress();
            _modelsChecking = false;
            PhaseText = ModelsPhaseLine(0);
            LoadingTicker.Start();

            var stall = RuntimeVariants.IsCpuFast(_variant) ? (int?)null : PreparationTracker.ModelV4StallSeconds;
            var needed = await Task
                .Run(() => Services.Models.AcquisitionCheck.NeedsModelDownload(_paths, _variant))
                .ConfigureAwait(true);
            _modelsChecking = !needed;
            PhaseText = ModelsPhaseLine(LoadingTicker.Seconds, _modelsChecking);
            SetDownloadTitle(needed ? ModelsTitle : null);
            var fetched = false; // 1 バイトでも本当に落ちてきたか

            var meter = _meter = new TransferMeter(TransferClock);
            var enterStage = DownloadStage(
                PreparationStages.DownloadingModel, FirstRunStep.Models, meter,
                static () => UiStrings.PreparationItemModels, stall, needed, _cancel.Token);
            void Enter()
            {
                _modelsChecking = false; // 画面の 1 行は、次の刻みで替わる
                fetched = true;
                enterStage();
            }

            IProgress<ModelFetchProgress> ui = new Progress<ModelFetchProgress>(OnModelsProgress);
            var progress = new SyncProgress<ModelFetchProgress>(p =>
            {
                if (p.Download is { } file)
                {
                    if (file.Phase is DownloadPhase.Downloading)
                    {
                        Enter();
                    }

                    _preparation?.Transfer(meter, meter.Report(file));
                }
                else if (p.DoneBytes is long done)
                {
                    if (done > 0)
                    {
                        Enter();
                    }

                    _preparation?.Transfer(meter, meter.Report(UiStrings.PreparationItemModels, done, p.TotalBytes));
                }

                ui.Report(p);
            });
            var outcome = await ModelFetcher(progress, _cancel.Token).ConfigureAwait(true);
            var ok = outcome.Ok;
            if (ok)
            {
                await SettleDownloadAsync(meter, _cancel.Token).ConfigureAwait(true);

                // **推測で言わない**＝落ちてきたのを見た回と、無かった物が揃った回だけ「ダウンロードしました」。
                if (!fetched && needed)
                {
                    fetched = !await Task
                        .Run(() => Services.Models.AcquisitionCheck.NeedsModelDownload(_paths, _variant))
                        .ConfigureAwait(true);
                    Record(fetched ? AcquisitionText.ModelsFetchedLog : AcquisitionText.ModelsReadyLog);
                }
                else
                {
                    Record(fetched ? AcquisitionText.ModelsFetchedLog : AcquisitionText.ModelsReusedLog);
                }

                // 「声のデータだけをダウンロードします」は、落とし終えたら残さない（次は確認の段）。
                if (Message == RuntimeSoundSkipLine)
                {
                    Message = string.Empty;
                }
            }
            else
            {
                // W6＝⑴ 声のデータをダウンロードできませんでした。 ⑵ 途中で止まりました。
                Fail(
                    outcome.Failure is DownloadFailureKind.DiskFull
                        ? FreeSpaceLineFor(
                            _variant, await Task.Run(() => ComputeNeed()?.ModelDiskBytes).ConfigureAwait(true))
                        : ModelsFailedLine,
                    "声のデータをダウンロードできませんでした。",
                    PreparationFailures.For(outcome.Failure, PreparationFailures.ModelDownloadFailed));
            }

            return ok;
        }
        catch (OperationCanceledException)
        {
            FailCancelled("中断しました。");
            return false;
        }
        finally
        {
            // 待ちが終わった＝秒はもう刻まない（決裁 137 ⒞）。
            LoadingTicker.Stop();
            _cancel?.Dispose();
            _cancel = null;
            IsBusy = false;
        }
    }

    /// <summary>
    /// 取得系の報せを受ける（<b>バーはここでだけ動く</b>＝決裁 137 の是正・検分）。
    /// <para>
    /// <c>server/ywk_fetch_models.py</c> は <c>progress</c> を 0.5 秒ごとに配り、
    /// その 1 通が <c>overall_downloaded</c>／<c>overall_bytes</c> を持つ＝
    /// <b>間引きは要らない</b>（もともと毎秒 2 通である）。
    /// </para>
    /// </summary>
    private void OnModelsProgress(ModelFetchProgress progress)
    {
        // 遅れて届いた 1 通で次の段の面を上書きしない（取消の後も同じ）。
        if (Step is not FirstRunStep.Models || _cancel?.IsCancellationRequested == true)
        {
            return;
        }

        // 在るはずの物が壊れていて、落とし始めた回＝題と説明を言い直す。
        if (!_modelsChecking && !_modelsFetched)
        {
            _modelsFetched = true;
            SetDownloadTitle(ModelsTitle);
            RaisePropertyChanged(nameof(ModelsReusedVisible));
        }

        // バイトの分かる報せは、数え役の数（速さと残りつき）で見せる＝v4 の取り手は残りを言わない。
        var reading = progress.DoneBytes is not null || progress.Download is not null ? _meter?.Read() : null;

        if (progress.Line.Length > 0)
        {
            ProgressDetailText = progress.DoneBytes is not null && reading?.BytesPerSecond is long speed
                ? progress.Line + "　" + UiText.Rate(speed) + "　残り " + UiText.Eta(reading.Eta)
                : progress.Line;
        }

        if ((reading?.Fraction ?? progress.Fraction) is { } fraction)
        {
            _stepFraction = Math.Max(_stepFraction, Math.Clamp(fraction, 0, 1));
            _eta = reading?.Eta ?? progress.Eta;
            ApplyProgress();
        }
    }

    // ================= 新しいファイルの確認（決裁 136 ⒜・137 ⒜・v2.0.1（2）） =================

    /// <summary>同時に読む本数（小さく保つ＝円盤と安全機能の列を詰まらせない）。</summary>
    public const int WarmupParallelism = 2;

    /// <summary>
    /// 檔 1 つを読む手（<b>試験の継ぎ目</b>＝既定は <see cref="Services.Ledger.NewFileScan.ReadOnce"/>）。
    /// <para>
    /// ここが開いているのは「<b>1 檔が長い間も画面が動く</b>」を試験が作れるようにするためである
    /// （3 GB の檔を実際に置くわけにいかない）。<b>本番では誰も差し替えない。</b>
    /// </para>
    /// </summary>
    public Func<string, CancellationToken, long>? WarmupReader { get; set; }

    /// <summary>
    /// 確認する根（<b>展開した一式</b>と<b>落としたモデル</b>＝<b>いま初めて書かれた檔</b>）。
    /// 無い根は <see cref="Services.Ledger.NewFileScan"/> が黙って飛ばす。
    /// </summary>
    /// <para>
    /// <b>モデルの窖だけ決まりが違う</b>（是正・検分）＝<c>huggingface_hub</c> は
    /// <c>blobs</c> に実体を置き、<c>snapshots</c> から<b>繋ぎ</b>で指す。繋ぎを作れない機体
    /// （開発者モードでない Windows）では <c>snapshots</c> 側が<b>複製</b>になるので、
    /// 両方を数えると同じ 3.5 GB を 2 度読む＝この段が縮めたかった待ちを倍にする。
    /// そこで<b><c>blobs</c> を数えず、<c>snapshots</c> の繋ぎは辿る</b>＝どちらの形でも
    /// 「本体が実際に開く檔」をちょうど 1 度ずつ読む。
    /// </para>
    /// <para>
    /// <b>読むのは、いまの動かし方のモデルだけ</b>（v4＝<c>models\hub</c>・v5＝<c>models\v5</c>）＝
    /// 動かし方を行き来した機体で、使わない方の数 GB まで読ませない。
    /// </para>
    public IReadOnlyList<Services.Ledger.NewFileScanRoot> WarmupRoots() =>
    [
        new(_paths.ResolveRuntimeDir(_variant) ?? Path.Combine(_paths.RuntimeRoot, _variant)),
        RuntimeVariants.IsCpuFast(_variant)
            ? new(Path.GetDirectoryName(_paths.CpuFastModelPath)!)
            : new(
                Path.Combine(_paths.HfHomeDir, Services.Models.AcquisitionCheck.HubSubdirectory),
                FollowLinks: true, SkipDirectory: "blobs"),
    ];

    /// <summary>確認し終えたことを残す 1 行（<b>純関数</b>＝件数と秒だけ・記録用）。</summary>
    public static string WarmupDoneLine(int files, TimeSpan elapsed) =>
        files <= 0
            ? "確認する新しいファイルはありませんでした。"
            : "新しいファイルを確認しました（" + Count(files) + " 件・"
              + elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture) + " 秒）。";

    /// <summary>
    /// <b>新しく書いた檔を 1 度ずつ読む段</b>（決裁 136 ⒜・137 ⒜）。
    /// <para>
    /// <b>何をしているか</b>＝展開とモデルの取得で<b>いま初めて書かれた</b> 2 万 5 千余の檔を、
    /// 頭から 1 度だけ読む。これでパソコンの安全機能の初回確認が<b>このバーの下で</b>終わり、
    /// 次の「起動の確認」で <c>import</c>／<c>mmap</c> が同じ代金を払わずに済む
    /// （決裁 136＝115 秒の静止の本命）。<b>檔は 1 つも書き換えない。</b>
    /// </para>
    /// <para>
    /// <b>失敗しない段である</b>＝読めない檔は数えて飛ばす。ここで止めると、
    /// 「読めたはずの機体」を確認のためだけに断ることになる。止まるのは〔やめる〕だけで、
    /// その回は<b>次に開いたときに安く走り直す</b>（同じ物をもう 1 度読むだけ＝冪等）。
    /// </para>
    /// <para>
    /// <b>設定は 1 つも足さない</b>（決裁 137）＝いつでも走り、2 度目は速い。
    /// </para>
    /// </summary>
    private async Task<bool> RunWarmupAsync()
    {
        IsBusy = true;
        _cancel = new CancellationTokenSource();
        try
        {
            PhaseText = PhaseLine(FirstRunStep.Warmup);
            _stepFraction = 0;
            _eta = null;
            _warmupSeen = null;
            ApplyProgress();

            // **秒も刻む**（決裁 137 ⒜の是正・検分）＝檔の数は<b>1 檔が大きい間は動かない</b>
            // （モデルの 3 GB の 1 檔＝初回の走査つきで数十秒）。そこだけ静止しないための錠である。
            LoadingTicker.Start();

            // **束縛の更新は間引かれて届く**（毎秒 2 回まで＝`NewFileScan.ShouldReport`）。
            PublishStage(PreparationStages.CheckingFiles, FirstRunStep.Warmup);
            IProgress<Services.Ledger.NewFileScanProgress> ui = new Progress<Services.Ledger.NewFileScanProgress>(OnWarmupProgress);
            var progress = new SyncProgress<Services.Ledger.NewFileScanProgress>(p =>
            {
                _preparation?.SetItems(p.Done, p.Total, UiStrings.PreparationCountFiles);
                ui.Report(p);
            });
            var result = await Services.Ledger.NewFileScan
                .RunAsync(WarmupRoots(), progress, WarmupParallelism, WarmupReader, _cancel.Token)
                .ConfigureAwait(true);

            if (result.Cancelled || _cancel.IsCancellationRequested)
            {
                FailCancelled("中断しました（続きから取り直せます）。");
                return false;
            }

            _stepFraction = 1;
            ApplyProgress();
            Record(WarmupDoneLine(result.Files, result.Elapsed));
            return true;
        }
        catch (OperationCanceledException)
        {
            FailCancelled("中断しました（続きから取り直せます）。");
            return false;
        }
        finally
        {
            // 段が終わった＝秒はもう刻まない（決裁 137 ⒞）。
            LoadingTicker.Stop();
            _warmupSeen = null;
            _cancel?.Dispose();
            _cancel = null;
            IsBusy = false;
        }
    }

    private void OnWarmupProgress(Services.Ledger.NewFileScanProgress progress)
    {
        // **遅れて届いた報せで次の段の 1 行を上書きしない**（是正＝<see cref="Progress{T}"/> は
        // 掴んだ綱へ投げるので、最後の 1 通が段を出た後に着くことがある）。
        // **やめた回も同じ**（是正・検分）＝<see cref="CancelRunning"/> は段を替えないので、
        // 走っていた読み手が最後に配る 1〜2 通が「中断しました」の画面を走る数で上書きしていた。
        if (Step is not FirstRunStep.Warmup || _cancel?.IsCancellationRequested == true)
        {
            return;
        }

        _warmupSeen = progress;
        _stepFraction = progress.Counting || progress.Total <= 0
            ? 0
            : Math.Clamp((double)progress.Done / progress.Total, 0, 1);
        _eta = null;
        ApplyProgress();

        // 画面の 1 行＝**動く数**（決裁 137 の測り方 ⑶）＝檔の数<b>と</b>経過秒。
        PhaseText = WarmupPhaseLine(
            progress.Done, progress.Total, progress.Counting, LoadingTicker.Seconds);

        // 件数の内訳は詳細の中だけ（`v2-spec.md` §3 段 3 の規則はこの段でも同じ）。
        ProgressDetailText = progress.Counting
            ? WarmupPhaseLine(progress.Done, progress.Total, counting: true)
            : UiText.Progress(progress.Done, progress.Total);
    }

    /// <summary>
    /// 起動の確認（最後の働く段）。
    /// <para>
    /// <b>ここも取消を持つ</b>（是正・便 D（3）の 3 巡目）＝1 巡目は <c>_cancel</c> を作らず
    /// <c>_startServer</c> にも token を渡していなかったのに、<see cref="CancelCommand"/> は
    /// 押せて「中断しました（続きから取り直せます）。」と名乗り、そのまま Done まで進んで
    /// <c>firstRunCompleted=true</c> が焼かれた（直前の段の <c>finally</c> が
    /// <c>_cancel</c> を null にした後だからである）。ready 待ちはこの機体の設定で 600 秒。
    /// </para>
    /// </summary>
    /// <summary>
    /// <b>起こす側が持っている「なぜ止まったか」の 1 行</b>（W7＝`v2-spec.md` §3・§2-1a）。
    /// <para>
    /// 主窓が <see cref="StatusViewModel"/> の帯（<see cref="BandText.For"/> が組んだ ⑴＋⑵）を渡す。
    /// null／空＝判らない回で、そのときだけ <see cref="StartFailedLine"/>（E-12）を出す。
    /// <b>ここが帯の文を作り直さない</b>＝同じ事故に 2 通りの文を持たせない（§2-1b）。
    /// </para>
    /// <para>
    /// ⑶（〔ドライバの入れ方を見る〕等の名指しの 1 手）は<b>まだ釦にしていない</b>＝
    /// 案内を開く配線は段 F の管掌で、いまは〔もう一度〕がその席に居る（`v2-plan.md` 段 B の申し送り）。
    /// </para>
    /// </summary>
    public Func<string?>? StartFailureLine { get; set; }

    private async Task<bool> RunStartAsync()
    {
        IsBusy = true;
        _cancel = new CancellationTokenSource();
        try
        {
            // **秒は段の頭から刻む**（決裁 137 ⒝の是正・検分）＝
            // 口が開くのを待っている間（python.exe の起動と読み込みの始まり＝実測 12 秒以上）も、
            // 以前は「動くか確かめています。」のまま 1 行も数も動かなかった。
            // 口が開いたら <see cref="ReportLoadingVoices"/> が<b>文言だけ</b>を替える
            // （刻みは止めない＝秒は 0 へ戻らずに続く）。
            _loadingVoices = false;
            LoadingTicker.Start();
            PhaseText = StartingLine(0);
            ProgressDetailText = UiStrings.WizardVerifyingRun;
            PublishStage(PreparationStages.StartingServer, FirstRunStep.Start);
            var ok = await _startServer(_cancel.Token).ConfigureAwait(true);
            if (_cancel.IsCancellationRequested)
            {
                // 起こす側は取消を例外で返さない（IServerProcess.StartAsync の約束＝
                // ツリー kill して Stopped で返る）ので、ここで「中断」に読み替える。
                FailCancelled("中断しました（続きから取り直せます）。");
                return false;
            }

            if (ok)
            {
                Record("使えるようになりました。");
            }
            else
            {
                // W7（`v2-spec.md` §3）＝**§2-1a の A〜D 群を共用**（同じ純関数 `BandText.For` を通す）。
                // 起こす側が持っている 1 行を受けて言い直す＝口が埋まっている（C1／D1）・
                // ドライバが下限未満（A4）・python.exe が起こせない（C3）・声の読込が落ちた（D2／D5）を
                // 「時間がかかりすぎました」と名乗らない（是正・検分＝⑶〔もう一度〕が永久に同じ所で失敗する）。
                var reason = StartFailureLine?.Invoke();
                Fail(
                    string.IsNullOrWhiteSpace(reason) ? StartFailedLine : reason.Trim(),
                    "サーバを起こせませんでした（状態タブの理由を見てください）。",
                    failure: StartFailure?.Invoke() ?? PreparationFailures.Of(PreparationFailures.StartFailed));
            }

            return ok;
        }
        catch (OperationCanceledException)
        {
            FailCancelled("中断しました（続きから取り直せます）。");
            return false;
        }
        finally
        {
            // 待ちが終わった＝秒はもう刻まない（決裁 137 ⒞）。
            LoadingTicker.Stop();
            _loadingVoices = false;
            _cancel?.Dispose();
            _cancel = null;
            IsBusy = false;
        }
    }
}
