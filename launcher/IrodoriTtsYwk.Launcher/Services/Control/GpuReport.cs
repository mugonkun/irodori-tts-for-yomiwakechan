using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace IrodoriTtsYwk.Launcher.Services.Control;

/// <summary>報告に載せる、窓の側が持っている事実。</summary>
/// <param name="FastPath">速い動かし方か（真＝速い・偽＝安全・<b>null＝その区別の無い動かし方</b>）。</param>
/// <param name="DisplayStops">画面のドライバが止まった記録（<b>null＝数えていない・読めていない</b>）。</param>
/// <param name="SynthesisFailures">読み上げの失敗の数（<b>null＝まだ 1 度も起こしていない</b>）。</param>
/// <param name="Counted">
/// 数が、いま報告する動かし方の物か。偽＝まだ起こしていないか、別の動かし方の回の物＝「不具合」の行ごと載せない。
/// </param>
/// <param name="Before">安全な動かし方の回に添える、速い動かし方で起きた事の覚え。</param>
/// <param name="Total">
/// 速い動かし方の回の覚え＝<b>この回に数えた分も入った合計</b>。在れば「不具合」の行はこの数で書く
/// （開き直しただけで 0 に戻って見えないように）。足し合わせない。
/// </param>
public sealed record GpuReportFacts(
    bool? FastPath, IReadOnlyList<DisplayDriverStop>? DisplayStops, int? SynthesisFailures,
    bool Counted = true, Contracts.RadeonFastTrouble? Before = null,
    Contracts.RadeonFastTrouble? Total = null);

/// <summary>
/// 〔結果の知らせ方〕でコピーする<b>短いまとめ</b>（<b>純関数</b>）。
/// <para>
/// 送り先は X（司令官の裁定 2026-12-24＝「Xのアカウトへ。」）。1 つの投稿に収まる長さにする＝
/// 板の名前・世代・ドライバ・結果（と理由の符丁）・暖機の 1 射ごとの秒数・GPU メモリ。
/// 長い記録は〔報告用のログを保存〕のファイルに任せる。<b>パスは 1 つも入れない</b>。
/// </para>
/// <para>
/// <b>不具合の数</b>（司令官の指示 2026-12-30＝速い動かし方で出た問題を、利用者の報告で回収できるように）。
/// 取れない数は項目ごと省く＝読めていない物を 0 と書かない。
/// </para>
/// </summary>
public static partial class GpuReport
{
    [GeneratedRegex(@"warmup shot (\d+)/(\d+) .*\bms=(\d+)", RegexOptions.CultureInvariant)]
    private static partial Regex WarmupShot();

    /// <summary>X の 1 つの投稿に入る重み（欧文 1・和文 2 の数え方で 280）。</summary>
    public const int PostLimit = 280;

    /// <summary>
    /// まとめを組む。<b>長くて 1 つの投稿に収まらない回だけ</b>、不具合の回収に要らない順に行を落とす＝
    /// GPU メモリ、それでも越えれば暖機の秒数（どちらも〔報告用のログを保存〕の記録には在る）。
    /// </summary>
    public static string Short(
        string version, GpuEntry? entry, string? variant, ControlSnapshot? snapshot, IReadOnlyList<string> logLines,
        GpuReportFacts? facts = null)
    {
        var text = Compose(version, entry, variant, snapshot, logLines, facts, memory: true, warmup: true);
        if (PostWeight(text) > PostLimit)
        {
            text = Compose(version, entry, variant, snapshot, logLines, facts, memory: false, warmup: true);
        }

        return PostWeight(text) > PostLimit
            ? Compose(version, entry, variant, snapshot, logLines, facts, memory: false, warmup: false)
            : text;
    }

    /// <summary>X の数え方の重み（<b>純関数</b>）＝欧文と一部の約物は 1・ほかは 2。</summary>
    public static int PostWeight(string text) => text.EnumerateRunes().Sum(static r =>
        r.Value <= 0x10FF || r.Value is >= 0x2000 and <= 0x200D or >= 0x2010 and <= 0x201F or >= 0x2032 and <= 0x2037
            ? 1 : 2);

    private static string Compose(
        string version, GpuEntry? entry, string? variant, ControlSnapshot? snapshot, IReadOnlyList<string> logLines,
        GpuReportFacts? facts, bool memory, bool warmup)
    {
        ArgumentNullException.ThrowIfNull(logLines);
        var text = new StringBuilder();
        text.Append("irodori-TTS ").Append(version).Append(" 結果\n");
        text.Append("GPU: ").Append(entry?.Name ?? (Contracts.RuntimeVariants.IsCpu(variant) ? "（使いません）" : "（不明）"));
        var arch = entry?.Arch?.Split(':')[0];

        // 世代は「動かし方」の行（rocm-gfx1102）と同じ事を言う回が多い＝その回は省いて、1 つの投稿に収める。
        if (!string.IsNullOrWhiteSpace(arch) && variant?.EndsWith(arch, StringComparison.OrdinalIgnoreCase) != true)
        {
            text.Append('（').Append(arch).Append('）');
        }

        text.Append('\n');
        text.Append("ドライバ: ").Append(entry?.DriverVersion ?? "-").Append('\n');
        text.Append("動かし方: ").Append(DescribeVariant(variant, facts)).Append('\n');

        if (snapshot is not null)
        {
            text.Append("結果: ").Append(snapshot.State);
            if (snapshot.ReasonCode is not null)
            {
                text.Append('（').Append(snapshot.ReasonCode).Append('）');
            }

            text.Append('\n');
        }

        if (DescribeTroubles(variant, snapshot, facts) is { } troubles)
        {
            text.Append(troubles).Append('\n');
        }

        if (DescribeBefore(facts) is { } before)
        {
            text.Append(before).Append('\n');
        }

        var shots = WarmupSeconds(logLines);
        if (warmup && shots.Count > 0)
        {
            text.Append("暖機: ")
                .Append(string.Join("/", shots.Select(static s => s.ToString("0.0", CultureInfo.InvariantCulture))))
                .Append(" 秒\n");
        }

        if (memory && snapshot?.Memory.Dedicated is long bytes && bytes > 0)
        {
            text.Append("GPU メモリ: ")
                .Append((bytes / (double)(1L << 30)).ToString("0.0", CultureInfo.InvariantCulture))
                .Append(" GB\n");
        }

        text.Append("読み上げ: （声が出たか・短い文で何秒か）");
        return text.ToString();
    }

