using System;
using IrodoriTtsYwk.Launcher.Contracts;
using IrodoriTtsYwk.Launcher.Services.Server;

namespace IrodoriTtsYwk.Launcher.Services.Control;

/// <summary>ランチャが「どうあるべきか」と思っている向き。</summary>
public enum ControlIntent
{
    /// <summary>止まっている（利用者が止めた・まだ起こしていない）。</summary>
    Stopped,

    /// <summary>動いているべき。</summary>
    Running,

    /// <summary>休止（頼まれて止めた）。</summary>
    Sleeping,
}

/// <summary>
/// 制御の口の<b>状態の持ち主</b>（契約 ⑽ 10-2）。<b>子プロセスも窓も持たない＝実機なしでテストできる</b>。
/// <para>
/// 入るのは 3 種＝⑴ wrapper の状態機械の動き（<see cref="OnServerState"/>）⑵ 利用者がランチャの
/// 画面で起こした・止めた（<see cref="NoteLocalStart"/>／<see cref="NoteLocalStop"/>）⑶ 口で頼まれた事の
/// 始まりと終わり（<see cref="TryBegin"/>／<see cref="Finish"/>）。出るのは <see cref="Snapshot"/> だけ。
/// </para>
/// <para>
/// <b>8 つの状態は、wrapper の状態・向き・進行中の頼み事の 3 つから毎回導く</b>＝別に覚えない。
/// 覚えるのは「いつその状態に入ったか」と「誰が起こした変化か」だけである。
/// </para>
/// </summary>
public sealed class ControlStateTracker
{
    private readonly object _gate = new();
    private readonly Func<DateTimeOffset> _clock;

    private ServerState _server = ServerState.Stopped;
    private string? _serverReason;
    private ControlIntent _intent = ControlIntent.Stopped;
    private string _changedBy = ControlContract.ByStartup;
    private string _state = ControlContract.StateStopped;
    private DateTimeOffset _since;
    private string? _failedCode;

    private ControlOperation? _operation;
    private ControlLastOperation? _last;

    private string? _current;
    private string? _selected;
    private string? _previous;

    /// <summary>次の「画面からの起動」は自動起動である（1 度だけ効く）。</summary>
    private bool _nextStartIsStartup;

    /// <summary>口の頼み事がランチャの起動・停止を呼んでいる最中（画面からの物と取り違えない）。</summary>
    private int _hostCalls;

    public ControlStateTracker(Func<DateTimeOffset>? clock = null)
    {
        _clock = clock ?? (static () => DateTimeOffset.UtcNow);
        _since = _clock();
    }

    /// <summary>
    /// 状態か頼み事の段が動いた（<b>画面の糸ではない</b>＝窓は Dispatcher へ渡してから描く）。
    /// 錠の外で上げる。同じ中身の回も上がりうる＝受ける側は読み直すだけにすること。
    /// </summary>
    public event EventHandler? Changed;

    private void Notify() => Changed?.Invoke(this, EventArgs.Empty);

    // ---- 読む ---------------------------------------------------------------

    public string State
    {
        get
        {
            lock (_gate)
            {
                return _state;
            }
        }
    }

    public ControlOperation? Operation
    {
        get
        {
            lock (_gate)
            {
                return _operation;
            }
        }
    }

    public string? CurrentGpu
    {
        get
        {
            lock (_gate)
            {
                return _current;
            }
        }
    }

    public string? SelectedGpu
    {
        get
        {
            lock (_gate)
            {
                return _selected;
            }
        }
    }

    /// <summary>載っていた個体が落ちたままか（起動の途中の失敗とは分ける）。</summary>
    public bool Crashed
    {
        get
        {
            lock (_gate)
            {
                return _server is ServerState.Failed && _failedCode == ControlContract.ReasonServerCrashed;
            }
        }
    }

    public ControlIntent Intent
    {
        get
        {
            lock (_gate)
            {
                return _intent;
            }
        }
    }

