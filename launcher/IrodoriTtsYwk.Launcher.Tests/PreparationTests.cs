using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using IrodoriTtsYwk.Launcher.Contracts;
using IrodoriTtsYwk.Launcher.Services.Control;
using IrodoriTtsYwk.Launcher.Services.Ledger;
using IrodoriTtsYwk.Launcher.Services.Models;
using IrodoriTtsYwk.Launcher.ViewModels;
using Xunit;

namespace IrodoriTtsYwk.Launcher.Tests;

/// <summary>準備の段階（<c>docs/design/preparation-status.md</c>）の、数え役と持ち主の単体。</summary>
public sealed class PreparationTests : IDisposable
{
    private readonly string _root = TestArchives.NewTempDir("preparation");
    private readonly TestHttpServer _http = new();
    private DateTimeOffset _now = new(2026, 12, 29, 12, 0, 0, TimeSpan.Zero);

    public void Dispose()
    {
        _http.Dispose();
        TestArchives.Remove(_root);
    }

    private PreparationTracker NewTracker() => new(() => _now);

    private TransferMeter NewMeter(params (string File, long Size)[] files)
    {
        var meter = new TransferMeter(() => _now);
        meter.Expect(files.Select(static f => new DownloadRequest("u", null, f.File, null, f.Size, f.File)));
        return meter;
    }

    private void Pass(double seconds) => _now += TimeSpan.FromSeconds(seconds);

    private static DownloadProgress P(string file, DownloadPhase phase, long bytes, long? total = null) =>
        new(file, phase, bytes, total, 0, null, 1, null) { FileKey = file };

    // ---- 持ち主 -------------------------------------------------------------

    [Fact]
    public void 何も無ければidleで_欄は全部在る()
    {
        var shot = NewTracker().Snapshot();
        Assert.False(shot.Active);
        Assert.Equal("idle", shot.Stage);
        Assert.Equal("2026-12-29T12:00:00Z", shot.StageSince);
        Assert.Equal(0, shot.ProgressSeq);
        Assert.Null(shot.StartedAt);
        Assert.Null(shot.LastProgressAt);

        var json = JsonDocument.Parse(JsonSerializer.Serialize(shot, ControlContract.Json)).RootElement;
        Assert.Equal(
            ["active", "stage", "label", "started_at", "stage_since", "overall", "download", "items",
             "progress_seq", "last_progress_at", "stall_after_seconds", "failure", "needs_user"],
            json.EnumerateObject().Select(static p => p.Name));
        Assert.Equal(JsonValueKind.Null, json.GetProperty("failure").ValueKind);
    }

    [Theory]
    [InlineData("downloading_runtime", 90)]
    [InlineData("installing", 180)]
    [InlineData("downloading_model", 90)]
    [InlineData("checking_files", 60)]
    [InlineData("starting_server", 60)]
    public void 働く段階は止まったと見てよい秒を持つ(string stage, int seconds)
    {
        var tracker = NewTracker();
        tracker.BeginStage(stage);
        var shot = tracker.Snapshot();
        Assert.True(shot.Active);
        Assert.Equal(stage, shot.Stage);
        Assert.Equal(seconds, shot.StallAfterSeconds);
        Assert.NotEqual(UiStrings.PreparationIdle, shot.Label);
        Assert.Equal(stage.StartsWith("downloading_", StringComparison.Ordinal), shot.Download is not null);
        Assert.True(tracker.Blocks);
    }

    [Fact]
    public void v4の声のデータだけは_止まったと見る秒が長い()
    {
        var tracker = NewTracker();
        tracker.BeginStage(PreparationStages.DownloadingModel, stallSeconds: PreparationTracker.ModelV4StallSeconds);
        Assert.Equal(150, tracker.Snapshot().StallAfterSeconds);
        tracker.BeginStage(PreparationStages.CheckingFiles);
        Assert.Equal(60, tracker.Snapshot().StallAfterSeconds);
    }

