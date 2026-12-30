using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using IrodoriTtsYwk.Launcher.Contracts;
using IrodoriTtsYwk.Launcher.Services.Control;
using IrodoriTtsYwk.Launcher.Services.Gpu;
using IrodoriTtsYwk.Launcher.Services.Server;
using Xunit;

namespace IrodoriTtsYwk.Launcher.Tests;

/// <summary>
/// 契約 ⑽（制御の口・<c>docs/contract.md</c>）を<b>実機なしで</b>釘付けする。
/// 題目は契約の節の末尾の「題目（予定）」と同じ綴りにしてある。
/// </summary>
public sealed class ControlEndpointTests
{
    private const string Rtx = "GPU-11111111-2222-3333-4444-555555555555";
    private const string Radeon = "GPU-aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee";

    // ---- 偽物 ---------------------------------------------------------------

    private sealed class FakeServer : IServerProcess
    {
        public ServerState State { get; private set; } = ServerState.Stopped;

        public int? ProcessId { get; private set; }

        /// <summary>次に起きる子の pid。</summary>
        public int NextPid { get; set; } = 4321;

        public int? ExitCode => null;

        public string? FailureReason { get; private set; }

        public ServerLogEvent? Banner => null;

        public Uri? BaseAddress => null;

        public StatusResponse? LatestStatus { get; set; }

        public IReadOnlyList<OsGpuMemoryRow> LatestOsGpuMemory { get; set; } = [];

        public event EventHandler<ServerStateChangedEventArgs>? StateChanged;

#pragma warning disable CS0067 // 偽物なので誰も上げない
        public event EventHandler<ServerLogLineEventArgs>? LogLine;
#pragma warning restore CS0067

        public event EventHandler<StatusResponse>? StatusSampled;

        public void Move(ServerState next, string? reason = null)
        {
            var previous = State;
            State = next;
            FailureReason = next == ServerState.Failed ? reason : null;
            ProcessId = next is ServerState.Stopped or ServerState.Failed ? null : NextPid;
            StateChanged?.Invoke(this, new ServerStateChangedEventArgs(previous, next, reason));
        }

        public void Sample(StatusResponse? status = null) => StatusSampled?.Invoke(this, status ?? new StatusResponse());

        public Task<ServerStartResult> StartAsync(ServerStartRequest request, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public void ReportPreflightFailure(string reason) => Move(ServerState.Failed, reason);

        public Task StopAsync(CancellationToken cancellationToken)
        {
            Move(ServerState.Stopped);
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class FakeHost(FakeServer server, ControlStateTracker tracker) : IControlHost
    {
        /// <summary>呼ばれた順の控え。頼み事は別の糸で走るので、糸をまたいで読める入れ物にする。</summary>
        public System.Collections.Concurrent.ConcurrentQueue<string> Calls { get; } = new();

        public string? SelectedUuid { get; set; } = Rtx;

        public bool StartSucceeds { get; set; } = true;

        public bool WarmAfterStart { get; set; }

        public int? InFlight { get; set; } = 0;

        public int InFlightReads { get; private set; }

        public TaskCompletionSource? StartGate { get; set; }

        public IReadOnlyList<GpuEntry> Gpus { get; set; } = TwoCards();

        public async Task<bool> StartServerAsync(CancellationToken cancellationToken)
        {
            tracker.NoteLocalStart(SelectedUuid is null ? null : GpuCatalog.IdForUuid(SelectedUuid));
            if (RunsOnCpuFast)
            {
                tracker.NoteGpu(null, runsOnCpu: true);
            }

            server.Move(ServerState.Starting);

            // **記すのは起こし始めた後**＝試験はこの 1 行を合図に「起こしている最中」の姿を読む
            // （先に記すと、合図と状態の間に隙ができて読む姿が回ごとに変わる）。
            Calls.Enqueue("start:" + SelectedUuid);
            if (StartGate is not null)
            {
                await StartGate.Task.ConfigureAwait(false);
            }

            if (!StartSucceeds)
            {
                server.Move(ServerState.Failed, "モデルの読込に失敗＝out of memory");
                return false;
            }

            server.Move(ServerState.Listening);
            server.Move(WarmAfterStart ? ServerState.Warming : ServerState.Ready);
            return true;
        }

        public Task StopServerAsync()
        {
            Calls.Enqueue("stop");
            tracker.NoteLocalStop();
            return server.StopAsync(CancellationToken.None);
        }

        public Task<IReadOnlyList<GpuEntry>> ListGpusAsync(bool refresh, CancellationToken cancellationToken)
        {
            Calls.Enqueue("list:" + refresh);
            return Task.FromResult(Gpus);
        }

        public Task ApplySelectionAsync(GpuEntry gpu)
        {
            Calls.Enqueue("select:" + gpu.Id);
            SelectedUuid = gpu.Uuid;
            RunsOnCpuFast = false;
            return Task.CompletedTask;
        }

        public bool RunsOnCpuFast { get; set; }

        public Task ApplyCpuFastAsync()
        {
            Calls.Enqueue("cpu-fast");
            SelectedUuid = null;
            RunsOnCpuFast = true;
            return Task.CompletedTask;
        }

        public Task QuiesceAsync(CancellationToken cancellationToken)
        {
            Calls.Enqueue("quiesce");
            return Task.CompletedTask;
        }

        public Task<int?> InFlightAsync(CancellationToken cancellationToken)
        {
            InFlightReads++;
            return Task.FromResult(InFlight);
        }
    }

    private static IReadOnlyList<GpuEntry> TwoCards() => GpuCatalog.Build(
        [
            new ProbedRuntime("cu130", [new GpuInfo(Rtx, "NVIDIA GeForce RTX 3090", 0, 24L << 30, "1", null, "616.92", GpuSource.NvidiaSmi)], true),
            new ProbedRuntime("rocm-gfx1151", [new GpuInfo(Radeon, "AMD Radeon(TM) 8060S Graphics", 0, 99L << 30, "197", "gfx1151:xnack-", null, GpuSource.TorchProbe)], true),
        ],
        [
            new GpuAdapterInfo("0x1", "NVIDIA GeForce RTX 3090", 24L << 30, GpuCatalog.VendorNvidia, 0x2204, 1, 1),
            new GpuAdapterInfo("0x2", "AMD Radeon(TM) 8060S Graphics", 64L << 30, GpuCatalog.VendorAmd, 0x1586, 2, 0),
            new GpuAdapterInfo("0x3", "AMD Radeon R9 200 Series", 4L << 30, GpuCatalog.VendorAmd, 0x67B1, 3, 0),
        ],
        Rtx,
        null);

    private sealed class Rig
    {
        public Rig()
        {
            Server = new FakeServer();
            Tracker = new ControlStateTracker(() => Now);
            Host = new FakeHost(Server, Tracker);
            Coordinator = new ControlCoordinator(
                Host, Server, Tracker, "v9.9.9",
                clock: () => Now,
                delay: (span, _) =>
                {
                    if (RealDelay)
                    {
                        return Task.Delay(5);
                    }

                    Now += span;
                    return Task.CompletedTask;
                },
                serverPort: static () => 18088,
                selectedUuid: () => Host.SelectedUuid);
            Http = new ControlHttpServer(Coordinator);
            Prep = Coordinator.Preparation;
        }

        public DateTimeOffset Now { get; set; } = new(2026, 12, 24, 9, 0, 0, TimeSpan.Zero);

        /// <summary>真＝時計を進めずに実際に少し待つ（暖機の待ちを途中で観る試験用）。</summary>
        public bool RealDelay { get; set; }

        public FakeServer Server { get; }

        public ControlStateTracker Tracker { get; }

        public FakeHost Host { get; }

        public ControlCoordinator Coordinator { get; }

        public ControlHttpServer Http { get; }

        /// <summary>準備の段階（はじめの準備の画面が書く側）。</summary>
        public PreparationTracker Prep { get; }

        /// <summary>自動起動で ready まで進めた形。</summary>
        public Rig Running()
        {
            Tracker.MarkNextStartAsStartup();
            Tracker.NoteLocalStart(GpuCatalog.IdForUuid(Rtx));
            Server.Move(ServerState.Starting);
            Server.Move(ServerState.Listening);
            Server.Move(ServerState.Ready);
            return this;
        }

        public Task<ControlReply> Send(
            string method, string path, string? json = null, string contentType = "application/json",
            IDictionary<string, string>? headers = null)
        {
            var all = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Host"] = "127.0.0.1:18089" };
            if (json is not null || method == "POST")
            {
                all["Content-Type"] = contentType;
            }

            foreach (var pair in headers ?? new Dictionary<string, string>())
            {
                all[pair.Key] = pair.Value;
            }

            var mark = path.IndexOf('?', StringComparison.Ordinal);
            return Http.RouteAsync(
                new ControlRequest(
                    method,
                    mark < 0 ? path : path[..mark],
                    mark < 0 ? string.Empty : path[(mark + 1)..],
                    all,
                    Encoding.UTF8.GetBytes(json ?? string.Empty)),
                CancellationToken.None);
        }
    }

    private static JsonElement Json(ControlReply reply) =>
        JsonDocument.Parse(JsonSerializer.Serialize(reply.Body, reply.Body.GetType(), ControlContract.Json)).RootElement;

    private static string? Code(ControlReply reply) =>
        Json(reply).TryGetProperty("error", out var error) ? error.GetProperty("code").GetString() : null;

    // ---- 状態 ---------------------------------------------------------------

    [Fact]
    public void 状態は8つ()
    {
        Assert.Equal("stopped", ControlStateTracker.Derive(ServerState.Stopped, ControlIntent.Stopped, null));
        Assert.Equal("sleeping", ControlStateTracker.Derive(ServerState.Stopped, ControlIntent.Sleeping, null));
        Assert.Equal("loading", ControlStateTracker.Derive(ServerState.Starting, ControlIntent.Running, null));
        Assert.Equal("loading", ControlStateTracker.Derive(ServerState.Listening, ControlIntent.Running, null));
        Assert.Equal("warming", ControlStateTracker.Derive(ServerState.Warming, ControlIntent.Running, null));
        Assert.Equal("ready", ControlStateTracker.Derive(ServerState.Ready, ControlIntent.Running, null));
        Assert.Equal("failed", ControlStateTracker.Derive(ServerState.Failed, ControlIntent.Running, null));
        Assert.Equal("switching", ControlStateTracker.Derive(ServerState.Stopped, ControlIntent.Running, "switch"));
        Assert.Equal("switching", ControlStateTracker.Derive(ServerState.Ready, ControlIntent.Running, "switch"));
        Assert.Equal("suspending", ControlStateTracker.Derive(ServerState.Ready, ControlIntent.Running, "sleep"));
        Assert.Equal("loading", ControlStateTracker.Derive(ServerState.Stopped, ControlIntent.Running, "wake"));
    }

    [Fact]
    public async Task 起動前はstoppedで出所はstartup()
    {
        var rig = new Rig();
        var body = Json(await rig.Send("GET", "/ywk/control"));

        Assert.Equal(1, body.GetProperty("schema").GetInt32());
        Assert.Equal("irodori-ywk", body.GetProperty("engine").GetString());
        Assert.Equal("v9.9.9", body.GetProperty("version").GetString());
        Assert.Equal("stopped", body.GetProperty("state").GetString());
        Assert.Equal("startup", body.GetProperty("changed_by").GetString());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("operation").ValueKind);
        Assert.Equal(JsonValueKind.Null, body.GetProperty("last_operation").ValueKind);
        Assert.Equal(JsonValueKind.Null, body.GetProperty("gpu").GetProperty("current").ValueKind);
        Assert.Equal(GpuCatalog.IdForUuid(Rtx), body.GetProperty("gpu").GetProperty("selected").GetString());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("memory").GetProperty("dedicated").ValueKind);
        Assert.Equal(18088, body.GetProperty("server").GetProperty("port").GetInt32());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("server").GetProperty("pid").ValueKind);
        Assert.Equal("2026-12-24T09:00:00Z", body.GetProperty("since").GetString());
    }