    /// <summary>
    /// 契約の形にする。<paramref name="memory"/>・<paramref name="pressure"/>・<paramref name="server"/> は
    /// 持ち主が別（見張りの標本・子の台帳）なので、呼び手が渡す。
    /// </summary>
    public ControlSnapshot Snapshot(
        string version, ControlMemory memory, ControlServer server, ControlGpuPressure? pressure = null,
        ControlPreparation? preparation = null)
    {
        lock (_gate)
        {
            var failed = _state == ControlContract.StateFailed;
            return new ControlSnapshot(
                ControlContract.Schema,
                ControlContract.Engine,
                version,
                _state,
                _serverReason,
                failed ? _failedCode ?? ControlContract.ReasonStartFailed : null,
                ControlContract.Stamp(_since),
                _changedBy,
                _operation,
                _last,
                new ControlGpu(_current, _selected, _previous),
                memory,
                pressure ?? ControlGpuPressure.Neutral,
                server,
                preparation ?? new PreparationTracker(_clock).Snapshot());
        }
    }

    // ---- wrapper の状態機械 -------------------------------------------------

    /// <summary>
    /// 状態機械が動いた。<paramref name="reason"/> は理由 1 行（Failed・「届かなくなった」の降格）。
    /// </summary>
    public void OnServerState(ServerState state, string? reason)
    {
        OnServerStateCore(state, reason);
        Notify();
    }

    private void OnServerStateCore(ServerState state, string? reason)
    {
        lock (_gate)
        {
            var before = _server;
            _server = state;
            _serverReason = Scrub(reason);

            if (state is ServerState.Failed && before is not ServerState.Failed)
            {
                // **載っていた個体が居なくなった＝落ちた**。頼まれて止めた回はここへ来ない
                // （StopAsync は Stopped へ移す）。起動の途中の失敗は、頼んだ者の出所のままにする。
                var crashed = before is ServerState.Ready or ServerState.Warming && _hostCalls == 0;
                if (crashed)
                {
                    _changedBy = ControlContract.ByCrash;
                    _failedCode = ControlContract.ReasonServerCrashed;
                }
                else
                {
                    _failedCode = ClassifyStartFailure(_serverReason);
                }

                // 落ちた個体は GPU を掴んでいない。
                _current = null;
            }
            else if (state is ServerState.Stopped)
            {
                _current = null;
                _failedCode = null;
            }
            else if (state is not ServerState.Failed)
            {
                _failedCode = null;
            }

            RefinePhaseUnlocked();
            RecomputeUnlocked();
        }
    }

