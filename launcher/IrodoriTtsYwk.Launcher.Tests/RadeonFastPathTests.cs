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
using Xunit.Abstractions;

namespace IrodoriTtsYwk.Launcher.Tests;

/// <summary>
/// v2.2.2（司令官の指示 2026-12-30）＝gfx1151 以外の Radeon を速い動かし方に寄せ、戻せるようにし、
/// 問題の検出と報告で回収する。
/// </summary>
public sealed class RadeonFastPathTests(ITestOutputHelper output) : IDisposable
{
    private const string Aotriton = "TORCH_ROCM_AOTRITON_ENABLE_EXPERIMENTAL";

    private static readonly DateTimeOffset T0 = new(2026, 12, 30, 12, 0, 0, TimeSpan.FromHours(9));

    private readonly string _root = TestArchives.NewTempDir("fast-path");

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static AppPaths Paths() =>
        new(@"C:\app", @"C:\app", @"C:\data\runtime", @"C:\data", developerMode: false);

    private static IReadOnlyDictionary<string, string> Env(string variant, bool safe = false) =>
        ServerEnvironment.Build(new LauncherSettings { Variant = variant, RadeonSafeMode = safe }, Paths(), 0);

    // ---- 起こし方 --------------------------------------------------------------

    [Theory]
    [InlineData("rocm-gfx1100")]
    [InlineData("rocm-gfx1101")]
    [InlineData("rocm-gfx1102")]
    [InlineData("rocm-gfx1200")]
    [InlineData("rocm-gfx1201")]
    public void 速い世代は復号もGPUで_注意機構の速い道を開け_安全な動かし方で戻る(string variant)
    {
        var fast = Env(variant);
        Assert.Equal("cuda:0", fast[ServerEnvironment.ModelDevice]);
        Assert.Equal("cuda:0", fast[ServerEnvironment.CodecDevice]);
        Assert.Equal("1", fast[Aotriton]);
        Assert.Equal("1", fast[ServerEnvironment.OpenBlasNumThreads]);
        Assert.False(fast.ContainsKey(ServerEnvironment.ModelPrecision));

        var safe = Env(variant, safe: true);
        Assert.Equal("cuda:0", safe[ServerEnvironment.ModelDevice]);
        Assert.Equal("cpu", safe[ServerEnvironment.CodecDevice]);
        Assert.False(safe.ContainsKey(Aotriton));
        Assert.False(safe.ContainsKey(ServerEnvironment.OpenBlasNumThreads));
        Assert.False(safe.ContainsKey(ServerEnvironment.ModelPrecision));

        // 精度は載せない（子が、置き場に合わせて決める）＝v2.2.1 と同じ形。
        Assert.False(safe.ContainsKey(ServerEnvironment.CodecPrecision));
        Assert.False(safe.ContainsKey(ServerEnvironment.RocmFp32Model));
    }

    [Theory]
    [InlineData("rocm-gfx1030")]
    [InlineData("rocm-gfx1031")]
    [InlineData("rocm-gfx1032")]
    [InlineData("rocm-gfx1010")]
    public void 旧世代も既定は同じ速い形で_安全な動かし方ではモデルfp32と復号CPUに戻る(string variant)
    {
        var fast = Env(variant);
        Assert.Equal("cuda:0", fast[ServerEnvironment.ModelDevice]);
        Assert.Equal("cuda:0", fast[ServerEnvironment.CodecDevice]);
        Assert.Equal("1", fast[Aotriton]);
        Assert.False(fast.ContainsKey(ServerEnvironment.ModelPrecision));
        Assert.False(fast.ContainsKey(ServerEnvironment.CodecPrecision));
        Assert.False(fast.ContainsKey(ServerEnvironment.RocmFp32Model));

        // 世代の名のほかは、RX 7900 の速い形と 1 つも違わない。
        static IEnumerable<string> Rest(IReadOnlyDictionary<string, string> env) =>
            env.Where(static p => p.Key != ServerEnvironment.Variant).Select(static p => p.Key + "=" + p.Value).Order();
        Assert.Equal(Rest(Env("rocm-gfx1100")), Rest(fast));

        var safe = Env(variant, safe: true);
        Assert.Equal("cuda:0", safe[ServerEnvironment.ModelDevice]);
        Assert.Equal("cpu", safe[ServerEnvironment.CodecDevice]);
        Assert.Equal("fp32", safe[ServerEnvironment.ModelPrecision]);
        Assert.Equal("1", safe[ServerEnvironment.RocmFp32Model]);
        Assert.False(safe.ContainsKey(ServerEnvironment.CodecPrecision));
        Assert.False(safe.ContainsKey(Aotriton));
        Assert.False(safe.ContainsKey(ServerEnvironment.OpenBlasNumThreads));
    }

    [Theory]
    [InlineData("rocm-gfx1151", "cuda:0")]
    [InlineData("cu130", "cuda:0")]
    [InlineData("cu126", "cuda:0")]
    [InlineData("cpu", "cpu")]
    public void ほかの動かし方は今のままで_安全な動かし方の印にも動じない(string variant, string codec)
    {
        foreach (var safe in new[] { false, true })
        {
            var env = Env(variant, safe);
            Assert.Equal(codec, env[ServerEnvironment.CodecDevice]);
            Assert.False(env.ContainsKey(Aotriton));
            Assert.False(env.ContainsKey(ServerEnvironment.RocmFp32Model));
        }
    }

