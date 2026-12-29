using System;
using System.Collections.Generic;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Unicode;
using IrodoriTtsYwk.Launcher.Contracts;

namespace IrodoriTtsYwk.Launcher.Services.Control;

/// <summary>
/// 契約 ⑽＝<b>制御の口</b>の綴り（司令官の号令 2026-12-24）。
/// <para>
/// <b>ランチャが持つ別のポート</b>である。切り替えと休止は wrapper のプロセスを落として行うので、
/// その間 18088 は閉じる＝状態を読む口と復帰を頼む口は wrapper の中に置けない。
/// 合成の口（18088）は 1 つも変えない。
/// </para>
/// </summary>
public static class ControlContract
{
    /// <summary>固定の番号。掴めなかったら<b>別の番号へ逃げない</b>（裁定 52 と同じ流儀）。</summary>
    public const int DefaultPort = 18089;

    /// <summary><c>GET /ywk/control</c> の <c>schema</c>。欄を消す・意味を変えるときだけ上げる。</summary>
    public const int Schema = 1;

    public const string Engine = "irodori-ywk";

    /// <summary><c>drain_seconds</c> を省いたときの値。</summary>
    public const int DefaultDrainSeconds = 15;

    public const int MaxDrainSeconds = 60;

    // ---- 状態 8 つ ----------------------------------------------------------
    public const string StateStopped = "stopped";
    public const string StateLoading = "loading";
    public const string StateWarming = "warming";
    public const string StateReady = "ready";
    public const string StateSwitching = "switching";
    public const string StateSuspending = "suspending";
    public const string StateSleeping = "sleeping";
    public const string StateFailed = "failed";

    // ---- 出所 ---------------------------------------------------------------
    public const string ByLauncherUi = "launcher_ui";
    public const string ByApi = "api";
    public const string ByStartup = "startup";
    public const string ByCrash = "crash";

    // ---- 頼み事 -------------------------------------------------------------
    public const string KindSwitch = "switch";
    public const string KindSleep = "sleep";
    public const string KindWake = "wake";

    public const string PhaseDraining = "draining";
    public const string PhaseStopping = "stopping";
    public const string PhaseStarting = "starting";
    public const string PhaseLoading = "loading";
    public const string PhaseWarming = "warming";

    public const string ResultDone = "done";
    public const string ResultFailed = "failed";

    // ---- failed の reason_code ----------------------------------------------
    public const string ReasonServerCrashed = "server_crashed";
    public const string ReasonLoadFailed = "load_failed";
    public const string ReasonStartTimeout = "start_timeout";
    public const string ReasonPortInUse = "port_in_use";
    public const string ReasonGpuNotFound = "gpu_not_found";
    public const string ReasonStartFailed = "start_failed";

    // ---- 一覧の reason_code -------------------------------------------------
    public const string GpuUnsupportedGeneration = "unsupported_generation";
    public const string GpuUnsupportedVendor = "unsupported_vendor";
    public const string GpuRuntimeNotInstalled = "runtime_not_installed";
    public const string GpuVramTooSmall = "vram_too_small";
    public const string GpuProbeFailed = "probe_failed";

    // ---- エラーの code ------------------------------------------------------
    public const string ErrorJsonOnly = "ywk_control_json_only";
    public const string ErrorBrowserOrigin = "ywk_browser_origin";
    public const string ErrorBadHost = "ywk_bad_host";
    public const string ErrorGpuUnknown = "ywk_gpu_unknown";
    public const string ErrorGpuUnusable = "ywk_gpu_unusable";
    public const string ErrorBusy = "ywk_control_busy";
    public const string ErrorStoppedByUser = "ywk_stopped_by_user";

    /// <summary>はじめの準備・入れ直しが走っている、または準備の窓が開いて利用者を待っている（v2.2.1）。</summary>
    public const string ErrorPreparing = "ywk_preparing";
    public const string ErrorUnknownField = "ywk_unknown_field";
    public const string ErrorTypeError = "ywk_type_error";
    public const string ErrorOutOfRange = "ywk_out_of_range";
    public const string ErrorInvalidBody = "ywk_invalid_body";
    public const string ErrorNotFound = "ywk_not_found";
    public const string ErrorMethodNotAllowed = "ywk_method_not_allowed";
    public const string ErrorTooLarge = "ywk_request_too_large";
    public const string ErrorServer = "ywk_server_error";

    /// <summary>応答の JSON（null の欄も出す＝契約の形どおり・日本語はそのまま）。</summary>
    public static readonly JsonSerializerOptions Json = new()
    {
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All),
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    /// <summary>時刻の綴り（ISO 8601・UTC・秒まで・末尾 Z）。</summary>
    public static string Stamp(DateTimeOffset at) =>
        at.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary><c>operation</c>（頼み事が進んでいる間だけ非 null）。</summary>
public sealed record ControlOperation(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("target")] string? Target,
    [property: JsonPropertyName("phase")] string Phase,
    [property: JsonPropertyName("started_at")] string StartedAt);