    [Theory]
    [InlineData(ServerState.Starting, "starting_server", true, 60)]
    [InlineData(ServerState.Listening, "loading_model", true, 180)]
    [InlineData(ServerState.Warming, "preparing_voices", true, 120)]
    [InlineData(ServerState.Ready, "ready", false, null)]
    [InlineData(ServerState.Failed, "failed", true, null)]
    [InlineData(ServerState.Stopped, "idle", false, null)]
    public void 読み上げ側の段階は子の状態から導き_口の頼み事は断らない(
        ServerState state, string stage, bool active, int? stall)
    {
        var tracker = NewTracker();
        tracker.Observe(new PreparationServerView(state, ReasonCode: "load_failed"));
        var shot = tracker.Snapshot();
        Assert.Equal(stage, shot.Stage);
        Assert.Equal(active, shot.Active);
        Assert.Equal(stall, shot.StallAfterSeconds);
        Assert.Equal(state is ServerState.Failed ? "load_failed" : null, shot.Failure?.Code);
        Assert.Equal(state is ServerState.Failed ? "retry" : null, shot.NeedsUser?.Kind);
        Assert.False(tracker.Blocks);
    }

    [Fact]
    public void 載っていた個体が落ちた回は_準備の失敗ではない()
    {
        var tracker = NewTracker();
        tracker.Observe(new PreparationServerView(ServerState.Ready));
        tracker.Observe(new PreparationServerView(ServerState.Failed, Crashed: true, ReasonCode: "server_crashed"));
        Assert.Equal("idle", tracker.Snapshot().Stage);

        // その後の起こし直しで起こせなかった回は、準備の失敗（落ちた印が残っていても）。
        using (tracker.BeginStart())
        {
            Assert.Equal("starting_server", tracker.Snapshot().Stage);
            tracker.NoteStartFailure(new ControlPreparationFailure("gpu_not_found", @"だめ C:\Users\taro\x.bin", true), null);
        }

        var failed = tracker.Snapshot();
        Assert.Equal("failed", failed.Stage);
        Assert.Equal("gpu_not_found", failed.Failure!.Code);
        Assert.Equal("だめ <path>", failed.Failure.Message);

        // 起きれば消える。
        tracker.Observe(new PreparationServerView(ServerState.Starting));
        tracker.Observe(new PreparationServerView(ServerState.Ready));
        Assert.Equal("ready", tracker.Snapshot().Stage);
        Assert.Null(tracker.Snapshot().Failure);
    }

    [Fact]
    public void 利用者待ちの種類ごとの字()
    {
        foreach (var (needs, kind, label) in new[]
                 {
                     (PreparationNeeds.Consent, "consent", "次へ"),
                     (PreparationNeeds.ConfirmStart, "confirm_start", "準備を始める"),
                     (PreparationNeeds.ChooseOtherRuntime, "choose_other_runtime", null),
                     (PreparationNeeds.Retry(), "retry", "もう一度"),
                     (PreparationNeeds.OpenPreparation, "open_preparation", "はじめの準備をする"),
                     (PreparationNeeds.StartManually(false), "start_manually", "もう一度動かす"),
                     (PreparationNeeds.StartManually(true), "start_manually", "もう一度試す"),
                     (PreparationNeeds.WindowsPermission, "windows_permission", "はい"),
                     (PreparationNeeds.AnswerDialog, "answer_dialog", null),
                 })
        {
            var tracker = NewTracker();
            tracker.WaitForUser(needs);
            var shot = tracker.Snapshot();
            Assert.Equal("waiting_user", shot.Stage);
            Assert.True(shot.Active);
            Assert.Null(shot.StallAfterSeconds);
            Assert.Equal(kind, shot.NeedsUser!.Kind);
            Assert.Equal(label, shot.NeedsUser.ActionLabel);
            Assert.NotEmpty(shot.NeedsUser.Message);

            // 自動で起こさない設定は「準備の途中」ではない＝口の頼み事は今までどおり。
            Assert.Equal(kind != "start_manually", tracker.Blocks);
        }

        // 画面の釦の字と同じ 1 つから出している。
        Assert.Contains(UiStrings.WizardStartButton, PreparationNeeds.ConfirmStart.Message, StringComparison.Ordinal);
    }

