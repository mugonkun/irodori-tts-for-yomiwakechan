using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using IrodoriTtsYwk.Launcher.Contracts;

namespace IrodoriTtsYwk.Launcher.Services.Control;

/// <summary>
/// 制御の口がランチャに頼む手（<b>窓の側が実装する</b>＝起動・停止は画面の糸で回っている）。
/// 試験は偽物を差す。
/// </summary>
public interface IControlHost
{
    /// <summary>画面の〔起動〕と同じ 1 本（材料を組んで ready まで待つ）。真＝起きた。</summary>
    Task<bool> StartServerAsync(CancellationToken cancellationToken);

    /// <summary>画面の〔停止〕と同じ 1 本（ツリー kill）。</summary>
    Task StopServerAsync();

    /// <summary>GPU の一覧。<paramref name="refresh"/> が真なら調べ直す（数秒）。</summary>
    Task<IReadOnlyList<GpuEntry>> ListGpusAsync(bool refresh, CancellationToken cancellationToken);

    /// <summary>選んだ GPU を設定の 1 か所へ書く（次に起こすときに使う）。</summary>
    Task ApplySelectionAsync(GpuEntry gpu);

    /// <summary>動かし方を CPU（高速）に書き換える（<b>ランチャの画面からだけ</b>・次に起こすときに使う）。</summary>
    Task ApplyCpuFastAsync();

    /// <summary>CPU（高速）で動かしているか（止まっている回は、設定がそうか）。</summary>
    bool RunsOnCpuFast { get; }

    /// <summary>
    /// 子に「もう新しい合成は受けない」と伝える（契約 ⑽ 10-4）。伝えられなくても投げない
    /// （古い子・もう居ない子）。
    /// </summary>
    Task QuiesceAsync(CancellationToken cancellationToken);

    /// <summary>いま走っている本物の合成の数（読めなければ null＝「判らない」）。</summary>
    Task<int?> InFlightAsync(CancellationToken cancellationToken);
}

/// <summary>
/// 契約 ⑽ の頼み事（切り替え・休止・復帰）を回す。<b>同時に走るのは 1 つ</b>。
/// <para>
/// 口（<see cref="ControlHttpServer"/>）はここの 5 つの手を呼ぶだけ＝HTTP を知らない側に
/// 判断を全部置く（実機もソケットも無しでテストできる）。
/// </para>
/// </summary>
public sealed class ControlCoordinator
{
    /// <summary>暖機が終わって <c>ready</c> になるのを待つ上限（過ぎたら頼み事は済んだ事にする）。</summary>
    public static readonly TimeSpan WarmupWait = TimeSpan.FromMinutes(5);

    private readonly IControlHost _host;
    private readonly IServerProcess _server;
    private readonly Func<DateTimeOffset> _clock;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly string _version;
    private readonly Func<int> _serverPort;
    private readonly Func<string?> _selectedUuid;

    private readonly LiveGpuPressure _pressure = new();

    private DateTimeOffset? _memorySampledAt;
    private IReadOnlyList<GpuEntry> _gpus = [];
    private DateTimeOffset _gpusScannedAt;
    private bool _gpusLoaded;

    public ControlCoordinator(
        IControlHost host,
        IServerProcess server,
        ControlStateTracker tracker,
        string version,
        Func<DateTimeOffset>? clock = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null,
        Func<int>? serverPort = null,
        Func<string?>? selectedUuid = null,
        PreparationTracker? preparation = null)
    {
        _selectedUuid = selectedUuid ?? (static () => null);
        _serverPort = serverPort ?? (static () => LauncherSettings.DefaultPort);
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _server = server ?? throw new ArgumentNullException(nameof(server));
        Tracker = tracker ?? throw new ArgumentNullException(nameof(tracker));
        _version = version ?? string.Empty;
        _clock = clock ?? (static () => DateTimeOffset.UtcNow);
        _delay = delay ?? Task.Delay;
        Preparation = preparation ?? new PreparationTracker(_clock);

        _server.StateChanged += (_, e) =>
        {
            if (e.Current is ServerState.Stopped or ServerState.Failed or ServerState.Starting)
            {
                _pressure.ChildGone();
            }

            Tracker.OnServerState(e.Current, e.Reason);
            ObserveServer();
        };
        _server.StatusSampled += (_, status) =>
        {
            _memorySampledAt = _clock();
            _pressure.Observe(status, _server.ProcessId);
            ObserveServer();
        };
    }

