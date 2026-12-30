using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using IrodoriTtsYwk.Launcher.Contracts;
using IrodoriTtsYwk.Launcher.Services.Control;
using IrodoriTtsYwk.Launcher.Services.Gpu;
using IrodoriTtsYwk.Launcher.Services.Models;
using IrodoriTtsYwk.Launcher.ViewModels;
using Xunit;

namespace IrodoriTtsYwk.Launcher.Tests;

/// <summary>
/// v2.2.3（司令官の言葉 2026-12-30）＝GPU を足した回に落としているのは、その GPU 用の ROCm であって声のデータではない、と
/// 準備の窓・記録・制御の口の全部で分かる。
/// </summary>
[Collection(AppServicesCollection.Name)]
public sealed class AcquisitionTextTests : IDisposable
{
    private const string Rx7600 = "AMD Radeon RX 7600";
    private const string RocmParts = "「AMD Radeon RX 7600」用の ROCm（この GPU を動かすための部品）";
    private const string Reused = "声のデータは、今ある物をそのまま使います（ダウンロードしません）。";

    private readonly string _root = TestArchives.NewTempDir("acquire-text");
    private readonly AppPaths _paths;
    private PreparationTracker? _tracker;

    public AcquisitionTextTests()
    {
        _paths = new AppPaths(
            Path.Combine(_root, "install"), Path.Combine(_root, "app"), Path.Combine(_root, "data", "runtime"),
            Path.Combine(_root, "data"), developerMode: true);
        Directory.CreateDirectory(_paths.LedgerDir);
        Directory.CreateDirectory(_paths.DownloadCacheDir);
        Directory.CreateDirectory(Path.GetDirectoryName(_paths.FirstRunNoticesPath)!);
        File.WriteAllText(_paths.FirstRunNoticesPath, "通知の本文");

        // 両方の会社の板が在る機体（選べる動かし方を、この PC の板に依らせない）。
        File.WriteAllText(_paths.LedgerPath("runtime-cu130"), "{}");
        File.WriteAllText(_paths.LedgerPath("runtime-rocm-gfx1102"), "{}");
        AppServices.GpuPresence = static () => (true, true);
        AppServices.RocmVariantsPresent = static () => ["rocm-gfx1102"];
    }

    public void Dispose()
    {
        AppServices.Reset();
        TestArchives.Remove(_root);
    }

    // ---- 名 --------------------------------------------------------------------

    [Theory]
    [InlineData("rocm-gfx1102", Rx7600, RocmParts, "ROCm の部品", "ROCm をダウンロードしています", "「Radeon RX 7600」用の ROCm をダウンロードしています")]
    [InlineData("cu130", "NVIDIA GeForce RTX 3090", "「NVIDIA GeForce RTX 3090」用の CUDA（この GPU を動かすための部品）", "CUDA の部品", "CUDA をダウンロードしています", "「GeForce RTX 3090」用の CUDA をダウンロードしています")]
    [InlineData("rocm-gfx1151", null, "ROCm（Radeon を動かすための部品）", "ROCm の部品", "ROCm をダウンロードしています", "ROCm（Radeon を動かすための部品）をダウンロードしています")]
    [InlineData("cu126", null, "CUDA（GeForce RTX を動かすための部品）", "CUDA の部品", "CUDA をダウンロードしています", "CUDA（GeForce RTX を動かすための部品）をダウンロードしています")]
    [InlineData("cpu-fast", "x", "「CPU（高速）」用の部品", "「CPU（高速）」用の部品", "部品をダウンロードしています", "「CPU（高速）」用の部品をダウンロードしています")]
    [InlineData("cpu", null, "CPU 用の部品", "CPU 用の部品", "部品をダウンロードしています", "CPU 用の部品をダウンロードしています")]
    public void 落としている物の名(string variant, string? board, string parts, string shortParts, string title, string stage)
    {
        Assert.Equal(parts, AcquisitionText.Parts(variant, board));
        Assert.Equal(title, AcquisitionText.DownloadTitle(variant));
        Assert.Equal(stage, AcquisitionText.StageLabel(variant, board));
        Assert.Equal(parts + "をダウンロードします。", AcquisitionText.StartedLog(variant, board));
        Assert.Equal(parts + "をダウンロードしています。", AcquisitionText.Downloading(variant, board));
        Assert.Equal(shortParts + "をダウンロードしました（108 個）。", AcquisitionText.FetchedLog(variant, 108));
    }