    /// <summary>読み分けちゃん2 の窓にそのまま出る文＝どの窓の話かの主語と、1 行で読める長さ（設計書 §2-2）。</summary>
    [Fact]
    public void 口へ出す文はirodoriの話だと分かり_1行で読める()
    {
        var needs = new List<ControlNeedsUser>
        {
            PreparationNeeds.Consent, PreparationNeeds.ConfirmStart, PreparationNeeds.OpenPreparation,
            PreparationNeeds.WindowsPermission, PreparationNeeds.AnswerDialog, PreparationNeeds.ChooseOtherRuntime,
            PreparationNeeds.StartManually(false), PreparationNeeds.StartManually(true), PreparationNeeds.Retry(),
            PreparationNeeds.Retry(UiStrings.SettingsStartButton), PreparationNeeds.Retry(UiStrings.StatusRebuildButton),
        };
        string[] codes =
        [
            "download_failed", "disk_full", "hash_mismatch", "install_failed", "model_download_failed",
            "windows_parts_failed", "ledger_unreadable", "notices_missing", "start_failed", "unexpected",
            "load_failed", "port_in_use", "gpu_not_found", "知らない名",
        ];
        var messages = needs.Select(static n => n.Message)
            .Concat(codes.Select(static c => PreparationFailures.Of(c).Message))
            .Concat([
                UiStrings.PreparationFailedNotAcquired, UiStrings.PreparationFailedMissingExe,
                UiStrings.PreparationFailedCpu,
            ]);
        foreach (var message in messages)
        {
            Assert.StartsWith("irodori-TTS ", message, StringComparison.Ordinal);
            Assert.True(message.Length <= 45, message.Length + "＝" + message);
            Assert.EndsWith("。", message, StringComparison.Ordinal);
            Assert.DoesNotContain("この画面", message, StringComparison.Ordinal);
            Assert.DoesNotContain("下の", message, StringComparison.Ordinal);
        }

        // 押す物が在る回は、その字が文の中にも在る。
        Assert.All(needs.Where(static n => n.ActionLabel is not null && n.Kind != "consent"),
            static n => Assert.Contains(n.ActionLabel!, n.Message, StringComparison.Ordinal));
        Assert.All(codes, static c => Assert.Equal(
            c is not ("ledger_unreadable" or "notices_missing"), PreparationFailures.Of(c).Retryable));
    }

    [Fact]
    public void 段階の名は画面の1行と同じ字()
    {
        foreach (var (step, stage) in new[]
                 {
                     (FirstRunStep.Download, PreparationStages.DownloadingRuntime),
                     (FirstRunStep.Install, PreparationStages.Installing),
                     (FirstRunStep.Models, PreparationStages.DownloadingModel),
                     (FirstRunStep.Warmup, PreparationStages.CheckingFiles),
                 })
        {
            Assert.Equal(FirstRunViewModel.PhaseLine(step), PreparationStages.Label(stage) + "。");
        }
    }

    [Fact]
    public void 進んだ数は本当に進んだ時だけ増え_時計では増えない()
    {
        var tracker = NewTracker();
        var meter = NewMeter(("a", 100));
        tracker.BeginStage(PreparationStages.DownloadingModel, static f => f, meter, "声のデータ");
        var seq = tracker.Snapshot().ProgressSeq;
        Assert.Equal(1, seq);

        void Report(DownloadProgress p) => tracker.Transfer(meter, meter.Report(p));

        // つないだだけ・同じ数・時計は、進みではない。
        Report(P("a", DownloadPhase.Connecting, 0));
        Report(P("a", DownloadPhase.Downloading, 0));
        Pass(30);
        Report(P("a", DownloadPhase.Downloading, 0));
        Assert.Equal(seq, tracker.Snapshot().ProgressSeq);
        Assert.Equal("2026-12-29T12:00:00Z", tracker.Snapshot().LastProgressAt);

        Report(P("a", DownloadPhase.Downloading, 40));
        Assert.Equal(seq + 1, tracker.Snapshot().ProgressSeq);
        Assert.Equal("2026-12-29T12:00:30Z", tracker.Snapshot().LastProgressAt);
        Pass(300);
        Assert.Equal(seq + 1, tracker.Snapshot().ProgressSeq);

        // 件数・段階・利用者待ち・失敗。
        tracker.BeginStage(PreparationStages.Installing);
        tracker.SetItems(1, 3);
        tracker.SetItems(1, 3);
        tracker.SetItems(0, 3); // 遅れて着いた 1 通
        Assert.Equal(seq + 3, tracker.Snapshot().ProgressSeq);
        Assert.Equal(new ControlItems(1, 3), tracker.Snapshot().Items);
        using (tracker.Prompt(PreparationNeeds.WindowsPermission))
        {
            Assert.Equal(seq + 4, tracker.Snapshot().ProgressSeq);
            Assert.Equal("windows_permission", tracker.Snapshot().NeedsUser!.Kind);
        }

        Assert.Equal("installing", tracker.Snapshot().Stage);
        tracker.Fail(new ControlPreparationFailure("install_failed", "x", true), PreparationNeeds.Retry());
        Assert.Equal(seq + 6, tracker.Snapshot().ProgressSeq);

        // 止まった後に着いた 1 通は数えない。
        Report(P("a", DownloadPhase.Downloading, 90));
        tracker.SetItems(3, 3);
        Assert.Equal(seq + 6, tracker.Snapshot().ProgressSeq);
        Assert.Null(tracker.Snapshot().Download);
        Assert.Null(tracker.Snapshot().Items);
    }

