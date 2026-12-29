using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using IrodoriTtsYwk.Launcher.Contracts;
using IrodoriTtsYwk.Launcher.Services.Control;
using IrodoriTtsYwk.Launcher.Services.Gpu;
using IrodoriTtsYwk.Launcher.Services.Ledger;
using IrodoriTtsYwk.Launcher.Services.Server;
using IrodoriTtsYwk.Launcher.Services.Settings;
using IrodoriTtsYwk.Launcher.ViewModels;
using Xunit;

namespace IrodoriTtsYwk.Launcher.Tests;

/// <summary>
/// 動かし方「CPU（高速）」（<c>docs/design/cpu-fast.md</c> §3・§7）。
/// 眼目は<b>「CPU で動く」と「従来の遅い CPU」を取り違えない</b>こと＝取り違えると GPU の動かし方として起きる。
/// </summary>
public sealed class CpuFastTests : IDisposable
{
    private const string Fast = RuntimeVariants.CpuFast;

    private static readonly string[] Unified =
    [
        "models", "models-v5", "python-embed", "runtime-cpu", "runtime-cpu-fast", "runtime-cu126", "runtime-cu130",
        "runtime-rocm-gfx1151", "vc_redist",
    ];

    private readonly string _root = Path.Combine(Path.GetTempPath(), "ywk-cpufast-" + Guid.NewGuid().ToString("N"));

    public CpuFastTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private AppPaths Paths(bool avx2 = true) => new(
        Path.Combine(_root, "app"), Path.Combine(_root, "app"), Path.Combine(_root, "data", "runtime"),
        Path.Combine(_root, "data"), developerMode: false)
    {
        HasAvx2 = avx2,
    };

    /// <summary>3 つとも揃った樹（欠かしたい物は後で消す）。</summary>
    private AppPaths FullTree()
    {
        var paths = Paths();
        Directory.CreateDirectory(paths.LedgerDir);
        foreach (var name in Unified)
        {
            File.WriteAllText(paths.LedgerPath(name), "{}");
        }

        Directory.CreateDirectory(Path.GetDirectoryName(paths.CpuFastExePath)!);
        File.WriteAllText(paths.CpuFastExePath, string.Empty);
        return paths;
    }

    // ---- 名前と性質 ----------------------------------------------------------

    [Theory]
    [InlineData("cpu", true, false, true, "v4")]
    [InlineData("cpu-fast", true, true, false, "v5")]
    [InlineData(" CPU-FAST ", true, true, false, "v5")]
    [InlineData("cu130", false, false, true, "v4")]
    [InlineData("rocm-gfx1151", false, false, true, "v4")]
    [InlineData(null, false, false, true, "v4")]
    public void CPUで動くかと高速かを分ける(string? variant, bool cpu, bool fast, bool torch, string family)
    {
        Assert.Equal(cpu, RuntimeVariants.IsCpu(variant));
        Assert.Equal(!cpu, RuntimeVariants.UsesGpu(variant));
        Assert.Equal(fast, RuntimeVariants.IsCpuFast(variant));
        Assert.Equal(torch, RuntimeVariants.UsesTorch(variant));
        Assert.Equal(family, RuntimeVariants.ModelFamily(variant));
    }

    [Fact]
    public void 名と既定()
    {
        Assert.Equal("cpu-fast", RuntimeVariants.ServerLabel(Fast));
        Assert.Equal("runtime-cpu-fast", RuntimeVariants.LedgerName(Fast));
        Assert.Equal("CPU（高速）", RuntimeVariants.ShortDisplayName(Fast));
        Assert.Equal("CPU（高速・GPU を使いません）", RuntimeVariants.DisplayName(Fast));
        Assert.Equal("CPU（高速）", BandText.VariantName(Fast));
        Assert.NotEqual(RuntimeVariants.ShortDisplayName("cpu"), RuntimeVariants.ShortDisplayName(Fast));

        Assert.Equal("int8", RuntimeVariants.DefaultPrecision(Fast));
        Assert.False(RuntimeVariants.AllowsPrecisionOverride(Fast));
        Assert.True(RuntimeVariants.AllowsPrecisionOverride("cpu"));
        Assert.False(RuntimeVariants.PrecomputeOnStartDefault(Fast));
        Assert.Equal(TimeSpan.FromSeconds(120), RuntimeVariants.ReadyTimeoutDefault(Fast));
        Assert.Equal(TimeSpan.FromSeconds(300), RuntimeVariants.ReadyTimeoutDefault("cpu"));
        Assert.Null(DriverRequirement.Minimum(Fast));
    }

    [Fact]
    public void モデルの台帳は動かし方で決まる()
    {
        Assert.Equal("models-v5", LedgerFileNames.ModelsFor(Fast));
        Assert.Equal("models", LedgerFileNames.ModelsFor("cpu"));
        Assert.Equal("models", LedgerFileNames.ModelsFor("cu130"));
        Assert.Equal("models", LedgerFileNames.ModelsFor(null));
    }

    // ---- 場所 ----------------------------------------------------------------

    [Fact]
    public void 実行ファイルとモデルの在り処()
    {
        static AppPaths At(string? exe) => AppPaths.Resolve(
            @"C:\app", @"C:\local", name => name == AppPaths.CpuFastExeEnvName ? exe : null);

        var plain = At(null);
        Assert.Equal(@"C:\app\cpu-fast\irodori-cpu.exe", plain.CpuFastExePath);
        Assert.Equal(
            @"C:\local\irodori-tts-ywk-cuda\models\v5\Irodori-TTS-1.3B-PDD-4step-v5-Q8_0.gguf",
            plain.CpuFastModelPath);

        var overridden = At(@" D:\x\irodori-cpu-win.exe ");
        Assert.Equal(@"D:\x\irodori-cpu-win.exe", overridden.CpuFastExePath);
        Assert.False(overridden.DeveloperMode);
    }