    [Fact]
    public async Task 自動起動でreadyまで進むと今のGPUとpidが載る()
    {
        var rig = new Rig().Running();
        rig.Server.LatestOsGpuMemory = [new OsGpuMemoryRow("0x1", "RTX", 4_400_000_000, null, null)];
        rig.Server.Sample();

        var body = Json(await rig.Send("GET", "/ywk/control"));
        Assert.Equal("ready", body.GetProperty("state").GetString());
        Assert.Equal("startup", body.GetProperty("changed_by").GetString());
        Assert.Equal(GpuCatalog.IdForUuid(Rtx), body.GetProperty("gpu").GetProperty("current").GetString());
        Assert.Equal(4321, body.GetProperty("server").GetProperty("pid").GetInt32());
        Assert.Equal(4_400_000_000, body.GetProperty("memory").GetProperty("dedicated").GetInt64());
        Assert.Equal("2026-12-24T09:00:00Z", body.GetProperty("memory").GetProperty("sampled_at").GetString());
    }

    /// <summary>wrapper の <c>/ywk/status</c> と同じ字から標本を作る（読みの道も一緒に通す）。</summary>
    private static StatusResponse PressureStatus(string json, int pid = 4321) =>
        JsonSerializer.Deserialize<StatusResponse>(
            "{\"pid\":" + pid + ",\"gpu_pressure\":" + json + "}",
            IrodoriTtsYwk.Launcher.Services.Http.WrapperClient.JsonOptions)!;

    private const string SlowPressure =
        "{\"state\":\"slow\",\"cause\":\"vram_full\",\"affected_total\":5,\"affected_consecutive\":3,"
        + "\"slow_count\":2,\"slow_since\":\"2026-12-24T08:59:40Z\","
        + "\"last_affected_at\":\"2026-12-24T08:59:50Z\",\"last_checked_at\":\"2026-12-24T08:59:50Z\",\"last_ratio\":3.8}";

    /// <summary>起きたばかりで何も判じていない wrapper。</summary>
    private const string FreshPressure =
        "{\"state\":\"ok\",\"cause\":null,\"affected_total\":0,\"affected_consecutive\":0,"
        + "\"slow_count\":0,\"slow_since\":null,"
        + "\"last_affected_at\":null,\"last_checked_at\":null,\"last_ratio\":null}";

    private static async Task<string> Pressure(Rig rig) =>
        Json(await rig.Send("GET", "/ywk/control")).GetProperty("gpu_pressure").GetRawText();

    [Fact]
    public async Task gpu_pressureは最上段に在りwrapperの申告が載る()
    {
        var rig = new Rig().Running();
        rig.Server.Sample(PressureStatus(SlowPressure));

        var body = Json(await rig.Send("GET", "/ywk/control"));
        Assert.Equal(SlowPressure, body.GetProperty("gpu_pressure").GetRawText());
        Assert.False(body.GetProperty("memory").TryGetProperty("gpu_pressure", out _));
        Assert.Equal("ready", body.GetProperty("state").GetString());

        // 知らない cause（後の版が足す）もそのまま通す。
        rig.Server.Sample(PressureStatus(SlowPressure.Replace("vram_full", "something_new", StringComparison.Ordinal)));
        Assert.Equal("something_new", rig.Coordinator.Snapshot().GpuPressure.Cause);
    }

    [Fact]
    public async Task 何も判じていない間のgpu_pressureはokと0とnull()
    {
        var rig = new Rig();
        Assert.Equal(FreshPressure, await Pressure(rig)); // 起動前

        rig.Running();
        Assert.Equal(FreshPressure, await Pressure(rig)); // 標本がまだ無い
        rig.Server.Sample(new StatusResponse()); // 欄の無い古い wrapper
        Assert.Equal(FreshPressure, await Pressure(rig));
    }

    [Fact]
    public async Task 休止中のgpu_pressureは何も判じていない形で新しい子は0から始まる()
    {
        var rig = new Rig().Running();
        rig.Server.Sample(PressureStatus(SlowPressure));
        Assert.Equal(SlowPressure, await Pressure(rig));

        await rig.Send("POST", "/ywk/sleep", "{}");
        await rig.Coordinator.LastRun;
        Assert.Equal("sleeping", rig.Coordinator.Snapshot().State);
        Assert.Equal(FreshPressure, await Pressure(rig));

        // 再開＝新しい子の標本がまだ無い間も、来た後も 0 から。
        rig.Server.NextPid = 5000;
        await rig.Send("POST", "/ywk/wake", "{}");
        await rig.Coordinator.LastRun;
        Assert.Equal("ready", rig.Coordinator.Snapshot().State);
        Assert.Equal(FreshPressure, await Pressure(rig));
        var second = SlowPressure.Replace("\"affected_total\":5", "\"affected_total\":2", StringComparison.Ordinal);
        rig.Server.Sample(PressureStatus(second, pid: 5000));
        Assert.Equal(second, await Pressure(rig)); // 前の子の 5 は足さない

        // 落ちた回も同じ。
        rig.Server.Move(ServerState.Failed, "サーバが異常終了した（終了コード 1）。");
        Assert.Equal(FreshPressure, await Pressure(rig));
    }

    [Fact]
    public async Task 切り替えの間と後のgpu_pressureは前の子の数を持ち越さない()
    {
        var rig = new Rig().Running();
        rig.Server.Sample(PressureStatus(SlowPressure));
        rig.Server.NextPid = 5000;
        rig.Host.StartGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await rig.Send("POST", "/ywk/gpu/select", "{\"id\":\"" + GpuCatalog.IdForUuid(Radeon) + "\",\"drain_seconds\":0}");
        Assert.Equal("switching", rig.Coordinator.Snapshot().State);
        Assert.Equal(FreshPressure, await Pressure(rig));

        rig.Host.StartGate.SetResult();
        await rig.Coordinator.LastRun;
        Assert.Equal("ready", rig.Coordinator.Snapshot().State);
        Assert.Equal(FreshPressure, await Pressure(rig));
    }

    [Fact]
    public async Task 前の子の遅れて届いた標本は新しい子の物として出さない()
    {
        var rig = new Rig().Running();
        rig.Server.Sample(PressureStatus(SlowPressure));
        await rig.Send("POST", "/ywk/sleep", "{}");
        await rig.Coordinator.LastRun;
        rig.Server.Sample(PressureStatus(SlowPressure)); // 止まった後に届いた
        Assert.Equal(FreshPressure, await Pressure(rig));

        rig.Server.NextPid = 5000;
        await rig.Send("POST", "/ywk/wake", "{}");
        await rig.Coordinator.LastRun;
        rig.Server.Sample(PressureStatus(SlowPressure)); // 新しい子が起きた後に届いた
        Assert.Equal(FreshPressure, await Pressure(rig));

        // いまの子の pid がまだ判らない間も、居なくなったと知っている pid は採らない。
        var live = new LiveGpuPressure();
        live.Observe(PressureStatus(SlowPressure), currentPid: null);
        Assert.Equal("slow", live.Snapshot().State);
        live.ChildGone();
        live.Observe(PressureStatus(SlowPressure), currentPid: null);
        Assert.Equal(ControlGpuPressure.Neutral, live.Snapshot());
        live.Observe(PressureStatus(SlowPressure, pid: 5000), currentPid: 5000);
        Assert.Equal("slow", live.Snapshot().State);
    }

    [Fact]
    public void wrapperが落ちたらfailedでsleepingと混ぜない()
    {
        var rig = new Rig().Running();
        rig.Server.Move(ServerState.Failed, "サーバが異常終了した（終了コード 1）。");

        var snapshot = rig.Coordinator.Snapshot();
        Assert.Equal("failed", snapshot.State);
        Assert.Equal("crash", snapshot.ChangedBy);
        Assert.Equal("server_crashed", snapshot.ReasonCode);
        Assert.NotNull(snapshot.Reason);
        Assert.Null(snapshot.Gpu.Current);
    }