    [Fact]
    public void 全体の進みは戻らず_始めからやり直した回だけ数え直す()
    {
        var tracker = NewTracker();
        tracker.WaitForUser(PreparationNeeds.ConfirmStart);
        Assert.Null(tracker.Snapshot().Overall);
        tracker.BeginRun();
        tracker.BeginStage(PreparationStages.Installing, static f => 0.5 + (0.1 * f));
        tracker.SetItems(2, 4);
        Assert.Equal(0.55, tracker.Snapshot().Overall);

        // 失敗 → もう一度（同じ準備の続き）。
        tracker.Fail(new ControlPreparationFailure("install_failed", "x", true), null);
        tracker.BeginStage(PreparationStages.DownloadingRuntime, static f => 0.5 * f);
        Assert.Equal(0.55, tracker.Snapshot().Overall);
        var began = tracker.Snapshot().StartedAt;

        // 戻って、〔準備を始める〕から＝新しい準備。
        Pass(60);
        tracker.WaitForUser(PreparationNeeds.ConfirmStart);
        Assert.Equal(began, tracker.Snapshot().StartedAt);
        tracker.BeginRun();
        tracker.BeginStage(PreparationStages.DownloadingRuntime, static f => 0.5 * f);
        Assert.Equal(0, tracker.Snapshot().Overall);
        Assert.Equal("2026-12-29T12:01:00Z", tracker.Snapshot().StartedAt);
    }

    [Fact]
    public void 途中で終わった準備の進みと始まりは_後のふだんの起動に残らない()
    {
        var tracker = NewTracker();
        tracker.WizardOpened();
        tracker.BeginRun();
        tracker.BeginStage(PreparationStages.StartingServer, static f => 0.9 + (0.1 * f));
        tracker.Fail(new ControlPreparationFailure("start_failed", "x", true), null);
        tracker.SetNeeded(PreparationNeeds.OpenPreparation);
        tracker.WizardClosed();
        Assert.Equal(0.9, tracker.Snapshot().Overall);

        Pass(60);
        using (tracker.BeginStart())
        {
            Assert.Null(tracker.Snapshot().Overall);
            Assert.Equal("2026-12-29T12:01:00Z", tracker.Snapshot().StartedAt);
            Pass(5);
            tracker.Observe(new PreparationServerView(ServerState.Listening));
            tracker.Observe(new PreparationServerView(ServerState.Ready));
        }

        Assert.Equal("ready", tracker.Snapshot().Stage);
        Assert.Null(tracker.Snapshot().Overall);
        Assert.Equal("2026-12-29T12:01:00Z", tracker.Snapshot().StartedAt);
    }

    [Fact]
    public void はじめの準備の中の起動は_進みを数え直さない()
    {
        var tracker = NewTracker();
        tracker.WizardOpened();
        tracker.BeginRun();
        tracker.BeginStage(PreparationStages.StartingServer, static f => 0.9 + (0.1 * f));
        Pass(10);
        using (tracker.BeginStart())
        {
            Assert.Equal(0.9, tracker.Snapshot().Overall);
            Assert.Equal("2026-12-29T12:00:00Z", tracker.Snapshot().StartedAt);
        }
    }