/// <summary><c>last_operation</c>（直前の頼み事の結末）。</summary>
public sealed record ControlLastOperation(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("target")] string? Target,
    [property: JsonPropertyName("result")] string Result,
    [property: JsonPropertyName("finished_at")] string FinishedAt,
    [property: JsonPropertyName("error")] string? Error);

public sealed record ControlGpu(
    [property: JsonPropertyName("current")] string? Current,
    [property: JsonPropertyName("selected")] string? Selected,
    [property: JsonPropertyName("previous")] string? Previous);

public sealed record ControlMemory(
    [property: JsonPropertyName("dedicated")] long? Dedicated,
    [property: JsonPropertyName("sampled_at")] string? SampledAt);

/// <summary>
/// <c>gpu_pressure</c>（契約 ⑽ 10-2・<c>decisions.md</c> 172）。<b>判じるのは wrapper</b>で、
/// ランチャは<b>いま居る子</b>の申告を写すだけ（<see cref="LiveGpuPressure"/>）。
/// </summary>
public sealed record ControlGpuPressure(
    [property: JsonPropertyName("state")] string State,
    [property: JsonPropertyName("cause")] string? Cause,
    [property: JsonPropertyName("affected_total")] int AffectedTotal,
    [property: JsonPropertyName("affected_consecutive")] int AffectedConsecutive,
    [property: JsonPropertyName("slow_count")] int SlowCount,
    [property: JsonPropertyName("slow_since")] string? SlowSince,
    [property: JsonPropertyName("last_affected_at")] string? LastAffectedAt,
    [property: JsonPropertyName("last_checked_at")] string? LastCheckedAt,
    [property: JsonPropertyName("last_ratio")] double? LastRatio)
{
    /// <summary>まだ何も判じていない形（子が居ない間・欄の無い古い子もこれ）。</summary>
    public static ControlGpuPressure Neutral { get; } = new("ok", null, 0, 0, 0, null, null, null, null);

    public static ControlGpuPressure From(StatusGpuPressure? status) =>
        status is null
            ? Neutral
            : new ControlGpuPressure(
                status.State ?? Neutral.State,
                status.Cause,
                status.AffectedTotal ?? 0,
                status.AffectedConsecutive ?? 0,
                status.SlowCount ?? 0,
                status.SlowSince,
                status.LastAffectedAt,
                status.LastCheckedAt,
                status.LastRatio);
}

public sealed record ControlServer(
    [property: JsonPropertyName("port")] int Port,
    [property: JsonPropertyName("pid")] int? Pid);

/// <summary>
/// <c>preparation.download</c>（ダウンロードの段階だけ）。バイト数は<b>その段階で、この回に本当に落とす分の合計</b>。
/// 速さと残りは、落ち着くまでと止まっている間は null（<see cref="TransferMeter"/>）。
/// </summary>
public sealed record ControlDownload(
    [property: JsonPropertyName("label")] string Label,
    [property: JsonPropertyName("done_bytes")] long DoneBytes,
    [property: JsonPropertyName("total_bytes")] long? TotalBytes,
    [property: JsonPropertyName("bytes_per_second")] long? BytesPerSecond,
    [property: JsonPropertyName("eta_seconds")] int? EtaSeconds);

/// <summary><c>preparation.items</c>（バイトの無い段階の件数）。<c>label</c>＝何を数えているかの短い名。</summary>
public sealed record ControlItems(
    [property: JsonPropertyName("done")] int Done,
    [property: JsonPropertyName("total")] int Total,
    [property: JsonPropertyName("label")] string Label);

/// <summary><c>preparation.failure</c>。<c>message</c> は利用者に見せられる文。</summary>
public sealed record ControlPreparationFailure(
    [property: JsonPropertyName("code")] string Code,
    [property: JsonPropertyName("message")] string Message,
    [property: JsonPropertyName("retryable")] bool Retryable);

/// <summary><c>preparation.needs_user</c>。<c>action_label</c>＝押す物の名（無ければ null）。</summary>
public sealed record ControlNeedsUser(
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("message")] string Message,
    [property: JsonPropertyName("action_label")] string? ActionLabel);

/// <summary>
/// <c>preparation</c>（<c>docs/design/preparation-status.md</c>・<b>必ず在る</b>）。
/// <b>利用者に見せるための物</b>＝合成してよいかは今までどおり <c>state</c> と 18088 が決める。
/// </summary>
public sealed record ControlPreparation(
    [property: JsonPropertyName("active")] bool Active,
    [property: JsonPropertyName("stage")] string Stage,
    [property: JsonPropertyName("label")] string Label,
    [property: JsonPropertyName("started_at")] string? StartedAt,
    [property: JsonPropertyName("stage_since")] string StageSince,
    [property: JsonPropertyName("overall")] double? Overall,
    [property: JsonPropertyName("download")] ControlDownload? Download,
    [property: JsonPropertyName("items")] ControlItems? Items,
    [property: JsonPropertyName("progress_seq")] long ProgressSeq,
    [property: JsonPropertyName("last_progress_at")] string? LastProgressAt,
    [property: JsonPropertyName("stall_after_seconds")] int? StallAfterSeconds,
    [property: JsonPropertyName("failure")] ControlPreparationFailure? Failure,
    [property: JsonPropertyName("needs_user")] ControlNeedsUser? NeedsUser);