    [Fact]
    public void 速い世代の印は確かめたかどうかと独立()
    {
        Assert.Equal(
            ["gfx1010", "gfx1030", "gfx1031", "gfx1032", "gfx1100", "gfx1101", "gfx1102", "gfx1200", "gfx1201"],
            RadeonGenerations.All.Where(static g => g.FastPath).Select(static g => g.Arch).Order());
        Assert.True(RadeonGenerations.ForArch("gfx1102") is { Verified: true, FastPath: true });
        Assert.True(RadeonGenerations.ForArch("gfx1100") is { Verified: false, FastPath: true });
        Assert.True(RadeonGenerations.ForArch("gfx1151") is { Verified: true, FastPath: false });
        Assert.All(RadeonGenerations.All.Where(static g => g.Legacy), static g => Assert.True(g is { Verified: false, FastPath: true }));
    }

    // ---- 設定 ------------------------------------------------------------------

    [Fact]
    public void 安全な動かし方は檔を往復しても写しでも残り_古い檔では切()
    {
        var path = Path.Combine(_root, "settings.json");
        var store = new JsonSettingsStore(path);
        store.Save(new LauncherSettings { Variant = "rocm-gfx1102", RadeonSafeMode = true });
        using (var saved = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path)))
        {
            Assert.True(saved.RootElement.GetProperty("radeonSafeMode").GetBoolean());
        }

        var back = store.Load();
        Assert.True(back.RadeonSafeMode);
        Assert.True(back.Clone().RadeonSafeMode);
        var target = new LauncherSettings();
        SettingsViewModel.CopyInto(back, target);
        Assert.True(target.RadeonSafeMode);

        File.WriteAllText(path, """{ "schema": 1, "variant": "rocm-gfx1102" }""");
        Assert.False(store.Load().RadeonSafeMode);
    }

    [Theory]
    [InlineData("rocm-gfx1102", true)]
    [InlineData("rocm-gfx1201", true)]
    [InlineData("rocm-gfx1151", false)]
    [InlineData("rocm-gfx1031", true)]
    [InlineData("rocm-gfx1010", true)]
    [InlineData("cu130", false)]
    [InlineData("cpu-fast", false)]
    public void 設定の欄は速い世代の時だけ見え_取り消しで戻る(string variant, bool visible)
    {
        var live = new LauncherSettings { Variant = variant };
        var vm = new SettingsViewModel(
            live, new JsonSettingsStore(Path.Combine(_root, "s.json")), Paths(), null, new DriverRequirement());
        Assert.Equal(visible, vm.IsRadeonFastPath);

        var raised = new List<string?>();
        vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
        vm.RadeonSafeMode = true;
        Assert.True(vm.IsDirty);
        Assert.False(live.RadeonSafeMode); // 適用するまで本物は動かない
        vm.Revert();
        Assert.False(vm.RadeonSafeMode);
        Assert.Contains(nameof(vm.RadeonSafeMode), raised);

        raised.Clear();
        vm.Variant = variant == "rocm-gfx1102" ? "cu130" : "rocm-gfx1102";
        Assert.Contains(nameof(vm.IsRadeonFastPath), raised);
        Assert.Equal(variant != "rocm-gfx1102", vm.IsRadeonFastPath);
    }

    [Fact]
    public void 設定の字は決めたとおり()
    {
        Assert.Equal("安全な動かし方にする（遅くなります）", UiStrings.SettingsRadeonSafeModeCheck);
        Assert.Equal(
            "Radeon RX 9000／7000／6000 シリーズと RX 5700／5600 XT は、速い動かし方が既定です（v2.2.2 から）。画面が暗くなる・読み上げが失敗する・起動できないなどの"
            + "不具合が出たときに✓を入れて、〔適用〕を押してください。読み上げは数倍遅くなります。（アプリを開き直すと効きます）",
            UiStrings.SettingsRadeonSafeModeNote);
    }

    // ---- 検出 ------------------------------------------------------------------

    private sealed class FakeStops : IDisplayDriverStopSource
    {
        public List<DisplayDriverStop> Log { get; } = [];

        public List<DateTimeOffset> Asked { get; } = [];

        public bool Available { get; set; } = true;

        public IReadOnlyList<DisplayDriverStop> ReadSince(DateTimeOffset since)
        {
            Asked.Add(since);
            return Available ? Log.ToArray() : [];
        }
    }

    [Fact]
    public void 数えるのは起こした後のAMDのドライバの物だけ()
    {
        DisplayDriverStop[] log =
        [
            new(T0.AddMinutes(-1), "amdwddmg"),
            new(T0, "amdwddmg"),
            new(T0.AddMinutes(1), "nvlddmkm"),
            new(T0.AddMinutes(2), "amdkmdag"),
            new(T0.AddMinutes(3), "AMDWDDMG"),
            new(T0.AddMinutes(4), string.Empty),
        ];
        Assert.Equal(["amdkmdag", "AMDWDDMG"], DisplayDriverWatch.OnlyAmd(log, T0).Select(static s => s.Driver));
    }

    [Fact]
    public async Task 増えた回だけ知らせ_起こし直しても捨てず_動かし方が替われば0から()
    {
        var source = new FakeStops();
        var watch = new DisplayDriverWatch { Source = source, Delay = static (_, _) => Task.CompletedTask };
        var increased = 0;
        watch.Increased += (_, _) => increased++;

        watch.Begin("a", T0);
        Assert.Null(watch.Stops); // まだ読んでいない＝0 とは言わない
        await watch.CheckAsync(T0);
        Assert.Empty(watch.Stops!);
        Assert.Equal(0, increased);

        source.Log.Add(new(T0.AddMinutes(1), "amdwddmg"));
        await watch.CheckAsync(T0);
        await watch.CheckAsync(T0);
        Assert.Single(watch.Stops!);
        Assert.Equal(1, increased);

        // 止めている間（T0+5〜T0+10）の物は数えない。
        source.Log.Add(new(T0.AddMinutes(7), "amdwddmg"));
        watch.Begin("a", T0.AddMinutes(10));
        source.Log.Add(new(T0.AddMinutes(11), "amdwddmg"));
        await watch.CheckAsync(T0.AddMinutes(10));
        Assert.Equal([T0.AddMinutes(1), T0.AddMinutes(11)], watch.Stops!.Select(static s => s.At));
        Assert.Equal(2, increased);

        // 読めなかった回は、前に数えた物を消さない。
        source.Available = false;
        await watch.CheckAsync(T0.AddMinutes(10));
        Assert.Equal(2, watch.Stops!.Count);

        watch.Begin("b", T0.AddMinutes(20));
        await watch.CheckAsync(T0.AddMinutes(20));
        Assert.Null(watch.Stops); // 読めないまま＝0 回とは言わない
        watch.Begin(null, T0.AddMinutes(30));
        Assert.Null(watch.Stops);
    }

    [Fact]
    public async Task 落ちた回はもう一度読み_起こす前の失敗では読まない()
    {
        var source = new FakeStops();
        var watch = new DisplayDriverWatch
        {
            Source = source,
            Delay = (_, _) =>
            {
                // 記録は、落ちた後に少し遅れて載る。
                source.Log.Add(new(T0.AddSeconds(30), "amdwddmg"));
                return Task.CompletedTask;
            },
        };
        await watch.EndAsync();
        Assert.Empty(source.Asked);

        watch.Begin("a", T0);
        await watch.EndAsync();
        Assert.Equal([T0, T0], source.Asked);
        Assert.Single(watch.Stops!);

        // もう終わっている（起こす前の検査で断られた回など）＝間に起きた物を拾わない。
        await watch.EndAsync();
        Assert.Equal(2, source.Asked.Count);
    }

    [Fact]
    public async Task 使えている間は60秒おきに読み_終われば止まる()
    {
        var source = new FakeStops();
        var waits = new List<TimeSpan>();
        var third = new TaskCompletionSource();
        var watch = new DisplayDriverWatch
        {
            Source = source,
            Delay = (span, token) =>
            {
                waits.Add(span);
                if (waits.Count < 3)
                {
                    return Task.CompletedTask;
                }

                third.TrySetResult();
                return Task.Delay(Timeout.Infinite, token);
            },
        };
        watch.Watch(); // 起こしていない＝何もしない
        Assert.Empty(waits);

        watch.Begin("a", T0);
        watch.Watch();
        watch.Watch(); // 二重に回さない
        await third.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(3, source.Asked.Count);
        Assert.All(waits, static w => Assert.Equal(TimeSpan.FromSeconds(60), w));
        watch.Close();
    }

    [Fact]
    public void 実機の記録は例外なく読める()
    {
        var failures = new List<string>();
        var source = new WindowsDisplayDriverStops(failures.Add);
        var stops = source.ReadSince(DateTimeOffset.Now.AddDays(-30));

        output.WriteLine("読めた={0}・30 日で {1} 回（AMD は {2} 回）", source.Available, stops.Count,
            DisplayDriverWatch.OnlyAmd(stops, DateTimeOffset.MinValue).Count());

        // 権限の無い機体では読めない事も在る＝その回は空で、1 行だけ残る。
        Assert.Equal(source.Available, failures.Count == 0);
        Assert.All(stops, static s => Assert.True(s.At > DateTimeOffset.Now.AddDays(-31)));
    }

    /// <summary>引く条件の字そのもの＝打ち間違えると、例外も出ずに「0 件」になる。時刻は UTC。</summary>
    [Fact]
    public void 記録を引く条件の字() => Assert.Equal(
        "*[System[Provider[@Name='Display'] and (EventID=4101) and TimeCreated[@SystemTime>='2026-12-30T03:00:00.000Z']]]",
        WindowsDisplayDriverStops.Query(T0));

    [Theory]
    [InlineData("amdwddmg", "amdwddmg", true)]
    [InlineData("amdkmdag ", "amdkmdag", true)]
    [InlineData("nvlddmkm", "nvlddmkm", false)]
    [InlineData("", "", false)]
    [InlineData(null, "", false)]
    public void 記録の最初のデータをドライバの名として採る(string? first, string driver, bool counted)
    {
        var stop = WindowsDisplayDriverStops.ToStop(T0.LocalDateTime, [first, "あと"]);
        Assert.Equal(driver, stop.Driver);
        Assert.Equal(T0, stop.At);
        Assert.Equal(counted, DisplayDriverWatch.OnlyAmd([stop], T0.AddSeconds(-1)).Any());
    }

    [Fact]
    public void データの無い記録は名無しで_数えない()
    {
        var stop = WindowsDisplayDriverStops.ToStop(T0.LocalDateTime, []);
        Assert.Equal(string.Empty, stop.Driver);
        Assert.Empty(DisplayDriverWatch.OnlyAmd([stop], T0.AddSeconds(-1)));
    }

    // ---- 黄色の知らせ -----------------------------------------------------------

    private static StatusViewModel Running(LauncherSettings settings, ServerState state = ServerState.Ready)
    {
        var vm = new StatusViewModel(static () => Task.CompletedTask, static () => Task.CompletedTask);
        vm.ApplySettings(settings);
        vm.BeginRun(settings);
        vm.ApplyState(state, null);
        return vm;
    }

    [Fact]
    public void 知らせは速い動かし方で_安全な動かし方が切の時だけ出る()
    {
        DisplayDriverStop[] stops = [new(T0, "amdwddmg"), new(T0.AddMinutes(5), "amdwddmg")];
        var settings = new LauncherSettings { Variant = "rocm-gfx1102" };
        var vm = Running(settings);
        vm.Clock = static () => T0.AddMinutes(10);
        Assert.False(vm.DisplayDriverNoticeVisible);

        vm.ApplyDisplayDriverStops(stops);
        Assert.True(vm.DisplayDriverNoticeVisible);
        var last = T0.AddMinutes(5).ToLocalTime().ToString("HH:mm");
        Assert.Equal(
            "Windows の記録に、画面のドライバが止まって復旧した跡が 2 回あります（最後は " + last + "）。"
            + "この GPU での読み上げが元かもしれません。まず〔結果の知らせ方〕を押して、知らせてください。"
            + "画面が暗くなる事が続くときは、そのあとで「設定」→「詳細（上級者向け）」の「安全な動かし方にする」を試してください。",
            vm.DisplayDriverReasonText);
        Assert.Equal("画面のドライバが一時止まった記録があります。", BandText.DisplayDriverHeadline);
        Assert.Equal(
            "画面のドライバが一時止まった記録があります（2 回・最後 " + last + "）。",
            BandText.DisplayDriverLogLine(2, T0.AddMinutes(5), T0.AddMinutes(10)));
        Assert.Equal(BandText.Ready, vm.BandStateText); // 読み上げの名乗りは変えない

        vm.ApplyState(ServerState.Failed, "落ちた");
        Assert.True(vm.DisplayDriverNoticeVisible);
        vm.ApplyState(ServerState.Stopped, null);
        Assert.False(vm.DisplayDriverNoticeVisible);
        vm.ApplyState(ServerState.Ready, null);

        // 安全な動かし方を選んだら黙る（効くのは次に開いた時から＝その 1 行が出る）。
        settings.RadeonSafeMode = true;
        vm.ApplySettings(settings);
        Assert.False(vm.DisplayDriverNoticeVisible);
        Assert.Equal(UiStrings.SettingsPending, vm.SettingsPendingText);
        Assert.True(vm.FastPathFor("rocm-gfx1102")); // 走っているのはまだ速い方

        foreach (var other in new[]
                 {
                     new LauncherSettings { Variant = "rocm-gfx1102", RadeonSafeMode = true },
                     new LauncherSettings { Variant = "rocm-gfx1151" },
                     new LauncherSettings { Variant = "rocm-gfx1031", RadeonSafeMode = true },
                     new LauncherSettings { Variant = "cu130" },
                 })
        {
            var quiet = Running(other);
            quiet.ApplyDisplayDriverStops(stops);
            Assert.False(quiet.DisplayDriverNoticeVisible);
        }

        var legacy = Running(new LauncherSettings { Variant = "rocm-gfx1031" });
        legacy.ApplyDisplayDriverStops(stops);
        Assert.True(legacy.DisplayDriverNoticeVisible);
    }

    [Fact]
    public void 日をまたいだ時刻には月日が付く()
    {
        // 端末の時計の地域に依らない＝現地の昼を基にする。
        var noon = new DateTimeOffset(new DateTime(2026, 12, 9, 12, 5, 0, DateTimeKind.Local));
        Assert.Contains("・最後 12:05）", BandText.DisplayDriverLogLine(1, noon, noon.AddHours(3)), StringComparison.Ordinal);
        Assert.Contains("・最後 12/9 12:05）", BandText.DisplayDriverLogLine(1, noon, noon.AddDays(1)), StringComparison.Ordinal);
        Assert.Contains("（最後は 12/9 12:05）", BandText.DisplayDriverWhy(1, noon, noon.AddDays(1)), StringComparison.Ordinal);
    }

    [Fact]
    public void 知らせは画面へ通知し_ほかの表示に譲り_声の準備中にも出る()
    {
        var vm = Running(new LauncherSettings { Variant = "rocm-gfx1102" });
        vm.SleepAction = static () => Task.CompletedTask;
        var raised = new List<string?>();
        vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
        vm.ApplyDisplayDriverStops([new(T0, "amdwddmg")]);
        Assert.Contains(nameof(vm.DisplayDriverNoticeVisible), raised);
        Assert.Contains(nameof(vm.DisplayDriverReasonText), raised);
        Assert.True(vm.DisplayDriverNoticeVisible);

        void Expect(bool visible, Action act)
        {
            raised.Clear();
            act();
            Assert.Equal(visible, vm.DisplayDriverNoticeVisible);
            Assert.Contains(nameof(vm.DisplayDriverNoticeVisible), raised);
        }

        Expect(false, vm.OpenSleepConfirm);
        Expect(true, () => vm.SleepConfirmOpen = false);
        Expect(false, vm.ShowWakeHint);
        Expect(true, vm.DismissWakeHint);
        Expect(false, () => vm.ApplyControl(ControlContract.StateSwitching));
        Expect(true, () => vm.ApplyControl(ControlContract.StateReady));
        Expect(true, () => vm.ApplyState(ServerState.Warming, null));
        Expect(false, () => vm.ApplyState(ServerState.Listening, null));
    }

    [Fact]
    public void 音がこわれていた回は_速い動かし方の時だけ安全な動かし方を案内する()
    {
        static string Reason(LauncherSettings settings)
        {
            var vm = Running(settings);
            vm.ApplyStatus(new StatusResponse { Warmup = new WarmupStatus { Error = StatusViewModel.AudioCheckMarker + ": x" } });
            return vm.BandReasonText;
        }

        Assert.Equal(
            BandText.AudioBrokenWhy
            + "「設定」→「詳細（上級者向け）」の「安全な動かし方にする」に✓を入れて〔適用〕を押し、アプリを開き直して試す事もできます。",
            Reason(new LauncherSettings { Variant = "rocm-gfx1201" }));
        Assert.EndsWith(BandText.AudioBrokenSafeMode, Reason(new LauncherSettings { Variant = "rocm-gfx1031" }), StringComparison.Ordinal);
        Assert.Equal(BandText.AudioBrokenWhy, Reason(new LauncherSettings { Variant = "rocm-gfx1201", RadeonSafeMode = true }));
        Assert.Equal(BandText.AudioBrokenWhy, Reason(new LauncherSettings { Variant = "rocm-gfx1151" }));
        Assert.Equal(BandText.AudioBrokenWhy, Reason(new LauncherSettings { Variant = "cu130" }));
    }

    // ---- 報告 ------------------------------------------------------------------

    [Theory]
    [InlineData("INFO:     127.0.0.1:50000 - \"POST /v1/audio/speech HTTP/1.1\" 500 Internal Server Error", true)]
    [InlineData("INFO:     127.0.0.1:50000 - \"POST /v1/audio/speech HTTP/1.1\" 503 Service Unavailable", false)]
    [InlineData("INFO:     127.0.0.1:50000 - \"POST /v1/audio/speech HTTP/1.1\" 400 Bad Request", false)]
    [InlineData("INFO:     127.0.0.1:50000 - \"POST /v1/audio/speech HTTP/1.1\" 200 OK", false)]
    [InlineData("INFO:     127.0.0.1:50000 - \"GET /ywk/status HTTP/1.1\" 500 Internal Server Error", false)]
    [InlineData("\"POST /v1/audio/speech HTTP/1.1\" 5", false)]
    [InlineData(null, false)]
    public void 読み上げの失敗の1行を見分ける(string? line, bool expected) =>
        Assert.Equal(expected, ServerLogParser.IsSynthesisFailure(line));

    [Fact]
    public void 失敗の数は動かし方か板が替わった時だけ0から()
    {
        var tally = new TroubleTally();
        tally.Begin("rocm-gfx1102", true, "a");
        tally.AddFailure();
        tally.Begin("rocm-gfx1102", true, "a");
        Assert.Equal(1, tally.Failures);
        tally.Begin("rocm-gfx1102", false, "a");
        Assert.Equal(0, tally.Failures);
        tally.AddFailure();
        tally.Begin("rocm-gfx1102", false, "b");
        Assert.Equal(0, tally.Failures);
    }

    private static ControlSnapshot Snapshot(string state, string? code, int affected) => new(
        1, "irodori", "v2.2.2", state, null, code, "x", "x", null, null, new ControlGpu(null, null, null),
        new ControlMemory(12L << 30, null),
        ControlGpuPressure.Neutral with { AffectedTotal = affected, SlowCount = 1 },
        new ControlServer(18088, state is "ready" or "warming" or "switching" ? 1 : null), null!);

    private static GpuEntry Board(string name, string arch, string? driver = null, bool usable = true) => new(
        "gpu-x", name, "amd", "rocm", 8L << 30, false, usable, GpuCatalog.IsVerifiedBoard(arch, name),
        null, usable ? null : ControlContract.GpuRuntimeNotInstalled, false, false, driver, arch);

    [Fact]
    public void まとめに動かし方と不具合の数が載る()
    {
        DisplayDriverStop[] stops = [new(T0, "amdwddmg")];
        string Text(string variant, GpuReportFacts facts) => GpuReport.Short(
            "v2.2.2", Board("AMD Radeon RX 7600", "gfx1102"), variant, Snapshot("ready", null, 3), [], facts);

        var fast = Text("rocm-gfx1102", new(true, stops, 2));
        Assert.Contains("\n動かし方: rocm-gfx1102（速い）\n", fast, StringComparison.Ordinal);
        Assert.Contains("\n不具合: 画面の停止 1・失敗 2・遅れ 3\n", fast, StringComparison.Ordinal);
        Assert.EndsWith("読み上げ: （声が出たか・短い文で何秒か）", fast, StringComparison.Ordinal);
        Assert.Contains("動かし方: rocm-gfx1102（安全）\n", Text("rocm-gfx1102", new(false, [], 0)), StringComparison.Ordinal);

        // 数えていない物は 0 と書かずに省く（RTX では画面の停止を数えていない）。
        var rtx = Text("cu130", new(null, null, 0));
        Assert.Contains("動かし方: cu130\n不具合", rtx.Replace("結果: ready\n", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Contains("不具合: 失敗 0・遅れ 3\n", rtx, StringComparison.Ordinal);
        Assert.Contains("（gfx1102）", rtx, StringComparison.Ordinal); // 動かし方と違う世代の板は、世代も書く
        Assert.DoesNotContain("不具合", Text(RuntimeVariants.CpuFast, new(null, null, 0)), StringComparison.Ordinal);

        // 前の事＝0 の項目は省き、両方 0 なら行ごと無い。
        string Before(int displayStops, int failures) => Text(
            "rocm-gfx1102", new(false, [], 0, Before: new("rocm-gfx1102", "x", displayStops, failures, T0)));
        Assert.Contains("\n前（速い）: 画面の停止 2・失敗 1\n", Before(2, 1), StringComparison.Ordinal);
        Assert.Contains("\n前（速い）: 失敗 1\n", Before(0, 1), StringComparison.Ordinal);
        Assert.DoesNotContain("前（速い）", Before(0, 0), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("failed")]
    [InlineData("sleeping")]
    [InlineData("stopped")]
    [InlineData("switching")]
    public void 読み上げ側が居ない間は遅れを載せない(string state)
    {
        var text = GpuReport.Short(
            "v", null, "rocm-gfx1102", Snapshot(state, null, 3), [], new GpuReportFacts(true, [], 0));
        Assert.Contains("不具合: 画面の停止 0・失敗 0\n", text, StringComparison.Ordinal);
    }

    /// <summary>長い回は行を落として収める＝不具合と「前」の行、終わりの行はどの回にも残る。</summary>
    [Theory]
    [InlineData("ready", null, 3, false)]
    [InlineData("ready", null, 6, false)]
    [InlineData("failed", "server_crashed", 3, false)]
    [InlineData("failed", "server_crashed", 6, false)]
    [InlineData("ready", null, 3, true)]
    [InlineData("ready", null, 6, true)]
    [InlineData("failed", "server_crashed", 3, true)]
    [InlineData("failed", "server_crashed", 6, true)]
    public void まとめは長い板の名でもXの1投稿に収まる(string state, string? code, int shots, bool before)
    {
        DisplayDriverStop[] stops = Enumerable.Range(0, 12)
            .Select(static i => new DisplayDriverStop(T0.AddMinutes(i), "amdwddmg")).ToArray();
        var log = Enumerable.Range(1, shots).Select(i => $"INFO warmup shot {i}/{shots} kind=voice key=a seconds=- ms=12340").ToArray();
        var text = GpuReport.Short(
            "v2.2.2", Board("AMD Radeon RX 7900 XTX", "gfx1100", "32.0.23033.1002"), "rocm-gfx1100",
            Snapshot(state, code, 345), log,
            new GpuReportFacts(
                !before, stops, 12, Before: before ? new("rocm-gfx1100", "AMD Radeon RX 7900 XTX", 12, 12, T0, 12) : null));
        output.WriteLine("重み {0}\n{1}", GpuReport.PostWeight(text), text);
        Assert.True(GpuReport.PostWeight(text) <= 280, text);
        Assert.Contains("\n不具合: 画面の停止 12・失敗 12", text, StringComparison.Ordinal);
        Assert.Equal(before, text.Contains("\n前（速い）: 画面の停止 12・失敗 12・起動できず 12\n", StringComparison.Ordinal));
        Assert.EndsWith("読み上げ: （声が出たか・短い文で何秒か）", text, StringComparison.Ordinal);
        Assert.Equal(!before, text.Contains("GPU メモリ", StringComparison.Ordinal)); // ふつうの回は 1 行も落とさない
    }

    [Theory]
    [InlineData("ready", null)]
    [InlineData("failed", "server_crashed")]
    public void 速い回に起動できずが付いてもXの1投稿に収まる(string state, string? code)
    {
        var log = Enumerable.Range(1, 6).Select(static i => $"INFO warmup shot {i}/6 kind=voice key=a seconds=- ms=12340").ToArray();
        var text = GpuReport.Short(
            "v2.2.2", Board("AMD Radeon RX 7900 XTX", "gfx1100", "32.0.23033.1002"), "rocm-gfx1100",
            Snapshot(state, code, 345), log,
            new GpuReportFacts(true, [], 0, Total: new("rocm-gfx1100", null, 12, 12, T0, 12)));
        Assert.True(GpuReport.PostWeight(text) <= GpuReport.PostLimit, text);
        Assert.Contains("\n不具合: 画面の停止 12・失敗 12" + (code is null ? "・遅れ 345" : null) + "・起動できず 12\n", text, StringComparison.Ordinal);
    }

    [Fact]
    public void 保存するファイルの頭に止まった時刻とドライバの名が載り_パスは畳む()
    {
        var lines = GpuReport.FileHeader(
            "rocm-gfx1102", Snapshot("ready", null, 0),
            new(true, [new(T0, "amdwddmg"), new(T0, @"amd C:\Users\someone\x")], 0,
                Before: new("rocm-gfx1102", null, 4, 0, T0)));
        Assert.Equal("動かし方: rocm-gfx1102（速い）", lines[0]);
        Assert.Equal("不具合: 画面の停止 2・失敗 0・遅れ 0", lines[1]);
        Assert.Equal("前（速い）: 画面の停止 4（最後 " + T0.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") + "）", lines[2]);
        Assert.Equal(
            "画面のドライバの停止: " + T0.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") + " amdwddmg", lines[3]);
        Assert.DoesNotContain("someone", string.Join('\n', lines), StringComparison.Ordinal);
    }

    // ---- RX 7600 を確認済みに -----------------------------------------------------

    [Theory]
    [InlineData("AMD Radeon RX 7600", true)]
    [InlineData("AMD Radeon(TM) RX 7600", true)]
    [InlineData("AMD Radeon RX 7600 XT", false)]
    [InlineData("AMD Radeon RX 7600XT", false)]
    [InlineData("AMD Radeon RX 7600S", false)]
    [InlineData("AMD Radeon RX 7600M XT", false)]
    [InlineData("AMD Radeon PRO W7600", false)]
    [InlineData("AMD Radeon RX 7700S", false)]
    [InlineData(null, false)]
    public void 確かめたのは無印のRX7600だけ(string? name, bool expected)
    {
        Assert.Equal(expected, GpuCatalog.IsPlainRx7600(name));
        Assert.Equal(expected, GpuCatalog.IsVerifiedBoard("gfx1102", name));
        Assert.False(GpuCatalog.IsVerifiedBoard("gfx1151", name));
        Assert.False(GpuCatalog.IsVerifiedBoard("gfx1100", name));
    }

    [Fact]
    public async Task RX7600は試作ではなくなるが_結果の知らせ方は残る()
    {
        Assert.False(RadeonGenerations.IsExperimental("rocm-gfx1102"));
        Assert.Equal("ROCm（Radeon RX 7600 / 7600 XT 向け）", RuntimeVariants.DisplayName("rocm-gfx1102"));

        var plain = Board("AMD Radeon RX 7600", "gfx1102");
        var xt = Board("AMD Radeon RX 7600 XT", "gfx1102");
        Assert.False(GpuPickerViewModel.IsExperimental(plain));
        Assert.False(GpuPickerViewModel.IsExperimental(xt));
        Assert.Equal("AMD Radeon RX 7600（8 GB）", GpuPickerViewModel.LabelFor(plain));
        Assert.EndsWith(UiStrings.GpuPickerUnverifiedSuffix, GpuPickerViewModel.LabelFor(xt), StringComparison.Ordinal);

        foreach (var (board, visible) in new[]
                 {
                     (plain, true), (xt, true), (Board("AMD Radeon RX 7600", "gfx1102", usable: false), true),
                     (Board("AMD Radeon(TM) 8060S Graphics", "gfx1151"), false),
                 })
        {
            var vm = new GpuPickerViewModel { ReportAction = static () => Task.FromResult<string?>(null) };
            vm.Attach(
                (_, _) => Task.FromResult<IReadOnlyList<GpuEntry>>([board]), static _ => Task.FromResult<string?>(null));
            await vm.RefreshAsync();
            Assert.Equal(visible, vm.ReportVisible);
            Assert.Equal(board == xt, vm.SelectedNote.Contains(UiStrings.UnverifiedBoardNote, StringComparison.Ordinal));
        }

        // 取得の前から「動作は未確認」と言う（8050S の字は変えない）。
        var absent = Board("AMD Radeon RX 7600 XT", "gfx1102", usable: false);
        Assert.Equal(
            "AMD Radeon RX 7600 XT（8 GB）　— 動作は未確認　— はじめに、動かすための一式の取得が要ります",
            GpuPickerViewModel.LabelFor(absent));
        Assert.DoesNotContain(
            UiStrings.GpuPickerUnverifiedSuffix,
            GpuPickerViewModel.LabelFor(Board("AMD Radeon(TM) 8050S Graphics", "gfx1151", usable: false)),
            StringComparison.Ordinal);

        var line = FirstRunViewModel.DecisionLineFor(
            "rocm-gfx1102", "AMD Radeon RX 7600", new Services.Gpu.DriverProbe(null, 1, true));
        Assert.StartsWith(FirstRunViewModel.DecisionLead + "AMD の Radeon", line, StringComparison.Ordinal);
        Assert.DoesNotContain("試作", line, StringComparison.Ordinal);
        Assert.EndsWith("ROCm で動かします。", line, StringComparison.Ordinal);
        const string Note = "この GPU では、まだ動作を確認できていません（同じ世代の Radeon RX 7600 では確認済みです）。"
                            + "動いた場合も、動かなかった場合も、結果をお知らせいただけると助かります。";
        Assert.EndsWith(
            "（AMD Radeon RX 7600 XT）・ROCm で動かします。" + Note,
            FirstRunViewModel.DecisionLineFor("rocm-gfx1102", "AMD Radeon RX 7600 XT"), StringComparison.Ordinal);

        // 名乗る名がまだ無い回・ほかの会社の板の名しか無い回も、一覧で決まった板で見る。
        Assert.EndsWith(
            Note, FirstRunViewModel.DecisionLineFor("rocm-gfx1102", null, boardName: "AMD Radeon RX 7600 XT"),
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            Note, FirstRunViewModel.DecisionLineFor("rocm-gfx1102", "NVIDIA GeForce RTX 3090"), StringComparison.Ordinal);
        Assert.DoesNotContain(
            Note, FirstRunViewModel.DecisionLineFor("rocm-gfx1151", "AMD Radeon(TM) 8050S Graphics"), StringComparison.Ordinal);
    }
}

/// <summary>
/// 環境変数を差し替える試験（ほかの試験と並べて走らせない＝同じ名を <see cref="ServerEnvironment.Build"/> が読む）。
/// </summary>
[Collection(EnvironmentVariableCollection.Name)]
public sealed class RadeonFastPathEnvironmentTests
{
    private const string Aotriton = "TORCH_ROCM_AOTRITON_ENABLE_EXPERIMENTAL";

    private static IReadOnlyDictionary<string, string> With(string name, string value, string variant)
    {
        var before = Environment.GetEnvironmentVariable(name);
        Environment.SetEnvironmentVariable(name, value);
        try
        {
            var paths = new AppPaths(@"C:\app", @"C:\app", @"C:\data\runtime", @"C:\data", developerMode: false);
            return ServerEnvironment.Build(new LauncherSettings { Variant = variant }, paths, 0);
        }
        finally
        {
            Environment.SetEnvironmentVariable(name, before);
        }
    }

    [Fact]
    public void 親の環境に同じ名が在ればそちらを通す()
    {
        var env = With(Aotriton, "0", "rocm-gfx1102");
        Assert.False(env.ContainsKey(Aotriton)); // 載せない＝子は親の 0 を継ぐ
        Assert.Equal("cuda:0", env[ServerEnvironment.CodecDevice]);
    }

    /// <summary>
    /// 人物像の声の固定＝親の環境に在る回は、ランチャは触らない（子が親の値を継ぐ・開発の確かめ用）。
    /// 起こす形（<c>ProcessStartInfo</c>）まで見る。
    /// </summary>
    [Fact]
    public void 人物像の声の固定は親の環境の値がそのまま子へ届く()
    {
        const string Name = "YWK_CPU_FAST_FIX_CAPTION_VOICE";
        Assert.False(With(Name, "1", RuntimeVariants.CpuFast).ContainsKey(Name));
        Environment.SetEnvironmentVariable(Name, "1");
        try
        {
            // 本番の組み立てを通す＝ランチャが消しても上書きしてもいない。
            var paths = new AppPaths(@"C:\app", @"C:\app", @"C:\data\runtime", @"C:\data", developerMode: false);
            var settings = new LauncherSettings { Variant = RuntimeVariants.CpuFast, CpuFastFixCaptionVoice = false };
            var request = new ServerStartRequest(
                @"C:\x\python.exe", @"C:\x", "127.0.0.1", 18197, ServerEnvironment.Build(settings, paths, null),
                TimeSpan.FromSeconds(1));
            Assert.Equal("1", Services.Server.ServerProcess.BuildStartInfo(request).Environment[Name]);
        }
        finally
        {
            Environment.SetEnvironmentVariable(Name, null);
        }
    }

    [Theory]
    [InlineData("YWK_LAUNCHER_CODEC_CPU", false)]
    [InlineData("YWK_LAUNCHER_LEGACY_RADEON", true)]
    public void 確かめ用のenvの回は復号がCPUで_注意機構の合図も載せない(string name, bool fp32)
    {
        var env = With(name, "1", "rocm-gfx1102");
        Assert.Equal("cpu", env[ServerEnvironment.CodecDevice]);
        Assert.False(env.ContainsKey(Aotriton));
        Assert.Equal(fp32, env.ContainsKey(ServerEnvironment.RocmFp32Model));
    }
}

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class EnvironmentVariableCollection
{
    public const string Name = "環境変数を差し替える試験";
}
