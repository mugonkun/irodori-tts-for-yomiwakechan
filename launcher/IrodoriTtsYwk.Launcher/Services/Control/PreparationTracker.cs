using System;
using System.Collections.Generic;
using IrodoriTtsYwk.Launcher.Contracts;
using IrodoriTtsYwk.Launcher.ViewModels;

namespace IrodoriTtsYwk.Launcher.Services.Control;

/// <summary>読み上げ側の、準備の段階に効く所だけ（<see cref="ControlCoordinator"/> が渡す）。</summary>
/// <param name="State">子の状態機械のいまの値。</param>
/// <param name="Crashed">載っていた個体が落ちた回か（<b>準備の失敗ではない</b>＝<c>state</c> が言う）。</param>
/// <param name="ReasonCode">起こせなかった理由の名（<see cref="ControlStateTracker.ClassifyStartFailure"/>）。</param>
/// <param name="Items">声の準備の件数（無ければ null）。</param>
public sealed record PreparationServerView(
    ServerState State, bool Crashed = false, string? ReasonCode = null, ControlItems? Items = null);

/// <summary>
/// <c>preparation</c>（<c>GET /ywk/control</c>・<c>docs/design/preparation-status.md</c>）の持ち主。
/// <para>
/// <b>窓も ViewModel も知らない</b>＝書き手（はじめの準備の画面・起動・入れ直し）が事実を書き、口の糸は
/// ここの写しだけを読む。読み上げ側の段階（起こしている・読み込んでいる・声の準備・使える）は<b>別に覚えず</b>、
/// 渡された子の状態から毎回導く。
/// </para>
/// <para>
/// <b><c>progress_seq</c> は本当に進んだ時だけ増える</b>＝バイト・件数・段階・利用者待ちと失敗の変化。
/// 時計では増えない（増やすと、固まっていても進んで見える）。
/// </para>
/// </summary>
public sealed class PreparationTracker
{
    private enum Own
    {
        /// <summary>準備の側には言う事が無い＝読み上げ側の状態から導く。</summary>
        None,
        Waiting,
        Working,
        Failed,
        Cancelled,
    }

    private sealed record Derived(
        string Stage,
        ControlItems? Items = null,
        ControlPreparationFailure? Failure = null,
        ControlNeedsUser? Needs = null,
        bool Blocks = false,
        string? Label = null);

    private static readonly IReadOnlyDictionary<string, int> StallAfter = new Dictionary<string, int>(StringComparer.Ordinal)
    {
        [PreparationStages.DownloadingRuntime] = 90,
        [PreparationStages.Installing] = 180,
        [PreparationStages.DownloadingModel] = 90,
        [PreparationStages.CheckingFiles] = 60,
        [PreparationStages.StartingServer] = 60,
        [PreparationStages.LoadingModel] = 180,
        [PreparationStages.PreparingVoices] = 120,
    };

    /// <summary>v4 の声のデータの「止まっているかもしれない」秒（落とした後の確かめで、数が止まって見える）。</summary>
    public const int ModelV4StallSeconds = 150;

    private readonly object _gate = new();
    private readonly Func<DateTimeOffset> _clock;

    private bool _wizardOpen;
    private Own _own;
    private string _ownStage = PreparationStages.Idle;
    private string? _ownLabel;
    private ControlItems? _ownItems;
    private ControlNeedsUser? _ownNeeds;
    private ControlPreparationFailure? _ownFailure;

    /// <summary>走っている途中で、Windows やランチャの確認の窓が出ている。</summary>
    private ControlNeedsUser? _prompt;

    private Func<double, double>? _overallOf;
    private double? _overall;
    private TransferMeter? _meter;
    private string _downloadLabel = string.Empty;
    private int? _stall;

    /// <summary>準備がまだ要る（窓を開いていなくても）。</summary>
    private ControlNeedsUser? _needed;

    /// <summary>〔起動〕の手が走っている数。</summary>
    private int _starting;

