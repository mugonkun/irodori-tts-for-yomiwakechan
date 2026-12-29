using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using IrodoriTtsYwk.Launcher.Audio;
using IrodoriTtsYwk.Launcher.Contracts;
using IrodoriTtsYwk.Launcher.Services;
using IrodoriTtsYwk.Launcher.Services.Gpu;
using IrodoriTtsYwk.Launcher.Services.Http;
using IrodoriTtsYwk.Launcher.Services.Server;
using IrodoriTtsYwk.Launcher.ViewModels;
using Xunit;

namespace IrodoriTtsYwk.Launcher.Tests;

/// <summary>
/// 司令官の指示（2026-12-29・v2.2.1）＝⑴ CPU で動かす回の<b>メインメモリのメーター</b>
/// ⑶ 発話テストの<b>人物像と演技指示の 2 欄</b>。⑵（「使う GPU」の置き場）は <see cref="AutomationIdsTests"/>。
/// </summary>
public sealed class ScreenOrdersTests
{
    private const long GiB = 1L << 30;

    private static Task NoOp() => Task.CompletedTask;

    // ---------------- ⑴ メーター ----------------

    [Fact]
    public void メインメモリも同じ三区画と同じ書き方()
    {
        var meter = GpuMeter.DescribeMainMemory(new MainMemorySample(2 * GiB, 24 * GiB, 32 * GiB));

        Assert.True(meter.HasData);
        Assert.Equal(2.0 / 32, meter.AppFraction, 10);
        Assert.Equal(22.0 / 32, meter.OthersFraction, 10);
        Assert.Equal(8.0 / 32, meter.FreeFraction, 10);
        Assert.Equal("このアプリ 2.00 GiB／使用中 24.00 GiB（75%）／全体 32.00 GiB", meter.Text);
        Assert.Equal("メインメモリ", UiStrings.MainMemoryMeterLabel);
    }

    [Fact]
    public void 読めない数を0と名乗らない()
    {
        Assert.Same(GpuMeter.Empty, GpuMeter.DescribeMainMemory(null));
        Assert.Same(GpuMeter.Empty, GpuMeter.DescribeMainMemory(new MainMemorySample(GiB, GiB, 0)));

        var meter = GpuMeter.DescribeMainMemory(new MainMemorySample(null, 8 * GiB, 32 * GiB));
        Assert.Equal("このアプリ —／使用中 8.00 GiB（25%）／全体 32.00 GiB", meter.Text);
        Assert.Equal(0, meter.AppFraction);
        Assert.Equal(0.25, meter.OthersFraction, 10);
    }

    [Fact]
    public void 一度読めないだけの回は前の数のまま_止まれば空()
    {
        var vm = new StatusViewModel(NoOp, NoOp);
        vm.BeginRun(new LauncherSettings { Variant = RuntimeVariants.CpuFast });
        Assert.True(vm.MainMemoryMeterVisible);
        Assert.False(vm.GpuMeterVisible);
        Assert.Same(GpuMeter.Empty, vm.MainMemoryMeter);

        vm.ApplyStatus(new StatusResponse(), null, new MainMemorySample(2 * GiB, 16 * GiB, 32 * GiB));
        var first = vm.MainMemoryMeter;
        Assert.True(first.HasData);

        // 丸ごと読めない回＝1 字も動かない。
        var raised = 0;
        vm.PropertyChanged += (_, e) => raised += e.PropertyName == nameof(StatusViewModel.MainMemoryMeter) ? 1 : 0;
        vm.ApplyStatus(new StatusResponse(), null, null);
        Assert.Equal(first, vm.MainMemoryMeter);
        Assert.Equal(0, raised);

        // このアプリの分だけが読めない回＝全体は新しく、このアプリは前の数。
        vm.ApplyStatus(new StatusResponse(), null, new MainMemorySample(null, 20 * GiB, 32 * GiB));
        Assert.StartsWith("このアプリ 2.00 GiB／使用中 20.00 GiB", vm.MainMemoryMeter.Text, StringComparison.Ordinal);

        vm.ApplyStatus(null);
        Assert.Same(GpuMeter.Empty, vm.MainMemoryMeter);
    }

    [Fact]
    public void GPUで動かす回はGPUメモリのメーターだけ()
    {
        var vm = new StatusViewModel(NoOp, NoOp);
        vm.BeginRun(new LauncherSettings { Variant = "cu130" });
        vm.ApplyStatus(new StatusResponse(), [new OsGpuMemoryRow("0x1", "G", GiB, 2 * GiB, 4 * GiB)]);

        Assert.True(vm.GpuMeterVisible);
        Assert.False(vm.MainMemoryMeterVisible);
        Assert.Equal(0.25, vm.GpuMeter.AppFraction, 10);
        Assert.Same(GpuMeter.Empty, vm.MainMemoryMeter);
    }

    // ---------------- ⑴ 計り（偽の口）----------------

