using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using IrodoriTtsYwk.Launcher.Contracts;
using IrodoriTtsYwk.Launcher.Services;
using IrodoriTtsYwk.Launcher.Services.Control;
using IrodoriTtsYwk.Launcher.ViewModels;
using Xunit;

namespace IrodoriTtsYwk.Launcher.Tests;

/// <summary>
/// 速い動かし方で起きた事が、検出 → 知らせ → 安全な動かし方 → 報告 の流れの終わりまで届くか
/// （司令官の指示 2026-12-30）。<b>本物の <see cref="MainViewModel"/> に、偽の記録と偽の読み上げ側を差す。</b>
/// </summary>
[Collection(AppServicesCollection.Name)]
public sealed class RadeonTroubleFlowTests : IDisposable
{
    private const string Fast = "rocm-gfx1101";
    private const string Board = "AMD Radeon RX 7800 XT";
    private const string Http500 = "INFO:     127.0.0.1:1 - \"POST /v1/audio/speech HTTP/1.1\" 500 Internal Server Error";

    private readonly string _root = TestArchives.NewTempDir("trouble-flow");
    private readonly AppPaths _paths;
    private readonly JsonSettingsStore _store;

    public RadeonTroubleFlowTests()
    {
        _paths = new AppPaths(
            Path.Combine(_root, "install"), Path.Combine(_root, "app"), Path.Combine(_root, "data", "runtime"),
            Path.Combine(_root, "data"), developerMode: true);
        Directory.CreateDirectory(_paths.LedgerDir);
        Directory.CreateDirectory(_paths.DataDir);
        foreach (var variant in new[] { Fast, "rocm-gfx1102", "cu130" })
        {
            Directory.CreateDirectory(Path.Combine(_paths.RuntimeRoot, variant));
            File.WriteAllBytes(Path.Combine(_paths.RuntimeRoot, variant, AppPaths.PythonExeName), []);
            File.WriteAllText(_paths.LedgerPath("runtime-" + variant), "{}");
        }

        AppServices.GpuPresence = static () => (true, true);
        AppServices.RocmVariantsPresent = static () => [Fast];
        _store = new JsonSettingsStore(_paths.SettingsPath);
    }

    public void Dispose()
    {
        AppServices.Reset();
        TestArchives.Remove(_root);
    }

    /// <summary>環境変数を差し替えて、終わりに戻す（この名を読むのは、この組と直列の組だけ）。</summary>
    private sealed class EnvironmentScope : IDisposable
    {
        private readonly string _name;
        private readonly string? _before;

        public EnvironmentScope(string name, string? value)
        {
            (_name, _before) = (name, Environment.GetEnvironmentVariable(name));
            Environment.SetEnvironmentVariable(name, value);
        }

        public void Dispose() => Environment.SetEnvironmentVariable(_name, _before);
    }

    private sealed class FakeStops : IDisplayDriverStopSource
    {
        private readonly List<DisplayDriverStop> _log = [];
        private int _reads;

        public int Reads => Volatile.Read(ref _reads);

        public ManualResetEventSlim Gate { get; } = new(true);

        public bool Available => true;

        public void Add(string driver = "amdwddmg")
        {
            lock (_log)
            {
                _log.Add(new DisplayDriverStop(DateTimeOffset.Now, driver));
            }
        }

        public IReadOnlyList<DisplayDriverStop> ReadSince(DateTimeOffset since)
        {
            Interlocked.Increment(ref _reads);
            Gate.Wait();
            lock (_log)
            {
                return _log.ToArray();
            }
        }
    }

    private sealed class FakeServer : IServerProcess
    {
        public ServerState State => ServerState.Stopped;

        public int? ProcessId => null;

        public int? ExitCode => null;

        public string? FailureReason => null;

        public ServerLogEvent? Banner => null;

        public Uri? BaseAddress => null;

        public StatusResponse? LatestStatus => null;

        public IReadOnlyList<Services.Gpu.OsGpuMemoryRow> LatestOsGpuMemory => [];

#pragma warning disable CS0067 // 状態は試験が主窓の代わりに渡す
        public event EventHandler<ServerStateChangedEventArgs>? StateChanged;