    [Fact]
    public void 板の名はWindowsの一覧と突き合わせ_前の板の名を使わない()
    {
        GpuAdapterInfo[] adapters =
        [
            new("1", "AMD Radeon(TM) 8060S Graphics", 0, 0x1002, 0x1586),
            new("2", Rx7600, 0, 0x1002, 0x7480),
            new("3", "NVIDIA GeForce RTX 3090", 0, 0x10DE, 0x2204),
            new("4", "NVIDIA GeForce RTX 4070", 0, 0x10DE, 0x2786),
        ];
        const string Strix = "AMD Radeon(TM) 8060S Graphics";
        Assert.Equal(Rx7600, AcquisitionText.BoardFor("rocm-gfx1102", adapters, Strix)); // 動かし方だけ替えた回
        Assert.Equal(Strix, AcquisitionText.BoardFor("rocm-gfx1151", adapters));
        Assert.Equal("NVIDIA GeForce RTX 4070", AcquisitionText.BoardFor("cu130", adapters, null, "NVIDIA GeForce RTX 4070"));
        Assert.Null(AcquisitionText.BoardFor("cu130", adapters)); // 2 枚＝どちらとも言わない
        Assert.Null(AcquisitionText.BoardFor("rocm-gfx1201", adapters, Strix));
        Assert.Null(AcquisitionText.BoardFor("cpu-fast", adapters, Rx7600));

        // 一覧が読めない回は、会社が合う名だけを使う。
        Assert.Equal(Rx7600, AcquisitionText.BoardFor("rocm-gfx1102", null, "NVIDIA GeForce RTX 3090", Rx7600));
        Assert.Null(AcquisitionText.BoardFor("cu130", [], Rx7600));
    }

    [Theory]
    [InlineData("cu130", "NVIDIA GeForce RTX 3090", "「GeForce RTX 3090」用の CUDA をダウンロードしています")]
    [InlineData("cu130", "NVIDIA GeForce RTX 4070 Ti SUPER", "CUDA をダウンロードしています")]
    [InlineData("rocm-gfx1151", "AMD Radeon(TM) 8060S Graphics", "「Radeon 8060S」用の ROCm をダウンロードしています")]
    [InlineData("rocm-gfx1100", "AMD Radeon RX 7900 XTX", "「Radeon RX 7900 XTX」用の ROCm をダウンロードしています")]
    [InlineData("rocm-gfx1102", "AMD Radeon RX 7600 XT", "「Radeon RX 7600 XT」用の ROCm をダウンロードしています")]
    [InlineData("rocm-gfx1151", null, "ROCm（Radeon を動かすための部品）をダウンロードしています")]
    [InlineData("cu126", null, "CUDA（GeForce RTX を動かすための部品）をダウンロードしています")]
    [InlineData("cpu-fast", null, "「CPU（高速）」用の部品をダウンロードしています")]
    public void 制御の口の短い文は40字に収まる(string variant, string? board, string expected)
    {
        Assert.Equal(expected, AcquisitionText.StageLabel(variant, board));
        Assert.True(expected.Length <= 40, expected.Length + "＝" + expected);
        Assert.True(AcquisitionText.WindowsPartsTitle.Length <= 40);
    }

    // ---- 量 --------------------------------------------------------------------

    [Fact]
    public void 押す前の字は_この回に落とす物と量だけを言う()
    {
        Assert.Equal(
            "これから、" + RocmParts + "、約 1.5 GB をダウンロードします。数分かかります（回線の速さによります）。\n" + Reused,
            AcquisitionText.Plan("rocm-gfx1102", Rx7600, new(true, 1_512_000_000, false, 0, false)));
        Assert.Equal(
            "これから、" + RocmParts + "と声のデータ、合わせて約 4.8〜5.3 GB をダウンロードします。10 分ほどかかります（回線の速さによります）。",
            AcquisitionText.Plan("rocm-gfx1102", Rx7600, new(true, 1_512_000_000, true, 3_500_000_000, true)));
        Assert.Equal(
            "これから、声のデータ、約 3.5 GB をダウンロードします。10 分ほどかかります（回線の速さによります）。",
            AcquisitionText.Plan("cu130", null, new(false, 0, true, 3_500_000_000, false)));
        Assert.Equal(AcquisitionText.NothingToFetch, AcquisitionText.Plan("cu130", null, new(true, 0, false, 0, false)));
        Assert.Equal(
            "これから、「CPU（高速）」用の部品と声のデータ、合わせて約 1.8 GB をダウンロードします。数分かかります（回線の速さによります）。",
            AcquisitionText.Plan("cpu-fast"));
        Assert.Equal("約 34 MB", AcquisitionText.Size(33_100_000));

        var add = FirstRunViewModel.NoticesSummaryFor("rocm-gfx1102", new(true, 1_512_000_000, false, 0, false));
        Assert.Contains("（約 1.5 GB・数分）。", add, StringComparison.Ordinal);
        Assert.Contains(
            "（このパソコンでは、もう揃っています）。",
            FirstRunViewModel.NoticesSummaryFor("cu130", new(false, 0, false, 0, false)), StringComparison.Ordinal);
    }

    // ---- 通し ------------------------------------------------------------------