    /// <summary>この後すぐ、自動で起こす（起動の決まりを立てた時から、起こし始めるまでの隙）。</summary>
    private bool _startExpected;

    private (ControlPreparationFailure Failure, ControlNeedsUser? Needs)? _startFailure;
    private PreparationServerView _server = new(ServerState.Stopped);

    private Derived _shown = new(PreparationStages.Idle);
    private DateTimeOffset? _startedAt;
    private DateTimeOffset _stageSince;
    private DateTimeOffset? _lastProgressAt;
    private long _seq;

    public PreparationTracker(Func<DateTimeOffset>? clock = null)
    {
        _clock = clock ?? (static () => DateTimeOffset.UtcNow);
        _stageSince = _clock();
    }

    /// <summary>
    /// <b>利用者の手が要る事・失敗が、立った・替わった・消えた</b>（書いた糸で、錠の外で上がる）。
    /// 読み分けちゃん2 に起こされた回に、窓を前へ出すかを決める側が聞く（<c>docs/design/preparation-status.md</c> §6）。
    /// </summary>
    public event EventHandler? AttentionChanged;

    // ---- 読む ---------------------------------------------------------------

    /// <summary>
    /// 口からの復帰・切り替え・休止を断る間か＝準備の仕事が走っている間と、準備の窓が開いている（出す直前を含む）間。
    /// <b>窓を閉じた後の「まだ要る」と、窓の外の入れ直しの失敗・中断は入らない</b>＝言い分は出し続けるが、
    /// 口は今までどおり答える（休止しているだけの読み上げ側を、読み分けちゃん2 が起こせる）。
    /// ふだんの起動（読み込み中）と「自動で起こさない設定」も入らない。
    /// </summary>
    public bool Blocks
    {
        get
        {
            lock (_gate)
            {
                Refresh();
                return _shown.Blocks;
            }
        }
    }

    /// <summary>利用者の操作を待っている（断りの文を分ける）。</summary>
    public bool WaitsForUser
    {
        get
        {
            lock (_gate)
            {
                Refresh();
                return _shown.Needs is not null;
            }
        }
    }

    /// <summary>口の形にした写し。</summary>
    public ControlPreparation Snapshot()
    {
        lock (_gate)
        {
            Refresh();
            var stage = _shown.Stage;
            ControlDownload? download = null;
            if (stage is PreparationStages.DownloadingRuntime or PreparationStages.DownloadingModel)
            {
                var reading = _meter?.Read() ?? new TransferReading(0, null, null, null);
                download = new ControlDownload(
                    _downloadLabel, reading.DoneBytes, reading.TotalBytes, reading.BytesPerSecond, reading.EtaSeconds);
            }

            return new ControlPreparation(
                IsActive(stage),
                stage,
                _shown.Label ?? PreparationStages.Label(stage),
                _startedAt is { } started ? ControlContract.Stamp(started) : null,
                ControlContract.Stamp(_stageSince),
                stage != PreparationStages.Idle && _overall is double overall ? Math.Round(overall, 3) : null,
                download,
                _shown.Items,
                _seq,
                _lastProgressAt is { } last ? ControlContract.Stamp(last) : null,
                StallAfter.TryGetValue(stage, out var seconds) ? _stall ?? seconds : null,
                _shown.Failure,
                _shown.Needs);
        }
    }

    // ---- 書く：はじめの準備の窓 ----------------------------------------------

    public void WizardOpened() => Write(() => _wizardOpen = true);

    /// <summary>窓が閉じた＝窓の側の言い分は終わり。まだ要るなら <see cref="SetNeeded"/> の 1 行が出る。</summary>
    public void WizardClosed() => Write(() =>
    {
        _wizardOpen = false;
        ClearOwn();
        if (_needed is not null)
        {
            _startFailure = null;
        }
    });

    /// <summary>準備がまだ要る（<paramref name="needs"/>）／要らない（null）。</summary>
    public void SetNeeded(ControlNeedsUser? needs) => Write(() => _needed = needs);

