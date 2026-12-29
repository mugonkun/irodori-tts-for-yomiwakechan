using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace IrodoriTtsYwk.Launcher.Services.Control;

/// <summary>
/// 〔結果の知らせ方〕でコピーする<b>短いまとめ</b>（<b>純関数</b>）。
/// <para>
/// 送り先は X（司令官の裁定 2026-12-24＝「Xのアカウトへ。」）。1 つの投稿に収まる長さにする＝
/// 板の名前・世代・ドライバ・結果（と理由の符丁）・暖機の 1 射ごとの秒数・GPU メモリ。
/// 長い記録は〔報告用のログを保存〕のファイルに任せる。<b>パスは 1 つも入れない</b>。
/// </para>
/// </summary>
public static partial class GpuReport
{
    [GeneratedRegex(@"warmup shot (\d+)/(\d+) .*\bms=(\d+)", RegexOptions.CultureInvariant)]
    private static partial Regex WarmupShot();

    public static string Short(
        string version, GpuEntry? entry, string? variant, ControlSnapshot? snapshot, IReadOnlyList<string> logLines)
    {
        ArgumentNullException.ThrowIfNull(logLines);
        var text = new StringBuilder();
        text.Append("irodori-TTS ").Append(version).Append(" 結果\n");
        text.Append("GPU: ").Append(entry?.Name ?? (Contracts.RuntimeVariants.IsCpu(variant) ? "（使いません）" : "（不明）"));
        var arch = entry?.Arch?.Split(':')[0];
        if (!string.IsNullOrWhiteSpace(arch))
        {
            text.Append('（').Append(arch).Append('）');
        }

        text.Append('\n');
        text.Append("ドライバ: ").Append(entry?.DriverVersion ?? "-").Append('\n');
        text.Append("動かし方: ").Append(variant ?? "-").Append('\n');

        if (snapshot is not null)
        {
            text.Append("結果: ").Append(snapshot.State);
            if (snapshot.ReasonCode is not null)
            {
                text.Append('（').Append(snapshot.ReasonCode).Append('）');
            }

            text.Append('\n');
        }

        var shots = WarmupSeconds(logLines);
        if (shots.Count > 0)
        {
            text.Append("暖機: ")
                .Append(string.Join("/", shots.Select(static s => s.ToString("0.0", CultureInfo.InvariantCulture))))
                .Append(" 秒\n");
        }

        if (snapshot?.Memory.Dedicated is long bytes && bytes > 0)
        {
            text.Append("GPU メモリ: ")
                .Append((bytes / (double)(1L << 30)).ToString("0.0", CultureInfo.InvariantCulture))
                .Append(" GB\n");
        }

        text.Append("読み上げ: （声が出たか・短い文で何秒か）");
        return text.ToString();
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
