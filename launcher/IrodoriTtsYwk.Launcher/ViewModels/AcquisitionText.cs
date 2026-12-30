using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using IrodoriTtsYwk.Launcher.Contracts;
using IrodoriTtsYwk.Launcher.Services.Gpu;

namespace IrodoriTtsYwk.Launcher.ViewModels;

/// <summary>この回に実際に落とす物（<see cref="FirstRunViewModel"/> が檔の在否から決める）。</summary>
/// <param name="Runtime">動かすための部品を入れるか（落とす物が 0 でも、使えるようにする段は通る）。</param>
/// <param name="RuntimeBytes">そのうち、まだ手元に無い分。</param>
/// <param name="Models">声のデータを落とすか。</param>
/// <param name="ModelBytes">その量。</param>
/// <param name="Everything">一覧の物を丸ごと落とす回か（まったく新しいパソコン）。</param>
public sealed record AcquisitionNeed(
    bool Runtime, long RuntimeBytes, bool Models, long ModelBytes, bool Everything)
{
    /// <summary>部品にこれから要る空き（まだ落ちていない分と、使えるようにした後の分）。手元に在る分は引いてある。</summary>
    public long RuntimeDiskBytes { get; init; }

    /// <summary>声のデータにこれから要る空き（同じく、途中まで落ちた分は引いてある）。</summary>
    public long ModelDiskBytes { get; init; }

    /// <summary>この回にこれから要る空き＝空きの判定も、断りの字も、量の行もこの 1 つの数から作る。</summary>
    public long DiskBytes => RuntimeDiskBytes + ModelDiskBytes;

    public long Bytes => RuntimeBytes + ModelBytes;

    /// <summary>部品を、これから落とすか。</summary>
    public bool FetchesRuntime => Runtime && RuntimeBytes > 0;
}

/// <summary>
/// <b>何を落としているか</b>を名乗る字（<b>純関数</b>）。
/// <para>
/// 司令官の言葉（逐語・2026-12-30）＝「モデルをダウンロードしてるように見えたので対象GPU用のROCmをダウンロードしてる事が
/// 分かるようにした方がよいかなー。」＝GPU を足した回に落とすのは、その GPU の世代用の部品だけで、声のデータは今ある物を
/// そのまま使う。準備の窓・記録・制御の口が、ここの同じ字を使う。
/// </para>
/// </summary>
public static class AcquisitionText
{
    /// <summary>声のデータが もう在る回の説明（準備の窓）。</summary>
    public const string ModelsReused = "声のデータは、今ある物をそのまま使います（ダウンロードしません）。";

    /// <summary>同・記録。</summary>
    public const string ModelsReusedLog = "声のデータは、今ある物を使います（ダウンロードなし）。";

    /// <summary>声のデータを実際に落とした回の記録。</summary>
    public const string ModelsFetchedLog = "声のデータをダウンロードしました。";

    /// <summary>
    /// 落としたのか、もう在ったのかを確かめられなかった回の記録（一覧が読めないなど）＝推測で言わない。
    /// </summary>
    public const string ModelsReadyLog = "声のデータの用意ができました。";

    /// <summary>落とす物が 1 つも無い回。</summary>
    public const string NothingToFetch = "ダウンロードする物はありません。今ある物をそのまま使います。";

    /// <summary>部品の原檔がもう手元に在る回の 1 行（前に途中でやめた回など）。</summary>
    public const string RuntimeAlreadyFetched = "必要な部品は、ダウンロード済みの物を使います。";

    /// <summary>始めてから、落とす物が在るかを見ている間の 1 行。</summary>
    public const string Checking = "必要な物を確かめています。";

    /// <summary>落としている部品の名（板の名が判らない回は、板の種類で言う）。</summary>
    public static string Parts(string? variant, string? board)
    {
        if (Kit(variant) is not { } kit)
        {
            return ShortParts(variant);
        }

        return string.IsNullOrWhiteSpace(board)
            ? kit + (kit == "ROCm" ? "（Radeon を動かすための部品）" : "（GeForce RTX を動かすための部品）")
            : "「" + board.Trim() + "」用の " + kit + "（この GPU を動かすための部品）";
    }