    [Fact]
    public void 選ばせてよいのは台帳2つと実行ファイルが揃った回だけ()
    {
        var paths = FullTree();
        Assert.True(paths.CanOfferCpuFast());

        string[] needed =
        [
            paths.LedgerPath("runtime-cpu-fast"), paths.LedgerPath("models-v5"), paths.CpuFastExePath,
        ];
        foreach (var one in needed)
        {
            Assert.False(paths.CanOfferCpuFast(path => path != one && File.Exists(path)));
        }
    }

    [Fact]
    public void AVX2の無いCPUでは揃っていても選ばせない()
    {
        FullTree();
        var paths = Paths(avx2: false);
        Assert.False(paths.CanOfferCpuFast());
        Assert.DoesNotContain(Fast, VariantGate.DetectInstalled(paths.LedgerDir, paths.CanOfferCpuFast()));

        // 既定は実際の CPU。
        Assert.Equal(CpuFeatures.HasAvx2, AppPaths.Resolve(@"C:\app", @"C:\local", static _ => null).HasAvx2);
    }

    // ---- 環境変数 ------------------------------------------------------------

    [Fact]
    public void 環境変数は子の在り処と復号器を載せGPUとtorchの物は載せない()
    {
        var settings = new LauncherSettings
        {
            Variant = Fast, Precision = "bf16", PrecomputeOnStart = true, GpuMemoryLimitGiB = 5, CpuFastThreads = 6,
            CpuFastDecoder = CpuFastOptions.DecoderFast,
        };
        var paths = Paths();
        var env = ServerEnvironment.Build(settings, paths, gpuIndex: 1);

        Assert.Equal("cpu-fast", env[ServerEnvironment.Variant]);
        Assert.Equal("cpu", env[ServerEnvironment.ModelDevice]);
        Assert.Equal("cpu", env[ServerEnvironment.CodecDevice]);
        Assert.Equal(paths.CpuFastExePath, env["YWK_CPU_FAST_EXE"]);
        Assert.Equal(paths.CpuFastModelPath, env["YWK_CPU_FAST_MODEL"]);
        Assert.Equal("6", env["YWK_CPU_FAST_THREADS"]);
        Assert.Equal("w384-48k", env["YWK_CPU_FAST_DECODER"]);

        string[] absent =
        [
            ServerEnvironment.ModelPrecision, ServerEnvironment.CodecPrecision, ServerEnvironment.PrecomputeOnStart,
            ServerEnvironment.CudaDeviceOrder, ServerEnvironment.HipVisibleDevices, ServerEnvironment.CudaAllocConf,
            ServerEnvironment.HipAllocConf, ServerEnvironment.GpuMemoryLimitMib, ServerEnvironment.MiopenFindMode,
            ServerEnvironment.GpuResourceCacheSize, ServerEnvironment.MimallocPurgeDelay,
        ];
        foreach (var name in absent)
        {
            Assert.False(env.ContainsKey(name), name);
        }
    }

    [Fact]
    public void スレッド数が自動の回は載せず_知らない復号器は既定にする()
    {
        var env = ServerEnvironment.Build(
            new LauncherSettings { Variant = Fast, CpuFastDecoder = "なにか" }, Paths(), null);
        Assert.False(env.ContainsKey(ServerEnvironment.CpuFastThreads));
        Assert.Equal("w768-48k", env[ServerEnvironment.CpuFastDecoder]);
    }

    [Theory]
    [InlineData(false, "0")]
    [InlineData(true, "1")]
    public void 人物像の声の固定は入切のどちらも載せる(bool on, string expected)
    {
        var env = ServerEnvironment.Build(
            new LauncherSettings { Variant = Fast, CpuFastFixCaptionVoice = on }, Paths(), null);
        Assert.Equal(expected, env["YWK_CPU_FAST_FIX_CAPTION_VOICE"]);
    }

    [Theory]
    [InlineData("cpu")]
    [InlineData("cu130")]
    [InlineData("rocm-gfx1151")]
    public void ほかの動かし方には1つも載せない(string variant)
    {
        var env = ServerEnvironment.Build(
            new LauncherSettings { Variant = variant, CpuFastThreads = 4, CpuFastFixCaptionVoice = true }, Paths(), 0);
        Assert.DoesNotContain(env.Keys, static key => key.StartsWith("YWK_CPU_FAST_", StringComparison.Ordinal));
    }

    // ---- 設定 ----------------------------------------------------------------