        public event EventHandler<ServerLogLineEventArgs>? LogLine;

        public event EventHandler<StatusResponse>? StatusSampled;
#pragma warning restore CS0067

        public Task<ServerStartResult> StartAsync(ServerStartRequest request, CancellationToken cancellationToken) =>
            Task.FromResult(new ServerStartResult(true, ServerState.Ready, null, null, TimeSpan.Zero, null));

        public void ReportPreflightFailure(string reason)
        {
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private MainViewModel Open(LauncherSettings settings, FakeStops source)
    {
        AppServices.Server = new FakeServer();
        AppServices.GpuEnumerator = null;
        settings.FirstRunCompleted = true;
        var main = new MainViewModel(_paths, settings, _store, new CorrectionThreeTree.SilentPlayer());
        main.DisplayDriver.Source = source;

        // 60 秒おきの輪は 1 度読んだら待たせ、落ちた後の念押しは待たずに読む。
        main.DisplayDriver.Delay = static (span, token) =>
            span == DisplayDriverWatch.Interval ? Task.Delay(Timeout.Infinite, token) : Task.CompletedTask;
        return main;
    }

    /// <summary>v2.2.3 で外した設定を入にしていた人＝CPU（高速）で起こした回に 1 度だけ、切で動くと残す。</summary>
    [Theory]
    [InlineData(true, null, 1)]
    [InlineData(false, null, 0)]
    [InlineData(true, "1", 0)] // 環境変数で本当に効いている回に「切として動きます」と言わない
    public async Task 外した人物像の声の固定は_入の人にだけ1度知らせる(bool on, string? environment, int lines)
    {
        using var scope = new EnvironmentScope("YWK_CPU_FAST_FIX_CAPTION_VOICE", environment);
        const string CpuFast = RuntimeVariants.CpuFast;
        var paths = new AppPaths(
            _paths.InstallDir, _paths.AppDir, _paths.RuntimeRoot, _paths.DataDir, developerMode: true) { HasAvx2 = true };
        Directory.CreateDirectory(Path.Combine(paths.RuntimeRoot, CpuFast));
        File.WriteAllBytes(Path.Combine(paths.RuntimeRoot, CpuFast, AppPaths.PythonExeName), []);
        foreach (var file in new[] { paths.CpuFastExePath, paths.CpuFastModelPath })
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllBytes(file, [1]);
        }

        AppServices.Server = new FakeServer();
        AppServices.GpuEnumerator = null;
        var main = new MainViewModel(
            paths, new LauncherSettings { Variant = CpuFast, FirstRunCompleted = true, CpuFastFixCaptionVoice = on }, _store,
            new CorrectionThreeTree.SilentPlayer());
        Assert.True(await main.StartServerAsync());
        Assert.True(await main.StartServerAsync());
        Assert.Equal(lines, main.Status.FullLogLines.Count(static l => l.EndsWith(
            "「人物像の声を固定する」の設定は、この版で外しました（切として動きます）。", StringComparison.Ordinal)));
    }

    private static async Task RunAsync(MainViewModel main, ServerState up = ServerState.Ready)
    {
        Assert.True(await main.StartServerAsync());
        main.ApplyServerState(up, null);

        // **はじめの読みが済んでから返る**＝試験には画面の糸が無いので、続けて記録を足して読み直すと、2 つの読みが
        // 別の糸で同時に足し込み、混んだ機体で数が狂う（本物の画面では 1 本の糸に並ぶ）。
        if (main.DisplayDriver.Source is not null && RuntimeVariants.IsRocm(main.Troubles.Variant!))
        {
            await Until(() => main.DisplayDriver.Stops is not null);
        }
    }

    private static async Task Until(Func<bool> condition)
    {
        for (var i = 0; i < 500 && !condition(); i++)
        {
            await Task.Delay(10);
        }

        Assert.True(condition());
    }

    private static LauncherSettings New(string variant = Fast, string board = Board, bool safe = false) =>
        new() { Variant = variant, GpuName = board, RadeonSafeMode = safe };

    // ---- 繋ぎ（tests-3） ---------------------------------------------------------

