using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using IrodoriTtsYwk.Launcher.Contracts;
using IrodoriTtsYwk.Launcher.Services.Control;
using IrodoriTtsYwk.Launcher.Services.Gpu;
using IrodoriTtsYwk.Launcher.Services.Ledger;
using IrodoriTtsYwk.Launcher.Services.Models;
using IrodoriTtsYwk.Launcher.Services.Server;
using IrodoriTtsYwk.Launcher.ViewModels;
using Xunit;

namespace IrodoriTtsYwk.Launcher.Tests;

/// <summary>
/// CPU（高速）の声のデータ（v5・1 檔）の取得と検分（<c>docs/design/cpu-fast.md</c> §7）。
/// 眼目は 2 つ＝<b>相手の系統のモデルを取らせない</b>ことと、<b>検証した檔だけを、子に渡す路へ置く</b>こと。
/// 取得は手元の HTTP サーバに撃つ（外へは 1 バイトも出ない）。
/// </summary>
[Collection(AppServicesCollection.Name)]
public sealed partial class CpuFastModelTests : IDisposable
{
    private const string Fast = RuntimeVariants.CpuFast;
    private const string V5Repo = "sakasegawa/Irodori-TTS-v5-Small-PDD-4step-GGUF";
    private const string RouteV5 = "v5.gguf";

    private readonly string _root = TestArchives.NewTempDir("cpufast-model");
    private readonly TestHttpServer _http = new();
    private readonly AppPaths _paths;

    public CpuFastModelTests()
    {
        _paths = new AppPaths(
            Path.Combine(_root, "install"), Path.Combine(_root, "app"), Path.Combine(_root, "data", "runtime"),
            Path.Combine(_root, "data"), developerMode: true)
        {
            HasAvx2 = true,
        };
        Directory.CreateDirectory(_paths.LedgerDir);
        Directory.CreateDirectory(_paths.DataDir);
    }

    public void Dispose()
    {
        AppServices.Reset();
        _http.Dispose();
        TestArchives.Remove(_root);
    }

    // ---- 材料 ----------------------------------------------------------------