    [Fact]
    public void 窓を閉じてもまだ要れば_準備の窓を開く手を待つ()
    {
        var tracker = NewTracker();
        tracker.SetNeeded(PreparationNeeds.OpenPreparation);
        Assert.Equal("open_preparation", tracker.Snapshot().NeedsUser!.Kind); // 窓を 1 度も出していなくても

        tracker.WizardOpened();
        tracker.BeginStage(PreparationStages.DownloadingModel);
        tracker.Cancel(PreparationNeeds.Retry());
        Assert.Equal("cancelled", tracker.Snapshot().Stage);
        Assert.True(tracker.Snapshot().Active);

        tracker.WizardClosed();
        Assert.Equal("waiting_user", tracker.Snapshot().Stage);
        Assert.Equal("open_preparation", tracker.Snapshot().NeedsUser!.Kind);
        Assert.False(tracker.Blocks); // 言い分は残るが、口の頼み事は今までどおり受ける

        // 読み上げ側が動いていれば、そちらが勝つ（使える物を「止まっている」と見せない）。
        tracker.Observe(new PreparationServerView(ServerState.Ready));
        Assert.Equal("ready", tracker.Snapshot().Stage);
        Assert.False(tracker.Blocks);
        tracker.Observe(new PreparationServerView(ServerState.Stopped));
        tracker.SetNeeded(null);
        Assert.Equal("idle", tracker.Snapshot().Stage);
    }

    /// <summary>口の頼み事を断るのは、準備の窓が開いている間と、仕事が走っている間だけ。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void 止まった準備が口の頼み事を断るのは_窓が開いている間だけ(bool cancelled)
    {
        void Stop(PreparationTracker t)
        {
            if (cancelled)
            {
                t.Cancel(PreparationNeeds.Retry());
            }
            else
            {
                t.Fail(PreparationFailures.Of("download_failed"), PreparationNeeds.Retry());
            }
        }

        var stage = cancelled ? "cancelled" : "failed";

        // 窓の外の仕事（入れ直し）＝走っている間は断り、止まれば断らない。言い分は残る。
        var outside = NewTracker();
        outside.BeginStage(PreparationStages.DownloadingRuntime);
        Assert.True(outside.Blocks);
        Stop(outside);
        outside.EndWork();
        Assert.False(outside.Blocks);
        Assert.Equal(stage, outside.Snapshot().Stage);
        Assert.True(outside.Snapshot().Active);
        Assert.Equal(!cancelled, outside.Snapshot().Failure is not null);
        Assert.Equal("retry", outside.Snapshot().NeedsUser!.Kind);

        // 準備の窓の中＝閉じるまで断る。
        var wizard = NewTracker();
        wizard.SetNeeded(PreparationNeeds.OpenPreparation);
        wizard.WizardOpened();
        wizard.BeginStage(PreparationStages.DownloadingRuntime);
        Stop(wizard);
        Assert.Equal(stage, wizard.Snapshot().Stage);
        Assert.True(wizard.Blocks);
        wizard.WizardClosed();
        Assert.False(wizard.Blocks);
        Assert.Equal("open_preparation", wizard.Snapshot().NeedsUser!.Kind);
    }

    // ---- 数え役 -------------------------------------------------------------

    [Fact]
    public void 並んだ2檔を1本に足し_取り直しでも戻らない()
    {
        var meter = NewMeter(("a", 1000), ("b", 3000), ("c", 500));
        Assert.Equal(new TransferReading(0, 4500, null, null), meter.Read());

        var last = 0L;
        void Step(bool moved, DownloadProgress p, long done)
        {
            Assert.Equal(moved, meter.Report(p));
            Assert.Equal(done, meter.Read().DoneBytes);
            Assert.True(meter.Read().DoneBytes >= last);
            last = meter.Read().DoneBytes;
        }

        // c は前に落としてあった檔＝検めは 0 で来て、在ったと分かれば全部。
        Step(false, P("c", DownloadPhase.Verifying, 0), 0);
        Step(true, P("c", DownloadPhase.CacheHit, 500, 500), 500);
        Assert.Null(meter.Read().BytesPerSecond); // 落としてはいない

        Step(false, P("a", DownloadPhase.Connecting, 0, 1000), 500);
        Step(false, P("a", DownloadPhase.Downloading, 0, 1000), 500);
        Step(false, P("b", DownloadPhase.Connecting, 600, 3000), 1100); // 途中の檔の続きから
        Step(false, P("b", DownloadPhase.Downloading, 600, 3000), 1100);
        Pass(1);
        Step(true, P("a", DownloadPhase.Downloading, 900, 1000), 2000);
        Pass(1);
        Step(true, P("b", DownloadPhase.Downloading, 1600, 3000), 3000);

        // 速さ＝落ちてきた 1,900 だけ（続きの 600 と、在った 500 は数えない）／2 秒。
        Assert.Equal(950, meter.Read().BytesPerSecond);
        Assert.Equal((int)Math.Ceiling(1500 / 950.0), meter.Read().EtaSeconds);

        // a が合わず 0 から＝合計は据え置き・落ちてくる間は「進んだ」。
        Step(true, P("a", DownloadPhase.Verifying, 1000, 1000), 3100);
        Step(false, P("a", DownloadPhase.Connecting, 0, 1000), 3100);
        Step(false, P("a", DownloadPhase.Downloading, 0, 1000), 3100);
        Pass(1);
        Step(true, P("a", DownloadPhase.Downloading, 700, 1000), 3100);
        Step(true, P("a", DownloadPhase.Verifying, 1000, 1000), 3100);
        Step(false, P("a", DownloadPhase.Committing, 1000, 1000), 3100);
        Step(true, P("a", DownloadPhase.Done, 1000, 1000), 3100);
        Step(false, P("b", DownloadPhase.Failed, 0, 3000), 3100);
        Step(true, P("b", DownloadPhase.Connecting, 1650, 3000), 3150); // 報せの来なかった終わりの 50
        Step(false, P("b", DownloadPhase.Downloading, 1650, 3000), 3150);
        Pass(1);
        Step(true, P("b", DownloadPhase.Done, 3000, 3000), 4500);
        Assert.Equal(1.0, meter.Read().Fraction);
        Assert.Equal(0, meter.Read().EtaSeconds);
    }