    private static readonly DateTime T0 = new(2026, 12, 29, 21, 0, 0, DateTimeKind.Local);

    private sealed class FakeSource : IMainMemorySource
    {
        public (long UsedBytes, long TotalBytes)? Whole { get; set; } = (10 * GiB, 32 * GiB);

        public List<ProcessLink>? Links { get; set; } = [];

        public Dictionary<int, ProcessMemory> Memory { get; } = [];

        public (long UsedBytes, long TotalBytes)? Machine() => Whole;

        public IReadOnlyList<ProcessLink>? Processes() => Links;

        public ProcessMemory? Read(int pid) => Memory.TryGetValue(pid, out var found) ? found : null;

        public void Add(int pid, int parent, long bytes, int startedAfterSeconds)
        {
            Links!.Add(new ProcessLink(pid, parent));
            Memory[pid] = new ProcessMemory(bytes, T0.AddSeconds(startedAfterSeconds));
        }
    }

    [Fact]
    public void 子と孫まで足し_他人と使い回されたpidは足さない()
    {
        var source = new FakeSource();
        source.Add(100, 1, 200, 10);      // 根＝wrapper の python
        source.Add(101, 100, 1_000, 11);  // 子＝irodori-cpu
        source.Add(102, 101, 30, 12);     // 孫
        source.Add(103, 100, 7_000, 5);   // 根より前から居る＝親の pid が使い回されただけの他人
        source.Add(104, 103, 9_000, 20);  // その他人の子
        source.Add(105, 1, 50_000, 30);   // 無関係
        source.Links!.Add(new ProcessLink(106, 100)); // 一覧を採った後に消えた子＝読めない

        var sample = new MainMemorySampler(source).Sample(100);
        Assert.Equal(new MainMemorySample(1_230, 10 * GiB, 32 * GiB), sample);
    }

    /// <summary>
    /// 時刻合わせで時計が戻ると、本物の子の始まりが親より前に見える＝道連れの箱に居る物は時刻を問わない。
    /// </summary>
    [Fact]
    public void 時計が戻っても箱の中の子は落とさない()
    {
        var source = new FakeSource();
        source.Add(100, 1, 200, 10);
        source.Links!.Add(new ProcessLink(101, 100));
        source.Memory[101] = new ProcessMemory(1_000, T0.AddSeconds(5), InJob: true);
        source.Add(102, 100, 7_000, 5); // 同じ時刻でも、箱の外＝他人

        Assert.Equal(1_200, new MainMemorySampler(source).Sample(100)!.AppBytes);
    }