    [Fact]
    public void 起動の途中の失敗は頼んだ者の出所のまま()
    {
        var rig = new Rig();
        rig.Tracker.NoteLocalStart(null);
        rig.Server.Move(ServerState.Starting);
        rig.Server.Move(ServerState.Failed, ServerStateMachine.RuntimeLoadFailedReason("out of memory"));

        var snapshot = rig.Coordinator.Snapshot();
        Assert.Equal("failed", snapshot.State);
        Assert.Equal("launcher_ui", snapshot.ChangedBy);
        Assert.Equal("load_failed", snapshot.ReasonCode);
    }

    [Fact]
    public void 落ちた後はpidを出さず理由に絶対パスを出さない()
    {
        var rig = new Rig().Running();
        rig.Server.Move(
            ServerState.Failed,
            @"サーバが異常終了した（終了コード 1）。 File ""C:\Users\someone\AppData\x\y.py"", line 3 と \\host\share\z");

        var snapshot = rig.Coordinator.Snapshot();
        Assert.Null(snapshot.Server.Pid);
        Assert.DoesNotContain("someone", snapshot.Reason, StringComparison.Ordinal);
        Assert.DoesNotContain("host", snapshot.Reason, StringComparison.Ordinal);
        Assert.Contains("<path>", snapshot.Reason, StringComparison.Ordinal);
        Assert.StartsWith("サーバが異常終了した", snapshot.Reason, StringComparison.Ordinal);

        Assert.Null(ControlStateTracker.Scrub("  "));
        Assert.Equal(301, ControlStateTracker.Scrub(new string('あ', 500))!.Length);
    }

    [Fact]
    public void 失敗の名は理由の1行から選ぶ()
    {
        Assert.Equal("port_in_use", ControlStateTracker.ClassifyStartFailure(ServerBindFailure.Message(18088)));
        Assert.Equal("gpu_not_found", ControlStateTracker.ClassifyStartFailure(GpuResolver.NotFoundMessage("RTX", Rtx)));
        Assert.Equal("start_failed", ControlStateTracker.ClassifyStartFailure("なにか"));
        Assert.Equal("start_failed", ControlStateTracker.ClassifyStartFailure(null));
    }

    [Fact]
    public void 画面で止めた回はstoppedで出所はlauncher_ui()
    {
        var rig = new Rig().Running();
        rig.Tracker.NoteLocalStop();
        rig.Server.Move(ServerState.Stopped);

        var snapshot = rig.Coordinator.Snapshot();
        Assert.Equal("stopped", snapshot.State);
        Assert.Equal("launcher_ui", snapshot.ChangedBy);
        Assert.Null(snapshot.Gpu.Current);
    }

    // ---- 「使う GPU」の欄の「CPU（高速）」（画面だけの行・司令官の裁定 2026-12-29） ----

    [Fact]
    public async Task CPU高速の行は一覧にもselectにも出ない()
    {
        var rig = new Rig().Running();
        async Task NotListed()
        {
            var reply = await rig.Send("GET", "/ywk/gpus");
            var gpus = Json(reply).GetProperty("gpus");
            Assert.Equal(3, gpus.GetArrayLength());
            Assert.DoesNotContain("cpu", gpus.GetRawText(), StringComparison.OrdinalIgnoreCase);
            Assert.All(await rig.Coordinator.EntriesAsync(false, CancellationToken.None), static g => Assert.Contains(g.Vendor, new[] { "nvidia", "amd" }));
        }

        await NotListed();
        rig.Host.Calls.Clear();
        foreach (var id in new[] { IrodoriTtsYwk.Launcher.ViewModels.GpuPickRow.CpuFastId, "cpu-fast", "cpu", "CPU（高速）" })
        {
            var reply = await rig.Send("POST", "/ywk/gpu/select", "{\"id\":\"" + id + "\"}");
            Assert.Equal(400, reply.Status);
            Assert.Equal("ywk_gpu_unknown", Code(reply));
        }

        Assert.DoesNotContain("cpu-fast", rig.Host.Calls);
        Assert.Equal("ready", rig.Coordinator.Snapshot().State);

        await rig.Coordinator.SelectCpuFastAsync(0);
        await rig.Coordinator.LastRun;
        await NotListed();
    }

    [Fact]
    public async Task 画面からCPU高速へ替えると板と同じ順で進み_controlのcurrentはnull()
    {
        var rig = new Rig().Running();
        rig.Host.StartGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reply = await rig.Coordinator.SelectCpuFastAsync(0);
        Assert.Equal(202, reply.Status);

        var during = Json(await rig.Send("GET", "/ywk/control"));
        Assert.Equal("switching", during.GetProperty("state").GetString());
        Assert.Equal("switch", during.GetProperty("operation").GetProperty("kind").GetString());
        Assert.Equal(JsonValueKind.Null, during.GetProperty("operation").GetProperty("target").ValueKind);

        // 進んでいる間の重ねは、画面からも口からも断る。
        Assert.Equal("ywk_control_busy", Code(await rig.Coordinator.SelectCpuFastAsync(0)));
        Assert.Equal(
            "ywk_control_busy",
            Code(await rig.Send("POST", "/ywk/gpu/select", "{\"id\":\"" + GpuCatalog.IdForUuid(Radeon) + "\"}")));

        rig.Host.StartGate.SetResult();
        await rig.Coordinator.LastRun;
        Assert.Equal(["quiesce", "stop", "cpu-fast", "start:"], rig.Host.Calls);

        var after = Json(await rig.Send("GET", "/ywk/control"));
        Assert.Equal("ready", after.GetProperty("state").GetString());
        Assert.Equal("launcher_ui", after.GetProperty("changed_by").GetString());
        Assert.Equal("done", after.GetProperty("last_operation").GetProperty("result").GetString());
        Assert.Equal(JsonValueKind.Null, after.GetProperty("gpu").GetProperty("current").ValueKind);
        Assert.Equal(JsonValueKind.Null, after.GetProperty("gpu").GetProperty("selected").ValueKind);
        Assert.DoesNotContain("cpu", after.GetRawText(), StringComparison.OrdinalIgnoreCase);

        // もうそれで動いている回は何もしない。
        rig.Host.Calls.Clear();
        var again = Assert.IsType<ControlAccepted>((await rig.Coordinator.SelectCpuFastAsync(0)).Body);
        Assert.False(again.Changed);
        Assert.Empty(rig.Host.Calls);

        // 板へ戻る＝今までの口の路のまま。
        await rig.Send("POST", "/ywk/gpu/select", "{\"id\":\"" + GpuCatalog.IdForUuid(Rtx) + "\",\"drain_seconds\":0}");
        await rig.Coordinator.LastRun;
        Assert.Equal(GpuCatalog.IdForUuid(Rtx), rig.Coordinator.Snapshot().Gpu.Current);
    }

    [Fact]
    public async Task 休止中のCPU高速は起こさずに書き換えるだけ()
    {
        var rig = new Rig().Running();
        await rig.Send("POST", "/ywk/sleep");
        await rig.Coordinator.LastRun;
        rig.Host.Calls.Clear();

        var accepted = Assert.IsType<ControlAccepted>((await rig.Coordinator.SelectCpuFastAsync(5)).Body);
        Assert.True(accepted.Changed);
        Assert.Null(accepted.Operation);
        Assert.Equal(["cpu-fast"], rig.Host.Calls);
        Assert.Equal("sleeping", rig.Coordinator.Snapshot().State);
        Assert.Null(rig.Coordinator.Snapshot().Gpu.Selected);
    }

    [Fact]
    public async Task 設定の適用でCPU高速からGPUへ替えた回は_使うGPUの欄がすぐ付いていく()
    {
        var rig = new Rig().Running();
        await rig.Send("POST", "/ywk/sleep");
        await rig.Coordinator.LastRun;
        await rig.Coordinator.SelectCpuFastAsync(5);

        var vm = new IrodoriTtsYwk.Launcher.ViewModels.GpuPickerViewModel();
        vm.Attach(
            rig.Coordinator.EntriesAsync, static _ => Task.FromResult<string?>(null),
            static () => new IrodoriTtsYwk.Launcher.ViewModels.CpuFastPick(NeedsAcquisition: false, Selected: false));
        await vm.RefreshAsync();
        var tracker = rig.Coordinator.Tracker;
        vm.ApplyControl(tracker.State, tracker.CurrentGpu, tracker.SelectedGpu, runsOnCpu: true, runsOnCpuFast: true);
        Assert.True(vm.Selected!.RunsOnCpuFast);

        // 設定 › 詳細 の〔適用〕が書いた板＝口の状態は動かない。主窓は、写してから配る。
        rig.Host.SelectedUuid = Rtx;
        rig.Coordinator.SyncSelected();
        Assert.Equal(GpuCatalog.IdForUuid(Rtx), tracker.SelectedGpu);
        vm.ApplyControl(tracker.State, tracker.CurrentGpu, tracker.SelectedGpu);
        Assert.Equal(GpuCatalog.IdForUuid(Rtx), vm.Selected!.Id);

        vm.Selected = vm.Rows[^1];
        Assert.True(vm.CanSwitch);
    }

    [Fact]
    public async Task CPU高速で起こせなかった回は黙って前のGPUへ戻さず_もう一度頼める()
    {
        var rig = new Rig().Running();
        rig.Host.StartSucceeds = false;
        await rig.Coordinator.SelectCpuFastAsync(0);
        await rig.Coordinator.LastRun;
        var failed = rig.Coordinator.Snapshot();
        Assert.Equal("failed", failed.State);
        Assert.Equal("failed", failed.LastOperation!.Result);
        Assert.Null(failed.Gpu.Current);
        Assert.Equal(GpuCatalog.IdForUuid(Rtx), failed.Gpu.Previous);

        rig.Host.StartSucceeds = true;
        Assert.Equal(202, (await rig.Coordinator.SelectCpuFastAsync(0)).Status);
        await rig.Coordinator.LastRun;
        Assert.Equal("ready", rig.Coordinator.Snapshot().State);
    }