    /// <summary>頼まれた檔を置き、途中の画面を覗かせる取り手。</summary>
    private sealed class PlacingDownloader(Action peek) : IDownloader
    {
        public Task<IReadOnlyList<DownloadResult>> DownloadAllAsync(
            IReadOnlyList<DownloadRequest> requests, IProgress<DownloadProgress>? progress, CancellationToken cancellationToken)
        {
            peek();
            var results = new List<DownloadResult>();
            foreach (var request in requests)
            {
                var cached = File.Exists(request.DestinationPath);
                File.WriteAllBytes(request.DestinationPath, new byte[request.ExpectedSize!.Value]);
                results.Add(new(true, request.DestinationPath, request.ExpectedSize.Value, request.Sha256, request.Url, false, cached, 1, null));
            }

            return Task.FromResult<IReadOnlyList<DownloadResult>>(results);
        }

        public Task<DownloadResult> DownloadAsync(
            DownloadRequest request, IProgress<DownloadProgress>? progress, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public void Dispose()
        {
        }
    }

    private sealed class CountingInstaller : IRuntimeInstaller
    {
        public Task<InstallResult> InstallAsync(
            InstallRequest request, IProgress<InstallProgress>? progress, CancellationToken cancellationToken) =>
            Task.FromResult(new InstallResult(true, 26_521, 4_660_000_000, 108, [], null, null));
    }

    private sealed record Seen(string Title, string Phase, bool Reused, ControlPreparation Preparation);

    private static readonly GpuAdapterInfo[] Boards =
    [
        new("1", "AMD Radeon(TM) 8060S Graphics", 0, 0x1002, 0x1586),
        new("2", Rx7600, 0, 0x1002, 0x7480),
        new("3", "NVIDIA GeForce RTX 3090", 0, 0x10DE, 0x2204),
    ];

    private async Task<(FirstRunViewModel Wizard, List<Seen> Seen, List<string> Log)> OpenAsync(
        string variant, string? board, IReadOnlyList<GpuAdapterInfo>? adapters = null, IDownloader? downloader = null)
    {
        File.WriteAllText(
            _paths.LedgerPath("python-embed"),
            """{"schema":1,"items":[{"kind":"python-embed","name":"python-embed","url":"https://example.invalid/p.zip","sha256":"aa","size":100}]}""");
        File.WriteAllText(
            _paths.LedgerPath("runtime-" + variant),
            """{"schema":1,"items":[{"kind":"wheel","name":"torch","url":"https://example.invalid/t.whl","sha256":"bb","size":3000000}]}""");
        Ruling121Tree.MakeModelsLedger(_paths);

        var seen = new List<Seen>();
        FirstRunViewModel wizard = null!;
        var preparation = _tracker = new PreparationTracker();
        void Peek() => seen.Add(new(wizard.StepTitle, wizard.PhaseText, wizard.ModelsReusedVisible, preparation.Snapshot()));
        wizard = new FirstRunViewModel(
            _paths, new LauncherSettings { Variant = variant, GpuName = board }, new JsonSettingsStore(_paths.SettingsPath),
            new DriverRequirement(), () => downloader ?? new PlacingDownloader(Peek), static () => new CountingInstaller(),
            static _ => Task.FromResult(true));
        wizard.ModelFetcher = (_, _) =>
        {
            Peek();
            Ruling121Tree.MakeModelCache(_paths);
            return Task.FromResult<ModelFetchOutcome>(true);
        };
        if (downloader is ReportingDownloader reporting)
        {
            reporting.Peek = () => (_seenStage, _seenLabel) = (preparation.Snapshot().Stage, preparation.Snapshot().Label);
        }

        wizard.AttachPreparation(preparation);
        wizard.GpuAdapters = () => adapters ?? Boards;
        await wizard.RefreshDriverAsync();
        var log = new List<string>();
        wizard.LogSink = log.Add;
        return (wizard, seen, log);
    }

    [Fact]
    public async Task GPUを足した回は_その板用のROCmだけを落とすと言う()
    {
        Ruling121Tree.MakeModelsLedger(_paths);
        Ruling121Tree.MakeModelCache(_paths); // 声のデータは もう在る
        var (wizard, seen, log) = await OpenAsync("rocm-gfx1102", Rx7600);
        Assert.Equal(
            "これから、" + RocmParts + "、約 4 MB をダウンロードします。数分かかります（回線の速さによります）。\n" + Reused, wizard.PlanText);
        Assert.Contains("・声のデータ （今ある物を使います）", wizard.SizeText, StringComparison.Ordinal);

        wizard.Accepted = true;
        await wizard.NextAsync();
        await wizard.NextAsync();
        Assert.True(wizard.Step is FirstRunStep.Done, wizard.Message);

        Assert.Equal("ROCm をダウンロードしています", seen[0].Title);
        Assert.Equal(RocmParts + "をダウンロードしています。", seen[0].Phase);
        Assert.True(seen[0].Reused);
        Assert.Equal("downloading_runtime", seen[0].Preparation.Stage);
        Assert.Equal("「Radeon RX 7600」用の ROCm をダウンロードしています", seen[0].Preparation.Label);
        Assert.Equal(RocmParts, seen[0].Preparation.Download!.Label);
        Assert.Equal(3_000_100, seen[0].Preparation.Download!.TotalBytes);

        // 声のデータの段＝落としているとは、題でも口でも言わない。
        Assert.Equal("準備しています", seen[1].Title);
        Assert.StartsWith("声のデータを確かめています（", seen[1].Phase, StringComparison.Ordinal);
        Assert.True(seen[1].Reused);
        Assert.Equal("checking_files", seen[1].Preparation.Stage);
        Assert.Equal("使えます。", wizard.StepTitle);

        string[] expected =
        [
            RocmParts + "をダウンロードします。",
            "ROCm の部品をダウンロードしました（2 個）。",
            "展開しました（26,521 個・4.34 GiB）。",
            "声のデータは、今ある物を使います（ダウンロードなし）。",
            "準備が終わりました。",
        ];
        Assert.Equal(expected, log.Where(expected.Contains));
        Assert.DoesNotContain(wizard.Trail, static l => l.Contains("モデル", StringComparison.Ordinal) || l.Contains("実行系", StringComparison.Ordinal));
        Assert.DoesNotContain("声のデータをダウンロードしました。", log);
    }