    /// <summary>同・短い名（落とし終えた記録）。</summary>
    public static string ShortParts(string? variant) =>
        Kit(variant) is { } kit ? kit + " の部品"
        : RuntimeVariants.IsCpuFast(variant) ? "「CPU（高速）」用の部品"
        : "CPU 用の部品";

    /// <summary>落としている間の、準備の窓の題。</summary>
    public static string DownloadTitle(string? variant) =>
        (Kit(variant) ?? "部品") + (Kit(variant) is null ? "を" : " を") + "ダウンロードしています";

    /// <summary>落としている間の 1 行（準備の窓）。</summary>
    public static string Downloading(string? variant, string? board) => Parts(variant, board) + "をダウンロードしています。";

    /// <summary>
    /// 制御の口の <c>preparation.label</c>。本体は 40 字を越えると途中で切る＝板の名を短くし、括弧の説明は落とす
    /// （全名と説明は <c>download.label</c> の方に付く）。それでも越える回は、板の名なしで言う。
    /// </summary>
    public static string StageLabel(string? variant, string? board)
    {
        var text = (Kit(variant) is { } kit && !string.IsNullOrWhiteSpace(board)
            ? "「" + ShortBoard(board) + "」用の " + kit + " を"
            : Parts(variant, board) + "を") + "ダウンロードしています";
        return text.Length <= StageLabelLimit ? text : DownloadTitle(variant);
    }

    /// <summary><c>preparation.label</c> の長さの上限（<c>docs/design/preparation-status.md</c> §2-2）。</summary>
    public const int StageLabelLimit = 40;

    /// <summary>Microsoft の部品を落としている間の題と、制御の口の字。</summary>
    public const string WindowsPartsTitle = "Microsoft の部品をダウンロードしています";