    // ---- 休止と復帰 ---------------------------------------------------------

    [Fact]
    public async Task 休止は202で止めてsleepingになる()
    {
        var rig = new Rig().Running();

        var reply = await rig.Send("POST", "/ywk/sleep", "{}");
        Assert.Equal(202, reply.Status);
        Assert.Equal("suspending", Json(reply).GetProperty("state").GetString());
        Assert.Equal("sleep", Json(reply).GetProperty("operation").GetProperty("kind").GetString());

        await rig.Coordinator.LastRun;
        var snapshot = rig.Coordinator.Snapshot();
        Assert.Equal("sleeping", snapshot.State);
        Assert.Equal("api", snapshot.ChangedBy);
        Assert.Null(snapshot.Operation);
        Assert.Equal("done", snapshot.LastOperation!.Result);
        Assert.Equal("sleep", snapshot.LastOperation.Kind);
        Assert.Null(snapshot.Server.Pid);
        Assert.Equal(["quiesce", "stop"], rig.Host.Calls);
    }

    [Fact]
    public async Task 休止中の休止は200で何もしない()
    {
        var rig = new Rig().Running();
        await rig.Send("POST", "/ywk/sleep");
        await rig.Coordinator.LastRun;
        rig.Host.Calls.Clear();

        var reply = await rig.Send("POST", "/ywk/sleep", "{}");
        Assert.Equal(200, reply.Status);
        Assert.Equal("sleeping", Json(reply).GetProperty("state").GetString());
        Assert.False(Json(reply).GetProperty("changed").GetBoolean());
        Assert.Empty(rig.Host.Calls);
    }

    [Fact]
    public async Task 復帰は202でloadingからreadyへ進み出所はapiのまま()
    {
        var rig = new Rig().Running();
        await rig.Send("POST", "/ywk/sleep");
        await rig.Coordinator.LastRun;

        rig.Host.StartGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reply = await rig.Send("POST", "/ywk/wake", "{}");
        Assert.Equal(202, reply.Status);
        Assert.Equal("loading", Json(reply).GetProperty("state").GetString());
        Assert.Equal("loading", rig.Coordinator.Snapshot().State);
        Assert.Equal("wake", rig.Coordinator.Snapshot().Operation!.Kind);

        rig.Host.StartGate.SetResult();
        await rig.Coordinator.LastRun;

        var snapshot = rig.Coordinator.Snapshot();
        Assert.Equal("ready", snapshot.State);
        Assert.Equal("api", snapshot.ChangedBy);
        Assert.Equal("done", snapshot.LastOperation!.Result);
        Assert.Equal(GpuCatalog.IdForUuid(Rtx), snapshot.Gpu.Current);
    }

    [Fact]
    public async Task stoppedからのwakeは409()
    {
        var rig = new Rig();
        var reply = await rig.Send("POST", "/ywk/wake", "{}");
        Assert.Equal(409, reply.Status);
        Assert.Equal("ywk_stopped_by_user", Code(reply));
        Assert.Empty(rig.Host.Calls);
    }

    [Fact]
    public async Task 休止していない時のwakeは200で何もしない()
    {
        var rig = new Rig().Running();
        var reply = await rig.Send("POST", "/ywk/wake");
        Assert.Equal(200, reply.Status);
        Assert.Equal("ready", Json(reply).GetProperty("state").GetString());
        Assert.False(Json(reply).GetProperty("changed").GetBoolean());
    }

    [Fact]
    public async Task failedからのsleepは落としてsleepingにする()
    {
        var rig = new Rig().Running();
        rig.Server.Move(ServerState.Failed, "サーバが異常終了した。");

        var reply = await rig.Send("POST", "/ywk/sleep", "{}");
        Assert.Equal(202, reply.Status);
        await rig.Coordinator.LastRun;
        Assert.Equal("sleeping", rig.Coordinator.Snapshot().State);
    }

    [Fact]
    public async Task failedからのwakeは起こし直す()
    {
        var rig = new Rig().Running();
        rig.Server.Move(ServerState.Failed, "サーバが異常終了した。");

        var reply = await rig.Send("POST", "/ywk/wake", "{}");
        Assert.Equal(202, reply.Status);
        await rig.Coordinator.LastRun;
        Assert.Equal("ready", rig.Coordinator.Snapshot().State);
    }

    [Fact]
    public async Task drainは走っている合成を待ち期限で打ち切る()
    {
        var rig = new Rig().Running();
        rig.Host.InFlight = 1;
        var started = rig.Now;

        await rig.Send("POST", "/ywk/sleep", "{\"drain_seconds\":3}");
        await rig.Coordinator.LastRun;

        Assert.Equal("sleeping", rig.Coordinator.Snapshot().State);
        Assert.True(rig.Now - started >= TimeSpan.FromSeconds(3));
        Assert.True(rig.Now - started < TimeSpan.FromSeconds(4));
    }

    [Fact]
    public async Task drainが0なら待たずに止める()
    {
        var rig = new Rig().Running();
        rig.Host.InFlight = 1;

        await rig.Send("POST", "/ywk/sleep", "{\"drain_seconds\":0}");
        await rig.Coordinator.LastRun;

        Assert.Equal(0, rig.Host.InFlightReads);
        Assert.Equal("sleeping", rig.Coordinator.Snapshot().State);
    }

    [Theory]
    [InlineData("{\"drain_seconds\":-1}", "ywk_out_of_range")]
    [InlineData("{\"drain_seconds\":61}", "ywk_out_of_range")]
    [InlineData("{\"drain_seconds\":\"3\"}", "ywk_type_error")]
    [InlineData("{\"drain_seconds\":1.5}", "ywk_type_error")]
    [InlineData("{\"force\":true}", "ywk_unknown_field")]
    [InlineData("[1]", "ywk_invalid_body")]
    [InlineData("{", "ywk_invalid_body")]
    public async Task drainは0から60で既定15(string body, string code)
    {
        var rig = new Rig().Running();
        var reply = await rig.Send("POST", "/ywk/sleep", body);
        Assert.Equal(400, reply.Status);
        Assert.Equal(code, Code(reply));
        Assert.Equal("ready", rig.Coordinator.Snapshot().State);
    }

    // ---- 切り替え -----------------------------------------------------------

    [Fact]
    public async Task 切り替えは止めてから起こす()
    {
        var rig = new Rig().Running();
        var target = GpuCatalog.IdForUuid(Radeon);

        var reply = await rig.Send("POST", "/ywk/gpu/select", "{\"id\":\"" + target + "\"}");
        Assert.Equal(202, reply.Status);
        Assert.Equal("switching", Json(reply).GetProperty("state").GetString());
        Assert.Equal(target, Json(reply).GetProperty("operation").GetProperty("target").GetString());

        await rig.Coordinator.LastRun;

        Assert.Equal(["list:True", "quiesce", "stop", "select:" + target, "start:" + Radeon], rig.Host.Calls);
        var snapshot = rig.Coordinator.Snapshot();
        Assert.Equal("ready", snapshot.State);
        Assert.Equal("api", snapshot.ChangedBy);
        Assert.Equal(target, snapshot.Gpu.Current);
        Assert.Equal(target, snapshot.Gpu.Selected);
        Assert.Equal(GpuCatalog.IdForUuid(Rtx), snapshot.Gpu.Previous);
        Assert.Equal("done", snapshot.LastOperation!.Result);
    }

    [Fact]
    public async Task 切り替えの間はswitchingのままで段が進む()
    {
        var rig = new Rig().Running();
        rig.Host.StartGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Host.WarmAfterStart = true;
        rig.RealDelay = true;

        await rig.Send("POST", "/ywk/gpu/select", "{\"id\":\"" + GpuCatalog.IdForUuid(Radeon) + "\",\"drain_seconds\":0}");
        await WaitFor(() => rig.Host.Calls.Any(c => c.StartsWith("start:", StringComparison.Ordinal)));

        var during = rig.Coordinator.Snapshot();
        Assert.Equal("switching", during.State);
        Assert.Equal("starting", during.Operation!.Phase);

        rig.Host.StartGate.SetResult();
        await WaitFor(() => rig.Coordinator.Snapshot().Operation?.Phase == "warming");
        Assert.Equal("switching", rig.Coordinator.Snapshot().State);

        rig.Server.Move(ServerState.Ready);
        await rig.Coordinator.LastRun;
        Assert.Equal("ready", rig.Coordinator.Snapshot().State);
    }

    [Fact]
    public async Task 失敗しても前のGPUへ戻さずpreviousを残す()
    {
        var rig = new Rig().Running();
        rig.Host.StartSucceeds = false;
        var target = GpuCatalog.IdForUuid(Radeon);

        await rig.Send("POST", "/ywk/gpu/select", "{\"id\":\"" + target + "\"}");
        await rig.Coordinator.LastRun;

        var snapshot = rig.Coordinator.Snapshot();
        Assert.Equal("failed", snapshot.State);
        Assert.Equal("load_failed", snapshot.ReasonCode);
        Assert.Equal("api", snapshot.ChangedBy);
        Assert.Equal(target, snapshot.Gpu.Selected);
        Assert.Equal(GpuCatalog.IdForUuid(Rtx), snapshot.Gpu.Previous);
        Assert.Null(snapshot.Gpu.Current);
        Assert.Equal("failed", snapshot.LastOperation!.Result);
        Assert.NotNull(snapshot.LastOperation.Error);
        Assert.Equal(1, rig.Host.Calls.Count(c => c.StartsWith("start:", StringComparison.Ordinal)));

        // 元の GPU へ戻す（本体の［元の GPU に戻す］＝previous への select）。戻った後は、自分自身を
        // 「元の GPU」と名乗らない（実機で見つけた・2026-12-24）。
        rig.Host.StartSucceeds = true;
        var back = await rig.Send("POST", "/ywk/gpu/select", "{\"id\":\"" + GpuCatalog.IdForUuid(Rtx) + "\"}");
        Assert.Equal(202, back.Status);
        await rig.Coordinator.LastRun;
        var after = rig.Coordinator.Snapshot();
        Assert.Equal("ready", after.State);
        Assert.Equal(GpuCatalog.IdForUuid(Rtx), after.Gpu.Current);
        Assert.Null(after.Gpu.Previous);
    }