    [Fact]
    public void 止まれば速さは0で残りは言わず_長さの分からない檔が在れば分母も言わない()
    {
        var meter = NewMeter(("a", 100_000));
        meter.Report(P("a", DownloadPhase.Downloading, 0));
        Pass(1);
        meter.Report(P("a", DownloadPhase.Downloading, 10_000));
        Assert.Equal(10_000, meter.Read().BytesPerSecond);
        Assert.Equal(9, meter.Read().EtaSeconds);
        Pass(20);
        Assert.Equal(0, meter.Read().BytesPerSecond);
        Assert.Null(meter.Read().EtaSeconds);

        // 動き出せば、止まっていた間で薄めない。
        meter.Report(P("a", DownloadPhase.Downloading, 60_000));
        Assert.Equal(10_000, meter.Read().BytesPerSecond);

        meter.Report(P("x", DownloadPhase.Downloading, 5));
        Assert.Null(meter.Read().TotalBytes);
        Assert.Null(meter.Read().Fraction);
        Assert.Null(meter.Read().EtaSeconds);
    }

    [Fact]
    public async Task 本物の取り手で_1檔が壊れて取り直しになっても合計は戻らない()
    {
        var good = TestHttpServer.Payload(200_000, 1);
        var other = TestHttpServer.Payload(300_000, 2);
        var cached = TestHttpServer.Payload(50_000, 3);
        _http.MapBadThenGood("a.bin", TestHttpServer.Payload(200_000, 9), good, badAttempts: 1);
        _http.MapTruncatedThenWhole("b.bin", other, cut: 120_000, truncatedAttempts: 1);
        await File.WriteAllBytesAsync(Path.Combine(_root, "c.bin"), cached);
        DownloadRequest Request(string file, byte[] body) => new(
            _http.Url(file), null, Path.Combine(_root, file), TestArchives.Sha256Of(body), body.Length, file);
        DownloadRequest[] requests = [Request("a.bin", good), Request("b.bin", other), Request("c.bin", cached)];

        var tracker = new PreparationTracker();
        var meter = new TransferMeter();
        meter.Expect(requests);
        tracker.BeginStage(PreparationStages.DownloadingRuntime, static f => f, meter, "x");
        var seen = new List<ControlPreparation>();
        using var downloader = new HttpDownloader { ProgressInterval = TimeSpan.Zero };
        var results = await downloader.DownloadAllAsync(
            requests,
            new SyncProgress<DownloadProgress>(p =>
            {
                lock (seen)
                {
                    tracker.Transfer(meter, meter.Report(p));
                    seen.Add(tracker.Snapshot());
                }
            }),
            CancellationToken.None);

        Assert.All(results, static r => Assert.True(r.Ok, r.FailureReason));
        Assert.Equal(2, _http.Hits("a.bin"));
        Assert.All(seen, static s => Assert.Equal(550_000, s.Download!.TotalBytes));
        Assert.All(seen.Zip(seen.Skip(1)), static pair =>
        {
            Assert.True(pair.Second.Download!.DoneBytes >= pair.First.Download!.DoneBytes);
            Assert.True(pair.Second.Overall >= pair.First.Overall);
            Assert.True(pair.Second.ProgressSeq >= pair.First.ProgressSeq);
        });
        Assert.Equal(550_000, seen[^1].Download!.DoneBytes);
    }