    /// <summary>板の名を短くする＝会社の名・商標の印・「Graphics」を落とす（<c>Radeon 8060S</c>・<c>GeForce RTX 3090</c>）。</summary>
    public static string ShortBoard(string board)
    {
        ArgumentNullException.ThrowIfNull(board);
        var name = board.Replace("(TM)", string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace("(R)", string.Empty, StringComparison.OrdinalIgnoreCase).Trim();
        foreach (var maker in new[] { "NVIDIA ", "AMD " })
        {
            if (name.StartsWith(maker, StringComparison.OrdinalIgnoreCase))
            {
                name = name[maker.Length..].Trim();
            }
        }

        const string Graphics = " Graphics";
        return name.EndsWith(Graphics, StringComparison.OrdinalIgnoreCase) ? name[..^Graphics.Length].Trim() : name;
    }

    /// <summary>落とし始めた記録。</summary>
    public static string StartedLog(string? variant, string? board) => Parts(variant, board) + "をダウンロードします。";

    /// <summary>落とし終えた記録（<paramref name="files"/>＝実際に落とした数）。</summary>
    public static string FetchedLog(string? variant, int files) =>
        ShortParts(variant) + "をダウンロードしました（" + files.ToString("N0", CultureInfo.InvariantCulture) + " 個）。";

    /// <summary>量の字（十進の GB・1 桁）。ごく小さい量は MB で言う。</summary>
    public static string Size(long bytes) => bytes >= 95_000_000
        ? "約 " + (bytes / 1e9).ToString("0.0", CultureInfo.InvariantCulture) + " GB"
        : "約 " + Math.Max(1, Math.Ceiling(bytes / 1e6)).ToString("0", CultureInfo.InvariantCulture) + " MB";

    /// <summary>この回に落とす量。丸ごとの回は、お知らせの一覧と同じ字（<see cref="FirstRunViewModel.DownloadSizeFor"/>）。</summary>
    public static string SizeFor(string? variant, AcquisitionNeed? need) =>
        need is null or { Everything: true } ? FirstRunViewModel.DownloadSizeFor(variant) : Size(need.Bytes);

    /// <summary>掛かる時間の字（量で決める＝2.5 GB までは数分）。</summary>
    public static string DurationFor(string? variant, AcquisitionNeed? need) =>
        (need is null or { Everything: true } ? RuntimeVariants.IsCpuFast(variant) : need.Bytes <= 2_500_000_000)
            ? "数分" : "10 分ほど";

    /// <summary>
    /// 押す前の「これからすること」＝何を・どれだけ落とすか（<paramref name="need"/> が null＝調べられなかった回は、丸ごとの字）。
    /// </summary>
    public static string Plan(string? variant, string? board = null, AcquisitionNeed? need = null) =>
        need is { FetchesRuntime: false, Models: false } ? NothingToFetch : "これから、" + Fetching(variant, board, need);

    /// <summary>
    /// 「使う GPU」で、まだ準備の済んでいない行を選んでいる間の註＝押した後の準備の窓と同じ名・同じ量で言う。
    /// 調べられなかった回は、名も量も言い切らない。
    /// </summary>
    public static string PickerNote(string? variant, string? board, AcquisitionNeed? need) =>
        need is null ? "必要な物をダウンロードします。"
        : need is { FetchesRuntime: false, Models: false } ? NothingToFetch
        : Fetching(variant, board, need);

    private static string Fetching(string? variant, string? board, AcquisitionNeed? need)
    {
        var runtime = need?.FetchesRuntime ?? true;
        var models = need?.Models ?? true;
        var what = runtime && models ? Parts(variant, board) + "と声のデータ、合わせて"
            : runtime ? Parts(variant, board) + "、"
            : "声のデータ、";
        return what + SizeFor(variant, need) + " をダウンロードします。"
            + DurationFor(variant, need) + "かかります（回線の速さによります）。"
            + (models ? null : "\n" + ModelsReused);
    }

    /// <summary>
    /// その動かし方で使う板の名（決められなければ null）。<b>設定に残っている名をそのまま信じない</b>＝動かし方だけを
    /// 替えた回は、前の板の名が残っている。Windows の一覧から、その動かし方の板を探して突き合わせる。
    /// </summary>
    /// <param name="variant">動かし方。</param>
    /// <param name="adapters">Windows の板の一覧（読めなければ null か空）。</param>
    /// <param name="preferred">名の候補（先の物ほど強い）。</param>
    public static string? BoardFor(
        string? variant, IReadOnlyList<GpuAdapterInfo>? adapters, params string?[] preferred)
    {
        ArgumentNullException.ThrowIfNull(preferred);
        if (Kit(variant) is not { } kit)
        {
            return null;
        }

        var names = preferred.Where(static n => !string.IsNullOrWhiteSpace(n)).Select(static n => n!.Trim()).ToArray();
        if (adapters is not { Count: > 0 })
        {
            return names.FirstOrDefault(n => kit == "ROCm" ? GpuVendors.IsAmd(n) : GpuVendors.IsNvidia(n));
        }

        var boards = adapters
            .Where(a => kit == "ROCm"
                ? a.VendorId == RadeonGenerations.VendorAmd
                  && string.Equals(
                      RadeonGenerations.ForDevice(a.DeviceId)?.Variant, variant!.Trim(), StringComparison.OrdinalIgnoreCase)
                : GpuVendors.IsNvidia(a.Name))
            .Select(static a => a.Name.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        return names.Select(n => boards.FirstOrDefault(b => string.Equals(b, n, StringComparison.OrdinalIgnoreCase)))
                   .FirstOrDefault(static b => b is not null)
               ?? (boards.Length == 1 ? boards[0] : null);
    }

    private static string? Kit(string? variant) =>
        RuntimeVariants.IsRocm(variant ?? string.Empty) ? "ROCm"
        : RuntimeVariants.IsCuda(variant ?? string.Empty) ? "CUDA"
        : null;
}