    [Theory]
    [InlineData(ServerState.Ready)]
    [InlineData(ServerState.Warming)]
    public async Task 起こして使えるようになれば読み_増えれば黄色の知らせと記録1行(ServerState up)
    {
        var source = new FakeStops();
        var main = Open(New(), source);
        Assert.True(await main.StartServerAsync());
        Assert.Equal(0, source.Reads); // 起こしただけでは読まない

        source.Add();
        source.Add("nvlddmkm");
        main.ApplyServerState(up, null);
        await Until(() => main.Status.DisplayDriverNoticeVisible);

        Assert.Single(main.DisplayDriver.Stops!);
        Assert.Single(main.Status.FullLogLines, static l => l.Contains("画面のドライバが一時止まった記録があります（1 回・最後 ", StringComparison.Ordinal));
        main.DisplayDriver.Close();
    }

    [Theory]
    [InlineData(ServerState.Failed)]
    [InlineData(ServerState.Stopped)]
    public async Task 落ちた回と止めた回はもう一度読む(ServerState down)
    {
        var source = new FakeStops();
        var main = Open(New(), source);
        await RunAsync(main);
        await Until(() => main.DisplayDriver.Stops is not null);

        source.Add();
        main.ApplyServerState(down, null);
        await Until(() => main.DisplayDriver.Stops!.Count == 1);
        await Until(() => source.Reads == 3); // はじめ・直後・念押し
    }

    [Fact]
    public async Task RTXの回は記録を読まず_画面の停止も載せない()
    {
        var source = new FakeStops();
        source.Add();
        var main = Open(New("cu130", "NVIDIA GeForce RTX 3090"), source);
        await RunAsync(main);
        main.AppendLog(Http500);
        var facts = await main.ReportFactsAsync();
        Assert.Equal(0, source.Reads);
        Assert.Null(facts.DisplayStops);
        Assert.Null(facts.FastPath);
        Assert.Equal(1, facts.SynthesisFailures);
        Assert.Null(_store.Load().RadeonFastTrouble); // 覚えるのは速い動かし方の回だけ
    }

    // ---- 数と動かし方の組（watch-2・report-2・report-4） ------------------------------

    [Fact]
    public async Task 適用した後に止めても_数えた回の動かし方で名乗る()
    {
        var source = new FakeStops();
        var settings = New();
        var main = Open(settings, source);
        await RunAsync(main);
        source.Add();
        main.AppendLog(Http500);

        settings.RadeonSafeMode = true;
        main.Status.ApplySettings(settings);
        main.ApplyServerState(ServerState.Stopped, null);
        await Until(() => main.DisplayDriver.Stops is { Count: 1 });

        var facts = await main.ReportFactsAsync();
        Assert.True(facts.FastPath);
        Assert.Single(facts.DisplayStops!);
        Assert.Equal(1, facts.SynthesisFailures);
        Assert.Null(facts.Before);

        // 動かし方そのものを替えた回は、前の数を新しい名に付けない。
        settings.Variant = "cu130";
        facts = await main.ReportFactsAsync();
        Assert.False(facts.Counted);
        Assert.DoesNotContain("不具合", GpuReport.Short("v", null, "cu130", null, [], facts), StringComparison.Ordinal);
    }

    [Fact]
    public async Task 使えている間に落ちた回は失敗に数え_起こし直しても0に戻さない()
    {
        var main = Open(New(), new FakeStops());
        await RunAsync(main);
        main.AppendLog(Http500);
        main.ApplyServerState(ServerState.Listening, "応答が消えた"); // 降格の後で落ちた回も数える
        main.ApplyServerState(ServerState.Failed, "落ちた");
        main.ApplyServerState(ServerState.Failed, "落ちた"); // 同じ 1 回を 2 度数えない
        Assert.Equal(2, main.Troubles.Failures);

        await RunAsync(main);
        Assert.Equal(2, (await main.ReportFactsAsync()).SynthesisFailures);

        // 頼まれて止めた・起こす途中で落ちた回は、読み上げの失敗ではない。
        main.ApplyServerState(ServerState.Stopped, null);
        main.ApplyServerState(ServerState.Failed, "起こせない");
        Assert.Equal(2, main.Troubles.Failures);
        main.DisplayDriver.Close();
    }