    public ControlStateTracker Tracker { get; }

    /// <summary><c>preparation</c> の持ち主（書き手は画面の側・ここは読み上げ側の姿を渡して写しを取る）。</summary>
    public PreparationTracker Preparation { get; }

    /// <summary>
    /// 読み上げ側のいまの姿を準備の写しへ渡す。理由の名は<b>いまの理由の 1 行から選び直す</b>＝続けて 2 度
    /// 起こせなかった回、<see cref="ControlStateTracker"/> の名は 1 度目の物のまま残る。
    /// </summary>
    private void ObserveServer() => Preparation.Observe(new PreparationServerView(
        _server.State,
        Tracker.Crashed,
        _server.State is ServerState.Failed
            ? ControlStateTracker.ClassifyStartFailure(ControlStateTracker.Scrub(_server.FailureReason))
            : null,
        _server.State is ServerState.Warming ? VoiceItems(_server.LatestStatus) : null));

    /// <summary>声の準備の件数（下ごしらえが走っていればその人数・でなければ起動時の試し読みの回数）。</summary>
    public static ControlItems? VoiceItems(StatusResponse? status)
    {
        if (status?.Precompute is { State: "running", Total: > 0 } voices)
        {
            return new ControlItems(
                Math.Clamp(voices.Done ?? 0, 0, voices.Total.Value), voices.Total.Value,
                ViewModels.UiStrings.PreparationCountVoices);
        }

        return status?.Warmup is { IsRunning: true, ShotsTotal: > 0 } shots
            ? new ControlItems(
                Math.Clamp(shots.ShotsDone ?? 0, 0, shots.ShotsTotal.Value), shots.ShotsTotal.Value,
                ViewModels.UiStrings.PreparationCountTrials)
            : null;
    }

    /// <summary>
    /// 準備の間は、口からの復帰・切り替え・休止を断る（契約 ⑽ 10-5）＝準備の途中で読み上げ側を起こしたり、
    /// 動かし方を書き換えたりしない。<b>ランチャの画面からの手は止めない</b>（画面の側が知っている）。
    /// </summary>
    private ControlReply? RefusePreparing(string origin)
    {
        if (origin != ControlContract.ByApi)
        {
            return null;
        }

        ObserveServer();
        return Preparation.Blocks
            ? ControlReply.Error(
                409, ControlContract.ErrorPreparing,
                Preparation.WaitsForUser
                    ? ViewModels.UiStrings.PreparationRefusedWaiting
                    : ViewModels.UiStrings.PreparationRefusedRunning)
            : null;
    }

    /// <summary>制御の口が実際に開いた番号（開けなかった・まだ開けていないなら null）。</summary>
    public int? Port { get; set; }

    /// <summary>直前の頼み事の走り（試験が待つための口）。</summary>
    public Task LastRun { get; private set; } = Task.CompletedTask;

    // ---- 読む口 -------------------------------------------------------------