    /// <summary>動かし方の綴り。速い動かし方の在る世代だけ、どちらで動いているかを添える。</summary>
    private static string DescribeVariant(string? variant, GpuReportFacts? facts) =>
        (variant ?? "-") + facts?.FastPath switch { true => "（速い）", false => "（安全）", _ => string.Empty };

    /// <summary>「不具合」の 1 行（GPU で動かす回だけ・1 つも取れなければ null）。</summary>
    private static string? DescribeTroubles(string? variant, ControlSnapshot? snapshot, GpuReportFacts? facts)
    {
        if (variant is null || !Contracts.RuntimeVariants.UsesGpu(variant) || facts is { Counted: false, Total: null })
        {
            return null;
        }

        var items = new List<string>(3);
        void Add(string name, int? count)
        {
            if (count is int value)
            {
                items.Add(name + " " + value.ToString(CultureInfo.InvariantCulture));
            }
        }

        // 覚えが 0 回でも、この回にまだ読めていなければ 0 と書かない。
        var total = facts?.Total;
        Add("画面の停止", total is { DisplayStops: > 0 } ? total.DisplayStops : facts?.DisplayStops?.Count);
        Add("失敗", total?.Failures ?? facts?.SynthesisFailures);
        Add("遅れ", IsReaderPresent(snapshot) ? snapshot!.GpuPressure.AffectedTotal : null);
        Add("起動できず", total is { StartFailures: > 0 } ? total.StartFailures : null);
        return items.Count == 0 ? null : "不具合: " + string.Join("・", items);
    }

    private static string LastAt(Contracts.RadeonFastTrouble trouble) =>
        "（最後 " + trouble.LastAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + "）";

    /// <summary>
    /// 読み上げ側がいま居るか＝居ない間（落ちた・休止・停止・切り替え中）の「遅れ」は 0 に戻っているだけなので載せない。
    /// </summary>
    private static bool IsReaderPresent(ControlSnapshot? snapshot) =>
        snapshot is { Server.Pid: not null }
        && snapshot.State is not (ControlContract.StateFailed or ControlContract.StateStopped
            or ControlContract.StateSleeping or ControlContract.StateSuspending or ControlContract.StateSwitching);

    /// <summary>安全な動かし方の回に添える「前（速い）」の 1 行（0 の項目は省く・両方 0 なら null）。</summary>
    private static string? DescribeBefore(GpuReportFacts? facts)
    {
        if (facts?.Before is not { } before)
        {
            return null;
        }

        var items = new List<string>(3);
        if (before.DisplayStops > 0)
        {
            items.Add("画面の停止 " + before.DisplayStops.ToString(CultureInfo.InvariantCulture));
        }

        if (before.Failures > 0)
        {
            items.Add("失敗 " + before.Failures.ToString(CultureInfo.InvariantCulture));
        }

        if (before.StartFailures > 0)
        {
            items.Add("起動できず " + before.StartFailures.ToString(CultureInfo.InvariantCulture));
        }

        return items.Count == 0 ? null : "前（速い）: " + string.Join("・", items);
    }

    /// <summary>
    /// 〔報告用のログを保存〕のファイルの頭に置く行（<b>純関数</b>）＝短いまとめと同じ事実に、画面のドライバが
    /// 止まった時刻とドライバの名を足す。
    /// </summary>
    public static IReadOnlyList<string> FileHeader(string? variant, ControlSnapshot? snapshot, GpuReportFacts? facts)
    {
        var lines = new List<string> { "動かし方: " + DescribeVariant(variant, facts) };
        if (DescribeTroubles(variant, snapshot, facts) is { } troubles)
        {
            lines.Add(troubles + (facts?.Total is { } total ? LastAt(total) : null));
        }

        if (DescribeBefore(facts) is { } before)
        {
            lines.Add(before + LastAt(facts!.Before!));
        }

        foreach (var stop in facts is { Counted: true } ? facts.DisplayStops ?? [] : [])
        {
            lines.Add("画面のドライバの停止: "
                + stop.At.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)
                + " " + (ControlStateTracker.Scrub(stop.Driver) ?? "-"));
        }

        return lines;
    }

    /// <summary>記録の中の、いちばん新しい暖機の 1 射ごとの秒数（1 射目から順に）。</summary>
    public static IReadOnlyList<double> WarmupSeconds(IReadOnlyList<string> logLines)
    {
        ArgumentNullException.ThrowIfNull(logLines);
        var shots = new List<double>();
        for (var i = logLines.Count - 1; i >= 0; i--)
        {
            var match = WarmupShot().Match(logLines[i] ?? string.Empty);
            if (!match.Success)
            {
                continue;
            }

            shots.Insert(0, int.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture) / 1000.0);
            if (match.Groups[1].Value == "1")
            {
                break;
            }
        }

        return shots;
    }
}
