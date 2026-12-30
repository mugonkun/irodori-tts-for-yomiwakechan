using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using IrodoriTtsYwk.Launcher.Contracts;
using IrodoriTtsYwk.Launcher.Services.Control;
using IrodoriTtsYwk.Launcher.Services.Gpu;
using IrodoriTtsYwk.Launcher.Services.Ledger;
using IrodoriTtsYwk.Launcher.Services.Server;
using IrodoriTtsYwk.Launcher.ViewModels;
using Xunit;

namespace IrodoriTtsYwk.Launcher.Tests;

/// <summary>
/// 準備の段階（<c>preparation</c>）を、<b>本物のはじめの準備・本物の取り手と組み立て</b>で通しながら、
/// 口が読むのと同じ写しを別の糸から覗く。偽物は子のプロセスだけ・通信は手元のサーバだけ。
/// </summary>
public sealed partial class CpuFastModelTests
{
    private const string Wheel = "h11-0.16.0-py3-none-any.whl";

    /// <summary>口の糸の代わり＝写しを続けて取り、変わった所だけを残す。</summary>
    private sealed class Watcher : IAsyncDisposable
    {
        private readonly ControlCoordinator _control;
        private readonly CancellationTokenSource _stop = new();
        private readonly List<ControlSnapshot> _seen = [];
        private readonly Task _loop;

        public Watcher(ControlCoordinator control)
        {
            _control = control;
            Look();
            _loop = Task.Run(() =>
            {
                while (!_stop.IsCancellationRequested)
                {
                    Look();
                    Thread.Sleep(1);
                }
            });
        }

        private void Look()
        {
            var shot = _control.Snapshot();
            lock (_seen)
            {
                if (_seen.Count == 0 || _seen[^1].Preparation != shot.Preparation)
                {
                    _seen.Add(shot);
                }
            }
        }

        public async Task<IReadOnlyList<ControlPreparation>> StopAsync()
        {
            await _stop.CancelAsync();
            await _loop;
            Look();
            return [.. _seen.Select(static s => s.Preparation)];
        }

        public IReadOnlyList<ControlSnapshot> Snapshots => _seen;

        public async ValueTask DisposeAsync()
        {
            await _stop.CancelAsync();
            await _loop;
            _stop.Dispose();
        }
    }

    /// <summary>状態を順に動かす子（プロセスは起こさない）。</summary>
    private sealed class SteppingServer : IServerProcess
    {
        public string? FailWith { get; set; }

        public int Starts { get; private set; }

        public ServerState State { get; private set; } = ServerState.Stopped;

        public int? ProcessId => State is ServerState.Stopped or ServerState.Failed ? null : 4321;

        public int? ExitCode => null;

        public string? FailureReason { get; private set; }

        public ServerLogEvent? Banner => null;

        public Uri? BaseAddress => null;

        public StatusResponse? LatestStatus { get; private set; }

        public IReadOnlyList<Services.Gpu.OsGpuMemoryRow> LatestOsGpuMemory => [];

        public event EventHandler<ServerStateChangedEventArgs>? StateChanged;

        public event EventHandler<StatusResponse>? StatusSampled;

#pragma warning disable CS0067 // 偽物なので誰も上げない
        public event EventHandler<ServerLogLineEventArgs>? LogLine;
#pragma warning restore CS0067

        public void Move(ServerState next, string? reason = null)
        {
            var before = State;
            FailureReason = reason;
            State = next;
            StateChanged?.Invoke(this, new ServerStateChangedEventArgs(before, next, reason));
        }

        public void Voices(int done, int total)
        {
            LatestStatus = JsonSerializer.Deserialize<StatusResponse>(
                "{\"precompute\":{\"state\":\"running\",\"done\":" + done + ",\"total\":" + total + "}}",
                JsonSettingsStore.JsonOptions);
            StatusSampled?.Invoke(this, LatestStatus!);
        }

        public async Task<ServerStartResult> StartAsync(ServerStartRequest request, CancellationToken cancellationToken)
        {
            // 本物と同じ＝起きている個体が在れば、状態を動かさずに断る。
            if (ProcessId is not null)
            {
                return new ServerStartResult(
                    false, State, ProcessId, null, TimeSpan.Zero, "サーバは既に起きています（停止してから起こしてください）。");
            }

            Starts++;
            Move(ServerState.Starting);
            await Task.Delay(30, cancellationToken);
            Move(ServerState.Listening);
            await Task.Delay(30, cancellationToken);
            if (FailWith is { } reason)
            {
                Move(ServerState.Failed, reason);
                return new ServerStartResult(false, State, null, null, TimeSpan.Zero, reason);
            }

            Voices(0, 2);
            Move(ServerState.Warming);
            await Task.Delay(30, cancellationToken);
            return new ServerStartResult(true, State, ProcessId, null, TimeSpan.Zero, null);
        }

        public void ReportPreflightFailure(string reason) => Move(ServerState.Failed, reason);