    /// <summary>利用者の操作を待つ。<b>窓を出す前に</b>立てる。</summary>
    public void WaitForUser(ControlNeedsUser needs)
    {
        ArgumentNullException.ThrowIfNull(needs);
        Write(() =>
        {
            ClearOwn();
            _startExpected = false;
            _own = Own.Waiting;
            _ownNeeds = needs;
        });
    }

    /// <summary>
    /// 利用者が準備を始めさせた。前にも走らせていた（やり直し・別の動かし方）回は、
    /// 新しい準備として数え直す（棒が前の回の高さで止まったままにならない）。
    /// </summary>
    public void BeginRun() => Write(() =>
    {
        if (_overall is not null)
        {
            _overall = null;
            _startedAt = _clock();
        }
    });

    /// <summary>働く段階に入る。</summary>
    /// <param name="stage">段階（<see cref="PreparationStages"/>）。</param>
    /// <param name="overall">その段階の進み（0〜1）を全体の進みへ写す手（無ければ全体は言わない）。</param>
    /// <param name="meter">ダウンロードの段階の数え役。</param>
    /// <param name="downloadLabel">落としている物の短い名。</param>
    /// <param name="stallSeconds">この段階だけの「止まっているかもしれない」秒（null＝段階の既定）。</param>
    /// <param name="label">この回だけの短い文（null＝段階の既定）。</param>
    public void BeginStage(
        string stage,
        Func<double, double>? overall = null,
        TransferMeter? meter = null,
        string? downloadLabel = null,
        int? stallSeconds = null,
        string? label = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stage);
        Write(() =>
        {
            ClearOwn();
            _own = Own.Working;
            _ownStage = stage;
            _ownLabel = label;
            _overallOf = overall;
            _meter = meter;
            _downloadLabel = downloadLabel ?? string.Empty;
            _stall = stallSeconds;
        });
        lock (_gate)
        {
            RaiseOverall(0);
        }
    }

    /// <summary>
    /// <b>何が要るかを確かめている</b>＝この後、自分で始めるか、押してもらうかがまだ決まっていない間。
    /// ここで「押してください」と言うと、押さずに始まる回にも一瞬だけ見えてしまう（本体の席の要求・2026-12-30）。
    /// </summary>
    /// <param name="stallSeconds">「止まっているかもしれない」秒（null＝段階の既定）。</param>
    public void CheckNeeds(int? stallSeconds = null)
    {
        Write(() => _startExpected = false);
        BeginStage(
            PreparationStages.CheckingFiles, stallSeconds: stallSeconds, label: UiStrings.PreparationCheckingNeeds);
    }

    /// <summary>落としている物が、段の途中で替わった（<paramref name="stageLabel"/>＝この間の短い文）。</summary>
    public void SetDownloadLabel(string label, string? stageLabel) => Write(() =>
    {
        // 段がまだ・もう「落としている」でない回に、ほかの段の名を書き換えない。
        if (_own == Own.Working && _ownStage is PreparationStages.DownloadingRuntime)
        {
            _downloadLabel = label;
            _ownLabel = stageLabel;
        }
    });

    /// <summary>数え役が 1 通受けた。<paramref name="moved"/>＝本当に進んだか。</summary>
    public void Transfer(TransferMeter meter, bool moved)
    {
        lock (_gate)
        {
            // 止めた後・次の段階に入った後に着いた 1 通は数えない。
            if (_own != Own.Working || !ReferenceEquals(_meter, meter))
            {
                return;
            }

            if (moved)
            {
                Advance();
            }

            RaiseOverall(meter.Read().Fraction ?? 0);
        }
    }

    /// <summary>
    /// バイトの無い段階の件数（<paramref name="label"/>＝何を数えているか）。遅れて着いた少ない数では戻さない。
    /// </summary>
    public void SetItems(int done, int total, string label) => Write(() =>
    {
        if (_own != Own.Working || total <= 0
            || (_ownItems is { } old && old.Total == total && done <= old.Done))
        {
            return;
        }

        _ownItems = new ControlItems(done, total, label);
        RaiseOverall((double)done / total);
    });

    /// <summary>失敗して止まった。</summary>
    public void Fail(ControlPreparationFailure failure, ControlNeedsUser? needs)
    {
        ArgumentNullException.ThrowIfNull(failure);
        Write(() =>
        {
            ClearOwn();
            _own = Own.Failed;
            _ownFailure = Clean(failure);
            _ownNeeds = Clean(needs);
        });
    }

    /// <summary>利用者が〔中断する〕を押した。</summary>
    public void Cancel(ControlNeedsUser? needs) => Write(() =>
    {
        ClearOwn();
        _own = Own.Cancelled;
        _ownNeeds = needs;
    });

    /// <summary>はじめの準備が最後まで通った（この先は読み上げ側の状態から導く）。</summary>
    public void Complete() => Write(() =>
    {
        ClearOwn();
        _needed = null;
        if (_overall is not null)
        {
            _overall = 1;
        }
    });

    /// <summary>窓の外の仕事（入れ直し）が終わった。失敗・中断を書いた後なら、それを残す。</summary>
    public void EndWork() => Write(() =>
    {
        if (_own == Own.Working)
        {
            ClearOwn();
        }
    });

    /// <summary>
    /// 走っている途中で、確認の窓が利用者を待つ。返りを捨てると元の段階へ戻る
    /// （途中で止まった・次の段階へ進んだ後に捨てても、何も書き換えない）。
    /// </summary>
    public IDisposable Prompt(ControlNeedsUser needs)
    {
        ArgumentNullException.ThrowIfNull(needs);
        Write(() => _prompt = needs);
        return new Lease(() => Write(() =>
        {
            if (ReferenceEquals(_prompt, needs))
            {
                _prompt = null;
            }
        }));
    }

    // ---- 書く：起動 ----------------------------------------------------------

    /// <summary>この後すぐ自動で起こす（起動の手が走り出せば消える）。</summary>
    public void ExpectStart() => Write(() => _startExpected = true);

    /// <summary>起動の手が走り始めた。返りを捨てるまで「起こしている」。</summary>
    public IDisposable BeginStart()
    {
        Write(() =>
        {
            // はじめの準備の外の起動＝途中で終わった準備の進みと始まりの時刻を引き継がない。
            if (_own != Own.Working && _starting == 0 && !_startExpected)
            {
                _overall = null;
                _startedAt = _clock();
            }

            _starting++;
            _startExpected = false;
            _startFailure = null;
            if (_own != Own.Working)
            {
                ClearOwn();
            }
        });
        return new Lease(() => Write(() => _starting--));
    }

    /// <summary>起こせなかった理由（画面の帯と同じ文）。落ちている間だけ効く。</summary>
    public void NoteStartFailure(ControlPreparationFailure failure, ControlNeedsUser? needs)
    {
        ArgumentNullException.ThrowIfNull(failure);
        Write(() => _startFailure = (Clean(failure)!, Clean(needs)));
    }

    /// <summary>読み上げ側のいまの姿（状態が動いた時と、口が読まれた時）。</summary>
    public void Observe(PreparationServerView server)
    {
        ArgumentNullException.ThrowIfNull(server);
        Write(() =>
        {
            if (server.State != ServerState.Failed
                && (server.State != ServerState.Stopped || _server.State == ServerState.Failed))
            {
                _startFailure = null;
            }

            // **載った＝物は揃っていた**。前に「まだ要る」と言った分を残すと、休止しただけで準備待ちに
            // 見えてしまう。載った後に改めて要ると言われた分は残す。
            if (IsServing(server.State) && !IsServing(_server.State))
            {
                _needed = null;
            }

            _server = server;
        });
    }

    // ---- 導く ---------------------------------------------------------------

    private Derived Derive()
    {
        var up = _server.State is ServerState.Starting or ServerState.Listening or ServerState.Ready
            or ServerState.Warming;

        if (_own == Own.Working && _prompt is not null)
        {
            return new Derived(PreparationStages.WaitingUser, Needs: _prompt, Blocks: true);
        }

        if (_own == Own.Working && _ownStage != PreparationStages.StartingServer)
        {
            return new Derived(_ownStage, _ownItems, Blocks: true, Label: _ownLabel);
        }

        // 窓の外の待ち・失敗は、読み上げ側が動いている間は言わない（使える物を「止まっている」と見せない）。
        if (_wizardOpen || !up)
        {
            switch (_own)
            {
                case Own.Waiting:
                    return new Derived(
                        PreparationStages.WaitingUser, Needs: _ownNeeds,
                        Blocks: _ownNeeds!.Kind != PreparationNeeds.KindStartManually);
                case Own.Failed:
                    return new Derived(
                        PreparationStages.Failed, Failure: _ownFailure, Needs: _ownNeeds, Blocks: _wizardOpen);
                case Own.Cancelled:
                    return new Derived(PreparationStages.Cancelled, Needs: _ownNeeds, Blocks: _wizardOpen);
            }
        }

        var inWizard = _own == Own.Working;
        switch (_server.State)
        {
            case ServerState.Starting:
                return new Derived(PreparationStages.StartingServer, Blocks: inWizard);
            case ServerState.Listening:
                return new Derived(PreparationStages.LoadingModel, Blocks: inWizard);
            case ServerState.Warming:
                return new Derived(PreparationStages.PreparingVoices, _server.Items, Blocks: inWizard);
            case ServerState.Ready:
                return new Derived(PreparationStages.Ready, Blocks: inWizard);
        }

        if (inWizard || _starting > 0 || _startExpected)
        {
            return new Derived(PreparationStages.StartingServer, Blocks: inWizard);
        }

        var failed = _server.State == ServerState.Failed;
        if (failed && _startFailure is { } noted)
        {
            return new Derived(PreparationStages.Failed, Failure: noted.Failure, Needs: noted.Needs);
        }

        if (_needed is not null)
        {
            return new Derived(PreparationStages.WaitingUser, Needs: _needed, Blocks: _wizardOpen);
        }

        return failed && !_server.Crashed
            ? new Derived(
                PreparationStages.Failed,
                Failure: PreparationFailures.Of(_server.ReasonCode ?? ControlContract.ReasonStartFailed),
                Needs: PreparationNeeds.Retry(UiStrings.SettingsStartButton))
            : new Derived(PreparationStages.Idle);
    }

    /// <summary>導き直して、変わっていれば「進んだ」と数える。<b>錠の中で呼ぶ。</b></summary>
    private void Refresh()
    {
        var next = Derive();
        if (next with { Blocks = _shown.Blocks } == _shown)
        {
            _shown = next;
            return;
        }

        var now = _clock();
        if (next.Stage != _shown.Stage)
        {
            if (IsActive(next.Stage) && !IsActive(_shown.Stage))
            {
                _startedAt = now;
                _overall = null;
            }

            _stageSince = now;
        }

        _shown = next;
        Advance();
    }

    private void Write(Action change)
    {
        bool raise;
        lock (_gate)
        {
            var before = (_shown.Needs, _shown.Failure);
            change();
            Refresh();
            raise = before != (_shown.Needs, _shown.Failure);
        }

        if (raise)
        {
            AttentionChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private void Advance()
    {
        _seq++;
        _lastProgressAt = _clock();
    }

    private void RaiseOverall(double fraction)
    {
        if (_overallOf is { } map)
        {
            _overall = Math.Max(_overall ?? 0, Math.Clamp(map(fraction), 0, 1));
        }
    }

    private void ClearOwn()
    {
        _own = Own.None;
        _ownStage = PreparationStages.Idle;
        _ownLabel = null;
        _ownItems = null;
        _ownNeeds = null;
        _ownFailure = null;
        _prompt = null;
        _overallOf = null;
        _meter = null;
        _downloadLabel = string.Empty;
        _stall = null;
    }

    private static bool IsServing(ServerState state) => state is ServerState.Warming or ServerState.Ready;

    private static bool IsActive(string stage) => stage is not (PreparationStages.Idle or PreparationStages.Ready);

    /// <summary>口の外へ出す文は 1 行・絶対パスなし（<see cref="ControlStateTracker.Scrub(string?)"/>）。</summary>
    private static ControlPreparationFailure Clean(ControlPreparationFailure failure) =>
        failure with { Message = ControlStateTracker.Scrub(failure.Message) ?? UiStrings.PreparationStartFailed };

    private static ControlNeedsUser? Clean(ControlNeedsUser? needs) =>
        needs is null ? null : needs with { Message = ControlStateTracker.Scrub(needs.Message) ?? string.Empty };

    private sealed class Lease(Action end) : IDisposable
    {
        private Action? _end = end;

        public void Dispose() => System.Threading.Interlocked.Exchange(ref _end, null)?.Invoke();
    }
}

/// <summary><c>preparation.stage</c> の綴りと、利用者に見せられる短い文。</summary>
public static class PreparationStages
{
    public const string Idle = "idle";
    public const string WaitingUser = "waiting_user";
    public const string DownloadingRuntime = "downloading_runtime";
    public const string Installing = "installing";
    public const string DownloadingModel = "downloading_model";
    public const string CheckingFiles = "checking_files";
    public const string StartingServer = "starting_server";
    public const string LoadingModel = "loading_model";
    public const string PreparingVoices = "preparing_voices";
    public const string Ready = "ready";
    public const string Failed = "failed";
    public const string Cancelled = "cancelled";

    public static string Label(string stage) => stage switch
    {
        WaitingUser => UiStrings.PreparationWaitingUser,
        DownloadingRuntime => UiStrings.PreparationDownloadingRuntime,
        Installing => UiStrings.PreparationInstalling,
        DownloadingModel => UiStrings.PreparationDownloadingModel,
        CheckingFiles => UiStrings.PreparationCheckingFiles,
        StartingServer => UiStrings.PreparationStartingServer,
        LoadingModel => UiStrings.PreparationLoadingModel,
        PreparingVoices => UiStrings.PreparationPreparingVoices,
        Ready => UiStrings.PreparationReady,
        Failed => UiStrings.PreparationFailed,
        Cancelled => UiStrings.PreparationCancelled,
        _ => UiStrings.PreparationIdle,
    };
}

/// <summary><c>preparation.failure.code</c>（起動の失敗は、今までの <c>reason_code</c> の名も使う）。</summary>
public static class PreparationFailures
{
    public const string DownloadFailed = "download_failed";
    public const string DiskFull = "disk_full";
    public const string HashMismatch = "hash_mismatch";
    public const string InstallFailed = "install_failed";
    public const string ModelDownloadFailed = "model_download_failed";
    public const string WindowsPartsFailed = "windows_parts_failed";
    public const string LedgerUnreadable = "ledger_unreadable";
    public const string NoticesMissing = "notices_missing";
    public const string StartFailed = ControlContract.ReasonStartFailed;
    public const string Unexpected = "unexpected";

    /// <summary>取り手の失敗の種類を名にする（分けられない回は <paramref name="other"/>）。</summary>
    public static string For(DownloadFailureKind kind, string other) => kind switch
    {
        DownloadFailureKind.DiskFull => DiskFull,
        DownloadFailureKind.HashMismatch => HashMismatch,
        DownloadFailureKind.Ledger => LedgerUnreadable,
        _ => other,
    };

    /// <summary>もう一度で直りうるか（アプリのファイルが壊れている回は直らない）。</summary>
    public static bool Retryable(string code) => code is not (LedgerUnreadable or NoticesMissing);

    /// <summary>その名の失敗を、読み分けちゃん2 の窓にそのまま出せる 1 行つきで作る（設計書 §2-2）。</summary>
    public static ControlPreparationFailure Of(string code) => new(code, Message(code), Retryable(code));

    private static string Message(string code) => code switch
    {
        DownloadFailed => UiStrings.PreparationFailedDownload,
        DiskFull => UiStrings.PreparationFailedDisk,
        HashMismatch => UiStrings.PreparationFailedHash,
        InstallFailed => UiStrings.PreparationFailedInstall,
        ModelDownloadFailed => UiStrings.PreparationFailedModels,
        WindowsPartsFailed => UiStrings.PreparationFailedWindowsParts,
        LedgerUnreadable => UiStrings.PreparationFailedAppFiles,
        NoticesMissing => UiStrings.PreparationFailedNotices,
        Unexpected => UiStrings.PreparationFailedUnexpected,
        ControlContract.ReasonLoadFailed => UiStrings.PreparationFailedLoad,
        ControlContract.ReasonPortInUse => UiStrings.PreparationFailedPort,
        ControlContract.ReasonGpuNotFound => UiStrings.PreparationFailedGpu,
        _ => UiStrings.PreparationStartFailed,
    };
}

/// <summary><c>preparation.needs_user</c> の作り口（字は <see cref="UiStrings"/>）。</summary>
public static class PreparationNeeds
{
    public const string KindConsent = "consent";
    public const string KindConfirmStart = "confirm_start";
    public const string KindChooseOtherRuntime = "choose_other_runtime";
    public const string KindRetry = "retry";
    public const string KindOpenPreparation = "open_preparation";
    public const string KindStartManually = "start_manually";
    public const string KindWindowsPermission = "windows_permission";
    public const string KindAnswerDialog = "answer_dialog";

    public static ControlNeedsUser Consent { get; } =
        new(KindConsent, UiStrings.PreparationNeedsConsent, UiStrings.WizardNextButton);

    public static ControlNeedsUser ConfirmStart { get; } =
        Press(KindConfirmStart, UiStrings.WizardStartButton);

    public static ControlNeedsUser OpenPreparation { get; } = OpenPreparationBy(UiStrings.StatusAcquireButton);

    public static ControlNeedsUser WindowsPermission { get; } =
        new(KindWindowsPermission, UiStrings.PreparationNeedsWindows, UiStrings.WindowsYesButton);

    public static ControlNeedsUser AnswerDialog { get; } =
        new(KindAnswerDialog, UiStrings.PreparationNeedsAnswer, null);

    public static ControlNeedsUser ChooseOtherRuntime { get; } =
        new(KindChooseOtherRuntime, UiStrings.PreparationNeedsOtherRuntime, null);

    /// <summary>失敗・中断の後（<paramref name="actionLabel"/>＝その場の釦の字。null＝準備の窓の〔もう一度〕）。</summary>
    public static ControlNeedsUser Retry(string? actionLabel = null) =>
        Press(KindRetry, actionLabel ?? UiStrings.WizardRetryButton);

    /// <summary>準備の窓を開く手（<paramref name="actionLabel"/>＝帯の釦の字）。</summary>
    public static ControlNeedsUser OpenPreparationBy(string actionLabel) => Press(KindOpenPreparation, actionLabel);

    private static ControlNeedsUser Press(string kind, string actionLabel) => new(
        kind,
        string.Format(
            System.Globalization.CultureInfo.InvariantCulture, UiStrings.PreparationNeedsPressFormat, actionLabel),
        actionLabel);

    public static ControlNeedsUser StartManually(bool heldAfterFailure) => heldAfterFailure
        ? new(KindStartManually, UiStrings.PreparationNeedsTryAgain, UiStrings.BandTryAgainButton)
        : Press(KindStartManually, UiStrings.SettingsStartButton);
}