    /// <summary><c>GET /ywk/control</c>。手元の値を返すだけ＝待たせない。</summary>
    public ControlSnapshot Snapshot()
    {
        SyncSelected();
        ObserveServer();
        long? dedicated = null;
        var rows = _server.LatestOsGpuMemory;
        if (_server.ProcessId is not null && rows is { Count: > 0 })
        {
            dedicated = rows.Sum(static r => r.ProcessBytes);
        }

        var memory = new ControlMemory(
            dedicated,
            dedicated is null || _memorySampledAt is null ? null : ControlContract.Stamp(_memorySampledAt.Value));

        // **居ない子の pid を出さない**（実機で見つけた・2026-12-24）＝落ちた個体の台帳は、利用者が
        // 〔停止〕を押すまでランチャに残る。口の外には「いま居る子」の数だけを出す。
        var alive = _server.State is not (ServerState.Failed or ServerState.Stopped);
        return Tracker.Snapshot(
            _version,
            memory,
            new ControlServer(_serverPort(), alive ? _server.ProcessId : null),
            // 切り替えの間は、止める前の子がまだ居ても出さない（契約 ⑽ 10-2）。
            alive && Tracker.State != ControlContract.StateSwitching ? _pressure.Snapshot() : null,
            Preparation.Snapshot());
    }

    /// <summary><c>GET /ywk/gpus</c>。</summary>
    public async Task<ControlReply> ListGpusAsync(bool refresh, CancellationToken cancellationToken)
    {
        if (refresh && Tracker.Operation is { } busy)
        {
            return Busy(busy);
        }

        SyncSelected();
        var gpus = await LoadGpusAsync(refresh, cancellationToken).ConfigureAwait(false);
        return ControlReply.Ok(new GpuListResponse(ControlContract.Stamp(_gpusScannedAt), Mark(gpus)));
    }

    // ---- 頼む口 -------------------------------------------------------------

    /// <summary><c>POST /ywk/gpu/select</c>。</summary>
    public Task<ControlReply> SelectAsync(string id, int drainSeconds, CancellationToken cancellationToken) =>
        SelectAsync(id, drainSeconds, ControlContract.ByApi, cancellationToken);

    /// <summary>
    /// 一覧をランチャの画面へ渡す（主窓の「使う GPU」）。口の <c>GET /ywk/gpus</c> と同じ物・同じ印。
    /// </summary>
    public async Task<IReadOnlyList<GpuEntry>> EntriesAsync(bool refresh, CancellationToken cancellationToken)
    {
        SyncSelected();
        var gpus = await LoadGpusAsync(refresh && Tracker.Operation is null, cancellationToken).ConfigureAwait(false);
        return Mark(gpus);
    }

    /// <param name="id">一覧の id。</param>
    /// <param name="drainSeconds">走っている合成を待つ上限（秒）。</param>
    /// <param name="origin">誰が頼んだか（口＝<c>api</c>・ランチャの画面＝<c>launcher_ui</c>）。</param>
    /// <param name="cancellationToken">一覧の読みの取消。</param>
    public async Task<ControlReply> SelectAsync(
        string id, int drainSeconds, string origin, CancellationToken cancellationToken)
    {
        if (Tracker.Operation is { } running)
        {
            return Busy(running);
        }

        if (RefusePreparing(origin) is { } preparing)
        {
            return preparing;
        }

        SyncSelected();
        var gpus = await LoadGpusAsync(refresh: false, cancellationToken).ConfigureAwait(false);
        var gpu = gpus.FirstOrDefault(g => string.Equals(g.Id, id, StringComparison.Ordinal));
        if (gpu is null)
        {
            // 挿し替えた直後かもしれない＝1 度だけ調べ直す。
            gpus = await LoadGpusAsync(refresh: true, cancellationToken).ConfigureAwait(false);
            gpu = gpus.FirstOrDefault(g => string.Equals(g.Id, id, StringComparison.Ordinal));
        }

        if (gpu is null)
        {
            return ControlReply.Error(400, ControlContract.ErrorGpuUnknown, "その GPU は見つかりません。", "id");
        }

        if (!gpu.Usable)
        {
            return ControlReply.Error(
                409, ControlContract.ErrorGpuUnusable, gpu.Reason ?? "この GPU は使えません。", "id");
        }

        // 一覧を読んでいる間に、画面で準備が始まった回。
        if (RefusePreparing(origin) is { } started)
        {
            return started;
        }

        var state = Tracker.State;
        var alreadySelected = Tracker.SelectedGpu == gpu.Id;

        if (state is ControlContract.StateSleeping or ControlContract.StateStopped)
        {
            // 起こさない＝選択だけ書き換える。次の復帰・起動でその GPU を使う。
            if (!alreadySelected)
            {
                await _host.ApplySelectionAsync(gpu).ConfigureAwait(false);
                Tracker.SetSelected(gpu.Id);
            }

            return ControlReply.Ok(new ControlAccepted(state, !alreadySelected, null));
        }

        if (state != ControlContract.StateFailed && alreadySelected && Tracker.CurrentGpu == gpu.Id)
        {
            return ControlReply.Ok(new ControlAccepted(state, false, null));
        }

        if (!Tracker.TryBegin(
                ControlContract.KindSwitch, gpu.Id, ControlContract.PhaseDraining, out var operation, origin))
        {
            return Busy(operation);
        }

        LastRun = Task.Run(
            () => RunSwitchAsync(
                () => _host.ApplySelectionAsync(gpu), gpu.Id, "新しい GPU で起動できませんでした。", drainSeconds),
            CancellationToken.None);
        return ControlReply.Accepted(new ControlAccepted(ControlContract.StateSwitching, null, operation));
    }