    [Fact]
    public async Task もうそのGPUなら200で何もしない()
    {
        var rig = new Rig().Running();
        var reply = await rig.Send("POST", "/ywk/gpu/select", "{\"id\":\"" + GpuCatalog.IdForUuid(Rtx) + "\"}");
        Assert.Equal(200, reply.Status);
        Assert.False(Json(reply).GetProperty("changed").GetBoolean());
        Assert.DoesNotContain("stop", rig.Host.Calls);
    }

    [Fact]
    public async Task 休止中のselectは選択だけ書き換える()
    {
        var rig = new Rig().Running();
        await rig.Send("POST", "/ywk/sleep");
        await rig.Coordinator.LastRun;
        rig.Host.Calls.Clear();
        var target = GpuCatalog.IdForUuid(Radeon);

        var reply = await rig.Send("POST", "/ywk/gpu/select", "{\"id\":\"" + target + "\"}");
        Assert.Equal(200, reply.Status);
        Assert.Equal("sleeping", Json(reply).GetProperty("state").GetString());
        Assert.True(Json(reply).GetProperty("changed").GetBoolean());
        Assert.DoesNotContain(rig.Host.Calls, c => c.StartsWith("start:", StringComparison.Ordinal));
        Assert.Equal(target, rig.Coordinator.Snapshot().Gpu.Selected);

        // 次の復帰でその GPU を使う。
        await rig.Send("POST", "/ywk/wake");
        await rig.Coordinator.LastRun;
        Assert.Equal(target, rig.Coordinator.Snapshot().Gpu.Current);
    }

    [Fact]
    public async Task 使えないGPUのselectは409()
    {
        var rig = new Rig().Running();
        var unusable = rig.Host.Gpus.Single(g => !g.Usable);

        var reply = await rig.Send("POST", "/ywk/gpu/select", "{\"id\":\"" + unusable.Id + "\"}");
        Assert.Equal(409, reply.Status);
        Assert.Equal("ywk_gpu_unusable", Code(reply));
        Assert.Equal("ready", rig.Coordinator.Snapshot().State);
    }

    [Fact]
    public async Task 知らないidは400()
    {
        var rig = new Rig().Running();
        var reply = await rig.Send("POST", "/ywk/gpu/select", "{\"id\":\"gpu-nobody\"}");
        Assert.Equal(400, reply.Status);
        Assert.Equal("ywk_gpu_unknown", Code(reply));
    }

    [Theory]
    [InlineData("{}", "ywk_invalid_body")]
    [InlineData("{\"id\":7}", "ywk_type_error")]
    [InlineData("{\"id\":\"x\",\"gpu\":1}", "ywk_unknown_field")]
    public async Task selectのbodyの検査(string body, string code)
    {
        var rig = new Rig().Running();
        var reply = await rig.Send("POST", "/ywk/gpu/select", body);
        Assert.Equal(400, reply.Status);
        Assert.Equal(code, Code(reply));
    }

    [Fact]
    public async Task 進行中に重ねると409でoperationが載る()
    {
        var rig = new Rig().Running();
        await rig.Send("POST", "/ywk/sleep");
        await rig.Coordinator.LastRun;

        rig.Host.StartGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await rig.Send("POST", "/ywk/wake");

        foreach (var (path, body) in new[]
                 {
                     ("/ywk/sleep", "{}"),
                     ("/ywk/wake", "{}"),
                     ("/ywk/gpu/select", "{\"id\":\"" + GpuCatalog.IdForUuid(Radeon) + "\"}"),
                 })
        {
            var reply = await rig.Send("POST", path, body);
            Assert.Equal(409, reply.Status);
            Assert.Equal("ywk_control_busy", Code(reply));
            Assert.Equal("wake", Json(reply).GetProperty("operation").GetProperty("kind").GetString());
        }

        var refresh = await rig.Send("GET", "/ywk/gpus?refresh=true");
        Assert.Equal(409, refresh.Status);
        Assert.Equal(200, (await rig.Send("GET", "/ywk/gpus")).Status);
        Assert.Equal(200, (await rig.Send("GET", "/ywk/control")).Status);

        rig.Host.StartGate.SetResult();
        await rig.Coordinator.LastRun;
    }

    // ---- 一覧 ---------------------------------------------------------------

    [Fact]
    public async Task 一覧は使える物が先で順は変わらない()
    {
        var rig = new Rig().Running();
        var body = Json(await rig.Send("GET", "/ywk/gpus"));
        var gpus = body.GetProperty("gpus").EnumerateArray().ToList();

        Assert.Equal(3, gpus.Count);
        Assert.Equal("NVIDIA GeForce RTX 3090", gpus[0].GetProperty("name").GetString());
        Assert.Equal("AMD Radeon(TM) 8060S Graphics", gpus[1].GetProperty("name").GetString());
        Assert.Equal("AMD Radeon R9 200 Series", gpus[2].GetProperty("name").GetString());

        Assert.Equal("cuda", gpus[0].GetProperty("runtime").GetString());
        Assert.Equal("nvidia", gpus[0].GetProperty("vendor").GetString());
        Assert.True(gpus[0].GetProperty("usable").GetBoolean());
        Assert.True(gpus[0].GetProperty("verified").GetBoolean());
        Assert.False(gpus[0].GetProperty("shared_memory").GetBoolean());
        Assert.Equal("616.92", gpus[0].GetProperty("driver_version").GetString());

        Assert.Equal("rocm", gpus[1].GetProperty("runtime").GetString());
        Assert.Equal("gfx1151", gpus[1].GetProperty("arch").GetString());
        Assert.True(gpus[1].GetProperty("shared_memory").GetBoolean());
        Assert.Equal(64L << 30, gpus[1].GetProperty("vram_total").GetInt64());

        Assert.False(gpus[2].GetProperty("usable").GetBoolean());
        Assert.Equal("unsupported_generation", gpus[2].GetProperty("reason_code").GetString());
        Assert.Equal(JsonValueKind.Null, gpus[2].GetProperty("runtime").ValueKind);
        Assert.StartsWith("adapter-", gpus[2].GetProperty("id").GetString(), StringComparison.Ordinal);

        // 内部の欄は外へ出ない。
        Assert.False(gpus[0].TryGetProperty("Uuid", out _));
        Assert.False(gpus[0].TryGetProperty("uuid", out _));
        Assert.False(gpus[0].TryGetProperty("Variant", out _));
    }

    [Fact]
    public async Task 一覧のcurrentとselectedはcontrolの写し()
    {
        var rig = new Rig().Running();
        var target = GpuCatalog.IdForUuid(Radeon);
        await rig.Send("POST", "/ywk/gpu/select", "{\"id\":\"" + target + "\"}");
        await rig.Coordinator.LastRun;

        var gpus = Json(await rig.Send("GET", "/ywk/gpus")).GetProperty("gpus").EnumerateArray().ToList();
        var radeon = gpus.Single(g => g.GetProperty("id").GetString() == target);
        var rtx = gpus.Single(g => g.GetProperty("id").GetString() == GpuCatalog.IdForUuid(Rtx));
        Assert.True(radeon.GetProperty("current").GetBoolean());
        Assert.True(radeon.GetProperty("selected").GetBoolean());
        Assert.False(rtx.GetProperty("current").GetBoolean());
        Assert.False(rtx.GetProperty("selected").GetBoolean());
    }

    [Fact]
    public void 使えない理由は実行系の在否と見え方で決まる()
    {
        ProbedRuntime[] cudaOnly = [new("cu130", [], true)];
        Assert.Equal("runtime_not_installed", GpuCatalog.WhyUnusable("amd", cudaOnly).Code);
        Assert.Equal("unsupported_generation", GpuCatalog.WhyUnusable("nvidia", cudaOnly).Code);
        Assert.Equal("probe_failed", GpuCatalog.WhyUnusable("nvidia", [new("cu130", [], false)]).Code);
        Assert.Equal("unsupported_vendor", GpuCatalog.WhyUnusable("intel", cudaOnly).Code);
        Assert.Equal("runtime_not_installed", GpuCatalog.WhyUnusable("nvidia", [new("cpu", [], true)]).Code);
    }

    [Fact]
    public void 同じ板がcu130とcu126の両方から見えても1枚()
    {
        var gpu = new GpuInfo(Rtx, "NVIDIA GeForce RTX 3090", 0, 24L << 30, "1", null, "616.92", GpuSource.NvidiaSmi);
        var list = GpuCatalog.Build(
            [new ProbedRuntime("cu130", [gpu], true), new ProbedRuntime("cu126", [gpu], true)],
            [new GpuAdapterInfo("0x1", "NVIDIA GeForce RTX 3090", 24L << 30, GpuCatalog.VendorNvidia)],
            null,
            null);

        var only = Assert.Single(list);
        Assert.Equal("cu130", only.Variant);
    }