    [Fact]
    public void 設定は檔を往復しても写しでも残る()
    {
        var path = Path.Combine(_root, "settings.json");
        var store = new JsonSettingsStore(path);
        var settings = new LauncherSettings
        {
            Variant = Fast, CpuFastThreads = 12, CpuFastDecoder = "original", CpuFastFixCaptionVoice = true,
        };
        store.Save(settings);
        using (var saved = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path)))
        {
            Assert.True(saved.RootElement.GetProperty("cpuFastFixCaptionVoice").GetBoolean());
        }

        var back = store.Load();
        Assert.Equal(12, back.CpuFastThreads);
        Assert.Equal("original", back.CpuFastDecoder);
        Assert.True(back.CpuFastFixCaptionVoice);
        Assert.Equal(1, back.Schema);

        var clone = back.Clone();
        Assert.Equal(12, clone.CpuFastThreads);
        Assert.Equal("original", clone.CpuFastDecoder);
        Assert.True(clone.CpuFastFixCaptionVoice);

        var target = new LauncherSettings();
        SettingsViewModel.CopyInto(clone, target);
        Assert.Equal(12, target.CpuFastThreads);
        Assert.Equal("original", target.CpuFastDecoder);
        Assert.True(target.CpuFastFixCaptionVoice);
    }

    [Fact]
    public void 古い檔と壊れた値は既定へ()
    {
        var path = Path.Combine(_root, "old.json");
        File.WriteAllText(path, """{ "schema": 1, "variant": "cpu" }""");
        var old = new JsonSettingsStore(path).Load();
        Assert.Equal(0, old.CpuFastThreads);
        Assert.Equal("w768-48k", old.CpuFastDecoder);
        Assert.False(old.CpuFastFixCaptionVoice);
        Assert.False(new LauncherSettings().CpuFastFixCaptionVoice);

        File.WriteAllText(path, """{ "schema": 1, "cpuFastThreads": -3, "cpuFastDecoder": null }""");
        var broken = new JsonSettingsStore(path).Load();
        Assert.Equal(0, broken.CpuFastThreads);
        Assert.Equal("w768-48k", broken.CpuFastDecoder);
    }

    [Fact]
    public void スレッドの一覧は機体に在る分まで()
    {
        Assert.Equal([0, 2, 4, 6, 8, 12, 16], CpuFastOptions.ThreadChoices(32).Select(static c => c.Value));
        Assert.Equal([0, 2, 4, 6, 8], CpuFastOptions.ThreadChoices(8).Select(static c => c.Value));
        Assert.Equal([0], CpuFastOptions.ThreadChoices(1).Select(static c => c.Value));

        // 手で書いた数は、一覧に無くても欄に出す。
        Assert.Equal([0, 2, 4, 10], CpuFastOptions.ThreadChoices(4, 10).Select(static c => c.Value));
        Assert.Equal("自動", CpuFastOptions.ThreadChoices(4)[0].Label);
    }

    [Fact]
    public void 音質は3択で利用者の言葉()
    {
        Assert.Equal(
            [("w384-48k", "はやさ優先"), ("w768-48k", "標準"), ("original", "音質優先")],
            CpuFastOptions.DecoderChoices.Select(static c => (c.Value, c.Label)));
    }

    [Fact]
    public void 選ぶとGPUの覚えと精度を消し_実効値も出さない()
    {
        var settings = SettingsDefaults.ApplyVariant(
            new LauncherSettings { Precision = "bf16", GpuUuid = "GPU-1", GpuName = "RTX", PrecomputeOnStart = true },
            Fast);
        Assert.Null(settings.Precision);
        Assert.Null(settings.GpuUuid);
        Assert.Null(settings.GpuName);
        Assert.Null(settings.PrecomputeOnStart);

        settings.Precision = "FP32";
        settings.PrecomputeOnStart = true;
        Assert.Null(settings.EffectivePrecision());
        Assert.False(settings.EffectivePrecomputeOnStart());
    }

    private SettingsViewModel SettingsModel(LauncherSettings settings, IGpuEnumerator? gpus = null) =>
        new(settings, new JsonSettingsStore(Path.Combine(_root, "s.json")), Paths(), gpus, new DriverRequirement())
        {
            LogicalProcessors = 8,
        };

    [Fact]
    public async System.Threading.Tasks.Task 設定の画面はCPU高速の回だけ専用の欄を出しGPUを書かない()
    {
        var vm = SettingsModel(new LauncherSettings { Variant = "cu130" }, new ThrowingEnumerator());
        Assert.False(vm.IsCpuFast);
        Assert.True(vm.GpuFieldsVisible);
        Assert.Equal(UiStrings.SettingsVariantNote, vm.VariantCostNote);

        var raised = new List<string?>();
        vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
        vm.Variant = Fast;

        Assert.True(vm.IsCpuFast);
        Assert.False(vm.GpuFieldsVisible);
        Assert.False(vm.PrecisionEnabled);
        Assert.Equal(UiStrings.SettingsPrecisionCpuFast, vm.PrecisionNote);
        Assert.Equal(UiStrings.SettingsVariantNoteCpuFast, vm.VariantCostNote);
        Assert.Contains(nameof(vm.IsCpuFast), raised);
        Assert.Contains(nameof(vm.GpuFieldsVisible), raised);
        Assert.Equal(5, vm.CpuFastThreadChoices.Count);

        // 数え直しは撃たない＝見つけた 1 枚目を写しに書かない（撃てば偽物が投げる）。
        await vm.RefreshGpusAsync();
        Assert.Null(vm.Draft.GpuUuid);
        Assert.Equal(UiStrings.SettingsGpuNotUsed, vm.GpuMessage);

        vm.CpuFastThreads = 4;
        vm.CpuFastDecoder = "original";
        vm.CpuFastDecoder = null!; // 一覧の作り直しで来る空は捨てる
        Assert.True(vm.IsDirty);
        Assert.Equal(4, vm.Draft.CpuFastThreads);
        Assert.Equal("original", vm.Draft.CpuFastDecoder);
    }

    [Fact]
    public void 人物像の声の固定は適用で檔へ書かれ_取り消しで戻る()
    {
        var live = new LauncherSettings { Variant = Fast };
        var store = new JsonSettingsStore(Path.Combine(_root, "s.json"));
        var vm = new SettingsViewModel(live, store, FullTree(), null, new DriverRequirement()); // 一式が揃った樹でないと適用が断る
        Assert.False(vm.CpuFastFixCaptionVoice);

        vm.CpuFastFixCaptionVoice = true;
        Assert.True(vm.IsDirty);
        Assert.False(live.CpuFastFixCaptionVoice); // 適用するまで本物は動かない
        vm.Apply();
        Assert.True(live.CpuFastFixCaptionVoice);
        Assert.True(vm.CpuFastFixCaptionVoice);
        Assert.True(store.Load().CpuFastFixCaptionVoice);

        vm.CpuFastFixCaptionVoice = false;
        var raised = new List<string?>();
        vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
        vm.Revert();
        Assert.True(vm.CpuFastFixCaptionVoice);
        Assert.Contains(nameof(vm.CpuFastFixCaptionVoice), raised);
    }

    [Theory]
    [InlineData(Fast, true)]
    [InlineData("cu130", false)] // 読まれない動かし方では「次に開いたときから」を出さない
    public void 人物像の声の固定を走行中に替えると次から効くと告げる(string variant, bool pending)
    {
        var vm = new StatusViewModel(NoOp, NoOp);
        var running = new LauncherSettings { Variant = variant };
        vm.ApplySettings(running);
        vm.BeginRun(running);
        Assert.Null(vm.SettingsPendingText);

        vm.ApplySettings(new LauncherSettings { Variant = variant, CpuFastFixCaptionVoice = true });
        Assert.Equal(pending ? UiStrings.SettingsPending : null, vm.SettingsPendingText);
    }

    private sealed class ThrowingEnumerator : IGpuEnumerator
    {
        public System.Threading.Tasks.Task<GpuEnumerationResult> EnumerateAsync(
            GpuEnumerationRequest request, System.Threading.CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("撃ってはいけない");
    }

    // ---- 一覧 ----------------------------------------------------------------

    [Fact]
    public void 一覧では従来のCPUの前に出る()
    {
        Assert.Equal(
            ["cu130", "cu126", "cpu-fast", "cpu"], ReleaseFlavors.RuntimeChoices(Unified, true, false, null, true));
        Assert.Equal(
            ["rocm-gfx1151", "cpu-fast", "cpu"], ReleaseFlavors.RuntimeChoices(Unified, false, true, null, true));
        Assert.Equal(["cpu-fast", "cpu"], ReleaseFlavors.RuntimeChoices(Unified, false, false, null, true));

        // 片方の台帳しか無い樹でも同じ。
        Assert.Equal(
            ["cu130", "cu126", "cpu-fast", "cpu"],
            ReleaseFlavors.RuntimeChoices(
                ["models", "models-v5", "runtime-cpu", "runtime-cpu-fast", "runtime-cu126", "runtime-cu130"],
                null, null, null, true));
    }

    [Theory]
    [InlineData("runtime-cpu-fast")]
    [InlineData("models-v5")]
    public void 台帳が片方でも欠ければ出ない(string missing) =>
        Assert.Equal(
            ["cpu"],
            ReleaseFlavors.RuntimeChoices(Unified.Where(n => n != missing), false, false, null, true));

    [Fact]
    public void 実行ファイルが無ければ出ない() =>
        Assert.Equal(["cpu"], ReleaseFlavors.RuntimeChoices(Unified, false, false, null, false));

    [Fact]
    public void 台帳から数える口も揃った回だけ数える()
    {
        var paths = FullTree();
        Assert.Contains(Fast, VariantGate.DetectInstalled(paths.LedgerDir, paths.CanOfferCpuFast()));
        Assert.DoesNotContain(Fast, VariantGate.DetectInstalled(paths.LedgerDir));

        File.Delete(paths.CpuFastExePath);
        Assert.DoesNotContain(Fast, VariantGate.DetectInstalled(paths.LedgerDir, paths.CanOfferCpuFast()));
    }

    [Fact]
    public void 台帳が在ってもどの版かの判定は動かない()
    {
        Assert.Equal(ReleaseFlavor.Cuda, ReleaseFlavors.Detect(["runtime-cpu-fast", "runtime-cu130"]));
        Assert.False(ReleaseFlavors.HasBothFamilies(["runtime-cpu-fast", "runtime-cu130"]));
    }

    // ---- 勧め ----------------------------------------------------------------

    private static readonly string[] CudaChoices = ["cu130", "cu126", "cpu-fast", "cpu"];

    [Theory]
    [InlineData(true, "cpu-fast")]
    [InlineData(false, "cpu")]
    public void GPUの無い機体への勧めはAVX2で決まる(bool avx2, string expected)
    {
        // 見た上で 0 台
        Assert.Equal(expected, VariantRecommendation.Recommend(CudaChoices, new DriverProbe(null, 0, true), avx2));

        // ドライバが下限に届かない
        Assert.Equal(expected, VariantRecommendation.Recommend(CudaChoices, new DriverProbe("400.00", 1, true), avx2));

        // 一覧が CPU だけ（並びの先頭は cpu-fast だが、AVX2 が無ければ勧めない）
        Assert.Equal(
            expected, VariantRecommendation.Recommend(["cpu-fast", "cpu"], DriverProbe.Unknown, avx2));
        Assert.Equal(
            expected,
            VariantRecommendation.Recommend(["cpu-fast", "cpu"], new DriverProbe(null, 0, true, "読めない"), avx2));
    }

    [Fact]
    public void 一覧に無ければ今までどおり()
    {
        Assert.Equal("cpu", VariantRecommendation.Recommend(["cu130", "cpu"], new DriverProbe(null, 0, true), true));
        Assert.Null(VariantRecommendation.BestCpu(["cu130"], true));
    }

    [Fact]
    public void GPUが使える機体の勧めは動かない()
    {
        Assert.Equal("cu130", VariantRecommendation.Recommend(CudaChoices, new DriverProbe("610.88", 1, true), true));
        Assert.Equal(
            "rocm-gfx1151",
            VariantRecommendation.Recommend(["rocm-gfx1151", "cpu-fast", "cpu"], DriverProbe.Unknown, true));

        // 判らない回は、勝手に CPU へ倒さない。
        Assert.Equal(
            "cu130", VariantRecommendation.Recommend(CudaChoices, new DriverProbe(null, 0, true, "読めない"), true));
    }

    [Fact]
    public void 門はCPU高速を素通しし_GPUが駄目な回の行き先に名指す()
    {
        Assert.True(VariantGate.Decide(Fast, null, null, []).Allow);

        string[] installed = ["cu130", "cpu-fast", "cpu"];
        Assert.Equal(Fast, VariantGate.Suggest("cu130", null, "400.00", installed, hasAvx2: true));
        Assert.Equal("cpu", VariantGate.Suggest("cu130", null, "400.00", installed, hasAvx2: false));
        Assert.Equal("cpu", VariantGate.Suggest("cu130", null, "400.00", ["cu130", "cpu"], hasAvx2: true));
        Assert.Null(VariantGate.Suggest(Fast, null, null, installed, hasAvx2: true));
    }

    // ---- 字 ------------------------------------------------------------------

    [Fact]
    public void はじめの準備の字はCPU高速を遅いとも配信に使えないとも言わない()
    {
        string?[] lines =
        [
            FirstRunViewModel.DecisionLineFor(Fast, null, new DriverProbe(null, 0, true)),
            FirstRunViewModel.DecisionLineFor(Fast, "NVIDIA GeForce GTX 1060", new DriverProbe("400.00", 1, true)),
            FirstRunViewModel.DecisionLineFor(Fast, null, new DriverProbe("610.88", 1, true)),
            FirstRunViewModel.DecisionLineFor(Fast, null, null, chosenInSettings: true),
            VariantRecommendation.ProbeNote(new DriverProbe(null, 0, true), Fast),
            FirstRunViewModel.CpuFastNote,
            FirstRunViewModel.PlanLineFor(Fast),
            RuntimeVariants.DisplayName(Fast),
        ];
        foreach (var line in lines)
        {
            Assert.False(string.IsNullOrEmpty(line));
            Assert.DoesNotContain("遅い", line, StringComparison.Ordinal);
            Assert.DoesNotContain("配信には", line, StringComparison.Ordinal);
        }

        // GPU の事情は、判っている回だけ言う。
        Assert.Contains("見つかりませんでした", lines[0]!, StringComparison.Ordinal);
        Assert.Contains("いまの版 400.00", lines[1]!, StringComparison.Ordinal);
        Assert.Equal("CPU（高速）で動かします。GPU は使いません。", lines[2]);

        // ドライバの話は出さない（使わないので、することが無い）。
        Assert.Null(VariantRecommendation.ProbeNote(new DriverProbe(null, 0, true, "読めない"), Fast));
    }

    [Fact]
    public void 従来のCPUの字は今までどおり()
    {
        Assert.Equal(
            FirstRunViewModel.NoGpuDecisionLine,
            FirstRunViewModel.DecisionLineFor("cpu", null, new DriverProbe(null, 0, true)));
        Assert.Contains("とても遅い", FirstRunViewModel.NoGpuDecisionLine, StringComparison.Ordinal);
        Assert.Equal(
            VariantRecommendation.NoGpuNote, VariantRecommendation.ProbeNote(new DriverProbe(null, 0, true), "cpu"));
        Assert.Equal(
            "これから約 3.8 GB をダウンロードします。10 分ほどかかります（回線の速さによります）。",
            FirstRunViewModel.PlanLineFor("cpu"));
    }

    [Theory]
    [InlineData("cpu-fast")]
    [InlineData("cpu")]
    public void CPUで動かす回の休止と再開はGPUの話をしない(string variant)
    {
        var sleeping = BandText.For(
            ServerState.Stopped, null, new BandContext(Variant: variant, ControlState: ControlContract.StateSleeping));
        Assert.Equal(BandText.SleepingWhyCpu, sleeping.Reason);
        Assert.Equal(UiStrings.WakeButtonCpu, sleeping.ActionLabel);
        Assert.Equal(BandActionKind.Wake, sleeping.Action);

        var resuming = BandText.For(ServerState.Listening, null, new BandContext(Variant: variant, Resuming: true));
        Assert.Equal(BandText.ResumingWhyCpu, resuming.Reason);

        var broken = BandText.For(ServerState.Ready, null, new BandContext(Variant: variant, AudioBroken: true));
        Assert.Equal(BandText.AudioBrokenHeadlineCpu, broken.Headline);

        foreach (var text in new[] { sleeping.Reason, sleeping.ActionLabel, broken.Headline, broken.Reason })
        {
            Assert.DoesNotContain("GPU", text!, StringComparison.Ordinal);
            Assert.DoesNotContain("VRAM", text!, StringComparison.Ordinal);
        }
    }

    // ---- 状態 ----------------------------------------------------------------

    private static System.Threading.Tasks.Task NoOp() => System.Threading.Tasks.Task.CompletedTask;

    private static StatusResponse Parse(string json) =>
        JsonSerializer.Deserialize<StatusResponse>(json, JsonSettingsStore.JsonOptions)!;

    [Fact]
    public void torchが空で精度がint8の標本を読む()
    {
        var status = Parse("""
            {
              "engine": "irodori-ywk", "variant": "cpu-fast", "pid": 12,
              "model": { "family": "v5", "name": "dena-ai/Irodori-TTS-v5-Small-PDD-4step" },
              "runtime": { "loaded": true, "loading": false, "error": null },
              "device": { "configured": "cpu", "actual": "cpu", "name": null, "uuid": null, "precision": "int8",
                          "hip": null, "gcn_arch": null },
              "torch": { "version": null, "cuda": null, "hip": null },
              "memory": { "device": "cpu", "allocated": null, "reserved": null, "latents": null },
              "warmup": { "state": "idle" }, "precompute": { "state": "idle" }
            }
            """);
        Assert.True(status.IsReady);
        Assert.Equal("v5", status.ModelFamily);

        var vm = new StatusViewModel(NoOp, NoOp);
        vm.BeginRun(new LauncherSettings { Variant = Fast, GpuName = "消し忘れた板", ShowMemoryPanel = true });
        vm.ApplyStatus(status);

        Assert.Equal("CPU（GPU を使いません）／int8", vm.DeviceText);
        Assert.Equal("v5（dena-ai/Irodori-TTS-v5-Small-PDD-4step）", vm.ModelText);
        Assert.Equal("CPU（高速・GPU を使いません）", vm.VariantText);
        Assert.Equal(UiStrings.StatusDeviceCpu, vm.GpuText);
        Assert.Null(vm.GpuMismatch);
        Assert.True(vm.RunsOnCpu);
        Assert.False(vm.GpuMeterVisible);
        Assert.True(vm.MainMemoryMeterVisible);
        Assert.False(vm.MemoryPanelVisible);
        Assert.Equal(UiStrings.SleepButtonCpu, vm.SleepButtonText);
        Assert.Equal(UiStrings.SleepConfirmLineCpu, vm.SleepConfirmText);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{ "model": null }""")]
    [InlineData("""{ "model": { "family": "v9" } }""")]
    public void 系統の欄が無い個体と知らない値はv4(string json)
    {
        var status = Parse(json);
        Assert.Equal("v4", status.ModelFamily);
        Assert.Equal("v4", StatusViewModel.DescribeModel(status));
    }

    [Fact]
    public void GPUで動かす回はメーターもVRAMの字も今までどおり()
    {
        var vm = new StatusViewModel(NoOp, NoOp);
        vm.BeginRun(new LauncherSettings { Variant = "cu130" });
        Assert.True(vm.GpuMeterVisible);
        Assert.False(vm.MainMemoryMeterVisible);
        Assert.Equal(UiStrings.SleepButton, vm.SleepButtonText);
    }

    // ---- 制御の口 ------------------------------------------------------------

    [Theory]
    [InlineData("cu130", "cu126", true)]
    [InlineData("cu130", "cu130", true)]
    [InlineData("cu130", "cpu-fast", false)]
    [InlineData("cu130", "cpu", false)]
    [InlineData("rocm-gfx1151", "cpu-fast", false)]
    [InlineData("rocm-gfx1151", "rocm-gfx1100", false)]
    [InlineData("rocm-gfx1151", " ROCM-GFX1151", true)]
    [InlineData("cpu", "cpu-fast", false)]
    [InlineData("cpu-fast", "cpu-fast", true)]
    public void 同じ一式かの判定(string left, string right, bool same)
    {
        Assert.Equal(same, WindowControlHost.SameRuntime(left, right));
        Assert.Equal(same, WindowControlHost.SameRuntime(right, left));
    }

    [Fact]
    public void CPUで起こした回は制御の口が前のGPUを名乗らない()
    {
        var tracker = new ControlStateTracker();
        tracker.NoteGpu("gpu-a");
        tracker.NoteGpu(null); // GPU で起こすのに板が判らない回＝覚えを残す
        Assert.Equal("gpu-a", tracker.CurrentGpu);

        tracker.NoteGpu(null, runsOnCpu: true);
        Assert.Null(tracker.CurrentGpu);
    }

    [Fact]
    public async System.Threading.Tasks.Task 使うGPUの欄はCPUの回に前の板を名乗らず_その板へ切り替えられる()
    {
        var board = new GpuEntry(
            "gpu-a", "NVIDIA GeForce RTX 3090", "nvidia", "cuda", 24L << 30, SharedMemory: false, Usable: true,
            Verified: true, Reason: null, ReasonCode: null, Current: false, Selected: false, DriverVersion: null,
            Arch: null);
        var vm = new GpuPickerViewModel();
        vm.Attach(
            (_, _) => System.Threading.Tasks.Task.FromResult<IReadOnlyList<GpuEntry>>([board]),
            _ => System.Threading.Tasks.Task.FromResult<string?>(null));
        await vm.RefreshAsync();

        vm.ApplyControl(ControlContract.StateReady, "gpu-a", "gpu-a");
        Assert.Contains("RTX 3090", vm.CurrentText, StringComparison.Ordinal);
        Assert.False(vm.CanSwitch);

        vm.ApplyControl(ControlContract.StateReady, null, null, null, runsOnCpu: true);
        Assert.Equal(UiStrings.GpuPickerOnCpu, vm.CurrentText);
        Assert.True(vm.CanSwitch);
    }

    [Fact]
    public async System.Threading.Tasks.Task 準備が済んだCPU高速の行は_引き直すまで取得が要るのまま_引き直すと直る()
    {
        // 読み分けちゃん2 に起こされて、押さずに最後まで通った回＝窓が開いた時の行は「取得が要ります」。
        var ready = false;
        var vm = new GpuPickerViewModel();
        vm.Attach(
            (_, _) => System.Threading.Tasks.Task.FromResult<IReadOnlyList<GpuEntry>>([]),
            _ => System.Threading.Tasks.Task.FromResult<string?>(null),
            () => new CpuFastPick(NeedsAcquisition: !ready, Selected: true));
        await vm.RefreshAsync();
        Assert.Contains(vm.Rows, static r => r is { RunsOnCpuFast: true, NeedsAcquisition: true });
        Assert.False(vm.CpuFastRowIsStale(runsOnCpu: false)); // GPU で動いている回は、まだ取得していないだけ

        // 準備が済んで CPU（高速）で動き出した＝行は古い。
        ready = true;
        Assert.True(vm.CpuFastRowIsStale(runsOnCpu: true));

        await vm.RefreshAsync();
        Assert.False(vm.CpuFastRowIsStale(runsOnCpu: true));
        var row = Assert.Single(vm.Rows);
        Assert.False(row.NeedsAcquisition);
        Assert.DoesNotContain(UiStrings.GpuPickerNeedsAcquisitionSuffix, row.Label, StringComparison.Ordinal);
        Assert.Equal(UiStrings.GpuPickerSwitchButton, vm.SwitchText);
    }

    [Fact]
    public async System.Threading.Tasks.Task 板が1枚でもCPUの回は切り替える欄を出す()
    {
        IReadOnlyList<GpuEntry> boards = [Board("nvidia", "cu130")];
        var vm = new GpuPickerViewModel();
        vm.Attach(
            (_, _) => System.Threading.Tasks.Task.FromResult(boards),
            _ => System.Threading.Tasks.Task.FromResult<string?>(null));
        await vm.RefreshAsync();
        vm.ApplyControl(ControlContract.StateReady, "gpu-a", "gpu-a");
        Assert.False(vm.HasList);
        Assert.False(vm.HasChoice);

        var raised = new List<string?>();
        vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
        vm.ApplyControl(ControlContract.StateReady, null, null, null, runsOnCpu: true);
        Assert.True(vm.HasList);
        Assert.True(vm.HasChoice);
        Assert.True(vm.CanSwitch);
        Assert.Contains(nameof(vm.HasList), raised);
        Assert.Contains(nameof(vm.HasChoice), raised);

        // 戻ったら、1 枚だけの人には名前だけ。
        vm.ApplyControl(ControlContract.StateReady, "gpu-a", "gpu-a");
        Assert.False(vm.HasList);

        // 選べない板しか無いなら、CPU の回でも出さない。
        boards = [Board("nvidia", "cu130") with { Usable = false, ReasonCode = "gpu_not_supported" }];
        await vm.RefreshAsync();
        vm.ApplyControl(ControlContract.StateReady, null, null, null, runsOnCpu: true);
        Assert.False(vm.HasList);
    }

    private static GpuEntry Board(string vendor, string? variant) => new(
        "gpu-a", "板", vendor, vendor == "amd" ? "rocm" : "cuda", 24L << 30, SharedMemory: false, Usable: true,
        Verified: true, Reason: null, ReasonCode: null, Current: false, Selected: false, DriverVersion: null,
        Arch: null)
    {
        Uuid = "GPU-1",
        Variant = variant,
    };

    [Fact]
    public void ドライバの古い板へは切り替える前に断る()
    {
        string[] cuda = ["cu130", "cu126"];
        var line = GpuPickerViewModel.DriverTooOldLine(cuda, "474.11");
        Assert.Contains("474.11", line!, StringComparison.Ordinal);
        Assert.Contains(DriverRequirement.Minimum("cu126")!, line!, StringComparison.Ordinal);
        Assert.Null(GpuPickerViewModel.DriverTooOldLine(cuda, "537.58"));
        Assert.Null(GpuPickerViewModel.DriverTooOldLine(cuda, null));
    }

    [Fact]
    public void CPUへ替えてから板を選び直すとその動かし方の既定も戻る()
    {
        var settings = new LauncherSettings { Variant = "rocm-gfx1151", WarmupOnStart = true };
        SettingsDefaults.ApplyVariant(settings, Fast);
        Assert.False(settings.WarmupOnStart);

        WindowControlHost.ApplySelection(settings, Board("amd", "rocm-gfx1151"), static _ => true);
        Assert.Equal("rocm-gfx1151", settings.Variant);
        Assert.True(settings.WarmupOnStart);
        Assert.Equal("GPU-1", settings.GpuUuid);
        Assert.Equal("板", settings.GpuName);
    }

    [Theory]
    [InlineData("rocm-gfx1151")]
    [InlineData("cu130")]
    [InlineData("cpu")]
    [InlineData(Fast)]
    public void 使うGPUの欄からCPU高速へ替えると既定を敷き_板の綴りを1つも残さない(string from)
    {
        var settings = new LauncherSettings
        {
            Variant = from, WarmupOnStart = true, PrecomputeOnStart = true, Precision = "FP32", GpuUuid = "GPU-1", GpuName = "板",
        };
        WindowControlHost.ApplyCpuFast(settings);
        Assert.Equal(Fast, settings.Variant);
        Assert.Null(settings.GpuUuid);
        Assert.Null(settings.GpuName);
        Assert.True(settings.VariantChosenByUser);
        if (from != Fast)
        {
            Assert.False(settings.WarmupOnStart);
            Assert.Null(settings.PrecomputeOnStart);
            Assert.Null(settings.Precision);
        }

        // そこから板へ戻る。
        WindowControlHost.ApplySelection(settings, Board("nvidia", "cu130"), static _ => true);
        Assert.Equal("cu130", settings.Variant);
        Assert.Equal("GPU-1", settings.GpuUuid);
    }

    [Fact]
    public void 同じ一式の中の選び直しと_一式の無い板では動かし方も既定も動かさない()
    {
        var settings = new LauncherSettings { Variant = "cu126", WarmupOnStart = true, Precision = "FP32" };
        WindowControlHost.ApplySelection(settings, Board("nvidia", "cu130"), static _ => true);
        Assert.Equal("cu126", settings.Variant);
        Assert.True(settings.WarmupOnStart);
        Assert.Equal("FP32", settings.Precision);

        WindowControlHost.ApplySelection(settings, Board("amd", "rocm-gfx1151"), static _ => false);
        Assert.Equal("cu126", settings.Variant);
        Assert.True(settings.WarmupOnStart);
    }

    // ---- 起こせない実行ファイル ------------------------------------------------

    [Theory]
    [InlineData("RuntimeError: irodori-cpu could not be started: アクセスが拒否されました。")]
    [InlineData("RuntimeError: irodori-cpu could not be started: [WinError 225] The system cannot find the file")]
    public void 実行ファイルを起こせない回は声のデータのせいにしない(string error)
    {
        var reason = ServerStateMachine.RuntimeLoadFailedReason(error);
        var band = BandText.For(ServerState.Failed, reason, new BandContext(Variant: Fast));
        Assert.Equal(BandActionKind.OpenSettings, band.Action);
        Assert.Contains("irodori-cpu.exe", band.Reason!, StringComparison.Ordinal);
        Assert.Contains("入れ直す", band.Reason!, StringComparison.Ordinal);
        Assert.DoesNotContain("声のデータ", band.Reason!, StringComparison.Ordinal);
        Assert.False(StatusViewModel.IsAcquisitionFailure(
            ServerState.Failed, reason + " OSError: No such file"));
    }

    // ---- 止められた実行ファイル（WinError 4551）が帯に届くまで ------------------------

    // OS の文は、標識の綴りに当たらない言語にする＝番号だけで見分けられることを固定する。
    private const string Blocked =
        "RuntimeError: irodori-cpu could not be started: [WinError 4551] Eine Richtlinie hat diese Datei blockiert";

    /// <summary>
    /// 読み上げ側が綴る字と、こちらの標識が同じか（読み上げ側のソースを読む）。
    /// どちらか一方だけを直すと、止められた回が「起動に失敗しました」に戻ってしまう。
    /// </summary>
    [Fact]
    public void 止められた1行の綴りは読み上げ側と同じ()
    {
        if (RepoLedger.RepoRoot() is not { } repo)
        {
            return;
        }

        var source = File.ReadAllText(Path.Combine(repo, "server", "ywk_cpu_backend.py"));
        Assert.Equal(
            2,
            source.Split("RuntimeError(f\"" + BandText.CpuFastExeStartFailedMarker + ": {_os_reason(exc)}\")").Length - 1);
        Assert.Contains("f\"[WinError {winerror}] {exc.strerror}\"", source, StringComparison.Ordinal);
        Assert.Contains("WinError 4551", SmartAppControlNotice.Markers);
    }

    private static void AssertBlockedBand(string? reason)
    {
        var band = BandText.For(ServerState.Failed, reason, new BandContext(Variant: Fast));
        Assert.Equal(BandActionKind.OpenSmartAppControl, band.Action);
        Assert.Equal(SmartAppControlNotice.Message(Fast), band.Reason);
    }

    [Fact]
    public void 止められた1行は準備運転の失敗から帯へ届く()
    {
        var status = Parse("""
            {
              "variant": "cpu-fast", "runtime": { "loaded": true, "loading": false, "error": null },
              "warmup": { "state": "failed", "error": "TEXT" }
            }
            """.Replace("TEXT", Blocked, StringComparison.Ordinal));
        var vm = new StatusViewModel(NoOp, NoOp);
        vm.BeginRun(new LauncherSettings { Variant = Fast });
        vm.ApplyState(ServerState.Ready, null);
        vm.ApplyStatus(status);

        Assert.Equal(BandActionKind.OpenSmartAppControl, vm.BandAction);
        Assert.Contains("irodori-cpu.exe", vm.BandReasonText, StringComparison.Ordinal);
        Assert.DoesNotContain("4551", vm.WarmupText, StringComparison.Ordinal);
    }

    [Fact]
    public void 止められた1行は読み込みの失敗から帯へ届く()
    {
        var machine = Starting();
        machine.ApplyReadiness(reachable: true, loaded: false, warmupRunning: false, runtimeError: Blocked);
        Assert.Equal(ServerState.Failed, machine.State);
        AssertBlockedBand(machine.FailureReason);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(1)]
    public void 止められた1行は起動のstderrから_後ろに行が続いても帯へ届く(int exitCode)
    {
        var machine = Starting();
        machine.ApplyLogLine("ywk_server: runtime load failed: " + Blocked, isStandardError: true, 18190);
        machine.ApplyLogLine("ERROR:    Application startup failed. Exiting.", isStandardError: true, 18190);
        machine.ApplyExit(exitCode);
        AssertBlockedBand(machine.FailureReason);

        // 次の起動には持ち越さない。
        machine.Reset();
        machine.ApplyLogLine("ほかの理由", isStandardError: true, 18190);
        machine.ApplyExit(exitCode);
        Assert.EndsWith("ほかの理由", machine.FailureReason, StringComparison.Ordinal);
    }

    [Fact]
    public void 声が載った後の終わりを_起動のときに止められた1行のせいにしない()
    {
        var machine = Starting();
        machine.ApplyLogLine(Blocked, isStandardError: true, 18190);
        machine.ApplyLogLine("runtime loaded in 0.4s", isStandardError: true, 18190);
        Assert.True(machine.RuntimeLoadedSeen);
        machine.ApplyLogLine("MemoryError", isStandardError: true, 18190);
        machine.ApplyExit(1);
        Assert.EndsWith("MemoryError", machine.FailureReason, StringComparison.Ordinal);
    }

    private static ServerStateMachine Starting()
    {
        var machine = new ServerStateMachine();
        machine.Reset();
        machine.ApplyStarted();
        return machine;
    }

    [Fact]
    public void 展開の見積りは従来のCPUの実測を借りない()
    {
        // torch の無い一式を組んで測った比（28,499,656 B → 79,550,195 B・2026-12-29）。
        Assert.Equal("実測 2.79 倍", FetchPlanner.ExpansionFactorFor(Fast).Describe());
        Assert.Equal("実測 3.6 倍", FetchPlanner.ExpansionFactorFor("cpu").Describe());
    }
}