    /// <summary>
    /// CPU（高速）へ切り替える（主窓の「使う GPU」の終わりの行・司令官の裁定 2026-12-29）。
    /// <para>
    /// <b>制御の口には出さない</b>＝<see cref="ControlHttpServer"/> はこの手を呼ばず、一覧にも載らない。
    /// 走りは板の切り替えと同じ 1 本（待つ → 止める → 書く → 起こす）で、口から見えるのは
    /// <c>switch</c> の頼み事（<c>target</c> は null＝行き先の板が無い）だけである。
    /// </para>
    /// </summary>
    public async Task<ControlReply> SelectCpuFastAsync(int drainSeconds)
    {
        if (Tracker.Operation is { } running)
        {
            return Busy(running);
        }

        var state = Tracker.State;
        var already = _host.RunsOnCpuFast;

        if (state is ControlContract.StateSleeping or ControlContract.StateStopped)
        {
            if (!already)
            {
                await _host.ApplyCpuFastAsync().ConfigureAwait(false);
                Tracker.SetSelected(null);
            }

            return ControlReply.Ok(new ControlAccepted(state, !already, null));
        }

        if (state != ControlContract.StateFailed && already)
        {
            return ControlReply.Ok(new ControlAccepted(state, false, null));
        }

        if (!Tracker.TryBegin(
                ControlContract.KindSwitch, null, ControlContract.PhaseDraining, out var operation,
                ControlContract.ByLauncherUi))
        {
            return Busy(operation);
        }

        LastRun = Task.Run(
            () => RunSwitchAsync(_host.ApplyCpuFastAsync, null, "CPU で起動できませんでした。", drainSeconds),
            CancellationToken.None);
        return ControlReply.Accepted(new ControlAccepted(ControlContract.StateSwitching, null, operation));
    }

    /// <summary><c>POST /ywk/sleep</c>。</summary>
    /// <param name="drainSeconds">走っている合成を待つ上限（秒）。</param>
    /// <param name="origin">誰が頼んだか（口＝<c>api</c>・ランチャの画面＝<c>launcher_ui</c>）。</param>
    public ControlReply Sleep(int drainSeconds, string origin = ControlContract.ByApi)
    {
        if (Tracker.Operation is { } running)
        {
            return Busy(running);
        }

        if (RefusePreparing(origin) is { } preparing)
        {
            return preparing;
        }

        var state = Tracker.State;
        if (state is ControlContract.StateSleeping or ControlContract.StateStopped)
        {
            return ControlReply.Ok(new ControlAccepted(state, false, null));
        }

        if (!Tracker.TryBegin(
                ControlContract.KindSleep, null, ControlContract.PhaseDraining, out var operation, origin))
        {
            return Busy(operation);
        }

        LastRun = Task.Run(() => RunSleepAsync(drainSeconds), CancellationToken.None);
        return ControlReply.Accepted(new ControlAccepted(ControlContract.StateSuspending, null, operation));
    }