    [Fact]
    public void メモリの小さい板と未検証の世代()
    {
        var list = GpuCatalog.Build(
            [
                new ProbedRuntime("cu130", [new GpuInfo(Rtx, "NVIDIA GeForce GTX 1050", 0, 2L << 30, "1", null, null, GpuSource.NvidiaSmi)], true),
                new ProbedRuntime("rocm-gfx1100", [new GpuInfo(Radeon, "AMD Radeon RX 7900 XTX", 0, 24L << 30, "3", "gfx1100", null, GpuSource.TorchProbe)], true),

                // 別の世代の一式から見えた板は採らない（その一式では動かない）。
                new ProbedRuntime("rocm-gfx1151", [new GpuInfo("GPU-other", "AMD Radeon RX 7900 XTX", 0, 24L << 30, "3", "gfx1100", null, GpuSource.TorchProbe)], true),
            ],
            [],
            null,
            null);

        var small = list.Single(g => g.Name.Contains("1050", StringComparison.Ordinal));
        Assert.False(small.Usable);
        Assert.Equal("vram_too_small", small.ReasonCode);

        var unverified = list.Single(g => g.Name.Contains("7900", StringComparison.Ordinal));
        Assert.True(unverified.Usable);
        Assert.False(unverified.Verified);
        Assert.False(unverified.SharedMemory);
    }

    [Fact]
    public void 使える板と素性が同じ写しは一覧に出さない()
    {
        // この機体（Radeon 8060S）で実際に見えた形＝仮想ディスプレイのぶん、同じ板が 4 枚に見える。
        var real = new GpuAdapterInfo("0x1", "AMD Radeon(TM) 8060S Graphics", 64L << 30, GpuCatalog.VendorAmd, 0x1586, 0x801D2014, 0xC1);
        var list = GpuCatalog.Build(
            [new ProbedRuntime("rocm-gfx1151", [new GpuInfo(Radeon, "AMD Radeon(TM) 8060S Graphics", 0, 99L << 30, "197", "gfx1151", null, GpuSource.TorchProbe)], true)],
            [real, real with { Luid = "0x2" }, real with { Luid = "0x3" }, real with { Luid = "0x4" }],
            Radeon,
            null);

        var only = Assert.Single(list);
        Assert.True(only.Usable);
        Assert.True(only.Selected);
    }

    [Fact]
    public void 自動起動の出所はGPUが決まった後もstartupのまま()
    {
        var tracker = new ControlStateTracker();
        tracker.MarkNextStartAsStartup();
        tracker.NoteLocalStart(null);
        tracker.NoteGpu(GpuCatalog.IdForUuid(Rtx));
        tracker.OnServerState(ServerState.Starting, null);

        var snapshot = tracker.Snapshot("v", new ControlMemory(null, null), new ControlServer(18088, 1));
        Assert.Equal("startup", snapshot.ChangedBy);
        Assert.Equal(GpuCatalog.IdForUuid(Rtx), snapshot.Gpu.Current);
    }

    [Fact]
    public void 綴りが変わっても同じ名前の板が1枚ならその板()
    {
        // 実機の形＝Radeon 8060S の綴りは、RTX 3090 を足したらバス 197 → 198 で変わった。
        var now = new GpuInfo("30303030-3031-3938-3030-303030303030", "AMD Radeon(TM) 8060S Graphics", 0, 99L << 30, "198", "gfx1151", null, GpuSource.TorchProbe);
        GpuInfo[] one = [now];

        Assert.Null(GpuResolver.Find(one, "30303030-3031-3937-3030-303030303030"));
        Assert.Same(now, GpuResolver.FindSameNamed(one, " amd radeon(tm) 8060s graphics "));

        // 同じ名前が 2 枚・名前を覚えていない・名前が違う回は当てない。
        Assert.Null(GpuResolver.FindSameNamed([now, now with { Index = 1, Uuid = "x" }], now.Name));
        Assert.Null(GpuResolver.FindSameNamed(one, null));
        Assert.Null(GpuResolver.FindSameNamed(one, "NVIDIA GeForce RTX 3090"));
    }

    [Fact]
    public void 同じ型の使えない板は番号で分かれる()
    {
        var adapter = new GpuAdapterInfo("0x9", "Intel(R) Arc(TM) A770", 16L << 30, GpuCatalog.VendorIntel, 0x56A0, 1, 8);
        var list = GpuCatalog.Build([], [adapter, adapter with { Luid = "0xa" }], null, null);

        Assert.Equal(2, list.Select(g => g.Id).Distinct().Count());
        Assert.All(list, g => Assert.Equal("unsupported_vendor", g.ReasonCode));
    }

    // ---- 口の守り -----------------------------------------------------------

    [Theory]
    [InlineData("Origin", "http://evil.example")]
    [InlineData("Referer", "http://evil.example/page")]
    public async Task ブラウザ由来の要求は403(string header, string value)
    {
        var rig = new Rig().Running();
        var headers = new Dictionary<string, string> { [header] = value };

        foreach (var (method, path) in new[] { ("GET", "/ywk/control"), ("GET", "/ywk/gpus"), ("POST", "/ywk/sleep") })
        {
            var reply = await rig.Send(method, path, method == "POST" ? "{}" : null, headers: headers);
            Assert.Equal(403, reply.Status);
            Assert.Equal("ywk_browser_origin", Code(reply));
        }

        Assert.Empty(rig.Host.Calls);
        Assert.Equal("ready", rig.Coordinator.Snapshot().State);
    }

    [Theory]
    [InlineData("localhost:18089")]
    [InlineData("evil.example")]
    [InlineData("127.0.0.1.evil.example:18089")]
    public async Task Hostが127_0_0_1でなければ403(string host)
    {
        var rig = new Rig().Running();
        var reply = await rig.Send("GET", "/ywk/control", headers: new Dictionary<string, string> { ["Host"] = host });
        Assert.Equal(403, reply.Status);
        Assert.Equal("ywk_bad_host", Code(reply));
    }

    [Theory]
    [InlineData("text/plain")]
    [InlineData("application/x-www-form-urlencoded")]
    [InlineData("multipart/form-data; boundary=x")]
    public async Task JSON以外は415(string contentType)
    {
        var rig = new Rig().Running();
        foreach (var path in new[] { "/ywk/sleep", "/ywk/wake", "/ywk/gpu/select" })
        {
            var reply = await rig.Send("POST", path, "{}", contentType);
            Assert.Equal(415, reply.Status);
            Assert.Equal("ywk_control_json_only", Code(reply));
        }

        Assert.Empty(rig.Host.Calls);
    }

    [Fact]
    public async Task 知らない口は404で呼び方違いは405()
    {
        var rig = new Rig();
        Assert.Equal("ywk_not_found", Code(await rig.Send("GET", "/ywk/nothing")));
        Assert.Equal("ywk_not_found", Code(await rig.Send("GET", "/health")));
        Assert.Equal("ywk_method_not_allowed", Code(await rig.Send("POST", "/ywk/control", "{}")));
        Assert.Equal("ywk_method_not_allowed", Code(await rig.Send("GET", "/ywk/sleep")));
        Assert.Equal("ywk_method_not_allowed", Code(await rig.Send("DELETE", "/ywk/gpus")));
    }

    [Fact]
    public async Task エラーの形は契約3_3と同じ4欄()
    {
        var rig = new Rig();
        var error = Json(await rig.Send("POST", "/ywk/wake", "{}")).GetProperty("error");
        Assert.Equal("invalid_request_error", error.GetProperty("type").GetString());
        Assert.Equal("ywk_stopped_by_user", error.GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.Null, error.GetProperty("param").ValueKind);
        Assert.False(string.IsNullOrWhiteSpace(error.GetProperty("message").GetString()));
    }

    // ---- 本物のソケット -----------------------------------------------------

    [Fact]
    public async Task 休止中も停止中もcontrolは200()
    {
        var rig = new Rig().Running();
        Assert.True(rig.Http.TryStart(0, out _));
        using var http = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:" + rig.Http.Port + "/") };

        try
        {
            using var ready = await http.GetAsync("ywk/control");
            Assert.Equal(200, (int)ready.StatusCode);
            Assert.Equal("application/json", ready.Content.Headers.ContentType?.MediaType);
            Assert.False(ready.Headers.Contains("Access-Control-Allow-Origin"));

            using var sleep = await http.PostAsync(
                "ywk/sleep", new StringContent("{\"drain_seconds\":0}", Encoding.UTF8, "application/json"));
            Assert.Equal(202, (int)sleep.StatusCode);
            await rig.Coordinator.LastRun;

            using var sleeping = await http.GetAsync("ywk/control");
            Assert.Equal(200, (int)sleeping.StatusCode);
            using var document = JsonDocument.Parse(await sleeping.Content.ReadAsStringAsync());
            Assert.Equal("sleeping", document.RootElement.GetProperty("state").GetString());

            using var gpus = await http.GetAsync("ywk/gpus");
            Assert.Equal(200, (int)gpus.StatusCode);

            using var form = await http.PostAsync("ywk/wake", new StringContent("x", Encoding.UTF8, "text/plain"));
            Assert.Equal(415, (int)form.StatusCode);

            using var browser = new HttpRequestMessage(HttpMethod.Get, "ywk/control");
            browser.Headers.Add("Origin", "http://evil.example");
            using var refused = await http.SendAsync(browser);
            Assert.Equal(403, (int)refused.StatusCode);
        }
        finally
        {
            rig.Http.Dispose();
        }
    }

    [Fact]
    public void 掴めなければ逃げずに偽を返す()
    {
        var holder = new TcpListener(System.Net.IPAddress.Loopback, 0);
        holder.Start();
        try
        {
            var taken = ((System.Net.IPEndPoint)holder.LocalEndpoint).Port;
            var rig = new Rig();

            Assert.False(rig.Http.TryStart(taken, out var failure));
            Assert.NotNull(failure);
            Assert.Null(rig.Http.Port);
            Assert.Null(rig.Coordinator.Port);
            Assert.Contains(taken.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ControlHttpServer.BindFailureMessage(taken), StringComparison.Ordinal);
        }
        finally
        {
            holder.Stop();
        }
    }