    [Fact]
    public async Task 一度も起こしていない回は数を載せない()
    {
        var facts = await Open(New(), new FakeStops()).ReportFactsAsync();
        Assert.Null(facts.DisplayStops);
        Assert.Null(facts.SynthesisFailures);
        Assert.True(facts.FastPath);
        Assert.DoesNotContain("不具合", GpuReport.Short("v", null, Fast, null, [], facts), StringComparison.Ordinal);
    }

    // ---- 開き直した後まで残る覚え（watch-1・report-1） ----------------------------------

    [Fact]
    public async Task 速い動かし方で起きた事は_安全に替えて開き直した後の報告に1行残る()
    {
        var source = new FakeStops();
        var main = Open(New(), source);
        await RunAsync(main);
        source.Add();
        source.Add();
        await main.ReportFactsAsync();
        main.AppendLog(Http500);
        main.DisplayDriver.Close();

        // 開き直す＝檔から読み直した設定と、新しい画面。
        var reopened = _store.Load();
        Assert.Equal((2, 1), (reopened.RadeonFastTrouble!.DisplayStops, reopened.RadeonFastTrouble.Failures));
        reopened.RadeonSafeMode = true;
        var next = Open(reopened, new FakeStops());
        await RunAsync(next);
        var facts = await next.ReportFactsAsync();
        Assert.False(facts.FastPath);
        var text = GpuReport.Short("v2.2.2", null, Fast, null, [], facts);
        Assert.Contains("\n動かし方: rocm-gfx1101（安全）\n不具合: 画面の停止 0・失敗 0\n前（速い）: 画面の停止 2・失敗 1\n", text, StringComparison.Ordinal);
        next.AppendLog(Http500); // 安全な回の失敗は、速い方の覚えに足さない
        Assert.Equal(1, _store.Load().RadeonFastTrouble!.Failures);
        next.DisplayDriver.Close();

        // 速い方に戻して、また起きたら足す。速い回の報告には「前」を書かない。
        var again = _store.Load();
        again.RadeonSafeMode = false;
        var third = Open(again, new FakeStops());
        await RunAsync(third);
        third.AppendLog(Http500);
        Assert.Equal((2, 2), (again.RadeonFastTrouble!.DisplayStops, again.RadeonFastTrouble.Failures));
        facts = await third.ReportFactsAsync();
        Assert.Null(facts.Before);
        Assert.Contains(
            "\n動かし方: rocm-gfx1101（速い）\n不具合: 画面の停止 2・失敗 2\n",
            GpuReport.Short("v2.2.2", null, Fast, null, [], facts), StringComparison.Ordinal);
        third.DisplayDriver.Close();
    }

    [Fact]
    public async Task 速いまま開き直しても報告は覚えの合計で書き_二重に足さない()
    {
        const string Expected = "\n動かし方: rocm-gfx1101（速い）\n不具合: 画面の停止 2・失敗 1\n読み上げ";
        static string Text(GpuReportFacts facts) => GpuReport.Short("v2.2.2", null, Fast, null, [], facts);

        var source = new FakeStops();
        var main = Open(New(), source);
        await RunAsync(main);
        source.Add();
        source.Add();
        await main.ReportFactsAsync();
        main.ApplyServerState(ServerState.Failed, "落ちた");
        Assert.Contains(Expected, Text(await main.ReportFactsAsync()), StringComparison.Ordinal);
        main.DisplayDriver.Close();

        var settings = _store.Load();
        var next = Open(settings, new FakeStops());
        Assert.Contains(Expected, Text(await next.ReportFactsAsync()), StringComparison.Ordinal); // まだ起こしていない回
        await RunAsync(next);
        Assert.Contains(Expected, Text(await next.ReportFactsAsync()), StringComparison.Ordinal);
        Assert.False(next.Status.DisplayDriverNoticeVisible); // 黄色の知らせは、この回に見つけた時だけ
        next.DisplayDriver.Close();
    }