    /// <summary><c>POST /ywk/wake</c>。</summary>
    public ControlReply Wake(string origin = ControlContract.ByApi)
    {
        if (Tracker.Operation is { } running)
        {
            return Busy(running);
        }

        if (RefusePreparing(origin) is { } preparing)
        {
            return preparing;
        }

        var state = Tracker.State;
        if (state == ControlContract.StateStopped)
        {
            return ControlReply.Error(
                409,
                ControlContract.ErrorStoppedByUser,
                "アプリの画面で止めてあります。アプリの画面から起動してください。");
        }

        if (state is not (ControlContract.StateSleeping or ControlContract.StateFailed))
        {
            return ControlReply.Ok(new ControlAccepted(state, false, null));
        }

        if (!Tracker.TryBegin(
                ControlContract.KindWake, null, ControlContract.PhaseStarting, out var operation, origin))
        {
            return Busy(operation);
        }

        LastRun = Task.Run(RunWakeAsync, CancellationToken.None);
        return ControlReply.Accepted(new ControlAccepted(ControlContract.StateLoading, null, operation));
    }

    // ---- 走り ---------------------------------------------------------------

    /// <param name="apply">行き先を設定に書く手。</param>
    /// <param name="selectedId">書いた後の「次に使う板」（CPU へ替える回は null）。</param>
    /// <param name="startFailed">起こせず、理由も無かった回の 1 行。</param>
    /// <param name="drainSeconds">走っている合成を待つ上限（秒）。</param>
    private async Task RunSwitchAsync(Func<Task> apply, string? selectedId, string startFailed, int drainSeconds)
    {
        string? error = null;
        try
        {
            using (Tracker.EnterHostCall())
            {
                await DrainAsync(drainSeconds).ConfigureAwait(false);

                // **止めてから起こす**＝メインメモリが 2 本分にならない（契約 ⑽ 10-2）。
                Tracker.SetPhase(ControlContract.PhaseStopping);
                await _host.StopServerAsync().ConfigureAwait(false);

                await apply().ConfigureAwait(false);
                Tracker.SetSelected(selectedId);

                Tracker.SetPhase(ControlContract.PhaseStarting);
                var ok = await _host.StartServerAsync(CancellationToken.None).ConfigureAwait(false);
                if (!ok)
                {
                    // **前の GPU へは戻さない**（黙って戻ると、空けたつもりの GPU をまた掴む）。
                    error = _server.FailureReason ?? startFailed;
                }
            }

            if (error is null)
            {
                await WaitReadyAsync().ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            error = Describe(ex);
        }
        finally
        {
            Tracker.Finish(error);
        }
    }

    private async Task RunSleepAsync(int drainSeconds)
    {
        string? error = null;
        try
        {
            using (Tracker.EnterHostCall())
            {
                await DrainAsync(drainSeconds).ConfigureAwait(false);
                Tracker.SetPhase(ControlContract.PhaseStopping);
                await _host.StopServerAsync().ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            error = Describe(ex);
        }
        finally
        {
            Tracker.Finish(error);
        }
    }

    private async Task RunWakeAsync()
    {
        string? error = null;
        try
        {
            bool ok;
            using (Tracker.EnterHostCall())
            {
                ok = await _host.StartServerAsync(CancellationToken.None).ConfigureAwait(false);
            }

            if (!ok)
            {
                error = _server.FailureReason ?? "起動できませんでした。";
            }
            else
            {
                await WaitReadyAsync().ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            error = Describe(ex);
        }
        finally
        {
            Tracker.Finish(error);
        }
    }

    /// <summary>
    /// 走っている合成が終わるのを待つ（合成は途中で取り消せない＝契約 ⑶ 3-4）。
    /// 読めない回（子が居ない・まだ口が無い）は待たない。
    /// </summary>
    private async Task DrainAsync(int drainSeconds)
    {
        Tracker.SetPhase(ControlContract.PhaseDraining);

        // **先に「もう受けない」と伝える**＝待っている間に新しい合成が入り続けると、数が 0 にならず
        // 待ちが上限まで延びる。伝えた後の新しい合成は、子が待たせずに 503 で断る。
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await _host.QuiesceAsync(cts.Token).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // 伝えられなくても止める手は進める。
        }

        if (drainSeconds <= 0)
        {
            return;
        }

        var deadline = _clock() + TimeSpan.FromSeconds(drainSeconds);
        while (_clock() < deadline)
        {
            int? inFlight;
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                inFlight = await _host.InFlightAsync(cts.Token).ConfigureAwait(false);
            }
            catch (Exception)
            {
                inFlight = null;
            }

            if (inFlight is null or <= 0)
            {
                return;
            }

            await _delay(TimeSpan.FromMilliseconds(250), CancellationToken.None).ConfigureAwait(false);
        }
    }

    /// <summary>暖機が済むまで待つ（「使える」は暖機の後）。落ちたら待ちをやめる。</summary>
    private async Task WaitReadyAsync()
    {
        var deadline = _clock() + WarmupWait;
        while (_clock() < deadline)
        {
            if (_server.State is not ServerState.Warming)
            {
                return;
            }

            await _delay(TimeSpan.FromMilliseconds(500), CancellationToken.None).ConfigureAwait(false);
        }
    }

    // ---- 一覧 ---------------------------------------------------------------

    private async Task<IReadOnlyList<GpuEntry>> LoadGpusAsync(bool refresh, CancellationToken cancellationToken)
    {
        if (_gpusLoaded && !refresh)
        {
            return _gpus;
        }

        var gpus = await _host.ListGpusAsync(refresh || !_gpusLoaded, cancellationToken).ConfigureAwait(false);
        _gpus = gpus;
        _gpusScannedAt = _clock();
        _gpusLoaded = true;
        return gpus;
    }

    /// <summary>一覧の <c>current</c>／<c>selected</c> は control の写し（正は <see cref="Tracker"/>）。</summary>
    private IReadOnlyList<GpuEntry> Mark(IReadOnlyList<GpuEntry> gpus)
    {
        var current = Tracker.CurrentGpu;
        var selected = Tracker.SelectedGpu;
        return gpus.Select(g => g with { Current = g.Id == current, Selected = g.Id == selected }).ToList();
    }

    /// <summary>
    /// 選んである GPU は<b>設定の 1 か所が正</b>（利用者がランチャの画面で選んでも、口で頼まれても同じ所）。
    /// 読むたびに写す＝画面で選び直された回も、次の問い合わせから合う。
    /// 設定を適用した直後に画面へ配る回は、主窓が先に呼ぶ。
    /// </summary>
    public void SyncSelected()
    {
        var uuid = _selectedUuid();
        Tracker.SetSelected(string.IsNullOrWhiteSpace(uuid) ? null : GpuCatalog.IdForUuid(uuid));
    }

    private static ControlReply Busy(ControlOperation operation) =>
        ControlReply.Error(
            409,
            ControlContract.ErrorBusy,
            "別の頼み事が進んでいます。終わるまでお待ちください。",
            operation: operation);

    /// <summary>理由 1 行（<b>例外の文は載せない</b>＝絶対パスが混じりうる。型の名だけ）。</summary>
    private static string Describe(Exception ex) =>
        "頼まれた操作の途中で失敗しました（" + ex.GetType().Name + "）。";
}