    [Fact]
    public async Task 大きすぎる本文は413()
    {
        var rig = new Rig().Running();
        Assert.True(rig.Http.TryStart(0, out _));
        using var http = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:" + rig.Http.Port + "/") };
        try
        {
            using var big = await http.PostAsync(
                "ywk/sleep",
                new StringContent(new string(' ', ControlHttpServer.MaxBodyBytes + 1), Encoding.UTF8, "application/json"));
            Assert.Equal(413, (int)big.StatusCode);
            Assert.Equal("ready", rig.Coordinator.Snapshot().State);
        }
        finally
        {
            rig.Http.Dispose();
        }
    }

    // ---- 応答の写し（本体の席と分け合う 1 枚） -------------------------------

    /// <summary>
    /// <c>tests/contract/control-samples.json</c>＝<b>この口が実際に返す JSON の写し</b>。
    /// 本体（読み分けちゃん2）の席が自分の試験の元にする＝ここで形が動けば、この釘が落ちる。
    /// 写しを書き直すときは env <c>YWK_UPDATE_CONTROL_SAMPLES=1</c> を立てて 1 度回す。
    /// 頼み事の id は毎回違うので、決まった綴りに置き換えてある。
    /// </summary>
    [Fact]
    public async Task 応答の写しは実物と同じ()
    {
        var samples = new SortedDictionary<string, object>(StringComparer.Ordinal);

        async Task Take(string name, Rig rig, string method, string path, string? json = null, string contentType = "application/json", IDictionary<string, string>? headers = null)
        {
            var reply = await rig.Send(method, path, json, contentType, headers);
            samples[name] = new Dictionary<string, object>
            {
                ["request"] = method + " " + path + (json is null ? string.Empty : " " + json),
                ["status"] = reply.Status,
                ["body"] = Json(reply),
            };
        }

        var radeon = GpuCatalog.IdForUuid(Radeon);

        // control を state ごとに
        var stopped = new Rig();
        await Take("control.stopped", stopped, "GET", "/ywk/control");

        var ready = new Rig().Running();
        ready.Server.LatestOsGpuMemory = [new OsGpuMemoryRow("0x1", "RTX", 4_455_000_000, null, null)];
        ready.Server.Sample();
        await Take("control.ready", ready, "GET", "/ywk/control");
        await Take("gpus", ready, "GET", "/ywk/gpus");
        await Take("select.same", ready, "POST", "/ywk/gpu/select", "{\"id\":\"" + GpuCatalog.IdForUuid(Rtx) + "\"}");

        // gpu_pressure の 4 つの姿＝収まった後・遅い最中・遅いまま読み上げが途絶えた後・そのまま休止した後（何も判じていない形に戻る）。
        async Task TakePressure(string name, string json, bool sleep = false)
        {
            var pressed = new Rig().Running();
            pressed.Server.Sample(PressureStatus(json));
            if (sleep)
            {
                await pressed.Send("POST", "/ywk/sleep", "{\"drain_seconds\":0}");
                await pressed.Coordinator.LastRun;
            }

            await Take(name, pressed, "GET", "/ywk/control");
        }

        await TakePressure(
            "control.gpu_pressure_ok",
            "{\"state\":\"ok\",\"cause\":\"evicted\",\"affected_total\":3,\"affected_consecutive\":0,"
            + "\"slow_count\":1,\"slow_since\":null,"
            + "\"last_affected_at\":\"2026-12-24T08:40:00Z\",\"last_checked_at\":\"2026-12-24T08:59:50Z\",\"last_ratio\":4.2}");
        await TakePressure("control.gpu_pressure_slow", SlowPressure);
        await TakePressure("control.gpu_pressure_slow_stale", SlowPressure.Replace("T08:59:", "T05:12:", StringComparison.Ordinal));
        await TakePressure("control.gpu_pressure_sleeping_resets", SlowPressure, sleep: true);

        var loading = new Rig();
        loading.Tracker.NoteLocalStart(GpuCatalog.IdForUuid(Rtx));
        loading.Server.Move(ServerState.Starting);
        await Take("control.loading", loading, "GET", "/ywk/control");
        loading.Server.Move(ServerState.Warming);
        await Take("control.warming", loading, "GET", "/ywk/control");

        var switching = new Rig().Running();
        switching.Host.StartGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await Take("select.accepted", switching, "POST", "/ywk/gpu/select", "{\"id\":\"" + radeon + "\",\"drain_seconds\":0}");
        await WaitFor(() => switching.Host.Calls.Any(c => c.StartsWith("start:", StringComparison.Ordinal)));
        await Take("control.switching", switching, "GET", "/ywk/control");
        await Take("error.ywk_control_busy", switching, "POST", "/ywk/sleep", "{}");
        switching.Host.StartGate.SetResult();
        await switching.Coordinator.LastRun;
        await Take("control.ready_after_switch", switching, "GET", "/ywk/control");

        var failedSwitch = new Rig().Running();
        failedSwitch.Host.StartSucceeds = false;
        await failedSwitch.Send("POST", "/ywk/gpu/select", "{\"id\":\"" + radeon + "\"}");
        await failedSwitch.Coordinator.LastRun;
        await Take("control.failed_after_switch", failedSwitch, "GET", "/ywk/control");

        var crashed = new Rig().Running();
        crashed.Server.Move(ServerState.Failed, "サーバが異常終了した（終了コード 1）。");
        await Take("control.failed_crash", crashed, "GET", "/ywk/control");

        var sleeping = new Rig().Running();
        await Take("sleep.accepted", sleeping, "POST", "/ywk/sleep", "{\"drain_seconds\":0}");
        await sleeping.Coordinator.LastRun;
        await Take("control.sleeping", sleeping, "GET", "/ywk/control");
        await Take("sleep.already", sleeping, "POST", "/ywk/sleep", "{}");
        await Take("select.while_sleeping", sleeping, "POST", "/ywk/gpu/select", "{\"id\":\"" + radeon + "\"}");
        sleeping.Host.StartGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await Take("wake.accepted", sleeping, "POST", "/ywk/wake", "{}");
        await WaitFor(() => sleeping.Host.Calls.Any(c => c.StartsWith("start:", StringComparison.Ordinal)));
        await Take("control.waking", sleeping, "GET", "/ywk/control");
        sleeping.Host.StartGate.SetResult();
        await sleeping.Coordinator.LastRun;
        await Take("wake.not_sleeping", sleeping, "POST", "/ywk/wake", "{}");

        var byUser = new Rig().Running();
        byUser.Tracker.NoteLocalStop();
        byUser.Server.Move(ServerState.Stopped);
        await Take("control.stopped_by_user", byUser, "GET", "/ywk/control");

        // preparation を段階ごとに（control-samples の名＝prep.<stage> と、利用者待ちは kind も）
        await TakePreparationAsync(Take);

        // エラーを code ごとに
        await Take("error.ywk_stopped_by_user", stopped, "POST", "/ywk/wake", "{}");
        await Take("error.ywk_gpu_unknown", ready, "POST", "/ywk/gpu/select", "{\"id\":\"gpu-nobody\"}");
        await Take("error.ywk_gpu_unusable", ready, "POST", "/ywk/gpu/select", "{\"id\":\"" + ready.Host.Gpus.Single(g => !g.Usable).Id + "\"}");
        await Take("error.ywk_unknown_field", ready, "POST", "/ywk/sleep", "{\"force\":true}");
        await Take("error.ywk_out_of_range", ready, "POST", "/ywk/sleep", "{\"drain_seconds\":61}");
        await Take("error.ywk_type_error", ready, "POST", "/ywk/sleep", "{\"drain_seconds\":\"3\"}");
        await Take("error.ywk_invalid_body", ready, "POST", "/ywk/gpu/select", "{}");
        await Take("error.ywk_control_json_only", ready, "POST", "/ywk/sleep", "{}", "text/plain");
        await Take("error.ywk_browser_origin", ready, "GET", "/ywk/control", headers: new Dictionary<string, string> { ["Origin"] = "http://example.invalid" });
        await Take("error.ywk_bad_host", ready, "GET", "/ywk/control", headers: new Dictionary<string, string> { ["Host"] = "localhost:18089" });
        await Take("error.ywk_not_found", ready, "GET", "/ywk/nothing");
        await Take("error.ywk_method_not_allowed", ready, "GET", "/ywk/sleep");

        var options = new JsonSerializerOptions(ControlContract.Json) { WriteIndented = true };
        var actual = System.Text.RegularExpressions.Regex.Replace(
            JsonSerializer.Serialize(samples, options).ReplaceLineEndings("\n"),
            "\"id\": \"[0-9a-f]{16}\"",
            "\"id\": \"0123456789abcdef\"") + "\n";

        var repo = RepoLedger.RepoRoot();
        Assert.NotNull(repo);
        var path = System.IO.Path.Combine(repo!, "tests", "contract", "control-samples.json");

        if (Environment.GetEnvironmentVariable("YWK_UPDATE_CONTROL_SAMPLES") == "1")
        {
            System.IO.File.WriteAllText(path, actual, new UTF8Encoding(false));
        }

        Assert.True(System.IO.File.Exists(path), "tests/contract/control-samples.json が在りません。");
        Assert.Equal(System.IO.File.ReadAllText(path).ReplaceLineEndings("\n"), actual);
    }