    [Fact]
    public void v4の台本の報せから全体のバイトを組む()
    {
        var bytes = new ModelFetchBytes();
        ModelFetchEvent E(string line) => ModelFetchEvent.Parse(line)!;
        bytes.Observe(E("""{"event":"plan","total_files":3,"total_bytes":1000}"""));
        Assert.Equal((0L, (long?)1000), (bytes.Done, bytes.Total));

        // キャッシュに在った檔は progress を 1 通も出さない。
        bytes.Observe(E("""{"event":"file_done","path":"a","bytes":300}"""));
        Assert.Equal(300, bytes.Done);
        bytes.Observe(E("""{"event":"progress","path":"b","downloaded":100,"overall_downloaded":400,"overall_bytes":1000}"""));
        Assert.Equal(400, bytes.Done);
        bytes.Observe(E("""{"event":"file_done","path":"b","bytes":600}"""));
        bytes.Observe(E("""{"event":"progress","path":"c","overall_downloaded":901,"overall_bytes":1000}"""));
        Assert.Equal(901, bytes.Done);
    }

    // ---- 失敗の種類 ----------------------------------------------------------

    [Fact]
    public async Task 取れなかった訳を分ける()
    {
        using var downloader = new HttpDownloader();
        var body = TestHttpServer.Payload(1_000, 1);
        DownloadRequest Request(string file, long size) => new(
            _http.Url(file), null, Path.Combine(_root, file), TestArchives.Sha256Of(body), size, file, MaxAttempts: 2);

        _http.MapStatus("500", System.Net.HttpStatusCode.InternalServerError);
        _http.MapBytes("bad", TestHttpServer.Payload(1_000, 2));
        _http.MapBytes("short", TestHttpServer.Payload(900, 1));
        _http.MapTruncatedThenWhole("cut", body, cut: 10, truncatedAttempts: 99);
        _http.MapBytes("ok", body);

        async Task<DownloadFailureKind> Kind(string file) =>
            (await downloader.DownloadAsync(Request(file, 1_000), null, CancellationToken.None)).Failure;

        Assert.Equal(DownloadFailureKind.Network, await Kind("500"));
        Assert.Equal(DownloadFailureKind.HashMismatch, await Kind("bad"));
        Assert.Equal(DownloadFailureKind.HashMismatch, await Kind("short"));
        Assert.Equal(DownloadFailureKind.Network, await Kind("cut"));
        Assert.Equal(DownloadFailureKind.None, await Kind("ok"));

        Assert.True(HttpDownloader.IsDiskFull(new IOException("x", unchecked((int)0x80070070))));
        Assert.True(HttpDownloader.IsDiskFull(new IOException("x", unchecked((int)0x80070027))));
        Assert.False(HttpDownloader.IsDiskFull(new IOException("x")));

        Assert.Equal("disk_full", PreparationFailures.For(DownloadFailureKind.DiskFull, "download_failed"));
        Assert.Equal("hash_mismatch", PreparationFailures.For(DownloadFailureKind.HashMismatch, "download_failed"));
        Assert.Equal("download_failed", PreparationFailures.For(DownloadFailureKind.Network, "download_failed"));
        Assert.Contains("空き", FirstRunViewModel.DownloadFailureLine(DownloadFailureKind.DiskFull, "cu130"), StringComparison.Ordinal);
        Assert.DoesNotContain("ネット", FirstRunViewModel.DownloadFailureLine(DownloadFailureKind.HashMismatch, "cu130"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0, DownloadFailureKind.None)]
    [InlineData(2, DownloadFailureKind.HashMismatch)]
    [InlineData(3, DownloadFailureKind.Network)]
    [InlineData(4, DownloadFailureKind.Ledger)]
    [InlineData(-1, DownloadFailureKind.Network)]
    public void v4の取り手の終了コードを訳に読む(int exitCode, DownloadFailureKind kind) =>
        Assert.Equal(kind, new ModelFetchResult(exitCode == 0, exitCode, 0, 0, [], string.Empty).Failure);

    // ---- 試し用の絞り ---------------------------------------------------------

    [Theory]
    [InlineData("1000", 1000L)]
    [InlineData(" 1000 ", 1000L)]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("0", null)]
    [InlineData("-5", null)]
    [InlineData("1.5", null)]
    [InlineData("1MB", null)]
    public void 絞りの値は正の整数だけ(string? value, long? expected) =>
        Assert.Equal(expected, HttpDownloader.ParseMaxBytesPerSecond(value));