    [Fact]
    public async Task 速い動かし方で起こせなかった回を覚え_起こす前に断った回は数えない()
    {
        var settings = New();
        var main = Open(settings, new FakeStops());
        main.ApplyServerState(ServerState.Failed, "起こす前の断り");
        Assert.True(await main.StartServerAsync());
        main.ApplyServerState(ServerState.Failed, "つなぎ口が塞がっている");
        Assert.Null(settings.RadeonFastTrouble);

        Assert.True(await main.StartServerAsync());
        main.ApplyServerState(ServerState.Starting, null);
        main.ApplyServerState(ServerState.Listening, null);
        main.ApplyServerState(ServerState.Failed, "読込で落ちた");
        main.ApplyServerState(ServerState.Starting, null);
        main.ApplyServerState(ServerState.Stopped, null); // 途中でやめた回
        Assert.Equal((0, 0, 1), (settings.RadeonFastTrouble!.DisplayStops, settings.RadeonFastTrouble.Failures, settings.RadeonFastTrouble.StartFailures));
        await Until(() => main.DisplayDriver.Stops is not null);
        Assert.Contains(
            "\n不具合: 画面の停止 0・失敗 0・起動できず 1\n",
            GpuReport.Short("v", null, Fast, null, [], await main.ReportFactsAsync()), StringComparison.Ordinal);

        var reopened = _store.Load();
        reopened.RadeonSafeMode = true;
        var next = Open(reopened, new FakeStops());
        await RunAsync(next);
        Assert.Contains(
            "\n前（速い）: 起動できず 1\n",
            GpuReport.Short("v", null, Fast, null, [], await next.ReportFactsAsync()), StringComparison.Ordinal);
        next.DisplayDriver.Close();
    }

    [Fact]
    public void 起動できずの欄の無い檔も読める()
    {
        File.WriteAllText(
            _paths.SettingsPath,
            """{"schema":1,"radeonFastTrouble":{"variant":"a","gpuName":"b","displayStops":2,"failures":1,"lastAt":"2026-12-30T21:40:12+09:00"}}""");
        Assert.Equal((2, 0), (_store.Load().RadeonFastTrouble!.DisplayStops, _store.Load().RadeonFastTrouble!.StartFailures));
        Assert.Null(_store.LastLoadError);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)] // 安全な動かし方の回は覚えない
    public async Task 閉じる直前の停止も覚えに入る(bool safe, bool remembered)
    {
        var source = new FakeStops();
        var main = Open(New(safe: safe), source);
        await RunAsync(main);
        await Until(() => main.DisplayDriver.Stops is not null);
        source.Add();
        main.RememberBeforeClose();
        main.DisplayDriver.Close();
        Assert.Equal(remembered ? 1 : null, _store.Load().RadeonFastTrouble?.DisplayStops);
    }