    [Theory]
    [InlineData("cu130", "NVIDIA GeForce RTX 3090", "「NVIDIA GeForce RTX 3090」用の CUDA（この GPU を動かすための部品）", "CUDA の部品をダウンロードしました（2 個）。")]
    [InlineData("cpu", null, "CPU 用の部品", "CPU 用の部品をダウンロードしました（2 個）。")]
    public async Task まったく新しい機体は_部品と声のデータの両方を落とすと言う(string variant, string? board, string parts, string fetched)
    {
        var (wizard, seen, log) = await OpenAsync(variant, board);
        Assert.Equal(FirstRunViewModel.PlanLineFor(variant, board), wizard.PlanText);
        Assert.Contains(parts + "と声のデータ、合わせて約 ", wizard.PlanText, StringComparison.Ordinal);
        wizard.Accepted = true;
        await wizard.NextAsync();
        await wizard.NextAsync();
        Assert.True(wizard.Step is FirstRunStep.Done, wizard.Message);

        Assert.False(seen[0].Reused);
        Assert.Equal(parts, seen[0].Preparation.Download!.Label);
        Assert.Equal("声のデータをダウンロードしています", seen[1].Title);
        Assert.Equal("声のデータをダウンロードしています", seen[1].Preparation.Label);
        Assert.Equal("声のデータ", seen[1].Preparation.Download!.Label);
        Assert.Contains(parts + "をダウンロードします。", log);
        Assert.Contains(fetched, log);
        Assert.Contains("声のデータをダウンロードしました。", log);
        Assert.DoesNotContain("声のデータは、今ある物を使います（ダウンロードなし）。", log);
    }

    [Fact]
    public async Task 部品の原檔がもう在る回は_ダウンロードしたと言わない()
    {
        Ruling121Tree.MakeModelsLedger(_paths);
        Ruling121Tree.MakeModelCache(_paths);
        var (first, _, _) = await OpenAsync("rocm-gfx1102", Rx7600);
        var plan = FirstRunViewModel.TryPlan(_paths, "rocm-gfx1102", skipVcRedist: true)!;
        foreach (var request in Services.Ledger.FetchPlanner.ToDownloadRequests(plan, _paths.DownloadCacheDir))
        {
            File.WriteAllBytes(request.DestinationPath, new byte[request.ExpectedSize!.Value]);
        }

        var (wizard, seen, log) = await OpenAsync("rocm-gfx1102", Rx7600);
        GC.KeepAlive(first);
        Assert.Equal(AcquisitionText.NothingToFetch, wizard.PlanText);
        wizard.Accepted = true;
        await wizard.NextAsync();
        await wizard.NextAsync();
        Assert.Equal("準備しています", seen[0].Title);
        Assert.Equal(AcquisitionText.Checking, seen[0].Phase);
        Assert.Contains(AcquisitionText.RuntimeAlreadyFetched, log);
        Assert.DoesNotContain(log, static l => l.Contains("ダウンロードしました", StringComparison.Ordinal));
    }

    [Fact]
    public async Task 在るはずの声のデータを落とし直した回は_画面も口も記録もダウンロードと言う()
    {
        Ruling121Tree.MakeModelsLedger(_paths);
        Ruling121Tree.MakeModelCache(_paths);
        var (wizard, _, log) = await OpenAsync("rocm-gfx1102", Rx7600);
        (string Title, bool Reused, string Stage)? during = null;
        wizard.ModelFetcher = async (progress, _) =>
        {
            progress.Report(new ModelFetchProgress("x") { DoneBytes = 8, TotalBytes = 16 });
            for (var i = 0; i < 500 && wizard.ModelsReusedVisible; i++)
            {
                await Task.Delay(10); // 報せが画面へ着くまで
            }

            during = (wizard.StepTitle, wizard.ModelsReusedVisible, _tracker!.Snapshot().Stage);
            return true;
        };
        await RunAsync(wizard);
        Assert.Equal(("声のデータをダウンロードしています", false, "downloading_model"), during);
        Assert.Contains("声のデータをダウンロードしました。", log);
        Assert.DoesNotContain("声のデータは、今ある物を使います（ダウンロードなし）。", log);
    }