    [Fact]
    public async Task 絞りは並べて落とす2檔の合計に効き_無ければ効かない()
    {
        var body = TestHttpServer.Payload(100_000, 1);
        _http.MapBytes("a", body);
        _http.MapBytes("b", body);
        DownloadRequest[] Requests(string dir) =>
        [
            .. new[] { "a", "b" }.Select(f => new DownloadRequest(
                _http.Url(f), null, Path.Combine(_root, dir, f), TestArchives.Sha256Of(body), body.Length, f)),
        ];

        // 無通信の期限より長く掛かっても、自分で待った分では打ち切らない。
        using var slow = new HttpDownloader { MaxBytesPerSecond = 200_000, IdleTimeout = TimeSpan.FromMilliseconds(400) };
        var watch = Stopwatch.StartNew();
        Assert.All(await slow.DownloadAllAsync(Requests("slow"), null, CancellationToken.None), static r => Assert.True(r.Ok, r.FailureReason));
        Assert.InRange(watch.Elapsed.TotalSeconds, 0.95, 10);

        using var free = new HttpDownloader();
        Assert.Null(free.MaxBytesPerSecond);
        watch.Restart();
        Assert.All(await free.DownloadAllAsync(Requests("free"), null, CancellationToken.None), static r => Assert.True(r.Ok, r.FailureReason));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(0.9), watch.Elapsed.ToString());
    }

    // ---- Windows の確認の窓 ----------------------------------------------------

    [Fact]
    public async Task Windowsの確認は出す直前から済むまで()
    {
        var body = new byte[] { 1, 2, 3 };
        _http.MapBytes("vc.exe", body);
        var ledger = new VcRedistLedger
        {
            Items =
            [
                new LedgerItem
                {
                    Kind = LedgerItemKinds.Installer, Name = "vc", Url = _http.Url("vc.exe"),
                    Sha256 = TestArchives.Sha256Of(body), Size = 3, SilentArgs = ["/quiet"],
                },
            ],
        };
        var calls = new List<string>();
        using var downloader = new HttpDownloader();
        VcRedistInstaller New(bool present) => new(downloader, (_, _, _) =>
        {
            calls.Add("run");
            return Task.FromResult(VcRedistInstaller.ExitUserCancelled);
        })
        {
            StateProbe = () => new MsvcpState(present, "14.44", null),
            ElevationPrompt = showing => calls.Add(showing ? "ask" : "answered"),
        };

        Assert.True((await New(present: true).EnsureAsync(ledger, _root, null, CancellationToken.None)).Ok);
        Assert.Empty(calls); // 在る機体では、窓も出ないので待ちにもしない

        Assert.False((await New(present: false).EnsureAsync(ledger, _root, null, CancellationToken.None)).Ok);
        Assert.Equal(["ask", "run", "answered"], calls);
    }

    // ---- 設定 ---------------------------------------------------------------

    [Fact]
    public void 自動で続ける設定は既定で入_切は写しと下書きを通って残る()
    {
        Assert.True(new LauncherSettings().AutoContinuePreparation);
        var off = new LauncherSettings { AutoContinuePreparation = false };
        Assert.False(off.Clone().AutoContinuePreparation);
        var live = new LauncherSettings();
        SettingsViewModel.CopyInto(off.Clone(), live);
        Assert.False(live.AutoContinuePreparation);

        var path = Path.Combine(_root, "settings.json");
        var store = new JsonSettingsStore(path);
        store.Save(off);
        Assert.False(store.Load().AutoContinuePreparation);
        Assert.Contains("\"autoContinuePreparation\": false", File.ReadAllText(path), StringComparison.Ordinal);

        // v2.2.0 までの設定（この欄が無い）でも入。
        File.WriteAllText(path, "{\"firstRunCompleted\": true}");
        Assert.True(store.Load().AutoContinuePreparation);
    }
}