    private static string LedgerJson(string url, string? sha256, long size, string? file = null) =>
        """
        {"schema":1,"name":"models-v5","repos":[{"kind":"hf-repo","role":"checkpoint","repo":"REPO",
         "revision":"555e378bc9b97d75ea17888bfc2c03dcd256d479","file_count":1,"total_bytes":SIZE,
         "files":[{"path":"FILE","size":SIZE,"sha256":SHA,"verify":"sha256","url":"URL"}]}]}
        """
            .Replace("REPO", V5Repo, StringComparison.Ordinal)
            .Replace("FILE", file ?? AppPaths.CpuFastModelFileName, StringComparison.Ordinal)
            .Replace("SIZE", size.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("SHA", sha256 is null ? "null" : "\"" + sha256 + "\"", StringComparison.Ordinal)
            .Replace("URL", url, StringComparison.Ordinal);

    /// <summary>手元のサーバの本文を指す v5 の台帳を置く。</summary>
    private void WriteV5Ledger(byte[] body) => File.WriteAllText(
        _paths.LedgerPath("models-v5"),
        LedgerJson(_http.Url(RouteV5), TestArchives.Sha256Of(body), body.Length));

    private static HttpDownloader Downloader() =>
        new(HttpDownloader.CreateDefaultClient(), ownsClient: true) { ProgressInterval = TimeSpan.Zero };

    private void PlaceModel(byte[] body)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_paths.CpuFastModelPath)!);
        File.WriteAllBytes(_paths.CpuFastModelPath, body);
    }

    private void PlaceExe()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_paths.CpuFastExePath)!);
        File.WriteAllBytes(_paths.CpuFastExePath, [1]);
    }

    private sealed class Sink<T>(List<T> into) : IProgress<T>
    {
        public void Report(T value)
        {
            lock (into)
            {
                into.Add(value);
            }
        }
    }

    // ---- 台帳 ----------------------------------------------------------------

    [Fact]
    public void 注文は台帳の1檔を子に渡すのと同じ路へ()
    {
        var request = CpuFastModelFetcher.RequestFor(
            LedgerReader.ParseModels(LedgerJson("https://example.invalid/m", "ab", 7), "models-v5"), _paths);

        Assert.Equal(_paths.CpuFastModelPath, request.DestinationPath);
        Assert.Equal(
            request.DestinationPath,
            ServerEnvironment.Build(new LauncherSettings { Variant = Fast }, _paths, null)["YWK_CPU_FAST_MODEL"]);
        Assert.Equal("ab", request.Sha256);
        Assert.Equal(7, request.ExpectedSize);
        Assert.Equal("https://example.invalid/m", request.Url);
        Assert.Null(request.FallbackUrl);
    }

    [Fact]
    public void 検証できない台帳と檔名の違う台帳は断る()
    {
        string[] broken =
        [
            LedgerJson("https://example.invalid/m", null, 7),
            LedgerJson("https://example.invalid/m", "ab", 0),
            LedgerJson(string.Empty, "ab", 7),
            LedgerJson("https://example.invalid/m", "ab", 7, "Irodori-TTS-1.3B-PDD-4step-v5-F16.gguf"),
        ];
        foreach (var json in broken)
        {
            Assert.Throws<LedgerException>(() => CpuFastModelFetcher.FileIn(LedgerReader.ParseModels(json)));
        }

        var error = Assert.Throws<LedgerException>(() => LedgerReader.ParseModels("""{"repos":[]}""", "models-v5"));
        Assert.Contains("models-v5.json", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void 実物のv5の台帳が読め_量の字とも合う()
    {
        if (RepoLedger.RepoRoot() is not { } repo || !File.Exists(Path.Combine(repo, "ledger", "models-v5.json")))
        {
            return;
        }

        var paths = new AppPaths(repo, repo, Path.Combine(_root, "r"), Path.Combine(_root, "d"), true);
        var request = CpuFastModelFetcher.RequestFor(new LedgerReader(paths.LedgerDir).ReadModels(Fast), paths);
        Assert.Equal(1_759_757_216, request.ExpectedSize);
        Assert.Equal("33b87bec3b9bcc7d777b7ecdaebd2b987584883098e119949f9aaf40cb3ad25d", request.Sha256);
        Assert.StartsWith("https://huggingface.co/" + V5Repo + "/resolve/", request.Url, StringComparison.Ordinal);
        Assert.EndsWith("/" + AppPaths.CpuFastModelFileName, request.Url, StringComparison.Ordinal);

        // 画面の「約 1.8 GB」「空き 約 2 GB」は、この計画の数を丸めた物である。
        var plan = FirstRunViewModel.TryPlan(paths, Fast, skipVcRedist: false)!;
        Assert.InRange(plan.TotalBytes, 1_750_000_000, 1_849_999_999);
        Assert.InRange(plan.EstimatedPeakDiskBytes, 1_750_000_000, 2_000_000_000);
        Assert.Contains("約 1.8 GB", FirstRunViewModel.PlanLineFor(Fast), StringComparison.Ordinal);
        Assert.Contains("約 1.8 GB", FirstRunViewModel.NoticesSummaryFor(Fast), StringComparison.Ordinal);
        Assert.Contains("約 2 GB", FirstRunViewModel.FreeSpaceLineFor(Fast), StringComparison.Ordinal);
    }

    // ---- 取得 ----------------------------------------------------------------

    [Fact]
    public async Task 落として検証して置き_進みはバイトで届く()
    {
        var body = TestHttpServer.Payload(200_000, 3);
        _http.MapBytes(RouteV5, body);
        WriteV5Ledger(body);
        var seen = new List<DownloadProgress>();

        using var downloader = Downloader();
        var result = await new CpuFastModelFetcher(downloader, _paths)
            .FetchAsync(new Sink<DownloadProgress>(seen), CancellationToken.None);

        Assert.True(result.Ok, result.Message);
        Assert.Equal(body.Length, result.Bytes);
        Assert.Equal(body, await File.ReadAllBytesAsync(_paths.CpuFastModelPath));
        Assert.False(File.Exists(_paths.CpuFastModelPath + ".part"));
        Assert.Contains(seen, p => p.Phase is DownloadPhase.Downloading && p.TotalBytes == body.Length);
        Assert.Equal(1.0, seen[^1].Fraction);

        // 取った側が写しを置く＝次の版で中身が動いた事を見分ける材料。
        Assert.True(File.Exists(ModelDiff.AppliedLedgerPath(_paths, Fast)));
        Assert.Empty(AcquisitionCheck.MissingModelFiles(_paths, Fast));

        // 2 度目は 1 バイトも落とさない。
        Assert.True((await new CpuFastModelFetcher(downloader, _paths).FetchAsync(null, CancellationToken.None)).Ok);
        Assert.Equal(1, _http.Hits(RouteV5));
    }

    [Fact]
    public async Task 途中で切れた檔は続きから取る()
    {
        var body = TestHttpServer.Payload(300_000, 5);
        _http.MapBytes(RouteV5, body);
        WriteV5Ledger(body);
        Directory.CreateDirectory(Path.GetDirectoryName(_paths.CpuFastModelPath)!);
        await File.WriteAllBytesAsync(_paths.CpuFastModelPath + ".part", body[..120_000]);
        var seen = new List<DownloadProgress>();

        using var downloader = Downloader();
        var result = await new CpuFastModelFetcher(downloader, _paths)
            .FetchAsync(new Sink<DownloadProgress>(seen), CancellationToken.None);

        Assert.True(result.Ok, result.Message);
        Assert.Equal(body, await File.ReadAllBytesAsync(_paths.CpuFastModelPath));
        Assert.Equal(120_000, seen.First(static p => p.Phase is DownloadPhase.Downloading).BytesReceived);
    }

    [Fact]
    public async Task 中身が違えば置かない()
    {
        var want = TestHttpServer.Payload(5_000, 1);
        _http.MapBytes(RouteV5, TestHttpServer.Payload(5_000, 9));
        WriteV5Ledger(want);

        using var downloader = Downloader();
        var result = await new CpuFastModelFetcher(downloader, _paths).FetchAsync(null, CancellationToken.None);

        Assert.False(result.Ok);
        Assert.Equal(ModelFetchExitCodes.DownloadFailed, result.ExitCode);
        Assert.False(File.Exists(_paths.CpuFastModelPath));
        Assert.False(File.Exists(ModelDiff.AppliedLedgerPath(_paths, Fast)));
        Assert.Single(AcquisitionCheck.MissingModelFiles(_paths, Fast));
    }

    [Fact]
    public async Task 台帳が無ければ取りに行かず理由を返す()
    {
        using var downloader = Downloader();
        var result = await new CpuFastModelFetcher(downloader, _paths).FetchAsync(null, CancellationToken.None);
        Assert.False(result.Ok);
        Assert.Equal(ModelFetchExitCodes.BadArguments, result.ExitCode);
        Assert.Contains("models-v5.json", result.Message, StringComparison.Ordinal);
    }

    // ---- 検分 ----------------------------------------------------------------

    [Fact]
    public void 相手の系統のモデルは足りないと言わない()
    {
        Ruling121Tree.MakeModelsLedger(_paths);
        var body = new byte[] { 1, 2, 3 };
        WriteV5Ledger(body);

        // どちらも無い＝それぞれ自分の分だけを名指す。
        Assert.Equal([V5Repo + ":" + AppPaths.CpuFastModelFileName], AcquisitionCheck.MissingModelFiles(_paths, Fast));
        foreach (var variant in new[] { "cu130", "cpu", "rocm-gfx1151" })
        {
            var missing = AcquisitionCheck.MissingModelFiles(_paths, variant);
            Assert.Equal(3, missing.Count);
            Assert.All(missing, static m => Assert.StartsWith(Ruling121Tree.Repo, m, StringComparison.Ordinal));
        }

        // v5 だけ在る
        PlaceModel(body);
        Assert.Empty(AcquisitionCheck.MissingModelFiles(_paths, Fast));
        Assert.Equal(3, AcquisitionCheck.MissingModelFiles(_paths, "cu130").Count);

        // v4 だけ在る
        File.Delete(_paths.CpuFastModelPath);
        Ruling121Tree.MakeModelCache(_paths);
        Assert.Single(AcquisitionCheck.MissingModelFiles(_paths, Fast));
        Assert.Empty(AcquisitionCheck.MissingModelFiles(_paths, "cu130"));
    }

    [Fact]
    public void 長さが違う檔と台帳が読めない回()
    {
        WriteV5Ledger([1, 2, 3]);
        PlaceModel([1, 2]);
        Assert.Single(AcquisitionCheck.MissingModelFiles(_paths, Fast));

        // 台帳が読めなくても在否は見る＝路は台帳に依らず、無ければ必ず起こせない。
        File.WriteAllText(_paths.LedgerPath("models-v5"), "{}");
        Assert.Empty(AcquisitionCheck.MissingModelFiles(_paths, Fast));
        File.Delete(_paths.CpuFastModelPath);
        Assert.Equal([AppPaths.CpuFastModelFileName], AcquisitionCheck.MissingModelFiles(_paths, Fast));
        Assert.Equal(0, CpuFastModelFetcher.MissingBytes(_paths));
    }

    [Fact]
    public async Task 長さが同じまま中身が新しくなった回を見落とさない()
    {
        // v5 の路には revision が無いので、長さだけでは見分けられない（量子化し直した檔は長さが同じ）。
        var first = TestHttpServer.Payload(4_000, 1);
        var second = TestHttpServer.Payload(4_000, 2);
        WriteV5Ledger(first);
        PlaceModel(first);
        Assert.True(ModelDiff.RecordAppliedIfReady(_paths, Fast));
        Assert.False(ModelDiff.RecordAppliedIfReady(_paths, Fast)); // もう同じ＝書かない

        WriteV5Ledger(second);
        Assert.Single(AcquisitionCheck.MissingModelFiles(_paths, Fast));
        Assert.Equal(4_000, CpuFastModelFetcher.MissingBytes(_paths));
        Assert.Equal(4_000, ModelDiff.PlanAgainstApplied(_paths, Fast).Bytes);

        // 揃っていない間は写しを置き直さない（置くと、古い檔を新しいと読んでしまう）。
        Assert.False(ModelDiff.RecordAppliedIfReady(_paths, Fast));
        Assert.Single(AcquisitionCheck.MissingModelFiles(_paths, Fast));

        _http.MapBytes(RouteV5, second);
        using var downloader = Downloader();
        Assert.True((await new CpuFastModelFetcher(downloader, _paths).FetchAsync(null, CancellationToken.None)).Ok);
        Assert.Equal(second, await File.ReadAllBytesAsync(_paths.CpuFastModelPath));
        Assert.Empty(AcquisitionCheck.MissingModelFiles(_paths, Fast));
        Assert.False(ModelDiff.PlanAgainstApplied(_paths, Fast).Any);
    }

    [Fact]
    public void 台帳の写しは系統ごとで_互いを潰さない()
    {
        Ruling121Tree.MakeModelsLedger(_paths);
        Ruling121Tree.MakeModelCache(_paths);
        WriteV5Ledger([1, 2, 3]);
        PlaceModel([1, 2, 3]);

        Assert.True(ModelDiff.RecordAppliedIfReady(_paths, "cu130"));
        Assert.True(ModelDiff.RecordAppliedIfReady(_paths, Fast));

        // v4 の写しの場所は今までと同じ＝入れてある機体の写しがそのまま効く。
        Assert.Equal(Path.Combine(_paths.HfHomeDir, ".ledger.json"), ModelDiff.AppliedLedgerPath(_paths, "cu130"));
        Assert.Equal(
            File.ReadAllText(_paths.LedgerPath("models")),
            File.ReadAllText(ModelDiff.AppliedLedgerPath(_paths, "cu130")));
        Assert.Equal(
            File.ReadAllText(_paths.LedgerPath("models-v5")),
            File.ReadAllText(ModelDiff.AppliedLedgerPath(_paths, Fast)));
        Assert.False(ModelDiff.RecordAppliedIfReady(_paths, "cu130"));
    }

    // ---- 計画と字 ------------------------------------------------------------

    /// <summary>一式の台帳 4 本（wheel は手元のサーバが出す）＋ v4 と v5 の台帳＋通知文＋実行ファイル。</summary>
    /// <param name="modelBytes">声のデータの長さ。</param>
    /// <param name="padding">wheel に足す、縮まない詰め物の長さ（ダウンロードの途中を観る試験用）。</param>
    private byte[] MakeWizardTree(int modelBytes = 150_000, int padding = 0)
    {
        void Item(string ledger, string kind, string name, string file, byte[] body)
        {
            _http.MapBytes(file, body);
            File.WriteAllText(
                _paths.LedgerPath(ledger),
                """{"schema":1,"items":[{"kind":"KIND","name":"NAME","url":"URL","sha256":"SHA","size":SIZE,"license":"x"}]}"""
                    .Replace("KIND", kind, StringComparison.Ordinal)
                    .Replace("NAME", name, StringComparison.Ordinal)
                    .Replace("URL", _http.Url(file), StringComparison.Ordinal)
                    .Replace("SHA", TestArchives.Sha256Of(body), StringComparison.Ordinal)
                    .Replace("SIZE", body.Length.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal));
        }

        var zips = Path.Combine(_root, "zips");
        Item("python-embed", "python-embed", "python", "python-embed.zip",
            File.ReadAllBytes(TestArchives.WritePythonEmbedZip(Path.Combine(zips, "p.zip"))));
        var wheel = File.ReadAllBytes(TestArchives.WriteZip(
            Path.Combine(zips, "w.whl"),
            new Dictionary<string, string>
            {
                ["h11/__init__.py"] = "x = 1\n",
                ["h11/padding.txt"] = Convert.ToBase64String(
                    System.Security.Cryptography.RandomNumberGenerator.GetBytes(padding)),
                ["h11-0.16.0.dist-info/METADATA"] = "Name: h11\nVersion: 0.16.0\n",
                ["h11-0.16.0.dist-info/RECORD"] = "h11/__init__.py,,\n",
            }));
        Item("runtime-cpu-fast", "wheel", "h11", "h11-0.16.0-py3-none-any.whl", wheel);
        Item("runtime-cpu", "wheel", "h11", "h11-0.16.0-py3-none-any.whl", wheel);
        Item("vc_redist", "installer", "vc_redist.x64", "VC_redist.x64.exe", [9, 9, 9]);

        Ruling121Tree.MakeModelsLedger(_paths);
        var model = TestHttpServer.Payload(modelBytes, 4);
        _http.MapBytes(RouteV5, model);
        WriteV5Ledger(model);

        Directory.CreateDirectory(_paths.LicensesDir);
        File.WriteAllText(_paths.FirstRunNoticesPath, "通知の本文", new UTF8Encoding(false));
        Directory.CreateDirectory(_paths.ServerDir);
        File.WriteAllText(
            _paths.PthTemplatePath, "python312.zip\n.\n@RUNTIME_DIR@/site-packages\n@APP_DIR@/server\n",
            new UTF8Encoding(false));
        PlaceExe();
        return model;
    }

    [Fact]
    public void 計画は自分の系統のモデルだけを数え_Microsoftの部品も載せない()
    {
        var model = MakeWizardTree();

        var fast = FirstRunViewModel.TryPlan(_paths, Fast, skipVcRedist: false)!;
        Assert.Equal(model.Length, fast.ModelBytes);
        Assert.Equal([V5Repo], fast.Stage(FetchStage.Models).Select(static s => s.Name));
        Assert.Empty(fast.Stage(FetchStage.VcRedist));
        Assert.Equal(2.79, fast.Expansion.Factor);

        var old = FirstRunViewModel.TryPlan(_paths, "cpu", skipVcRedist: false)!;
        Assert.Equal([Ruling121Tree.Repo], old.Stage(FetchStage.Models).Select(static s => s.Name));
        Assert.Single(old.Stage(FetchStage.VcRedist));

        // 画面の内訳にも Microsoft の部品は出ない。
        Assert.DoesNotContain(
            UiStrings.WizardSizeVcRedist.Trim('・', ' '),
            FirstRunViewModel.EstimateSizeText(_paths, Fast), StringComparison.Ordinal);
    }

    [Fact]
    public void 従来の動かし方の空きの字は動かず_アプリに入っている物の1文はCPU高速にだけ付く()
    {
        foreach (var variant in new[] { "cu130", "cpu", null })
        {
            Assert.Contains("10 分ほど", FirstRunViewModel.PlanLineFor(variant), StringComparison.Ordinal);
            Assert.DoesNotContain("irodori-cpu", FirstRunViewModel.NoticesSummaryFor(variant), StringComparison.Ordinal);
            Assert.Equal(FirstRunViewModel.FreeSpaceLine, FirstRunViewModel.FreeSpaceLineFor(variant));
        }

        // CPU（高速）は、量と時間が変わり、アプリに入っているプログラムの 1 文が後ろに付くだけ。
        Assert.StartsWith(
            FirstRunViewModel.NoticesSummaryFor("cu130").Replace("約 5.6 GB・10 分ほど", "約 1.8 GB・数分", StringComparison.Ordinal),
            FirstRunViewModel.NoticesSummaryFor(Fast), StringComparison.Ordinal);
        Assert.Contains("irodori-cpu", FirstRunViewModel.NoticesSummaryFor(Fast), StringComparison.Ordinal);
    }

    [Fact]
    public void バーの重みはCPU高速でも総和が1で逆行しない()
    {
        FirstRunStep[] steps =
            [FirstRunStep.Download, FirstRunStep.Install, FirstRunStep.Models, FirstRunStep.Warmup, FirstRunStep.Start];
        var last = 0.0;
        foreach (var step in steps)
        {
            Assert.Equal(last, FirstRunProgress.Overall(step, 0, Fast), 10);
            last = FirstRunProgress.Overall(step, 1, Fast);
        }

        Assert.Equal(1, last, 10);
        Assert.True(
            FirstRunProgress.Overall(FirstRunStep.Models, 1, Fast)
            - FirstRunProgress.Overall(FirstRunStep.Models, 0, Fast) > 0.7);
        Assert.Equal(
            FirstRunProgress.Overall(FirstRunStep.Models, 0.5),
            FirstRunProgress.Overall(FirstRunStep.Models, 0.5, "cu130"));
    }

    // ---- はじめの準備を通す --------------------------------------------------

    private MainViewModel NewMain(LauncherSettings settings, FakeServer server)
    {
        AppServices.Server = server;
        AppServices.GpuEnumerator = null;
        AppServices.Downloader = Downloader();
        AppServices.RuntimeInstaller = new WheelInstaller();
        return new MainViewModel(
            _paths, settings, new JsonSettingsStore(_paths.SettingsPath), new CorrectionThreeTree.SilentPlayer());
    }

    [Fact]
    public async Task はじめの準備は最後まで通りv4のモデルにもMicrosoftの部品にも触れない()
    {
        var model = MakeWizardTree();
        var settings = new LauncherSettings { Variant = Fast, Port = 18197 };
        var server = new FakeServer { Ok = true };
        var main = NewMain(settings, server);

        var wizard = main.CreateFirstRun();
        wizard.SettleTime = TimeSpan.Zero;
        Assert.Contains(Fast, wizard.VariantChoices);
        Assert.Equal(Fast, wizard.Variant);
        Assert.Contains("約 1.8 GB", wizard.PlanText, StringComparison.Ordinal);
        Assert.Contains("約 1.8 GB", wizard.NoticesSummaryText, StringComparison.Ordinal);

        wizard.VcRedistRunner = static (_, _, _) => throw new InvalidOperationException("撃ってはいけない");
        wizard.Accepted = true;
        await wizard.NextAsync();
        await wizard.NextAsync();

        Assert.True(wizard.Step is FirstRunStep.Done, wizard.Step + "：" + wizard.Message);
        Assert.True(settings.FirstRunCompleted);
        Assert.Equal(model, await File.ReadAllBytesAsync(_paths.CpuFastModelPath));
        Assert.True(File.Exists(Path.Combine(_paths.RuntimeRoot, Fast, "site-packages", "h11", "__init__.py")));
        Assert.Equal(0, _http.Hits("VC_redist.x64.exe"));
        Assert.False(Directory.Exists(Path.Combine(_paths.HfHomeDir, "hub")));

        // 起こした注文＝GPU を数えず、子とモデルの在り処を載せる。
        Assert.NotNull(server.Request);
        Assert.Equal("cpu-fast", server.Request!.Environment[ServerEnvironment.Variant]);
        Assert.Equal("cpu", server.Request.Environment[ServerEnvironment.ModelDevice]);
        Assert.Equal(_paths.CpuFastModelPath, server.Request.Environment["YWK_CPU_FAST_MODEL"]);

        // 確認の段が読むのは自分のモデルだけ。
        Assert.Equal(
            Path.GetDirectoryName(_paths.CpuFastModelPath), wizard.WarmupRoots()[1].Path);
        wizard.Variant = "cpu";
        Assert.Equal(Path.Combine(_paths.HfHomeDir, "hub"), wizard.WarmupRoots()[1].Path);
        Assert.Contains("約 3.8 GB", wizard.NoticesSummaryText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 声のデータだけが無い機体は一式を落とし直さない()
    {
        MakeWizardTree();
        var settings = new LauncherSettings { Variant = Fast, Port = 18197, FirstRunCompleted = true };
        var main = NewMain(settings, new FakeServer { Ok = true });
        var wizard = main.CreateFirstRun();
        wizard.SettleTime = TimeSpan.Zero;
        wizard.Accepted = true;
        await wizard.NextAsync();
        await wizard.NextAsync();
        var before = _http.Hits("h11-0.16.0-py3-none-any.whl");

        File.Delete(_paths.CpuFastModelPath);
        main.ReapplySettings();
        Assert.True(main.NeedsAcquisition);

        var again = main.CreateFirstRun();
        again.SettleTime = TimeSpan.Zero;
        Assert.Equal(FirstRunStep.Variant, again.Step); // お知らせは同意済み
        await again.NextAsync();
        Assert.Equal(FirstRunStep.Done, again.Step);
        Assert.True(File.Exists(_paths.CpuFastModelPath));
        Assert.Equal(before, _http.Hits("h11-0.16.0-py3-none-any.whl"));
        Assert.Equal(2, _http.Hits(RouteV5));
    }

    [Fact]
    public async Task 落とせなかった回は声のデータの段で止まり平語で告げる()
    {
        MakeWizardTree();
        _http.MapStatus(RouteV5, System.Net.HttpStatusCode.NotFound);
        var main = NewMain(new LauncherSettings { Variant = Fast }, new FakeServer { Ok = true });
        var wizard = main.CreateFirstRun();
        wizard.SettleTime = TimeSpan.Zero;
        wizard.Accepted = true;
        await wizard.NextAsync();
        await wizard.NextAsync();

        Assert.Equal(FirstRunStep.Models, wizard.Step);
        Assert.Equal(FirstRunViewModel.ModelsFailedLine, wizard.Message);

        // 生の理由は記録に在る。
        var log = string.Concat(Directory.GetFiles(_paths.LogDir).Select(File.ReadAllText));
        Assert.Contains("HTTP 404", log, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 入れ直すの1押しで新しくなった声のデータも取る()
    {
        MakeWizardTree();
        var settings = new LauncherSettings { Variant = Fast, Port = 18197 };
        var main = NewMain(settings, new FakeServer { Ok = true });
        var wizard = main.CreateFirstRun();
        wizard.SettleTime = TimeSpan.Zero;
        wizard.Accepted = true;
        await wizard.NextAsync();
        await wizard.NextAsync();
        Assert.Equal(FirstRunStep.Done, wizard.Step);

        var next = TestHttpServer.Payload(150_000, 8);
        _http.MapBytes(RouteV5, next);
        WriteV5Ledger(next);
        await main.RebuildRuntimeAsync();

        Assert.Equal(next, await File.ReadAllBytesAsync(_paths.CpuFastModelPath));
        Assert.False(main.NeedsAcquisition);
    }

    // ---- 起動 ----------------------------------------------------------------

    private void PlaceRuntime()
    {
        var dir = Path.Combine(_paths.RuntimeRoot, Fast);
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, AppPaths.PythonExeName), []);
    }

    [Fact]
    public async Task 実行ファイルが無い回は起こさず_入れ直しを案内する()
    {
        WriteV5Ledger([1, 2, 3]);
        PlaceModel([1, 2, 3]);
        PlaceRuntime();
        var server = new FakeServer { Ok = true };
        var main = NewMain(new LauncherSettings { Variant = Fast, FirstRunCompleted = true }, server);

        Assert.False(await main.StartServerAsync());
        Assert.Null(server.Request);
        Assert.Equal(BandText.CpuFastExeMissingReason, server.FailureReason);
        Assert.Contains("irodori-cpu.exe", main.Status.BandReasonText, StringComparison.Ordinal);
        Assert.Contains("入れ直す", main.Status.BandReasonText, StringComparison.Ordinal);
        Assert.Equal(BandActionKind.OpenSettings, main.Status.BandAction);

        // はじめの準備では戻らないので、そちらへは誘わない。
        Assert.False(main.Status.AcquisitionNeeded);
    }

    [Fact]
    public async Task 声のデータが無い回は起こさず取得へ導く()
    {
        WriteV5Ledger([1, 2, 3]);
        PlaceRuntime();
        PlaceExe();
        var server = new FakeServer { Ok = true };
        var main = NewMain(new LauncherSettings { Variant = Fast, FirstRunCompleted = true }, server);

        Assert.False(await main.StartServerAsync());
        Assert.Null(server.Request);
        Assert.Equal(BandActionKind.FirstRun, main.Status.BandAction);
        Assert.Contains("声のデータが 1 件足りません", main.Status.BandReasonText, StringComparison.Ordinal);

        // v4 が 1 檔も無くても、v5 が在れば起きる。
        Ruling121Tree.MakeModelsLedger(_paths);
        PlaceModel([1, 2, 3]);
        Assert.True(await main.StartServerAsync());
        Assert.NotNull(server.Request);
    }

    [Theory]
    [InlineData("起動前の検査で止まった（設定を見直してください）。 RuntimeError: irodori-cpu could not be started: [WinError 4551] アプリケーション制御ポリシーによってこのファイルがブロックされました。")]
    [InlineData("モデルの読込に失敗＝RuntimeError: irodori-cpu could not be started: [WinError 4551] Eine Richtlinie hat diese Datei blockiert")]
    public void 子の実行ファイルが止められた回は既存の知らせに載る(string reason)
    {
        var band = BandText.For(ServerState.Failed, reason, new BandContext(Variant: Fast));
        Assert.Equal(BandActionKind.OpenSmartAppControl, band.Action);
        Assert.Contains("irodori-cpu.exe", band.Reason!, StringComparison.Ordinal);
        Assert.DoesNotContain("_spline", band.Reason!, StringComparison.Ordinal);
        Assert.DoesNotContain("4551", band.Reason!, StringComparison.Ordinal);

        // 取り直しても直らない＝「はじめの準備」へは誘わない。
        Assert.False(StatusViewModel.IsAcquisitionFailure(ServerState.Failed, reason));

        // ほかの動かし方の文は今までどおり。
        Assert.Equal(
            SmartAppControlNotice.Message(),
            BandText.For(ServerState.Failed, reason, new BandContext(Variant: "cu130")).Reason);
    }

    [Fact]
    public async Task AVX2の無いCPUに残った設定は起こさず別の動かし方へ導く()
    {
        WriteV5Ledger([1, 2, 3]);
        PlaceModel([1, 2, 3]);
        PlaceRuntime();
        PlaceExe();
        var paths = new AppPaths(
            _paths.InstallDir, _paths.AppDir, _paths.RuntimeRoot, _paths.DataDir, developerMode: true)
        {
            HasAvx2 = false,
        };
        var server = new FakeServer { Ok = true };
        AppServices.Server = server;
        AppServices.GpuEnumerator = null;
        var main = new MainViewModel(
            paths, new LauncherSettings { Variant = Fast, FirstRunCompleted = true },
            new JsonSettingsStore(paths.SettingsPath), new CorrectionThreeTree.SilentPlayer());

        Assert.False(await main.StartServerAsync());
        Assert.Null(server.Request);
        Assert.Contains("AVX2", main.Status.BandReasonText, StringComparison.Ordinal);
        Assert.Equal(BandActionKind.OpenSettings, main.Status.BandAction);
        Assert.False(main.Status.AcquisitionNeeded);
    }

    /// <summary>断られた動かし方が cpu-fast へ言い替わり、検分の後もそのまま（どちらが版を読めた回でも）。</summary>
    [Theory]
    [InlineData("474.11", null)]
    [InlineData(null, "474.11")]
    public async Task ドライバの古いRTXの機体では_はじめの準備がCPU高速を選んでおく(string? probed, string? board)
    {
        MakeWizardTree();
        foreach (var name in new[] { "runtime-cu130", "runtime-cu126", "runtime-cpu" })
        {
            File.WriteAllText(_paths.LedgerPath(name), "{}");
        }

        var main = NewMain(new LauncherSettings(), new FakeServer { Ok = true });
        var wizard = main.CreateFirstRun();
        wizard.SettleTime = TimeSpan.Zero;
        Assert.Contains("cu130", wizard.VariantChoices);
        wizard.DriverProbeAsync = _ => Task.FromResult(new DriverProbe(probed, 1, true));
        wizard.GpuEntriesAsync = _ => Task.FromResult<IReadOnlyList<GpuEntry>>(
        [
            new GpuEntry(
                "gpu-a", "NVIDIA GeForce GTX 1060", "nvidia", "cuda", 6L << 30, SharedMemory: false, Usable: false,
                Verified: false, Reason: null, ReasonCode: ControlContract.GpuRuntimeNotInstalled, Current: false,
                Selected: false, DriverVersion: board, Arch: null),
        ]);
        await wizard.RefreshDriverAsync();

        // AVX2 の有無はこの機体の CPU で決まる（一覧の側は試験が真を差している）。
        Assert.Equal(VariantRecommendation.BestCpu(wizard.VariantChoices, CpuFeatures.HasAvx2), wizard.Variant);
        Assert.False(wizard.VariantBlocked);
        Assert.False(wizard.FirstGpuVisible);
    }

    [Fact]
    public void 発話テストの品質はv5の声のデータの回だけ押せなくなる()
    {
        var main = NewMain(new LauncherSettings(), new FakeServer { Ok = true });
        static StatusResponse Status(string json) =>
            System.Text.Json.JsonSerializer.Deserialize<StatusResponse>(json, JsonSettingsStore.JsonOptions)!;

        Assert.True(main.Try.QualityEnabled);
        Assert.False(main.Try.QualityNoteVisible);

        var raised = new List<string?>();
        main.Try.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
        main.ApplyStatusSample(Status("""{ "model": { "family": "v5" } }"""));
        Assert.False(main.Try.QualityEnabled);
        Assert.True(main.Try.QualityNoteVisible);
        Assert.Contains(nameof(TryViewModel.QualityEnabled), raised);
        Assert.Contains(nameof(TryViewModel.QualityNoteVisible), raised);

        main.ApplyStatusSample(null);
        Assert.False(main.Try.QualityEnabled);

        main.ApplyStatusSample(Status("{}"));
        Assert.True(main.Try.QualityEnabled);
    }

    /// <summary>「使う GPU」の終わりの行の材料＝<c>CanOfferCpuFast</c> と、一式・声のデータの在否（実物の檔で見る）。</summary>
    [Fact]
    public void 使うGPUの行は出せる回だけで_一式か声のデータが欠ければ準備から()
    {
        var settings = new LauncherSettings { Variant = "cu130" };
        WriteV5Ledger([1, 2, 3]);
        File.WriteAllText(_paths.LedgerPath(RuntimeVariants.LedgerName(Fast)), "{}");
        Assert.Null(CpuFastPick.From(_paths, settings)); // 実行ファイルが無い

        PlaceExe();
        Assert.Equal(new CpuFastPick(NeedsAcquisition: true, Selected: false), CpuFastPick.From(_paths, settings));
        PlaceRuntime();
        Assert.True(CpuFastPick.From(_paths, settings)!.NeedsAcquisition); // 声のデータがまだ
        PlaceModel([1, 2, 3]);
        settings.Variant = Fast;
        Assert.Equal(new CpuFastPick(NeedsAcquisition: false, Selected: true), CpuFastPick.From(_paths, settings));

        var old = new AppPaths(
            _paths.InstallDir, _paths.AppDir, _paths.RuntimeRoot, _paths.DataDir, developerMode: true)
        {
            HasAvx2 = false,
        };
        Assert.Null(CpuFastPick.From(old, settings));
    }

    /// <summary>
    /// 欄から進んだ取得（設定を書き換えて はじめの準備を開く）＝板の在る機体でも、検分の後に GPU へ決め直されず、
    /// 最後まで通って、板の綴りを書かない。
    /// </summary>
    [Fact]
    public async Task 使うGPUの欄から開いたはじめの準備はCPU高速のまま通り_板を書かない()
    {
        MakeWizardTree();
        foreach (var name in new[] { "runtime-cu130", "runtime-cu126", "runtime-cpu" })
        {
            File.WriteAllText(_paths.LedgerPath(name), "{}");
        }

        var settings = new LauncherSettings
        {
            Variant = "cu130", Port = 18197, FirstRunCompleted = true, VariantChosenByUser = false, GpuUuid = "GPU-1", GpuName = "RTX",
        };
        var server = new FakeServer { Ok = true };
        var main = NewMain(settings, server);
        WindowControlHost.ApplyCpuFast(settings);
        main.ReapplySettings();

        var wizard = main.CreateFirstRun(openedForAcquisition: true);
        wizard.SettleTime = TimeSpan.Zero;
        wizard.Preselect(Fast, null);
        wizard.DriverProbeAsync = _ => Task.FromResult(new DriverProbe("610.88", 1, true));
        wizard.GpuEntriesAsync = _ => Task.FromResult<IReadOnlyList<GpuEntry>>(
        [
            new GpuEntry(
                "gpu-a", "NVIDIA GeForce RTX 3090", "nvidia", "cuda", 24L << 30, SharedMemory: false, Usable: true,
                Verified: true, Reason: null, ReasonCode: null, Current: false, Selected: false, DriverVersion: "610.88",
                Arch: null) { Uuid = "GPU-1", Variant = "cu130" },
        ]);
        await wizard.RefreshDriverAsync();
        Assert.Equal(Fast, wizard.Variant);

        wizard.Accepted = true;
        await wizard.NextAsync();
        await wizard.NextAsync();
        Assert.True(wizard.Step is FirstRunStep.Done, wizard.Step + "：" + wizard.Message);
        Assert.Equal(Fast, settings.Variant);
        Assert.Null(settings.GpuUuid);
        Assert.Null(settings.GpuName);
        Assert.Equal("cpu", server.Request!.Environment[ServerEnvironment.ModelDevice]);
    }

    /// <summary>注文を覚えるだけの繋ぎ（何も起こさない）。</summary>
    private sealed class FakeServer : IServerProcess
    {
        public bool Ok { get; init; }

        public ServerStartRequest? Request { get; private set; }

        public ServerState State { get; private set; } = ServerState.Stopped;

        public int? ProcessId => null;

        public int? ExitCode => null;

        public string? FailureReason { get; private set; }

        public ServerLogEvent? Banner => null;

        public Uri? BaseAddress => null;

        public StatusResponse? LatestStatus => null;

        public IReadOnlyList<Services.Gpu.OsGpuMemoryRow> LatestOsGpuMemory => [];

#pragma warning disable CS0067 // 偽物なので誰も上げない
        public event EventHandler<ServerStateChangedEventArgs>? StateChanged;

        public event EventHandler<ServerLogLineEventArgs>? LogLine;

        public event EventHandler<StatusResponse>? StatusSampled;
#pragma warning restore CS0067

        public Task<ServerStartResult> StartAsync(ServerStartRequest request, CancellationToken cancellationToken)
        {
            Request = request;
            return Task.FromResult(new ServerStartResult(Ok, ServerState.Ready, null, null, TimeSpan.Zero, null));
        }

        public void ReportPreflightFailure(string reason)
        {
            State = ServerState.Failed;
            FailureReason = reason;
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