    [Fact]
    public async Task 閉じる直前の読みが返らなくても待たせない()
    {
        var source = new FakeStops();
        var main = Open(New(), source);
        await RunAsync(main);
        await Until(() => main.DisplayDriver.Stops is not null);
        source.Gate.Reset();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        main.RememberBeforeClose();
        clock.Stop();
        source.Gate.Set();
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), clock.Elapsed.ToString());
        main.DisplayDriver.Close();
    }

    [Theory]
    [InlineData(Fast, "AMD Radeon RX 7700 XT")]
    [InlineData("rocm-gfx1102", "AMD Radeon RX 7600")]
    public async Task 動かし方か板が替わったら覚えを捨てる(string variant, string board)
    {
        var settings = New(variant, board, safe: true);
        settings.RadeonFastTrouble = new RadeonFastTrouble(Fast, Board, 2, 1, DateTimeOffset.Now);
        var main = Open(settings, new FakeStops());
        await RunAsync(main);
        Assert.Null((await main.ReportFactsAsync()).Before);
        Assert.Null(_store.Load().RadeonFastTrouble);
        main.DisplayDriver.Close();
    }

    [Fact]
    public void 設定の頁の適用は覚えを消さない()
    {
        var trouble = new RadeonFastTrouble(Fast, Board, 2, 1, DateTimeOffset.Now);
        var live = new LauncherSettings { RadeonFastTrouble = trouble };
        SettingsViewModel.CopyInto(new LauncherSettings { RadeonSafeMode = true }, live);
        Assert.Equal(trouble, live.RadeonFastTrouble);
        Assert.Equal(trouble, live.Clone().RadeonFastTrouble);
    }

    // ---- 報告の直前の読み直し（watch-3・report-5） -------------------------------------

    [Fact]
    public async Task 報告の直前に読み直し_読めなければ2秒で手元の値で進む()
    {
        var source = new FakeStops();
        var main = Open(New(), source);
        await RunAsync(main);
        await Until(() => main.DisplayDriver.Stops is not null);

        source.Add();
        Assert.Single((await main.ReportFactsAsync()).DisplayStops!);

        source.Add();
        source.Gate.Reset();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var facts = await main.ReportFactsAsync();
        source.Gate.Set();
        Assert.Single(facts.DisplayStops!);
        Assert.InRange(clock.Elapsed, TimeSpan.FromSeconds(1.5), TimeSpan.FromSeconds(15));
        await Until(() => main.DisplayDriver.Stops!.Count == 2); // 遅れて読めた物も捨てない
        main.DisplayDriver.Close();
    }

    // ---- 起こせなかった板（env-1・ui-3・ui-5） ------------------------------------------

    [Theory]
    [InlineData("rocm-gfx1102", "AMD Radeon RX 7600 XT", true)]
    [InlineData("rocm-gfx1102", null, true)]
    [InlineData("rocm-gfx1102", "AMD Radeon RX 7600", false)]
    [InlineData("rocm-gfx1100", "AMD Radeon RX 7900 XTX", true)]
    [InlineData("rocm-gfx1031", "AMD Radeon RX 6700 XT", true)]
    [InlineData("rocm-gfx1151", "AMD Radeon(TM) 8060S Graphics", false)]
    [InlineData("rocm-gfx1151", "AMD Radeon(TM) 8050S Graphics", false)]
    [InlineData("cu130", "NVIDIA GeForce RTX 3090", false)]
    [InlineData("cpu-fast", null, false)]
    public void 起こせなかった次の回に自動で起こさない板(string variant, string? board, bool held)
    {
        Assert.Equal(held, LauncherSettings.HoldsAfterFailure(variant, board));
        var settings = New(variant, board!);
        var main = Open(settings, new FakeStops());
        main.ApplyServerState(ServerState.Failed, "起こせない");
        Assert.Equal(held ? variant : null, settings.FailedGpuVariant);
        Assert.Equal(held, settings.HeldAfterFailure());
    }

    /// <summary>bf16 で起動できないという報告の在る旧世代＝起こせなかった次の回に、安全な動かし方へ導く。報告にも残る。</summary>
    [Fact]
    public async Task 旧世代で起動できなかった回も_安全な動かし方を案内し_報告に残る()
    {
        const string Legacy = "rocm-gfx1031";
        const string LegacyBoard = "AMD Radeon RX 6700 XT";
        AppServices.RocmVariantsPresent = static () => [Legacy];
        Directory.CreateDirectory(Path.Combine(_paths.RuntimeRoot, Legacy));
        File.WriteAllBytes(Path.Combine(_paths.RuntimeRoot, Legacy, AppPaths.PythonExeName), []);
        File.WriteAllText(_paths.LedgerPath("runtime-" + Legacy), "{}");

        var main = Open(New(Legacy, LegacyBoard), new FakeStops());
        Assert.True(await main.StartServerAsync());
        main.ApplyServerState(ServerState.Starting, null);
        main.ApplyServerState(ServerState.Failed, "落ちた");
        Assert.Contains(
            "\n動かし方: rocm-gfx1031（速い）\n", GpuReport.Short("v", null, Legacy, null, [], await main.ReportFactsAsync()),
            StringComparison.Ordinal);
        main.DisplayDriver.Close();

        // 開き直す＝自動では起こさず、試作の字に続けて案内する。
        var settings = _store.Load();
        Assert.True(settings.HeldAfterFailure());
        var next = Open(settings, new FakeStops());
        Assert.Equal(BandText.HeldAfterFailureHint + BandText.HeldAfterFailureSafeMode, next.Status.BandReasonText);
        Assert.Equal(BandActionKind.Start, next.Status.BandAction);

        Assert.True(next.Settings.IsRadeonFastPath);
        next.Settings.RadeonSafeMode = true;
        next.Settings.Apply();
        Assert.Equal(UiStrings.SettingsSaved, next.Settings.Message);
        Assert.False(_store.Load().HeldAfterFailure());
        await RunAsync(next);
        var text = GpuReport.Short("v", null, Legacy, null, [], await next.ReportFactsAsync());
        Assert.Contains("\n動かし方: rocm-gfx1031（安全）\n", text, StringComparison.Ordinal);
        Assert.Contains("\n前（速い）: 起動できず 1\n", text, StringComparison.Ordinal);
        next.DisplayDriver.Close();
    }

    [Fact]
    public void 起こせなかった帯は板に合う字で_安全な動かし方を案内し_適用したら忘れる()
    {
        const string SafeMode = "「設定」→「詳細（上級者向け）」の「安全な動かし方にする」に✓を入れて〔適用〕を押してから、もう一度試す事もできます。";
        Assert.Equal(BandText.HeldAfterFailureHint + SafeMode, BandText.HeldAfterFailureLine("rocm-gfx1100", true));
        Assert.Equal(BandText.HeldAfterFailureHint, BandText.HeldAfterFailureLine("rocm-gfx1031", false));
        Assert.Equal(
            "前回、この GPU では読み上げの用意ができませんでした。自動では始めません。"
            + "もう一度試すか、この下の「使う GPU」で別の GPU を選んでください。",
            BandText.HeldAfterFailureLine("rocm-gfx1102", false));

        var settings = New();
        settings.FailedGpuVariant = Fast;
        settings.FailedGpuName = Board;
        var main = Open(settings, new FakeStops());
        Assert.Equal(BandText.HeldAfterFailureHint + SafeMode, main.Status.BandReasonText);

        main.Settings.RadeonSafeMode = true;
        main.Settings.Apply();
        Assert.True(settings.RadeonSafeMode, main.Settings.Message);
        Assert.False(_store.Load().HeldAfterFailure()); // 開き直した時は自動で起こす
        Assert.Null(settings.FailedGpuVariant);

        // いまの画面には〔もう一度試す〕を残す＝「準備しています…」のまま待たせない。
        Assert.Equal(BandText.HeldAfterFailureHint, main.Status.BandReasonText);
        Assert.Equal(BandActionKind.Start, main.Status.BandAction);

        // 動き出したら、もう言わない。
        main.ApplyServerState(ServerState.Starting, null);
        main.ApplyServerState(ServerState.Stopped, null);
        Assert.NotEqual(BandText.HeldAfterFailureHint, main.Status.BandReasonText);
    }

    [Fact]
    public async Task 安全を適用した後に_まだ速い形の個体が落ちても_覚えを付け直さない()
    {
        var settings = New();
        var main = Open(settings, new FakeStops());
        await RunAsync(main);
        main.Settings.RadeonSafeMode = true;
        main.Settings.Apply();
        Assert.Equal(UiStrings.SettingsSaved, main.Settings.Message);
        main.ApplyServerState(ServerState.Failed, "落ちた");
        Assert.False(settings.HeldAfterFailure());

        // 安全な形で起こして落ちた回は、今までどおり覚える。
        await RunAsync(main);
        main.ApplyServerState(ServerState.Failed, "落ちた");
        Assert.True(settings.HeldAfterFailure());
    }

    /// <summary>旧世代は試作＝速い形でも安全な形でも、落ちたら守る。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void 旧世代は落ちたら覚える(bool safe)
    {
        var settings = New("rocm-gfx1031", "AMD Radeon RX 6700 XT", safe);
        var main = Open(settings, new FakeStops());
        main.Status.BeginRun(settings);
        main.ApplyServerState(ServerState.Ready, null);
        main.ApplyServerState(ServerState.Failed, "落ちた");
        Assert.True(settings.HeldAfterFailure());
    }

    [Fact]
    public void ほかの設定の適用では覚えを忘れない()
    {
        var settings = New();
        settings.FailedGpuVariant = Fast;
        settings.FailedGpuName = Board;
        var main = Open(settings, new FakeStops());
        main.Settings.AutoStartServer = !main.Settings.AutoStartServer;
        main.Settings.Apply();
        Assert.Equal(UiStrings.SettingsSaved, main.Settings.Message);
        Assert.True(settings.HeldAfterFailure());
    }
}