    [Fact]
    public void 実機の口は箱の中の子を見分ける()
    {
        var info = new ProcessStartInfo(System.IO.Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/c ping -n 6 127.0.0.1 >nul")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        using var job = new ChildProcessJob();
        using var child = Process.Start(info)!;
        try
        {
            var source = new WindowsMemorySource(job);
            Assert.False(source.Read(child.Id)!.Value.InJob);
            Assert.Null(job.Assign(child));
            Assert.True(source.Read(child.Id)!.Value.InJob);
            Assert.False(source.Read(Environment.ProcessId)!.Value.InJob);
        }
        finally
        {
            child.Kill(entireProcessTree: true);
        }
    }

    [Fact]
    public void 親子の輪が在っても止まる()
    {
        var source = new FakeSource();
        source.Add(100, 101, 1, 0);
        source.Add(101, 100, 2, 0);
        Assert.Equal(3, new MainMemorySampler(source).Sample(100)!.AppBytes);
    }

    [Fact]
    public void 読めない所が在れば小さい数を名乗らず空ける()
    {
        var source = new FakeSource();
        source.Add(100, 1, 200, 10);
        var sampler = new MainMemorySampler(source);
        Assert.Null(sampler.Sample(999)!.AppBytes); // 根が居ない

        source.Links = null;
        Assert.Equal(new MainMemorySample(null, 10 * GiB, 32 * GiB), sampler.Sample(100)); // 一覧が読めない

        source.Whole = null;
        Assert.Null(sampler.Sample(100)); // 全体が読めない＝棒が組めない
    }

    /// <summary>実機の口＝この試験のプロセス自身と、いま起こした子を数える（構造体の並びの違いはここで落ちる）。</summary>
    [Fact]
    public void 実機の口は自分と起こした子を見つける()
    {
        var info = new ProcessStartInfo(System.IO.Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/c ping -n 6 127.0.0.1 >nul")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        using var child = Process.Start(info)!;
        try
        {
            var source = new WindowsMemorySource();
            Assert.Contains(new ProcessLink(child.Id, Environment.ProcessId), source.Processes()!);

            var own = source.Read(Environment.ProcessId)!.Value.WorkingSetBytes;
            Assert.True(own > 1L << 20);
            Assert.True(source.Read(child.Id)!.Value.WorkingSetBytes > 0);

            var sample = new MainMemorySampler(source).Sample(Environment.ProcessId)!;
            Assert.True(sample.AppBytes > 1L << 20);
            Assert.InRange(sample.UsedBytes, 1, sample.TotalBytes);
        }
        finally
        {
            child.Kill(entireProcessTree: true);
        }
    }

    // ---------------- ⑵ 「使う GPU」の註の欄 ----------------

    [Theory]
    [InlineData(520.0, 52.0)] // いちばん小さい窓
    [InlineData(639.0, 52.0)]
    [InlineData(640.0, 84.0)]
    [InlineData(760.0, 84.0)] // はじめの大きさ
    public void 註の欄は低い窓でだけ詰める(double window, double expected)
    {
        Assert.Equal(expected, new Views.PickerNotesHeightConverter().Convert(
            window, typeof(double), null!, System.Globalization.CultureInfo.InvariantCulture));
    }

    // ---------------- ⑶ 発話テスト ----------------

    [Fact]
    public void 人物像と演技指示はそれぞれ2048字まで()
    {
        var full = new string('あ', SpeechRequestBuilder.MaxCaptionLength);
        Assert.Equal(2048, full.Length);
        Assert.True(SpeechRequestBuilder.Build(new TryShot("あ", VoiceCaption: full, Instructions: full)).Ok);

        var voice = SpeechRequestBuilder.Build(new TryShot("あ", VoiceCaption: full + "い"));
        Assert.False(voice.Ok);
        Assert.StartsWith("人物像が長すぎます", voice.FailureReason, StringComparison.Ordinal);

        var how = SpeechRequestBuilder.Build(new TryShot("あ", Instructions: full + "い"));
        Assert.False(how.Ok);
        Assert.StartsWith("演技指示が長すぎます", how.FailureReason, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(RuntimeVariants.FamilyV4)]
    [InlineData(RuntimeVariants.FamilyV5)]
    public async Task どちらの系統でも2欄を送り1本のcaptionは送らない(string family)
    {
        var handler = new SpeechHandler(null);
        using var client = new WrapperClient(new Uri("http://127.0.0.1:18099/"), handler);
        var vm = Try(client);
        vm.ModelFamily = family;
        vm.VoiceCaption = "低い声";
        vm.Instructions = "ゆっくり";
        vm.CfgScaleCaptionInput = "2.5";
        await vm.SynthesizeAsync();

        using var body = JsonDocument.Parse(handler.Body!);
        var irodori = body.RootElement.GetProperty("irodori");
        Assert.Equal("低い声", irodori.GetProperty("voice_caption").GetString());
        Assert.Equal("ゆっくり", irodori.GetProperty("instructions").GetString());
        Assert.Equal(2.5, irodori.GetProperty("cfg_scale_caption").GetDouble());
        Assert.False(irodori.TryGetProperty("caption", out _));
        Assert.False(body.RootElement.TryGetProperty("caption", out _));
        Assert.False(vm.IgnoredVisible);
    }

    [Fact]
    public async Task 人物像が使われなかった回だけ1行出し次の回に消える()
    {
        var handler = new SpeechHandler("num_steps, voice_caption");
        using var client = new WrapperClient(new Uri("http://127.0.0.1:18099/"), handler);
        var vm = Try(client);
        vm.VoiceCaption = "低い声";

        await vm.SynthesizeAsync();
        Assert.True(vm.HasAudio);
        Assert.True(vm.IgnoredVisible);
        Assert.Equal(UiStrings.TryVoiceCaptionIgnored, vm.IgnoredText);
        Assert.Contains("人物像", vm.IgnoredText, StringComparison.Ordinal);

        // 歩数だけが使われなかった回（v5 ではいつもの事）＝何も言わない。
        handler.Ignored = "num_steps,cfg_scale_text";
        await vm.SynthesizeAsync();
        Assert.False(vm.IgnoredVisible);
        Assert.Equal(string.Empty, vm.IgnoredText);
    }

    private static TryViewModel Try(IWrapperClient client) =>
        new(() => client, new QuietPlayer(), new LauncherSettings()) { Input = "あ。" };

    private sealed class SpeechHandler(string? ignored) : HttpMessageHandler
    {
        public string? Ignored { get; set; } = ignored;

        public string? Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Body = await request.Content!.ReadAsStringAsync(cancellationToken);
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(WavTests.MakeWav(24000, new short[2400])),
            };
            if (Ignored is not null)
            {
                response.Headers.Add("X-Ywk-Ignored", Ignored);
            }

            return response;
        }
    }

    private sealed class QuietPlayer : IAudioPlayer
    {
        public bool IsPlaying => false;

        public PlaybackResult Play(byte[] wav) => new(true, 0.1, null, null);

        public PlaybackResult PlayFile(string path) => new(true, 0.1, null, null);

        public void Stop()
        {
        }

        public void Dispose()
        {
        }
    }
}