        public Task StopAsync(CancellationToken cancellationToken)
        {
            Move(ServerState.Stopped);
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    /// <summary>口の頼み事を受けた後の仕事＝起こす・止めるは本物の画面の手へ渡す（ほかは、この試験では呼ばれない）。</summary>
    private sealed class ModelHost(MainViewModel main) : IControlHost
    {
        public bool RunsOnCpuFast => false;

        public Task<bool> StartServerAsync(CancellationToken cancellationToken) =>
            main.StartServerAsync(cancellationToken);

        public Task StopServerAsync() => main.StopServerAsync();

        public Task<IReadOnlyList<GpuEntry>> ListGpusAsync(bool refresh, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task ApplySelectionAsync(GpuEntry gpu) => throw new NotSupportedException();

        public Task ApplyCpuFastAsync() => throw new NotSupportedException();

        public Task QuiesceAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<int?> InFlightAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    /// <summary>画面の糸の代わり（窓は出さない）。</summary>
    private sealed class UiThread : IDisposable
    {
        private readonly Thread _thread;

        public UiThread()
        {
            using var up = new ManualResetEventSlim();
            System.Windows.Threading.Dispatcher? dispatcher = null;
            _thread = new Thread(() =>
            {
                dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
                up.Set();
                System.Windows.Threading.Dispatcher.Run();
            }) { IsBackground = true };
            _thread.SetApartmentState(ApartmentState.STA);
            _thread.Start();
            up.Wait();
            Dispatcher = dispatcher!;
        }

        public System.Windows.Threading.Dispatcher Dispatcher { get; }

        public void Dispose()
        {
            Dispatcher.InvokeShutdown();
            _thread.Join();
        }
    }

    /// <summary>本物の組み立てを、覗ける速さにする。</summary>
    private sealed class PacedInstaller : IRuntimeInstaller
    {
        public Task<InstallResult> InstallAsync(
            InstallRequest request, IProgress<InstallProgress>? progress, CancellationToken cancellationToken) =>
            new WheelInstaller().InstallAsync(
                request,
                new SyncProgress<InstallProgress>(p =>
                {
                    progress?.Report(p);
                    Thread.Sleep(20);
                }),
                cancellationToken);
    }

    private (MainViewModel Main, ControlCoordinator Control, SteppingServer Server) NewPrepared(
        LauncherSettings settings, long? bytesPerSecond = null)
    {
        var server = new SteppingServer();
        AppServices.Server = server;
        AppServices.GpuEnumerator = null;
        AppServices.Downloader = new HttpDownloader
        {
            ProgressInterval = TimeSpan.FromMilliseconds(20),
            MaxBytesPerSecond = bytesPerSecond,
        };
        AppServices.RuntimeInstaller = new PacedInstaller();
        var main = new MainViewModel(
            _paths, settings, new JsonSettingsStore(_paths.SettingsPath), new CorrectionThreeTree.SilentPlayer());
        var control = new ControlCoordinator(
            new ModelHost(main), server, new ControlStateTracker(), "v9.9.9", preparation: main.Preparation);
        main.PublishLaunchDecision();
        return (main, control, server);
    }

    private FirstRunViewModel OpenWizard(
        MainViewModel main, bool openedForAcquisition = true, int readMilliseconds = 1)
    {
        var wizard = main.CreateFirstRun(openedForAcquisition);
        wizard.SettleTime = TimeSpan.Zero; // 待つのを見る試験だけが戻す
        wizard.WarmupReader = (path, _) =>
        {
            Thread.Sleep(readMilliseconds);
            return new FileInfo(path).Length;
        };
        return wizard;
    }

    /// <summary>続けて同じ物を 1 つに畳んだ段階の並び（利用者待ちは種類つき）。</summary>
    private static string[] Stages(IEnumerable<ControlPreparation> seen)
    {
        var stages = new List<string>();
        foreach (var shot in seen)
        {
            var name = shot.NeedsUser is { } needs && shot.Stage == "waiting_user"
                ? shot.Stage + ":" + needs.Kind
                : shot.Stage;
            if (stages.Count == 0 || stages[^1] != name)
            {
                stages.Add(name);
            }
        }

        return [.. stages];
    }

    private static void AssertNeverGoesBack(IReadOnlyList<ControlPreparation> seen)
    {
        foreach (var (before, after) in seen.Zip(seen.Skip(1)))
        {
            Assert.True(after.ProgressSeq >= before.ProgressSeq, before + " → " + after);
            Assert.True(
                (after.Stage == before.Stage && after.NeedsUser == before.NeedsUser)
                || after.ProgressSeq > before.ProgressSeq);
            if (before.Overall is double from && after.Stage != "idle")
            {
                Assert.True(after.Overall >= from, before + " → " + after);
            }

            if (after.Stage == before.Stage && before.Download is { } a && after.Download is { } b)
            {
                Assert.True(b.DoneBytes >= a.DoneBytes, before + " → " + after);
            }

            Assert.Equal(after.Stage == "failed", after.Failure is not null);
            Assert.True(after.Stage != "waiting_user" || after.NeedsUser is not null);
        }
    }

    /// <summary>報告に写すために、実際の JSON を手元に残す（<c>build/out</c>＝配布に入らない）。</summary>
    private static void Keep(string name, IEnumerable<ControlPreparation> shots)
    {
        if (Environment.GetEnvironmentVariable("YWK_KEEP_PREPARATION_SHOTS") is { Length: > 0 } dir)
        {
            File.WriteAllLines(
                Path.Combine(dir, name + ".jsonl"),
                shots.Select(static s => JsonSerializer.Serialize(s, ControlContract.Json)));
        }
    }

    [Fact]
    public async Task 通し_まったく新しい機体のはじめの準備が段階ごとに口から見える()
    {
        MakeWizardTree(modelBytes: 700_000, padding: 200_000);
        var (main, control, server) = NewPrepared(new LauncherSettings { Variant = Fast, Port = 18197 }, 500_000);

        // 窓を作る前から（読み分けちゃん2 の最初の 1 回の問い合わせ）、同意待ちが見える。
        Assert.Equal("consent", control.Snapshot().Preparation.NeedsUser!.Kind);
        await using var watcher = new Watcher(control);
        var wizard = OpenWizard(main, readMilliseconds: 250); // 件数の報せは 0.5 秒ごと
        wizard.Accepted = true;
        wizard.SettleTime = TimeSpan.FromMilliseconds(100);

        // 速さは 5 秒見てから言う＝数え役の時計だけを 8 倍で進める。
        var began = DateTimeOffset.UtcNow;
        wizard.TransferClock = () => began + ((DateTimeOffset.UtcNow - began) * 8);
        await wizard.NextAsync();
        await Task.Delay(50);
        Assert.Equal("ywk_preparing", Assert.IsType<ControlErrorResponse>(control.Wake().Body).Error.Code);

        var seq = control.Snapshot().Preparation.ProgressSeq;
        await wizard.NextAsync();
        Assert.True(wizard.Step is FirstRunStep.Done, wizard.Step + "：" + wizard.Message);

        // 最後の頁が開いていても、利用者待ちにはしない（もう合成できる）＝口の頼み事も受ける。
        Assert.Equal("preparing_voices", control.Snapshot().Preparation.Stage);
        Assert.False(main.Preparation.Blocks);
        server.Voices(1, 2);
        await Task.Delay(50);
        server.Move(ServerState.Ready);
        main.ReapplySettings();
        main.WizardClosed(wizard);

        var seen = await watcher.StopAsync();
        Keep("happy", seen);
        // 押した直後の「確かめている」は一瞬＝覗けない回も在るので、並びからは外して見る。
        var stages = Stages(seen).ToList();
        if (stages[2] == "checking_files")
        {
            stages.RemoveAt(2);
        }

        Assert.Equal(
            ["waiting_user:consent", "waiting_user:confirm_start", "downloading_runtime", "installing",
             "downloading_model", "checking_files", "starting_server", "loading_model", "preparing_voices", "ready"],
            stages);
        AssertNeverGoesBack(seen);
        Assert.True(seen[^1].ProgressSeq > seq + 10);
        Assert.Equal(1, seen[^1].Overall);
        Assert.Single(seen.Select(static s => s.StartedAt).Distinct());

        // 状態の 8 値は動かさない＝準備の間は stopped のまま。
        Assert.All(
            watcher.Snapshots.Where(static s => s.Preparation.Stage is "downloading_runtime" or "downloading_model"),
            static s => Assert.Equal("stopped", s.State));

        // バイト＝一式は 2 檔の合計・声のデータは 1 檔の長さ。途中の姿が見えている。
        var wheel = new FileInfo(Path.Combine(_paths.DownloadCacheDir, Wheel)).Length;
        var embed = new FileInfo(Path.Combine(_paths.DownloadCacheDir, "python-embed.zip")).Length;
        var runtime = seen.Where(static s => s.Stage == "downloading_runtime").ToArray();
        Assert.Equal("「CPU（高速）」用の部品", runtime[^1].Download!.Label);
        Assert.Equal("「CPU（高速）」用の部品をダウンロードしています", runtime[^1].Label);
        Assert.Equal(wheel + embed, runtime[^1].Download!.TotalBytes);
        Assert.Contains(runtime, s => s.Download!.DoneBytes > embed && s.Download.DoneBytes < wheel);
        var model = seen.Where(static s => s.Stage == "downloading_model").ToArray();
        Assert.Equal("声のデータ", model[^1].Download!.Label);
        Assert.Equal(700_000, model[^1].Download!.TotalBytes);
        Assert.Equal(700_000, model[^1].Download!.DoneBytes);
        Assert.Contains(model, static s => s.Download is { BytesPerSecond: > 0, EtaSeconds: > 0 });

        // 件数の段階。
        Assert.Contains(seen, static s => s is { Stage: "checking_files", Items: { Done: > 0, Total: > 1 } });
        Assert.Contains(seen, static s => s is { Stage: "preparing_voices", Items: { Done: 1, Total: 2 } });
        Assert.Contains(seen, static s => s is { Stage: "installing", Items: { Done: 1, Total: 1 } });
        Assert.Equal(
            ["部品", "ファイル", "声"],
            seen.Where(static s => s.Items is not null).Select(static s => s.Items!.Label).Distinct());

        // 落とした後の確認は、いつもの名。
        Assert.Equal("新しいファイルを確認しています", seen.Last(static s => s.Stage == "checking_files").Label);

        // 落とし終えた数が見えてから、次の段階へ移る。
        Assert.Equal(runtime[^1].Download!.TotalBytes, runtime[^1].Download!.DoneBytes);
    }

    [Theory]
    [InlineData("500", "download_failed")]
    [InlineData("truncated", "download_failed")]
    [InlineData("other", "hash_mismatch")]
    public async Task 通し_一式を落とせない回は失敗の名を添えて止まり_もう一度で続く(string how, string code)
    {
        MakeWizardTree(padding: 20_000);
        var body = await File.ReadAllBytesAsync(Path.Combine(_root, "zips", "w.whl"));
        switch (how)
        {
            case "500":
                _http.MapStatus(Wheel, System.Net.HttpStatusCode.InternalServerError);
                break;
            case "truncated":
                _http.MapTruncatedThenWhole(Wheel, body, cut: 100, truncatedAttempts: int.MaxValue);
                break;
            default:
                _http.MapBytes(Wheel, TestHttpServer.Payload(body.Length, 7));
                break;
        }

        var (main, control, _) = NewPrepared(new LauncherSettings { Variant = Fast, Port = 18197 });
        await using var watcher = new Watcher(control);
        var wizard = OpenWizard(main);
        wizard.Accepted = true;
        await wizard.NextAsync();
        await wizard.NextAsync();

        var failed = control.Snapshot().Preparation;
        Assert.Equal("failed", failed.Stage);
        Assert.True(failed.Active);
        Assert.Equal(code, failed.Failure!.Code);
        Assert.True(failed.Failure.Retryable);
        Assert.Equal(PreparationFailures.Of(code).Message, failed.Failure.Message); // 画面の長い文は渡さない
        Assert.Equal(("retry", "もう一度"), (failed.NeedsUser!.Kind, failed.NeedsUser.ActionLabel));
        Assert.DoesNotContain("h11", failed.Failure.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("HTTP", failed.Failure.Message, StringComparison.Ordinal);
        Assert.Equal("stopped", control.Snapshot().State);

        await Task.Delay(50); // 覗く側が「止まった」を見てから
        _http.MapBytes(Wheel, body);
        await wizard.NextAsync();
        Assert.True(wizard.Step is FirstRunStep.Done, wizard.Step + "：" + wizard.Message);
        var seen = await watcher.StopAsync();
        Keep("failed-" + how, seen);
        AssertNeverGoesBack(seen);
        Assert.Contains("failed", Stages(seen));
    }

    [Fact]
    public async Task 声のデータと組み立ての失敗にも名が付く()
    {
        MakeWizardTree();
        _http.MapStatus(RouteV5, System.Net.HttpStatusCode.NotFound);
        var (main, control, _) = NewPrepared(new LauncherSettings { Variant = Fast, Port = 18197 });
        var wizard = OpenWizard(main);
        wizard.Accepted = true;
        await wizard.NextAsync();

        AppServices.RuntimeInstaller = new BrokenInstaller();
        await wizard.NextAsync();
        Assert.Equal("install_failed", control.Snapshot().Preparation.Failure!.Code);

        AppServices.RuntimeInstaller = new WheelInstaller();
        await wizard.NextAsync();
        Assert.Equal(FirstRunStep.Models, wizard.Step);
        Assert.Equal("model_download_failed", control.Snapshot().Preparation.Failure!.Code);
        Assert.Equal(UiStrings.PreparationFailedModels, control.Snapshot().Preparation.Failure!.Message);

        _http.MapBytes(RouteV5, TestHttpServer.Payload(150_000, 9));
        await wizard.NextAsync();
        Assert.Equal("hash_mismatch", control.Snapshot().Preparation.Failure!.Code);

        File.WriteAllText(_paths.LedgerPath("models-v5"), "{}");
        await wizard.NextAsync();
        Assert.Equal("ledger_unreadable", control.Snapshot().Preparation.Failure!.Code);
        Assert.False(control.Snapshot().Preparation.Failure!.Retryable);
        Assert.Null(control.Snapshot().Preparation.NeedsUser);
    }

    private sealed class BrokenInstaller : IRuntimeInstaller
    {
        public Task<InstallResult> InstallAsync(
            InstallRequest request, IProgress<InstallProgress>? progress, CancellationToken cancellationToken) =>
            Task.FromResult(new InstallResult(false, 0, 0, 0, [], null, @"C:\secret\x"));
    }

    [Fact]
    public async Task 起こせなかった回は名と短い文を添え_もう一度で通る()
    {
        MakeWizardTree();
        var (main, control, server) = NewPrepared(new LauncherSettings { Variant = Fast, Port = 18197 });
        server.FailWith = "モデルの読込に失敗＝RuntimeError: out of memory";
        server.StateChanged += (_, e) => main.ApplyServerState(e.Current, e.Reason); // 主窓の代わり
        var wizard = OpenWizard(main);
        wizard.Accepted = true;
        await wizard.NextAsync();
        await wizard.NextAsync();

        Assert.Equal(FirstRunStep.Start, wizard.Step);
        var shot = control.Snapshot();
        Assert.Equal("failed", shot.State);
        Assert.Equal("load_failed", shot.Preparation.Failure!.Code);
        Assert.Equal(UiStrings.PreparationFailedLoad, shot.Preparation.Failure.Message);
        Assert.DoesNotContain("RuntimeError", shot.Preparation.Failure.Message, StringComparison.Ordinal);

        server.FailWith = null;
        await wizard.NextAsync();
        Assert.Equal(FirstRunStep.Done, wizard.Step);
        Assert.Equal(2, server.Starts);
        Assert.Equal("preparing_voices", control.Snapshot().Preparation.Stage);
    }

    [Fact]
    public async Task 中断と窓を閉じた後()
    {
        MakeWizardTree(modelBytes: 2_000_000);
        var (main, control, _) = NewPrepared(new LauncherSettings { Variant = Fast, Port = 18197 }, 400_000);
        var wizard = OpenWizard(main);
        wizard.Accepted = true;
        await wizard.NextAsync();
        var running = wizard.NextAsync();
        for (var i = 0; i < 500 && control.Snapshot().Preparation.Download?.DoneBytes is not > 200_000; i++)
        {
            await Task.Delay(10);
        }

        wizard.CancelRunning();
        await running;
        var cancelled = control.Snapshot().Preparation;
        Assert.Equal("cancelled", cancelled.Stage);
        Assert.Null(cancelled.Failure);
        Assert.Equal("retry", cancelled.NeedsUser!.Kind);
        Assert.Null(cancelled.StallAfterSeconds);

        // 主窓が ShowDialog の後にする 2 手。
        main.ReapplySettings();
        main.WizardClosed(wizard);
        var closed = control.Snapshot().Preparation;
        Assert.Equal(("waiting_user", "open_preparation"), (closed.Stage, closed.NeedsUser!.Kind));
        Assert.Equal("はじめの準備をする", closed.NeedsUser.ActionLabel);

        // 閉じた後に、残っていた仕事が何を言っても書き換わらない。
        wizard.CancelRunning();
        Assert.Equal(closed, control.Snapshot().Preparation);
    }

    [Fact]
    public async Task 走らせたまま閉じた窓は_次の段へ進まない()
    {
        MakeWizardTree();
        var (main, control, server) = NewPrepared(new LauncherSettings { Variant = Fast, Port = 18197 });
        var wizard = OpenWizard(main);
        wizard.Accepted = true;
        await wizard.NextAsync();
        wizard.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(FirstRunViewModel.Step) && wizard.Step is FirstRunStep.Models)
            {
                main.WizardClosed(wizard);
            }
        };
        await wizard.NextAsync();
        Assert.Equal(0, server.Starts);
        Assert.Equal("open_preparation", control.Snapshot().Preparation.NeedsUser!.Kind);
    }

    [Fact]
    public void お知らせが読めない回は_やり直しでは直らない失敗()
    {
        MakeWizardTree();
        File.Delete(_paths.FirstRunNoticesPath);
        var (main, control, _) = NewPrepared(new LauncherSettings { Variant = Fast });
        OpenWizard(main);
        var shot = control.Snapshot().Preparation;
        Assert.Equal("notices_missing", shot.Failure!.Code);
        Assert.False(shot.Failure.Retryable);
        Assert.Equal(UiStrings.PreparationFailedNotices, shot.Failure.Message);
    }

    [Fact]
    public void ドライバの古い動かし方を選んである間は_ほかの動かし方を待つ()
    {
        MakeWizardTree();
        foreach (var name in new[] { "runtime-cu130", "runtime-cu126" })
        {
            File.WriteAllText(_paths.LedgerPath(name), "{}");
        }

        var settings = new LauncherSettings { Variant = "cu130" };
        settings.AcceptedNoticesSha256 = TestArchives.Sha256Of(File.ReadAllBytes(_paths.FirstRunNoticesPath)).ToUpperInvariant();
        var (main, control, _) = NewPrepared(settings);
        Assert.Equal("confirm_start", control.Snapshot().Preparation.NeedsUser!.Kind); // 同意済み

        var wizard = OpenWizard(main);
        wizard.Preselect(null, "474.11");
        var blocked = control.Snapshot().Preparation.NeedsUser!;
        Assert.Equal("choose_other_runtime", blocked.Kind);
        Assert.Contains("ドライバが古い", blocked.Message, StringComparison.Ordinal);
        Assert.Null(blocked.ActionLabel);

        wizard.Variant = Fast;
        Assert.Equal("confirm_start", control.Snapshot().Preparation.NeedsUser!.Kind);
    }

    [Fact]
    public async Task v4の声のデータのバイトは口と画面に届き_部品の確かめの箱も見える()
    {
        MakeWizardTree();
        var (main, control, _) = NewPrepared(new LauncherSettings { Variant = "cpu", Port = 18197 });
        var wizard = OpenWizard(main);
        Assert.Equal("cpu", wizard.Variant);
        ControlPreparation? asked = null;
        wizard.VcRedistRunner = static (_, _, _) => Task.FromResult<VcRedistResult?>(
            new VcRedistResult(false, VcRedistAction.Unknown, null, "判らない", false));
        wizard.AskVcRedist = _ =>
        {
            asked = control.Snapshot().Preparation;
            return false;
        };

        ControlPreparation? during = null;
        var now = DateTimeOffset.UtcNow;
        wizard.TransferClock = () => now;
        wizard.ModelFetcher = async (progress, token) =>
        {
            progress.Report(new ModelFetchProgress("plan") { DoneBytes = 0, TotalBytes = 3_500 });
            foreach (var done in new[] { 500, 1_000, 1_400 })
            {
                now += TimeSpan.FromSeconds(2);
                progress.Report(new ModelFetchProgress("1") { DoneBytes = done, TotalBytes = 3_500 });
            }

            during = control.Snapshot().Preparation;
            for (var i = 0; i < 100 && !wizard.ProgressDetailText.Contains("/s", StringComparison.Ordinal); i++)
            {
                await Task.Delay(10, token);
            }

            return new ModelFetchOutcome(false, DownloadFailureKind.HashMismatch);
        };
        wizard.Accepted = true;
        await wizard.NextAsync();
        await wizard.NextAsync();

        Assert.Equal("answer_dialog", asked!.NeedsUser!.Kind);
        Assert.Equal(150, during!.StallAfterSeconds);
        Assert.Equal((1_400L, (long?)3_500), (during.Download!.DoneBytes, during.Download.TotalBytes));
        Assert.True(during.Download.BytesPerSecond > 0);
        Assert.Equal(0.7, during.Overall); // .60 ＋ .25 × 0.4

        Assert.Contains("残り", wizard.ProgressDetailText, StringComparison.Ordinal);
        Assert.Equal(0.7, wizard.ProgressFraction, 3);
        Assert.Contains("まもなく", wizard.ProgressText, StringComparison.Ordinal);
        Assert.Equal("hash_mismatch", control.Snapshot().Preparation.Failure!.Code);
    }

    // ---- 開いた時の決まり・自動で続ける -------------------------------------------

    /// <summary>1 度通した機体（一式も声のデータも在る）。</summary>
    private async Task<LauncherSettings> PreparedOnceAsync(bool auto)
    {
        var settings = new LauncherSettings
        {
            Variant = Fast, Port = 18197, AutoContinuePreparation = auto,
        };
        var (main, _, _) = NewPrepared(settings);
        var wizard = OpenWizard(main);

        // まったく新しい機体では、設定が入でも自動では始めない（同意も〔準備を始める〕も利用者の手）。
        Assert.False(await wizard.TryAutoContinueAsync());
        wizard.Accepted = true;
        await wizard.NextAsync();
        Assert.False(await wizard.TryAutoContinueAsync());
        Assert.Equal(FirstRunStep.Variant, wizard.Step);
        await wizard.NextAsync();
        Assert.Equal(FirstRunStep.Done, wizard.Step);
        return settings;
    }

    [Fact]
    public async Task 開いた時の決まりは_窓を出す前から見える()
    {
        MakeWizardTree();
        var settings = await PreparedOnceAsync(auto: false);

        var (_, ready, _) = NewPrepared(settings);
        Assert.Equal("starting_server", ready.Snapshot().Preparation.Stage);

        settings.AutoStartServer = false;
        var (main, manual, server) = NewPrepared(settings);
        var shot = manual.Snapshot().Preparation;
        Assert.Equal("start_manually", shot.NeedsUser!.Kind);
        Assert.Equal("ywk_stopped_by_user", Assert.IsType<ControlErrorResponse>(manual.Wake().Body).Error.Code);
        Assert.Equal(200, manual.Sleep(0).Status);

        // 画面で起こせば、待ちは消える。止めた後は「何も無い」。
        Assert.True(await main.StartServerAsync());
        Assert.Equal("preparing_voices", manual.Snapshot().Preparation.Stage);
        server.Move(ServerState.Ready);
        Assert.False(manual.Snapshot().Preparation.Active);
        await main.StopServerAsync();
        Assert.Equal("idle", manual.Snapshot().Preparation.Stage);

        // 声のデータだけ無い＝同意済みなので、〔準備を始める〕待ちから（自動で始める設定が切の回）。
        File.Delete(_paths.CpuFastModelPath);
        var (again, missing, _) = NewPrepared(settings);
        Assert.Equal("confirm_start", missing.Snapshot().Preparation.NeedsUser!.Kind);

        // 窓を出さずに起こして断られた回＝帯の〔はじめの準備をする〕を案内する。
        Assert.False(await again.StartServerAsync());
        var refused = missing.Snapshot().Preparation;
        Assert.Equal("failed", refused.Stage);
        Assert.Equal("open_preparation", refused.NeedsUser!.Kind);
        Assert.DoesNotContain(AppPaths.CpuFastModelFileName, refused.Failure!.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task 足りない物の取り直しは_設定が入の回だけ押さずに始まる(bool auto)
    {
        MakeWizardTree();
        var settings = await PreparedOnceAsync(auto);
        File.Delete(_paths.CpuFastModelPath);
        var (main, control, _) = NewPrepared(settings);
        Assert.True(main.NeedsAcquisition);
        await using var watcher = new Watcher(control);
        var wizard = OpenWizard(main);
        await wizard.RefreshDriverAsync();
        var closeSignals = 0;
        wizard.Completed += (_, _) => closeSignals++;

        Assert.Equal(auto, await wizard.TryAutoContinueAsync());
        Assert.Equal(auto ? FirstRunStep.Done : FirstRunStep.Variant, wizard.Step);
        Assert.Equal(auto, File.Exists(_paths.CpuFastModelPath));

        // 押さずに始めて通った回は、窓を閉じる合図も押さずに出る（1 回だけ）。
        Assert.Equal(auto ? 1 : 0, closeSignals);
        var seen = await watcher.StopAsync();
        Assert.Equal(auto, Stages(seen).Contains("downloading_model"));

        // 一式は在る＝落とす段階も組み立ての段階も名乗らない。
        Assert.DoesNotContain("downloading_runtime", Stages(seen));
        Assert.DoesNotContain("installing", Stages(seen));

        // 押さずに始まる回は、「押してください」を 1 度も言わない。
        if (!auto)
        {
            Assert.Equal(["waiting_user:confirm_start"], Stages(seen));
            return;
        }

        AssertNeverGoesBack(seen);
        Assert.All(seen, static s => Assert.Null(s.NeedsUser));
        Assert.Equal(("checking_files", "必要な物を確かめています"), (seen[0].Stage, seen[0].Label));
        Assert.True(seen[0].Active);

        // 棒は、この回にする仕事だけ＝0 の近くから始まる。
        Assert.True(seen.First(static s => s.Overall is not null).Overall < 0.05);
        Assert.Equal(1, seen[^1].Overall);
        Assert.Equal(string.Empty, wizard.Message);
    }

    /// <summary>グラフィックスを見終える前の画面＝「確かめています」だけ。量も、押せる釦も、選びも出さない。</summary>
    private static void AssertOnlyChecking(FirstRunViewModel wizard)
    {
        Assert.Equal(FirstRunStep.Variant, wizard.Step);
        Assert.Equal("このパソコンに合う動かし方を確かめています…", wizard.DecisionLine);
        Assert.True(wizard.DecisionVisible);
        Assert.False(wizard.FirstGpuVisible);
        Assert.False(wizard.PlanVisible);
        Assert.Empty(wizard.PlanText);
        Assert.False(wizard.HasAdvanced);
        Assert.False(wizard.NextCommand.CanExecute(null));
    }

    /// <summary>同意済みで、一式の無い RTX 用（押されるのを待つ回）。</summary>
    private FirstRunViewModel OpenAcceptedCuda()
    {
        MakeWizardTree();
        File.WriteAllText(_paths.LedgerPath("runtime-cu130"), "{}");
        var settings = new LauncherSettings { Variant = "cu130", VariantChosenByUser = false };
        settings.AcceptedNoticesSha256 = TestArchives.Sha256Of(File.ReadAllBytes(_paths.FirstRunNoticesPath));
        var wizard = OpenWizard(NewPrepared(settings).Main);
        wizard.GpuEntriesAsync = null;
        return wizard;
    }

    [Theory]
    [InlineData("ok")]
    [InlineData("unreadable")]
    [InlineData("throws")]
    [InlineData("cancelled")]
    [InlineData("none")]
    public async Task グラフィックスを見終えるまでは確かめていますとだけ言い_見終えたら今までの画面になる(string how)
    {
        var wizard = OpenAcceptedCuda();
        var probe = new TaskCompletionSource<DriverProbe>();
        wizard.DriverProbeAsync = how == "none" ? null : _ => probe.Task;
        var raised = new List<string?>();
        wizard.BeginChecking();
        AssertOnlyChecking(wizard);
        wizard.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        var deciding = wizard.CheckAndDecideAsync();
        if (how != "none")
        {
            AssertOnlyChecking(wizard);
            Assert.False(deciding.IsCompleted);
        }

        switch (how)
        {
            case "ok":
                probe.SetResult(new DriverProbe("616.92", 1, Probed: true, GpuName: "NVIDIA GeForce RTX 3090"));
                break;
            case "unreadable":
                probe.SetResult(new DriverProbe(null, 0, Probed: true, FailureReason: "読めません。"));
                break;
            case "throws":
                probe.SetException(new InvalidOperationException("落ちた"));
                break;
            case "cancelled":
                probe.SetCanceled();
                break;
        }

        await deciding;
        Assert.Equal(FirstRunStep.Variant, wizard.Step);
        Assert.Equal("cu130", wizard.Variant);
        if (how == "ok")
        {
            Assert.Contains("RTX 3090", wizard.DecisionLine, StringComparison.Ordinal);
            Assert.DoesNotContain("確かめ", wizard.DecisionLine, StringComparison.Ordinal);
        }
        else
        {
            Assert.Equal(FirstRunViewModel.UnknownDecisionLine("cu130"), wizard.DecisionLine);
        }

        Assert.Equal(FirstRunViewModel.PlanLineFor("cu130"), wizard.PlanText);
        Assert.True(wizard.PlanVisible);
        Assert.True(wizard.HasAdvanced);
        Assert.True(wizard.NextCommand.CanExecute(null));
        foreach (var name in new[]
                 {
                     nameof(wizard.DecisionLine), nameof(wizard.PlanText), nameof(wizard.PlanVisible),
                     nameof(wizard.HasAdvanced), nameof(wizard.DecisionVisible), nameof(wizard.FirstGpuVisible),
                 })
        {
            Assert.Contains(name, raised);
        }
    }

    [Fact]
    public async Task 返ってこない検分でも_上限を過ぎれば押せる()
    {
        var wizard = OpenAcceptedCuda();
        var probe = new TaskCompletionSource<DriverProbe>();
        wizard.DriverProbeAsync = _ => probe.Task;
        wizard.CheckingLimit = TimeSpan.FromMilliseconds(50);
        wizard.BeginChecking();
        var deciding = wizard.CheckAndDecideAsync();
        for (var i = 0; i < 500 && !wizard.NextCommand.CanExecute(null); i++)
        {
            await Task.Delay(10);
        }

        Assert.False(deciding.IsCompleted);
        Assert.True(wizard.NextCommand.CanExecute(null));
        Assert.Equal(FirstRunViewModel.UnknownDecisionLine("cu130"), wizard.DecisionLine);

        // 遅れて届いた答えは、今までどおり画面に入る。
        probe.SetResult(new DriverProbe("616.92", 1, Probed: true, GpuName: "NVIDIA GeForce RTX 3090"));
        await deciding;
        Assert.Contains("RTX 3090", wizard.DecisionLine, StringComparison.Ordinal);
    }

    [Fact]
    public async Task まったく新しい機体_同意は見終える前から押せて_量は決まってから言う()
    {
        MakeWizardTree();
        var wizard = OpenWizard(NewPrepared(new LauncherSettings { Variant = Fast }).Main);
        var probe = new TaskCompletionSource<DriverProbe>();
        wizard.DriverProbeAsync = _ => probe.Task;
        wizard.GpuEntriesAsync = null;
        wizard.BeginChecking();
        var deciding = wizard.CheckAndDecideAsync();
        Assert.Equal(FirstRunStep.Notices, wizard.Step);
        Assert.DoesNotContain("GB", wizard.NoticesSummaryText, StringComparison.Ordinal);
        Assert.Contains("これからこのパソコンへダウンロードします。\n", wizard.NoticesSummaryText, StringComparison.Ordinal);
        Assert.False(wizard.NextCommand.CanExecute(null));
        wizard.Accepted = true;
        Assert.True(wizard.NextCommand.CanExecute(null));

        // 見終える前に次の画面へ進んでも、そこで待つ。
        await wizard.NextCommand.ExecuteAsync();
        AssertOnlyChecking(wizard);

        probe.SetResult(new DriverProbe(null, 0, Probed: true));
        await deciding;
        Assert.Equal(FirstRunStep.Variant, wizard.Step);
        Assert.Equal(FirstRunViewModel.NoticesSummaryFor(wizard.Variant), wizard.NoticesSummaryText);
        Assert.Contains("GB", wizard.PlanText, StringComparison.Ordinal);
        Assert.True(wizard.NextCommand.CanExecute(null));
    }

    [Fact]
    public async Task 押さずに始まる回は_量も押せる釦も1度も見せずに始まる()
    {
        MakeWizardTree();
        var settings = await PreparedOnceAsync(auto: true);
        File.Delete(_paths.CpuFastModelPath);
        var (main, control, _) = NewPrepared(settings);
        var wizard = OpenWizard(main);
        var probe = new TaskCompletionSource<DriverProbe>();
        wizard.DriverProbeAsync = _ => probe.Task;
        wizard.GpuEntriesAsync = null;
        wizard.BeginChecking();
        var wrong = new List<string>();
        void Look()
        {
            if (wizard.Step is FirstRunStep.Variant
                && (wizard.NextCommand.CanExecute(null) || wizard.PlanVisible || wizard.HasAdvanced
                    || wizard.DecisionLine != UiStrings.WizardCheckingRuntime))
            {
                wrong.Add(wizard.DecisionLine);
            }
        }

        wizard.PropertyChanged += (_, _) => Look();
        wizard.NextCommand.CanExecuteChanged += (_, _) => Look();
        var deciding = wizard.CheckAndDecideAsync();
        AssertOnlyChecking(wizard);
        Assert.Equal("checking_files", control.Snapshot().Preparation.Stage);

        probe.SetResult(new DriverProbe("616.92", 1, Probed: true));
        await deciding;
        Assert.True(wizard.Step is FirstRunStep.Done, wizard.Step + "：" + wizard.Message);
        Assert.True(File.Exists(_paths.CpuFastModelPath));
        Assert.Empty(wrong);
        Assert.True(wizard.HasAdvanced);
    }

    /// <summary>
    /// 窓の側の約束を原文で見る（窓はアイコンを「動いている exe」の中から探すので、試験の中では作れない）＝
    /// 束縛する前に「確かめています」を立て、開いたら必ず決めに行く。量に続く 3 行は、決まるまで出さない。
    /// </summary>
    [Fact]
    public void 窓は束縛する前から確かめていますで_開いたら決めに行く()
    {
        var views = Path.Combine(AppContext.BaseDirectory, "Views");
        var code = File.ReadAllText(Path.Combine(views, "FirstRunWizard.xaml.cs"));
        var begin = code.IndexOf("model.BeginChecking();", StringComparison.Ordinal);
        Assert.InRange(begin, 0, code.IndexOf("DataContext = model;", StringComparison.Ordinal));
        Assert.Contains("_ = _model.CheckAndDecideAsync();", code, StringComparison.Ordinal);
        Assert.Equal(
            3, File.ReadAllText(Path.Combine(views, "FirstRunWizard.xaml")).Split("{Binding PlanVisible,").Length - 1);
    }

    [Fact]
    public async Task 声のデータだけを落とす間_画面の2行は食い違わない()
    {
        MakeWizardTree();
        var settings = await PreparedOnceAsync(auto: true);
        File.Delete(_paths.CpuFastModelPath);
        var wizard = OpenWizard(NewPrepared(settings).Main);
        var fetch = wizard.ModelFetcher!;
        (string Phase, string Message)? during = null;
        wizard.ModelFetcher = (progress, token) =>
        {
            during = (wizard.PhaseText, wizard.Message);
            return fetch(progress, token);
        };
        Assert.True(await wizard.TryAutoContinueAsync());
        Assert.StartsWith("声のデータをダウンロードしています", during!.Value.Phase, StringComparison.Ordinal);
        Assert.Equal("必要な部品は揃っています。声のデータだけをダウンロードします。", during.Value.Message);

        // どちらも揃っている回のやり直し＝どちらの行も「ダウンロード」と言わず、段階も名乗らない。
        var (main, control, _) = NewPrepared(settings);
        await using var watcher = new Watcher(control);
        var again = OpenWizard(main, openedForAcquisition: false);
        fetch = again.ModelFetcher!;
        during = null;
        again.ModelFetcher = (progress, token) =>
        {
            during = (again.PhaseText, again.Message);
            return fetch(progress, token);
        };
        await again.NextAsync();
        Assert.Equal(FirstRunStep.Done, again.Step);
        Assert.StartsWith("声のデータを確かめています", during!.Value.Phase, StringComparison.Ordinal);
        Assert.Equal("必要な部品は揃っています。", during.Value.Message);
        var seen = await watcher.StopAsync();
        Assert.DoesNotContain("downloading_model", Stages(seen));
        AssertNeverGoesBack(seen);
    }

    [Fact]
    public async Task 揃っているはずの声のデータが壊れていれば_落とし直しの段階を名乗る()
    {
        var body = MakeWizardTree();
        var settings = await PreparedOnceAsync(auto: false);
        await File.WriteAllBytesAsync(_paths.CpuFastModelPath, TestHttpServer.Payload(body.Length, 77)); // 長さは同じ
        var (main, control, _) = NewPrepared(settings);
        await using var watcher = new Watcher(control);
        var wizard = OpenWizard(main, openedForAcquisition: false);
        wizard.SettleTime = TimeSpan.FromMilliseconds(100);
        await wizard.NextAsync();
        Assert.Equal(FirstRunStep.Done, wizard.Step);
        var model = (await watcher.StopAsync()).Where(static s => s.Stage == "downloading_model").ToArray();
        Assert.Equal(body.Length, model[^1].Download!.TotalBytes);
        Assert.Equal(body.Length, model[^1].Download!.DoneBytes);
        Assert.Equal(body, await File.ReadAllBytesAsync(_paths.CpuFastModelPath));
    }

    [Fact]
    public async Task 最後の檔がまとめて書かれても_落とし終えた数が見えてから次へ移る()
    {
        MakeWizardTree();
        var (main, control, _) = NewPrepared(new LauncherSettings { Variant = "cpu", Port = 18197 });
        Assert.Equal(FirstRunViewModel.DefaultSettleTime, main.CreateFirstRun().SettleTime); // 本番は待つ
        await using var watcher = new Watcher(control);
        var wizard = OpenWizard(main);
        wizard.SettleTime = TimeSpan.FromMilliseconds(300);
        wizard.VcRedistRunner = static (_, _, _) => Task.FromResult<VcRedistResult?>(null);
        wizard.ModelFetcher = static (progress, _) =>
        {
            progress.Report(new ModelFetchProgress("1") { DoneBytes = 0, TotalBytes = 3_500 });
            progress.Report(new ModelFetchProgress("1") { DoneBytes = 3_071, TotalBytes = 3_500 });
            return Task.FromResult<ModelFetchOutcome>(true); // 残りの 429 は 1 度も報せずに終わる
        };
        wizard.Accepted = true;
        await wizard.NextAsync();
        await wizard.NextAsync();
        var seen = await watcher.StopAsync();
        var model = seen.Where(static s => s.Stage == "downloading_model").ToArray();
        Assert.Equal((3_500L, (long?)3_500), (model[^1].Download!.DoneBytes, model[^1].Download!.TotalBytes));
        Assert.Equal(0, model[^1].Download!.EtaSeconds);
    }

    [Fact]
    public async Task 自動で続けるのは_同じ文面と同じ動かし方で足りない物が在る回だけ()
    {
        MakeWizardTree();
        var settings = await PreparedOnceAsync(auto: true);

        // 揃っている。
        Assert.False(await OpenWizard(NewPrepared(settings).Main).TryAutoContinueAsync());
        File.Delete(_paths.CpuFastModelPath);

        // 〔はじめの準備をやり直す〕。
        Assert.False(await OpenWizard(NewPrepared(settings).Main, openedForAcquisition: false).TryAutoContinueAsync());

        // 動かし方が前と違う（勧めで替わった・窓で替えた）。
        var other = OpenWizard(NewPrepared(settings).Main);
        other.Preselect("cpu");
        Assert.Equal("cpu", other.Variant);
        Assert.False(await other.TryAutoContinueAsync());

        // 文面が新しくなった。
        await File.WriteAllTextAsync(_paths.FirstRunNoticesPath, "新しい通知の本文");
        var consent = OpenWizard(NewPrepared(settings).Main);
        Assert.False(await consent.TryAutoContinueAsync());
        Assert.Equal(FirstRunStep.Notices, consent.Step);
        Assert.False(File.Exists(_paths.CpuFastModelPath));
    }

    [Fact]
    public async Task 一式が入った後に途切れたはじめの準備は_次に開くと押さずに続く()
    {
        var body = MakeWizardTree();
        _http.MapStatus(RouteV5, System.Net.HttpStatusCode.NotFound);
        var settings = new LauncherSettings { Variant = Fast, Port = 18197 };
        var (main, _, _) = NewPrepared(settings);
        var wizard = OpenWizard(main);
        wizard.Accepted = true;
        await wizard.NextAsync();
        await wizard.NextAsync();
        Assert.Equal(FirstRunStep.Models, wizard.Step);
        main.WizardClosed(wizard);
        Assert.False(settings.FirstRunCompleted);

        _http.MapBytes(RouteV5, body);
        var next = OpenWizard(NewPrepared(settings).Main);
        await next.RefreshDriverAsync();
        Assert.True(await next.TryAutoContinueAsync());
        Assert.True(next.Step is FirstRunStep.Done, next.Step + "：" + next.Message);
    }

    [Theory]
    [InlineData("runtime")]
    [InlineData("broken")]
    [InlineData("both")]
    public async Task 一式が揃っていない回は_押されるまで落とし始めない(string missing)
    {
        MakeWizardTree();
        var settings = await PreparedOnceAsync(auto: true);
        var runtime = _paths.ResolveRuntimeDir(Fast)!;
        if (missing == "broken")
        {
            Directory.Delete(Path.Combine(runtime, "site-packages"), recursive: true); // 組みかけ
        }
        else
        {
            Directory.Delete(runtime, recursive: true);
        }

        if (missing != "runtime")
        {
            File.Delete(_paths.CpuFastModelPath);
        }

        var (main, control, _) = NewPrepared(settings);
        var wizard = OpenWizard(main);
        Assert.False(await wizard.TryAutoContinueAsync());
        Assert.Equal(FirstRunStep.Variant, wizard.Step);
        Assert.Equal("confirm_start", control.Snapshot().Preparation.NeedsUser!.Kind);
    }

    [Fact]
    public async Task 使えている間にはじめの準備をやり直しても_止めて起こし直して通る()
    {
        MakeWizardTree();
        var settings = await PreparedOnceAsync(auto: false);
        var (main, control, server) = NewPrepared(settings);
        Assert.True(await main.StartServerAsync());
        server.Move(ServerState.Ready);

        var wizard = OpenWizard(main, openedForAcquisition: false);
        await wizard.NextAsync();
        Assert.True(wizard.Step is FirstRunStep.Done, wizard.Step + "：" + wizard.Message);
        Assert.Equal(2, server.Starts);
        var shot = control.Snapshot().Preparation;
        Assert.Equal("preparing_voices", shot.Stage);
        Assert.Null(shot.Failure);
    }

    [Fact]
    public async Task 起動だけ落ちて閉じた準備は_後で起きれば_もう要るとは言わない()
    {
        MakeWizardTree();
        var settings = new LauncherSettings { Variant = Fast, Port = 18197 };
        var (main, control, server) = NewPrepared(settings);
        server.FailWith = "モデルの読込に失敗＝RuntimeError: out of memory";
        var wizard = OpenWizard(main);
        wizard.Accepted = true;
        await wizard.NextAsync();
        await wizard.NextAsync();
        Assert.Equal(FirstRunStep.Start, wizard.Step);
        main.ReapplySettings();
        main.WizardClosed(wizard);
        Assert.False(settings.FirstRunCompleted);
        Assert.Equal("open_preparation", control.Snapshot().Preparation.NeedsUser!.Kind);

        server.FailWith = null;
        Assert.True(await main.StartServerAsync());
        server.Move(ServerState.Ready);
        control.Tracker.NoteLocalSleep();
        server.Move(ServerState.Stopped);
        Assert.Equal("idle", control.Snapshot().Preparation.Stage);

        // 休止中に設定を「適用」しても、同じ動かし方で起きた事は変わらない。
        main.ReapplySettings();
        Assert.Equal("idle", control.Snapshot().Preparation.Stage);
        Assert.False(main.Preparation.Blocks);

        // 物が無くなった回は、また要る。
        File.Delete(_paths.CpuFastModelPath);
        main.ReapplySettings();
        Assert.Equal("open_preparation", control.Snapshot().Preparation.NeedsUser!.Kind);
    }

    [Fact]
    public async Task 押しても直らない起動の失敗は_利用者待ちにしない()
    {
        MakeWizardTree();
        var settings = await PreparedOnceAsync(auto: false);
        File.Delete(_paths.CpuFastExePath);
        var (main, control, server) = NewPrepared(settings);
        server.StateChanged += (_, e) => main.ApplyServerState(e.Current, e.Reason);
        Assert.False(await main.StartServerAsync());

        var shot = control.Snapshot().Preparation;
        Assert.Equal("failed", shot.Stage);
        Assert.False(shot.Failure!.Retryable);
        Assert.Equal(UiStrings.PreparationFailedMissingExe, shot.Failure.Message);
        Assert.Null(shot.NeedsUser);
    }

    // ---- 窓の外の仕事（入れ直し） --------------------------------------------------

    [Fact]
    public async Task 入れ直しも段階が見え_落とせなければ名を添えて止まる()
    {
        MakeWizardTree();
        var settings = await PreparedOnceAsync(auto: false);
        var (main, control, _) = NewPrepared(settings);
        Assert.True(await main.StartServerAsync());

        var next = TestHttpServer.Payload(150_000, 8);
        WriteV5Ledger(next);
        _http.MapStatus(RouteV5, System.Net.HttpStatusCode.ServiceUnavailable);
        await using (var watcher = new Watcher(control))
        {
            await main.RebuildRuntimeAsync();
            Assert.Contains("downloading_model", Stages(await watcher.StopAsync()));
        }

        var failed = control.Snapshot().Preparation;
        Assert.Equal("model_download_failed", failed.Failure!.Code);
        Assert.Equal("動かすための一式を入れ直す", failed.NeedsUser!.ActionLabel);

        _http.MapBytes(RouteV5, next);
        await main.RebuildRuntimeAsync();
        Assert.Equal(next, await File.ReadAllBytesAsync(_paths.CpuFastModelPath));
        Assert.Equal("idle", control.Snapshot().Preparation.Stage);
    }

    /// <summary>
    /// 休止の間の入れ直しが中断・失敗で止まっても、読み分けちゃん2 は口から起こせる
    /// （言い分は残り、起きれば消える）。走っている間だけは断る。
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task 休止中の入れ直しが止まっても_口から起こせる(bool cancel)
    {
        MakeWizardTree(padding: 200_000);
        var settings = await PreparedOnceAsync(auto: false);
        settings.DifferentialUpdate = false;
        var (main, control, server) = NewPrepared(settings, 100_000);
        AppServices.Control = control;
        Assert.True(await main.StartServerAsync());
        server.Move(ServerState.Ready);
        Assert.Equal(202, control.Sleep(0).Status);
        await control.LastRun;
        Assert.Equal("sleeping", control.Snapshot().State);
        var starts = server.Starts;

        // 落としてあった物が消えた機体＝取り直しから始まる。入っている一式には、落とし終えるまで触れない。
        Directory.Delete(_paths.DownloadCacheDir, recursive: true);
        if (!cancel)
        {
            _http.MapStatus(Wheel, System.Net.HttpStatusCode.ServiceUnavailable);
        }

        // 入れ直しは記録を 1 本ごとに画面へ書く＝本物と同じく、報せが画面の糸 1 本に集まる形で回す。
        using var ui = new UiThread();
        var rebuild = ui.Dispatcher.Invoke(main.RebuildRuntimeAsync);
        Assert.Equal("ywk_preparing", Assert.IsType<ControlErrorResponse>(control.Wake().Body).Error.Code);
        if (cancel)
        {
            for (var i = 0; i < 500 && control.Snapshot().Preparation.Stage != "downloading_runtime"; i++)
            {
                await Task.Delay(10);
            }

            ui.Dispatcher.Invoke(main.CancelRebuildRuntime);
        }

        await rebuild;
        ui.Dispatcher.Invoke(static () => { }, System.Windows.Threading.DispatcherPriority.ContextIdle); // 遅れて着く報せ
        var stopped = control.Snapshot();
        Assert.Equal("sleeping", stopped.State);
        Assert.Equal(cancel ? "cancelled" : "failed", stopped.Preparation.Stage);
        Assert.Equal(cancel ? null : "download_failed", stopped.Preparation.Failure?.Code);
        Assert.Equal("retry", stopped.Preparation.NeedsUser!.Kind);

        Assert.Equal(202, control.Wake().Status);
        for (var i = 0; i < 500 && server.State != ServerState.Warming; i++)
        {
            await Task.Delay(10);
        }

        Assert.Equal(starts + 1, server.Starts);
        server.Move(ServerState.Ready);
        await control.LastRun;
        Assert.Equal(("ready", "ready"), (control.Snapshot().State, control.Snapshot().Preparation.Stage));

        // 起きた後は、前の言い分が残らない＝また休止しても「失敗」「中断」に戻らない。
        Assert.Equal(202, control.Sleep(0).Status);
        await control.LastRun;
        var asleep = control.Snapshot();
        Assert.Equal(("sleeping", "idle"), (asleep.State, asleep.Preparation.Stage));
        Assert.Null(asleep.Preparation.Failure);
        Assert.Null(asleep.Preparation.NeedsUser);
    }
}