    /// <summary>
    /// 口の外へ出す理由 1 行に整える（<b>純関数</b>）＝絶対パスを <c>&lt;path&gt;</c> に畳み、長すぎる行は切る
    /// （契約 ⑶ 3-3 と同じ規則。落ちた回の理由には、子が最後に吐いた 1 行が続くことがある）。
    /// </summary>
    public static string? Scrub(string? reason) =>
        Scrub(reason, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

    /// <summary>
    /// <see cref="Scrub(string?)"/> の中身（<b>純関数</b>・<paramref name="userProfile"/>＝この機体の利用者のフォルダー）。
    /// <para>
    /// ⑴ <b>改行は 1 つの空白に畳む</b>＝口の理由は 1 行（読む側が行で割っても崩れない）。
    /// ⑵ <b>利用者のフォルダーを先に、字面どおりに畳む</b>＝利用者名に空白が在る機体では、空白で止まる下の規則だけだと
    ///    名前の後ろ半分が残った（本体の席の検分・2026-12-24）。
    /// ⑶ ほかの利用者のフォルダー（<c>X:\Users\名前\…</c>）は、名前の区切りまでを 1 つとして畳む
    ///    （名前の後ろに区切りが無い形は、行の終わりまで畳む＝字が減っても、名前を残さない方を採る）。
    /// ⑷ 残りの絶対パスは今までどおり、空白までを畳む。
    /// </para>
    /// </summary>
    public static string? Scrub(string? reason, string? userProfile)
    {
        if (string.IsNullOrWhiteSpace(reason))
        {
            return null;
        }

        const System.Text.RegularExpressions.RegexOptions Options =
            System.Text.RegularExpressions.RegexOptions.CultureInvariant
            | System.Text.RegularExpressions.RegexOptions.IgnoreCase;
        const string Tail = @"(?:[\\/][^\s""'<>|]*)*";

        var text = System.Text.RegularExpressions.Regex.Replace(reason.Trim(), @"\s*[\r\n]+\s*", " ");

        var profile = userProfile?.Trim().TrimEnd('\\', '/');
        if (!string.IsNullOrEmpty(profile) && profile.Length > 3)
        {
            var literal = System.Text.RegularExpressions.Regex.Escape(profile)
                .Replace(@"\\", @"[\\/]", StringComparison.Ordinal)
                .Replace("/", @"[\\/]", StringComparison.Ordinal);
            text = System.Text.RegularExpressions.Regex.Replace(text, literal + Tail, "<path>", Options);
        }

        text = System.Text.RegularExpressions.Regex.Replace(
            text, @"[A-Za-z]:[\\/]Users[\\/][^\\/""'<>|]+" + Tail, "<path>", Options);
        text = System.Text.RegularExpressions.Regex.Replace(
            text, @"(?:[A-Za-z]:[\\/]|\\\\)[^\s""'<>|]+", "<path>");
        return text.Length <= 300 ? text : text[..300] + "…";
    }

    /// <summary>起動の失敗の理由 1 行から機械用の名を選ぶ（<b>純関数</b>・判らなければ <c>start_failed</c>）。</summary>
    public static string ClassifyStartFailure(string? reason)
    {
        if (string.IsNullOrWhiteSpace(reason))
        {
            return ControlContract.ReasonStartFailed;
        }

        if (reason.StartsWith(ServerStateMachine.RuntimeLoadFailedPrefix, StringComparison.Ordinal))
        {
            return ControlContract.ReasonLoadFailed;
        }

        if (reason.Contains("つなぎ口（", StringComparison.Ordinal))
        {
            return ControlContract.ReasonPortInUse;
        }

        if (reason.Contains("が見つかりません。設定で GPU を選び直してください", StringComparison.Ordinal))
        {
            return ControlContract.ReasonGpuNotFound;
        }

        return ControlContract.ReasonStartFailed;
    }

    // ---- ランチャの画面から -------------------------------------------------

    /// <summary>次の 1 回の起動は自動起動（<c>startup</c>）として数える。</summary>
    public void MarkNextStartAsStartup()
    {
        lock (_gate)
        {
            _nextStartIsStartup = true;
        }
    }

    /// <summary>
    /// ランチャが起こし始めた（画面の〔起動〕・自動起動・設定の適用の起こし直し）。
    /// <paramref name="gpuId"/>＝この起動で使う GPU（判らなければ null）。
    /// 口の頼み事の中から呼ばれた回は、出所を書き換えない。
    /// </summary>
    public void NoteLocalStart(string? gpuId)
    {
        NoteLocalStartCore(gpuId);
        Notify();
    }

    private void NoteLocalStartCore(string? gpuId)
    {
        lock (_gate)
        {
            if (_hostCalls == 0)
            {
                _changedBy = _nextStartIsStartup ? ControlContract.ByStartup : ControlContract.ByLauncherUi;
                _intent = ControlIntent.Running;
            }

            _nextStartIsStartup = false;
            if (gpuId is not null)
            {
                _current = gpuId;
            }

            RecomputeUnlocked();
        }
    }

    /// <summary>
    /// この起動で使う GPU が決まった（<b>出所は動かさない</b>）。
    /// <para>
    /// <see cref="NoteLocalStart"/> を 2 度呼ぶ形にしていた回は、1 度目が「自動起動」の印を使い切り、
    /// 2 度目が出所を <c>launcher_ui</c> に書き換えていた（実機で見つけた・2026-12-24）。
    /// </para>
    /// </summary>
    /// <param name="gpuId">板の id（判らなければ null）。</param>
    /// <param name="runsOnCpu">
    /// CPU で動かす起動か。null の意味が 2 つ在るので分ける＝GPU で動かすのに板が判らない回は前の覚えを残し、
    /// <b>CPU で動かす回は消す</b>（GPU から CPU へ替えた後も「前の GPU を使っている」と答え続けないため）。
    /// </param>
    public void NoteGpu(string? gpuId, bool runsOnCpu = false)
    {
        NoteGpuCore(gpuId, runsOnCpu);
        Notify();
    }

    private void NoteGpuCore(string? gpuId, bool runsOnCpu)
    {
        lock (_gate)
        {
            if (runsOnCpu)
            {
                _current = null;
            }
            else if (gpuId is not null)
            {
                _current = gpuId;
            }
        }
    }

    /// <summary>ランチャが止めた（画面の〔停止〕）。口の頼み事の中から呼ばれた回は何もしない。</summary>
    public void NoteLocalStop()
    {
        NoteLocalStopCore();
        Notify();
    }

    private void NoteLocalStopCore()
    {
        lock (_gate)
        {
            if (_hostCalls != 0)
            {
                return;
            }

            _changedBy = ControlContract.ByLauncherUi;
            _intent = ControlIntent.Stopped;
            RecomputeUnlocked();
        }
    }

    /// <summary>ランチャの画面で休止した（同じ路を通るが出所が違う）。</summary>
    public void NoteLocalSleep()
    {
        NoteLocalSleepCore();
        Notify();
    }

    private void NoteLocalSleepCore()
    {
        lock (_gate)
        {
            if (_hostCalls != 0)
            {
                return;
            }

            _changedBy = ControlContract.ByLauncherUi;
            _intent = ControlIntent.Sleeping;
            RecomputeUnlocked();
        }
    }

    /// <summary>選んである GPU（設定の 1 か所の写し）。</summary>
    public void SetSelected(string? gpuId)
    {
        lock (_gate)
        {
            _selected = gpuId;
        }
    }

    // ---- 口の頼み事 ---------------------------------------------------------

    /// <summary>
    /// 頼み事を始める。<b>進行中が在れば偽</b>（＝409 <c>ywk_control_busy</c>）。
    /// </summary>
    public bool TryBegin(
        string kind, string? target, string phase, out ControlOperation operation,
        string origin = ControlContract.ByApi)
    {
        var begun = TryBeginCore(kind, target, phase, out operation, origin);
        if (begun)
        {
            Notify();
        }

        return begun;
    }

    private bool TryBeginCore(
        string kind, string? target, string phase, out ControlOperation operation, string origin)
    {
        lock (_gate)
        {
            if (_operation is not null)
            {
                operation = _operation;
                return false;
            }

            operation = new ControlOperation(
                Guid.NewGuid().ToString("N")[..16],
                kind,
                target,
                phase,
                ControlContract.Stamp(_clock()));
            _operation = operation;
            _changedBy = origin;

            if (kind == ControlContract.KindSwitch)
            {
                // 直前に動いていた GPU を残す（失敗したとき、本体が［元の GPU に戻す］を出せる）。
                if (_current is not null && _current != target)
                {
                    _previous = _current;
                }
                else if (_previous == target)
                {
                    // 元の GPU へ戻す回（失敗の後など）＝「直前に動いていた GPU」が行き先と同じになる。
                    // 自分自身を「元の GPU」と名乗らせない。
                    _previous = null;
                }

                _intent = ControlIntent.Running;
            }
            else if (kind == ControlContract.KindWake)
            {
                _intent = ControlIntent.Running;
            }

            RecomputeUnlocked();
            return true;
        }
    }

    /// <summary>頼み事の段を進める。</summary>
    public void SetPhase(string phase)
    {
        SetPhaseCore(phase);
        Notify();
    }

    private void SetPhaseCore(string phase)
    {
        lock (_gate)
        {
            if (_operation is not null)
            {
                _operation = _operation with { Phase = phase };
            }
        }
    }

    /// <summary>頼み事がランチャの起動・停止を呼ぶ間を囲む（画面からの物と取り違えないため）。</summary>
    public IDisposable EnterHostCall()
    {
        lock (_gate)
        {
            _hostCalls++;
        }

        return new HostCall(this);
    }

    /// <summary>
    /// 頼み事が終わった。<paramref name="error"/> が null なら <c>done</c>。
    /// 休止が通った回は<b>向きを休止に</b>する＝wrapper の <c>Stopped</c> を <c>sleeping</c> と読む。
    /// </summary>
    public void Finish(string? error)
    {
        FinishCore(error);
        Notify();
    }

    private void FinishCore(string? error)
    {
        lock (_gate)
        {
            if (_operation is null)
            {
                return;
            }

            var op = _operation;
            _operation = null;
            _last = new ControlLastOperation(
                op.Id,
                op.Kind,
                op.Target,
                error is null ? ControlContract.ResultDone : ControlContract.ResultFailed,
                ControlContract.Stamp(_clock()),
                Scrub(error));

            if (op.Kind == ControlContract.KindSleep && error is null)
            {
                _intent = ControlIntent.Sleeping;
            }

            RecomputeUnlocked();
        }
    }

    // ---- 導く ---------------------------------------------------------------

    /// <summary>
    /// 3 つの材料から契約の状態を導く（<b>純関数</b>）。
    /// </summary>
    public static string Derive(ServerState server, ControlIntent intent, string? operationKind)
    {
        if (operationKind == ControlContract.KindSwitch)
        {
            return ControlContract.StateSwitching;
        }

        if (operationKind == ControlContract.KindSleep)
        {
            return ControlContract.StateSuspending;
        }

        return server switch
        {
            // 復帰を受け付けた直後は、子がまだ起きていなくても「読み込み中」と答える。
            ServerState.Stopped when operationKind == ControlContract.KindWake => ControlContract.StateLoading,
            ServerState.Stopped => intent == ControlIntent.Sleeping
                ? ControlContract.StateSleeping
                : ControlContract.StateStopped,
            ServerState.Starting or ServerState.Listening => ControlContract.StateLoading,
            ServerState.Warming => ControlContract.StateWarming,
            ServerState.Ready => ControlContract.StateReady,
            _ => ControlContract.StateFailed,
        };
    }

    private void RecomputeUnlocked()
    {
        var next = Derive(_server, _intent, _operation?.Kind);
        if (next != _state)
        {
            _state = next;
            _since = _clock();
        }
    }

    /// <summary>起こしている最中の段は、子の状態から読む（starting → loading → warming）。</summary>
    private void RefinePhaseUnlocked()
    {
        if (_operation is null
            || _operation.Phase is ControlContract.PhaseDraining or ControlContract.PhaseStopping)
        {
            return;
        }

        var phase = _server switch
        {
            ServerState.Starting => ControlContract.PhaseStarting,
            ServerState.Listening => ControlContract.PhaseLoading,
            ServerState.Warming or ServerState.Ready => ControlContract.PhaseWarming,
            _ => _operation.Phase,
        };

        if (phase != _operation.Phase)
        {
            _operation = _operation with { Phase = phase };
        }
    }

    private sealed class HostCall(ControlStateTracker owner) : IDisposable
    {
        private bool _done;

        public void Dispose()
        {
            if (_done)
            {
                return;
            }

            _done = true;
            lock (owner._gate)
            {
                owner._hostCalls--;
            }
        }
    }
}