/// <summary><c>GET /ywk/control</c> の応答（契約 ⑽ 10-2）。</summary>
public sealed record ControlSnapshot(
    [property: JsonPropertyName("schema")] int Schema,
    [property: JsonPropertyName("engine")] string Engine,
    [property: JsonPropertyName("version")] string Version,
    [property: JsonPropertyName("state")] string State,
    [property: JsonPropertyName("reason")] string? Reason,
    [property: JsonPropertyName("reason_code")] string? ReasonCode,
    [property: JsonPropertyName("since")] string Since,
    [property: JsonPropertyName("changed_by")] string ChangedBy,
    [property: JsonPropertyName("operation")] ControlOperation? Operation,
    [property: JsonPropertyName("last_operation")] ControlLastOperation? LastOperation,
    [property: JsonPropertyName("gpu")] ControlGpu Gpu,
    [property: JsonPropertyName("memory")] ControlMemory Memory,
    [property: JsonPropertyName("gpu_pressure")] ControlGpuPressure GpuPressure,
    [property: JsonPropertyName("server")] ControlServer Server,
    [property: JsonPropertyName("preparation")] ControlPreparation Preparation);

/// <summary>
/// 一覧の 1 枚（契約 ⑽ 10-3）。<b>JSON に出ない欄</b>（<see cref="Uuid"/>・<see cref="Variant"/>・
/// <see cref="PciBusId"/>）はランチャの中だけで使う＝起こすときに要る物と並べ順の鍵。
/// </summary>
public sealed record GpuEntry(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("vendor")] string Vendor,
    [property: JsonPropertyName("runtime")] string? Runtime,
    [property: JsonPropertyName("vram_total")] long? VramTotal,
    [property: JsonPropertyName("shared_memory")] bool SharedMemory,
    [property: JsonPropertyName("usable")] bool Usable,
    [property: JsonPropertyName("verified")] bool Verified,
    [property: JsonPropertyName("reason")] string? Reason,
    [property: JsonPropertyName("reason_code")] string? ReasonCode,
    [property: JsonPropertyName("current")] bool Current,
    [property: JsonPropertyName("selected")] bool Selected,
    [property: JsonPropertyName("driver_version")] string? DriverVersion,
    [property: JsonPropertyName("arch")] string? Arch)
{
    /// <summary>torch／nvidia-smi の UUID（使えない板は null）。設定に保存するのはこれ。</summary>
    [JsonIgnore] public string? Uuid { get; init; }

    /// <summary>この板を動かす取得台帳の変種名（<c>cu130</c>・<c>rocm-gfx1151</c> …）。使えない板は null。</summary>
    [JsonIgnore] public string? Variant { get; init; }

    /// <summary>並べ順の鍵（PCI のバス番号）。</summary>
    [JsonIgnore] public string? PciBusId { get; init; }

    /// <summary>メインモニタが繋がっている板か（はじめに選んでおく GPU の決まりの 2 つ目）。判らなければ偽。</summary>
    [JsonIgnore] public bool OnPrimaryDisplay { get; init; }
}

/// <summary><c>GET /ywk/gpus</c> の応答。</summary>
public sealed record GpuListResponse(
    [property: JsonPropertyName("scanned_at")] string ScannedAt,
    [property: JsonPropertyName("gpus")] IReadOnlyList<GpuEntry> Gpus);

/// <summary>頼み事への答え（202／200）。</summary>
public sealed record ControlAccepted(
    [property: JsonPropertyName("state")] string State,
    [property: JsonPropertyName("changed")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? Changed,
    [property: JsonPropertyName("operation")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ControlOperation? Operation);

/// <summary>エラーの中身（契約 ⑶ 3-3 と同じ 4 欄）。</summary>
public sealed record ControlErrorBody(
    [property: JsonPropertyName("message")] string Message,
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("param")] string? Param,
    [property: JsonPropertyName("code")] string Code);

/// <summary>エラーの応答。<c>ywk_control_busy</c> のときだけ <c>operation</c> が付く。</summary>
public sealed record ControlErrorResponse(
    [property: JsonPropertyName("error")] ControlErrorBody Error,
    [property: JsonPropertyName("operation")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ControlOperation? Operation = null);

/// <summary>口が返す 1 件（状態番号と JSON にする物）。</summary>
public sealed record ControlReply(int Status, object Body)
{
    public static ControlReply Ok(object body) => new(200, body);

    public static ControlReply Accepted(object body) => new(202, body);

    public static ControlReply Error(
        int status, string code, string message, string? param = null, ControlOperation? operation = null) =>
        new(status, new ControlErrorResponse(
            new ControlErrorBody(
                message,
                status >= 500 ? "server_error" : "invalid_request_error",
                param,
                code),
            operation));
}