    /// <summary>はじめの準備の画面が書くのと同じ順で書いて、段階ごとの姿を写す。</summary>
    private static async Task TakePreparationAsync(
        Func<string, Rig, string, string, string?, string, IDictionary<string, string>?, Task> take)
    {
        Task Take(string name, Rig rig, string method = "GET", string path = "/ywk/control", string? json = null) =>
            take(name, rig, method, path, json, "application/json", null);

        var rig = new Rig();
        void Pass(int seconds) => rig.Now += TimeSpan.FromSeconds(seconds);

        rig.Prep.WaitForUser(PreparationNeeds.Consent);
        rig.Prep.WizardOpened();
        await Take("control.prep_waiting_consent", rig);
        await Take("error.ywk_preparing", rig, "POST", "/ywk/wake", "{}");
        Pass(20);
        rig.Prep.WaitForUser(PreparationNeeds.ConfirmStart);
        await Take("control.prep_waiting_confirm_start", rig);
        Pass(10);

        rig.Prep.BeginRun();
        var runtime = new TransferMeter(() => rig.Now);
        runtime.Expect([new DownloadRequest("u", null, "a.zip", "00", 11_000_000, "a"), new DownloadRequest("u", null, "b.whl", "00", 17_000_000, "b")]);
        const string Board = "AMD Radeon RX 7600"; // 字は本番と同じ口（AcquisitionText）で作る
        rig.Prep.BeginStage(
            PreparationStages.DownloadingRuntime, f => 0.05 * f, runtime,
            ViewModels.AcquisitionText.Parts("rocm-gfx1102", Board),
            label: ViewModels.AcquisitionText.StageLabel("rocm-gfx1102", Board));
        foreach (var (file, bytes) in new[] { ("a.zip", 0L), ("b.whl", 0L), ("a.zip", 5_000_000L), ("b.whl", 6_000_000L), ("a.zip", 8_000_000L), ("a.zip", 11_000_000L) })
        {
            Pass(1);
            rig.Prep.Transfer(runtime, runtime.Report(new DownloadProgress(
                file, DownloadPhase.Downloading, bytes, null, 0, null, 1, null) { FileKey = file }));
        }

        await Take("control.prep_downloading_runtime", rig);
        using (rig.Prep.Prompt(PreparationNeeds.WindowsPermission))
        {
            await Take("control.prep_waiting_windows_permission", rig);
        }

        Pass(2);
        rig.Prep.BeginStage(PreparationStages.Installing, f => 0.05 + (0.05 * f));
        rig.Prep.SetItems(8, 22, "部品");
        await Take("control.prep_installing", rig);

        Pass(3);
        var model = new TransferMeter(() => rig.Now);
        rig.Prep.BeginStage(PreparationStages.DownloadingModel, f => 0.1 + (0.75 * f), model, "声のデータ");
        await Take("control.prep_downloading_model_start", rig);
        for (var i = 0; i <= 100; i++)
        {
            Pass(1);
            rig.Prep.Transfer(model, model.Report("m", 11_000_000L * i, 1_759_757_216));
        }

        await Take("control.prep_downloading_model", rig);
        Pass(60);
        await Take("control.prep_downloading_model_stalled", rig);
        await Take("error.ywk_preparing_running", rig, "POST", "/ywk/sleep", "{}");

        rig.Prep.Fail(
            PreparationFailures.Of(PreparationFailures.ModelDownloadFailed), PreparationNeeds.Retry());
        await Take("control.prep_failed_model_download", rig);
        rig.Prep.Cancel(PreparationNeeds.Retry());
        await Take("control.prep_cancelled", rig);

        rig.Prep.BeginStage(PreparationStages.CheckingFiles, f => 0.85 + (0.1 * f));
        rig.Prep.SetItems(900, 1507, "ファイル");
        await Take("control.prep_checking_files", rig);

        Pass(5);
        rig.Prep.BeginStage(PreparationStages.StartingServer, f => 0.95 + (0.05 * f));
        rig.Tracker.NoteLocalStart(null);
        await Take("control.prep_starting_server", rig);
        rig.Server.Move(ServerState.Starting);
        rig.Server.Move(ServerState.Listening);
        await Take("control.prep_loading_model", rig);
        rig.Server.LatestStatus = JsonSerializer.Deserialize<StatusResponse>(
            """{"precompute":{"state":"running","done":1,"total":2}}""", JsonSettingsStore.JsonOptions);
        rig.Server.Move(ServerState.Warming);
        rig.Prep.Complete();
        await Take("control.prep_preparing_voices", rig);
        Pass(4);
        rig.Server.Move(ServerState.Ready);
        await Take("control.prep_ready", rig);

        // 押さずに始まるかもしれない回＝決まるまでは「押してください」と言わない。
        var checking = new Rig();
        checking.Prep.CheckNeeds();
        checking.Prep.WizardOpened();
        await Take("control.prep_checking_needs", checking);

        var closed = new Rig();
        closed.Prep.SetNeeded(PreparationNeeds.OpenPreparation);
        await Take("control.prep_waiting_open_preparation", closed);

        var manual = new Rig();
        manual.Prep.WaitForUser(PreparationNeeds.StartManually(heldAfterFailure: false));
        await Take("control.prep_waiting_start_manually", manual);

        var broken = new Rig();
        broken.Tracker.NoteLocalStart(null);
        broken.Server.Move(ServerState.Starting);
        broken.Server.Move(ServerState.Failed, "モデルの読込に失敗＝out of memory");
        await Take("control.prep_failed_start", broken);
    }

    private static async Task WaitFor(Func<bool> condition)
    {
        for (var i = 0; i < 400; i++)
        {
            if (condition())
            {
                return;
            }

            await Task.Delay(10);
        }

        Assert.Fail("条件が満たされませんでした。");
    }

    [Fact]
    public async Task 前に要ると言った準備が残っていても_起きた後の休止と復帰は断らない()
    {
        var rig = new Rig();
        rig.Prep.SetNeeded(PreparationNeeds.OpenPreparation);

        // 窓は開いていない＝この欄が無かった頃と同じ答え。
        Assert.Equal("ywk_stopped_by_user", Code(await rig.Send("POST", "/ywk/wake", "{}")));

        rig.Running();
        Assert.Equal(202, (await rig.Send("POST", "/ywk/sleep", "{}")).Status);
        await rig.Coordinator.LastRun;
        var body = Json(await rig.Send("GET", "/ywk/control"));
        Assert.Equal("sleeping", body.GetProperty("state").GetString());
        Assert.Equal("idle", body.GetProperty("preparation").GetProperty("stage").GetString());
        Assert.Equal(202, (await rig.Send("POST", "/ywk/wake", "{}")).Status);
        await rig.Coordinator.LastRun;
    }

    /// <summary>準備の窓で失敗した後＝開いている間は 3 つとも断り、閉じれば今までどおり答える。</summary>
    [Fact]
    public async Task 準備の窓で止まった後は_閉じるまで3つとも断り_閉じれば受ける()
    {
        var rig = new Rig().Running();
        Assert.Equal(202, (await rig.Send("POST", "/ywk/sleep", "{}")).Status);
        await rig.Coordinator.LastRun;

        (string Path, string Body)[] asks =
        [
            ("/ywk/wake", "{}"),
            ("/ywk/gpu/select", JsonSerializer.Serialize(new { id = GpuCatalog.IdForUuid(Rtx) })),
            ("/ywk/sleep", "{}"),
        ];
        rig.Prep.WizardOpened();
        rig.Prep.BeginStage(PreparationStages.DownloadingModel);
        foreach (var (path, json) in asks)
        {
            Assert.Equal("ywk_preparing", Code(await rig.Send("POST", path, json)));
        }

        rig.Prep.Fail(
            PreparationFailures.Of(PreparationFailures.ModelDownloadFailed), PreparationNeeds.Retry());
        foreach (var (path, json) in asks)
        {
            var refused = await rig.Send("POST", path, json);
            Assert.Equal((409, "ywk_preparing"), (refused.Status, Code(refused)));
        }

        rig.Prep.SetNeeded(PreparationNeeds.OpenPreparation);
        rig.Prep.WizardClosed();
        Assert.Equal(
            "open_preparation",
            Json(await rig.Send("GET", "/ywk/control")).GetProperty("preparation")
                .GetProperty("needs_user").GetProperty("kind").GetString());
        Assert.Equal(200, (await rig.Send("POST", "/ywk/sleep", "{}")).Status);
        Assert.Equal(200, (await rig.Send("POST", asks[1].Path, asks[1].Body)).Status);
        Assert.Equal(202, (await rig.Send("POST", "/ywk/wake", "{}")).Status);
        await rig.Coordinator.LastRun;
        Assert.Equal(ServerState.Ready, rig.Server.State);
    }

    [Fact]
    public void 理由の1行は_空白の在る利用者名も改行も残さない()
    {
        const string Profile = @"C:\Users\Taro Yamada";

        // 利用者名に空白が在る機体＝名前の後ろ半分を残さない。
        var a = ControlStateTracker.Scrub(
            @"python.exe を起こせませんでした（C:\Users\Taro Yamada\AppData\Local\irodori-tts-ywk-cuda\runtime\cu130\python.exe）", Profile)!;
        Assert.DoesNotContain("Yamada", a, StringComparison.Ordinal);
        Assert.DoesNotContain("Taro", a, StringComparison.Ordinal);
        Assert.Contains("<path>", a, StringComparison.Ordinal);
        Assert.StartsWith("python.exe を起こせませんでした", a, StringComparison.Ordinal);

        // 区切りが / でも・大文字小文字が違っても。
        var b = ControlStateTracker.Scrub("failed: c:/users/taro yamada/AppData/x.dll was not found", Profile)!;
        Assert.DoesNotContain("yamada", b, StringComparison.OrdinalIgnoreCase);
        Assert.EndsWith("was not found", b, StringComparison.Ordinal);

        // ほかの利用者のフォルダーも、名前を残さない。
        var c = ControlStateTracker.Scrub(@"open D:\Users\Hanako Sato\Desktop\a.wav failed", Profile)!;
        Assert.DoesNotContain("Sato", c, StringComparison.Ordinal);
        Assert.DoesNotContain("Hanako", c, StringComparison.Ordinal);

        // 改行は 1 つの空白に。
        var d = ControlStateTracker.Scrub("1 行目\r\n   2 行目\n3 行目", Profile)!;
        Assert.Equal("1 行目 2 行目 3 行目", d);

        // 今までの形（空白の無いパス・UNC）はそのまま畳まれる。
        Assert.Equal("<path> が見つかりません", ControlStateTracker.Scrub(@"E:\data\x.bin が見つかりません", Profile));
        Assert.Equal("<path> busy", ControlStateTracker.Scrub(@"\\server\share\x busy", Profile));
    }
}