    [Fact]
    public async Task 揃っていたはずの部品を落とし直す回は_題と1行を名乗り直す()
    {
        await PrepareCachedAsync();
        (string Title, string Phase)? during = null;
        FirstRunViewModel wizard = null!;
        var (opened, _, _) = await OpenAsync("rocm-gfx1102", Rx7600, downloader: new ReportingDownloader(async progress =>
        {
            progress.Report(new DownloadProgress("t.whl", DownloadPhase.Downloading, 1, 3_000_000, 0, null, 1, null) { FileKey = "t.whl" });
            for (var i = 0; i < 500 && wizard.StepTitle == "準備しています"; i++)
            {
                await Task.Delay(10);
            }

            during = (wizard.StepTitle, wizard.PhaseText);
        }));
        wizard = opened;
        await RunAsync(wizard);
        Assert.Equal(("ROCm をダウンロードしています", RocmParts + "をダウンロードしています。"), during);
        Assert.Equal("downloading_runtime", _seenStage);
        Assert.Equal("「Radeon RX 7600」用の ROCm をダウンロードしています", _seenLabel);
    }

    /// <summary>声のデータの一覧が読めない回＝落としたとも、在ったとも言い切らない。</summary>
    [Fact]
    public async Task 声のデータの在否を確かめられない回は_用意ができたとだけ言う()
    {
        var (wizard, _, log) = await OpenAsync("rocm-gfx1102", Rx7600);
        File.WriteAllText(_paths.LedgerPath("models"), "こわれた");
        await RunAsync(wizard);
        Assert.Contains(AcquisitionText.ModelsReadyLog, log);
        Assert.DoesNotContain("声のデータをダウンロードしました。", log);
        Assert.DoesNotContain("声のデータは、今ある物を使います（ダウンロードなし）。", log);
    }

    // ---- Microsoft の部品（truth-4） ----------------------------------------------

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // GPU の部品は全部手元に在る
    public async Task Microsoftの部品を落としている間はそう名乗り_済んだら戻す(bool cached)
    {
        if (cached)
        {
            await PrepareCachedAsync();
        }

        var (wizard, seen, log) = await OpenAsync("rocm-gfx1102", Rx7600);
        (string Title, string Phase, string? Label, string? Item)? during = null;
        wizard.VcRedistRunner = async (_, progress, _) =>
        {
            progress.Report(new DownloadProgress("vc_redist.x64.exe", DownloadPhase.Downloading, 1, 100, 0, null, 1, null) { FileKey = "vc" });
            for (var i = 0; i < 500 && !wizard.StepTitle.StartsWith("Microsoft", StringComparison.Ordinal); i++)
            {
                await Task.Delay(10);
            }

            var shot = _tracker!.Snapshot();
            during = (wizard.StepTitle, wizard.PhaseText, shot.Label, shot.Download?.Label);
            return null;
        };
        await RunAsync(wizard);
        const string Parts = "Microsoft の部品をダウンロードしています";
        Assert.Equal((Parts, Parts + "。", Parts, "Microsoft の部品"), during);

        // その後の、GPU の部品の段。
        Assert.Equal(cached ? "準備しています" : "ROCm をダウンロードしています", seen[0].Title);
        Assert.Equal(cached ? "checking_files" : "downloading_runtime", seen[0].Preparation.Stage);
        Assert.Equal(
            cached ? "必要な物を確かめています" : "「Radeon RX 7600」用の ROCm をダウンロードしています", seen[0].Preparation.Label);
        Assert.Contains(cached ? AcquisitionText.RuntimeAlreadyFetched : RocmParts + "をダウンロードします。", log);
    }

    // ---- 板の名（truth-5・tests-5） ------------------------------------------------

    [Fact]
    public async Task 設定に前の板の名が残っていても_一覧の板の名で言う()
    {
        var (wizard, _, _) = await OpenAsync("rocm-gfx1102", "AMD Radeon(TM) 8060S Graphics");
        Assert.StartsWith("これから、" + RocmParts, wizard.PlanText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 板の一覧が読めない回は_設定の板の名を使わない()
    {
        var (wizard, seen, _) = await OpenAsync("rocm-gfx1102", "AMD Radeon(TM) 8060S Graphics", adapters: []);
        Assert.StartsWith("これから、ROCm（Radeon を動かすための部品）", wizard.PlanText, StringComparison.Ordinal);
        await RunAsync(wizard);
        Assert.Equal("ROCm（Radeon を動かすための部品）をダウンロードしています", seen[0].Preparation.Label);
        Assert.DoesNotContain("8060S", seen[0].Phase + seen[0].Preparation.Download!.Label, StringComparison.Ordinal);
    }

    // ---- 空き（truth-2・truth-3・tests-2） ------------------------------------------

    /// <summary>一覧の大きさだけを本物に近づけた機体（部品 2 GB・声のデータ 3.5 GB）。檔は置かない。</summary>
    private void WriteBigLedgers(string variant, long runtime = 2_000_000_000, long models = 3_500_000_000)
    {
        File.WriteAllText(
            _paths.LedgerPath("python-embed"),
            """{"schema":1,"items":[{"kind":"python-embed","name":"python-embed","url":"https://example.invalid/p.zip","sha256":"aa","size":100}]}""");
        File.WriteAllText(
            _paths.LedgerPath("runtime-" + variant),
            """{"schema":1,"items":[{"kind":"wheel","name":"torch","url":"https://example.invalid/t.whl","sha256":"bb","size":SIZE}]}"""
                .Replace("SIZE", runtime.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal));
        File.WriteAllText(
            _paths.LedgerPath("models"),
            """{"schema":1,"name":"models","repos":[{"kind":"hf-repo","role":"checkpoint","repo":"a/b","revision":"r","files":[{"path":"big","size":SIZE},{"path":"small","size":8}]}]}"""
                .Replace("SIZE", models.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal));
    }

    [Fact]
    public void 要る空きは_もう手元に在る物を引いて数える()
    {
        const string Variant = "rocm-gfx1102";
        const long Runtime = 2_000_000_000;
        WriteBigLedgers(Variant);
        var settings = new LauncherSettings { Variant = Variant };
        AcquisitionNeed Need() => FirstRunViewModel.NeedFor(_paths, settings, Variant)!;
        var factor = Services.Ledger.FetchPlanner.ExpansionFactorFor(Variant).Factor;
        var expanded = (long)((Runtime + 100) * factor);

        Assert.Equal(Runtime + 100 + expanded + 3_500_000_008, Need().DiskBytes);

        // 途中まで落ちた原檔（.part）。
        File.WriteAllBytes(Path.Combine(_paths.DownloadCacheDir, "t.whl.part"), new byte[1000]);
        Assert.Equal(Runtime + 100 + expanded - 1000 + 3_500_000_008, Need().DiskBytes);

        // 出来上がった原檔。
        File.WriteAllBytes(Path.Combine(_paths.DownloadCacheDir, "p.zip"), new byte[100]);
        Assert.Equal(Runtime + expanded - 1000 + 3_500_000_008, Need().DiskBytes);

        // 声のデータの、もう在る檔と、途中まで落ちた檔。
        var hub = Path.Combine(_paths.HfHomeDir, AcquisitionCheck.HubSubdirectory);
        var small = AcquisitionCheck.SnapshotPath(hub, "a/b", "r", "small");
        Directory.CreateDirectory(Path.GetDirectoryName(small)!);
        File.WriteAllBytes(small, new byte[8]);
        File.WriteAllBytes(Path.Combine(hub, "x.incomplete"), new byte[500]);
        Assert.Equal(3_500_000_000 - 500, Need().ModelDiskBytes);
        Assert.Equal(3_500_000_000, Need().ModelBytes);
    }

    [Theory]
    [InlineData(20_000_000, true)]  // 部品だけなら足り、声のデータまで数えると足りない
    [InlineData(11_000_000, false)]
    public async Task 声のデータが在る機体は_部品の分だけ空いていれば進む(long free, bool goes)
    {
        Ruling121Tree.MakeModelsLedger(_paths);
        Ruling121Tree.MakeModelCache(_paths);
        var (wizard, seen, _) = await OpenAsync("rocm-gfx1102", Rx7600);
        wizard.FreeBytesReader = _ => free; // 要るのは 3 MB＋展開した後の約 9 MB
        await RunAsync(wizard);
        Assert.Equal(goes, seen.Count > 0);
        if (goes)
        {
            Assert.True(wizard.Step is FirstRunStep.Done, wizard.Message);
            return;
        }

        Assert.Equal(
            "ディスクの空きが足りません。準備には空き 約 1 GB が要ります。要らないファイルを消してから〔もう一度〕を押してください。",
            wizard.Message);
        Assert.Equal("disk_full", _tracker!.Snapshot().Failure!.Code);
    }

    [Fact]
    public void 空きが足りない断りは_これから要る量で言う()
    {
        Assert.Equal(
            "ディスクの空きが足りません。準備には空き 約 7 GB が要ります。要らないファイルを消してから〔もう一度〕を押してください。",
            FirstRunViewModel.FreeSpaceLineFor("rocm-gfx1102", 6_560_000_000));
        Assert.Equal(
            FirstRunViewModel.FreeSpaceLineFor("rocm-gfx1102", 6_560_000_000),
            FirstRunViewModel.DownloadFailureLine(DownloadFailureKind.DiskFull, "rocm-gfx1102", 6_560_000_000));
        Assert.Equal(FirstRunViewModel.FreeSpaceLine, FirstRunViewModel.FreeSpaceLineFor("rocm-gfx1102", null));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task 途中で空きが尽きた断りも_残りに要る量で言う(bool runtime)
    {
        var (wizard, _, _) = await OpenAsync(
            "rocm-gfx1102", Rx7600, downloader: runtime ? new FullDiskDownloader() : null);
        wizard.FreeBytesReader = static _ => long.MaxValue;
        wizard.ModelFetcher = static (_, _) => Task.FromResult(new ModelFetchOutcome(false, DownloadFailureKind.DiskFull));
        await RunAsync(wizard);
        Assert.Equal(runtime ? FirstRunStep.Download : FirstRunStep.Models, wizard.Step);
        Assert.Contains("空き 約 1 GB が要ります", wizard.Message, StringComparison.Ordinal); // 決まった字の 約 12 GB ではない
    }

    // ---- 「使う GPU」の註（truth-1・tests-1） ----------------------------------------

    private const string Rtx = "NVIDIA GeForce RTX 3090";

    private MainViewModel NewMain(LauncherSettings settings)
    {
        AppServices.GpuEnumerator = null;
        return new MainViewModel(
            _paths, settings, new JsonSettingsStore(_paths.SettingsPath), new CorrectionThreeTree.SilentPlayer(),
            gpuAdapters: new FakeAdapters());
    }

    private sealed class FakeAdapters : IGpuAdapterInfoSource
    {
        public IReadOnlyList<GpuAdapterInfo> Adapters() => Boards;
    }

    private async Task<string> NoteAsync(string name)
    {
        var main = NewMain(new LauncherSettings { Variant = "rocm-gfx1151" });
        GpuEntry Entry(string board, string vendor, string? arch, string? variant) => new(
            "id-" + board, board, vendor, null, 8L << 30, false, Usable: false, Verified: true, null,
            ControlContract.GpuRuntimeNotInstalled, false, false, null, arch) { Variant = variant };
        main.GpuPicker.Attach(
            (_, _) => Task.FromResult<IReadOnlyList<GpuEntry>>(
                [Entry(Rtx, "nvidia", null, null), Entry(Rx7600, "amd", "gfx1102", "rocm-gfx1102")]),
            static _ => Task.FromResult<string?>(null),
            static () => new CpuFastPick(NeedsAcquisition: true, Selected: false));
        await main.GpuPicker.RefreshAsync();
        main.GpuPicker.Selected = main.GpuPicker.Rows.Single(r => r.Name == name);
        return main.GpuPicker.SelectedNote;
    }

    [Fact]
    public async Task 使うGPUの註_v4だけ在る機体でCPU高速_部品と声のデータの両方を言う()
    {
        WriteBigLedgers("cu130");
        File.WriteAllText(
            _paths.LedgerPath("runtime-cpu-fast"),
            """{"schema":1,"items":[{"kind":"wheel","name":"n","url":"https://example.invalid/n.whl","sha256":"bb","size":17000000}]}""");
        File.WriteAllText(
            _paths.LedgerPath("models-v5"),
            """{"schema":1,"name":"models-v5","repos":[{"kind":"hf-repo","role":"checkpoint","repo":"a/b","revision":"r","files":[{"path":"FILE","size":1760000000,"sha256":"cc","url":"https://example.invalid/v5"}]}]}"""
                .Replace("FILE", AppPaths.CpuFastModelFileName, StringComparison.Ordinal));
        Assert.Equal(
            UiStrings.GpuPickerCpuNote
            + "\n「CPU（高速）」用の部品と声のデータ、合わせて約 1.8 GB をダウンロードします。数分かかります（回線の速さによります）。",
            await NoteAsync("CPU（高速）"));

        // 部品は入っていて、声のデータだけが無い。
        MakeSoundRuntime("cpu-fast", "n-1.dist-info");
        Assert.EndsWith("\n声のデータ、約 1.8 GB をダウンロードします。数分かかります（回線の速さによります）。", await NoteAsync("CPU（高速）"), StringComparison.Ordinal);
    }

    private void MakeSoundRuntime(string variant, params string[] distInfos)
    {
        var dir = Path.Combine(_paths.RuntimeRoot, variant);
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, AppPaths.PythonExeName), []);
        foreach (var name in distInfos)
        {
            Directory.CreateDirectory(Path.Combine(dir, "site-packages", name));
        }
    }

    [Fact]
    public async Task 使うGPUの註_v4の無い機体でRTX_声のデータの分まで量を言う()
    {
        WriteBigLedgers("cu130");
        Assert.Equal(
            "「NVIDIA GeForce RTX 3090」用の CUDA（この GPU を動かすための部品）と声のデータ、合わせて約 5.6 GB をダウンロードします。"
            + "10 分ほどかかります（回線の速さによります）。",
            await NoteAsync(Rtx));
    }

    [Fact]
    public async Task 使うGPUの註_声のデータが在る機体でRadeonを足す_部品だけを言う()
    {
        WriteBigLedgers("rocm-gfx1102", runtime: 1_640_000_000);
        Ruling121Tree.MakeModelsLedger(_paths);
        Ruling121Tree.MakeModelCache(_paths);
        Assert.Equal(
            RocmParts + "、約 1.6 GB をダウンロードします。数分かかります（回線の速さによります）。\n" + Reused, await NoteAsync(Rx7600));
    }

    // ---- 入れ直しの道（tests-3） ------------------------------------------------------

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task 入れ直しでも_口はその板用のROCmと名乗る(bool differential)
    {
        const string Variant = "rocm-gfx1102";
        const string Wheel = """{"kind":"wheel","name":"NAME","url":"https://example.invalid/NAME-1.whl","sha256":"SHA","size":SIZE,"license":"MIT"}""";
        static string Item(string name, string sha, int size) => Wheel
            .Replace("NAME", name, StringComparison.Ordinal).Replace("SHA", sha, StringComparison.Ordinal)
            .Replace("SIZE", size.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
        static string Ledger(string sha) =>
            "{\"schema\":1,\"items\":[" + string.Join(",", Item("a", sha, 1000), Item("b", "cc", 200), Item("c", "dd", 300)) + "]}";
        WriteBigLedgers(Variant);
        File.WriteAllText(_paths.LedgerPath("runtime-" + Variant), Ledger("bb"));
        MakeSoundRuntime(Variant, "a-1.dist-info", "b-1.dist-info", "c-1.dist-info");
        File.WriteAllText(Services.Ledger.RuntimeStamp.AppliedLedgerPath(_paths, Variant), Ledger("old"));

        // 設定には前の板の名が残っている＝一覧の板の名で言う。
        var settings = new LauncherSettings
        {
            Variant = Variant, GpuName = "AMD Radeon(TM) 8060S Graphics", DifferentialUpdate = differential, FirstRunCompleted = true,
        };
        settings.SetRuntimeStamp(Variant, "0123456789abcdef", "v1");
        MainViewModel main = null!;
        var shots = new List<ControlPreparation>();
        AppServices.Downloader = new PlacingDownloader(() => shots.Add(main.Preparation.Snapshot()));
        AppServices.RuntimeInstaller = new CountingInstaller();
        main = NewMain(settings);
        await main.RebuildRuntimeAsync();

        Assert.Equal(differential, main.Status.LogText.Contains(UiStrings.DifferentialStarting, StringComparison.Ordinal));
        Assert.NotEmpty(shots);
        Assert.All(shots, static shot =>
        {
            Assert.Equal("downloading_runtime", shot.Stage);
            Assert.Equal("「Radeon RX 7600」用の ROCm をダウンロードしています", shot.Label);
            Assert.Equal(RocmParts, shot.Download!.Label);
        });
    }

    // ---- 手 ----------------------------------------------------------------------

    private string? _seenStage;
    private string? _seenLabel;

    /// <summary>GPU の部品の原檔と声のデータが、全部手元に在る。</summary>
    private async Task PrepareCachedAsync()
    {
        Ruling121Tree.MakeModelsLedger(_paths);
        Ruling121Tree.MakeModelCache(_paths);
        await OpenAsync("rocm-gfx1102", Rx7600); // 一覧を置く
        var plan = FirstRunViewModel.TryPlan(_paths, "rocm-gfx1102", skipVcRedist: true)!;
        foreach (var request in Services.Ledger.FetchPlanner.ToDownloadRequests(plan, _paths.DownloadCacheDir))
        {
            File.WriteAllBytes(request.DestinationPath, new byte[request.ExpectedSize!.Value]);
        }
    }

    private static async Task RunAsync(FirstRunViewModel wizard)
    {
        wizard.Accepted = true;
        await wizard.NextAsync();
        await wizard.NextAsync();
    }

    /// <summary>落としている報せを出してから、落とせたと答える取り手。</summary>
    private sealed class ReportingDownloader(Func<IProgress<DownloadProgress>, Task> during) : IDownloader
    {
        public Action? Peek { get; set; }

        public async Task<IReadOnlyList<DownloadResult>> DownloadAllAsync(
            IReadOnlyList<DownloadRequest> requests, IProgress<DownloadProgress>? progress, CancellationToken cancellationToken)
        {
            await during(progress!);
            Peek?.Invoke();
            return [.. requests.Select(static r => new DownloadResult(true, r.DestinationPath, 1, r.Sha256, r.Url, false, false, 1, null))];
        }

        public Task<DownloadResult> DownloadAsync(
            DownloadRequest request, IProgress<DownloadProgress>? progress, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public void Dispose()
        {
        }
    }

    private sealed class FullDiskDownloader : IDownloader
    {
        public Task<IReadOnlyList<DownloadResult>> DownloadAllAsync(
            IReadOnlyList<DownloadRequest> requests, IProgress<DownloadProgress>? progress, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<DownloadResult>>(
                [new DownloadResult(false, "x", 0, null, null, false, false, 1, "full") { Failure = DownloadFailureKind.DiskFull }]);

        public Task<DownloadResult> DownloadAsync(
            DownloadRequest request, IProgress<DownloadProgress>? progress, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public void Dispose()
        {
        }
    }
}
