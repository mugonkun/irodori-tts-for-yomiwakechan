using System;
using System.Collections.Generic;
using System.Globalization;

namespace IrodoriTtsYwk.Launcher.Contracts;

/// <summary>一覧の 1 行（保存する値と、画面に出す字）。</summary>
/// <param name="Value">設定に保存する値。</param>
/// <param name="Label">画面に出す字。</param>
public sealed record CpuFastChoice<T>(T Value, string Label)
{
    /// <summary>読み上げ機（UI Automation）が項目の名に採るのはこの字である。</summary>
    public override string ToString() => Label;
}

/// <summary>
/// CPU（高速）だけの設定の値域（<b>純関数</b>・<c>docs/design/cpu-fast.md</c> §3）。
/// </summary>
public static class CpuFastOptions
{
    /// <summary>復号器＝いちばん軽い物。</summary>
    public const string DecoderFast = "w384-48k";

    /// <summary>復号器＝既定（聴いてから見直す）。</summary>
    public const string DecoderStandard = "w768-48k";

    /// <summary>復号器＝元のモデルの物。</summary>
    public const string DecoderOriginal = "original";

    /// <summary>復号器の既定。</summary>
    public const string DefaultDecoder = DecoderStandard;

    /// <summary>スレッド数の上限（手で書いた値の砦）。</summary>
    public const int MaxThreads = 256;

    private static readonly int[] ThreadSteps = [2, 4, 6, 8, 12, 16];

    /// <summary>知らない綴り・空は既定へ。</summary>
    public static string NormalizeDecoder(string? decoder) => decoder?.Trim().ToLowerInvariant() switch
    {
        DecoderFast => DecoderFast,
        DecoderOriginal => DecoderOriginal,
        _ => DefaultDecoder,
    };

    /// <summary>範囲の外は 0（＝自動）へ。</summary>
    public static int NormalizeThreads(int threads) => threads is < 0 or > MaxThreads ? 0 : threads;

    /// <summary>
    /// スレッド数の一覧＝自動・2・4・6・8・12・16 のうち、この機体に在る分まで。
    /// 手で書いた値（一覧に無い数）が入っていれば、それも出す（画面の欄が空にならないように）。
    /// </summary>
    public static IReadOnlyList<CpuFastChoice<int>> ThreadChoices(int logicalProcessors, int current = 0)
    {
        var values = new SortedSet<int> { 0 };
        foreach (var step in ThreadSteps)
        {
            if (step <= logicalProcessors)
            {
                values.Add(step);
            }
        }

        values.Add(NormalizeThreads(current));

        var rows = new List<CpuFastChoice<int>>(values.Count);
        foreach (var value in values)
        {
            rows.Add(new CpuFastChoice<int>(
                value,
                value == 0
                    ? ViewModels.UiStrings.SettingsCpuFastThreadsAuto
                    : value.ToString(CultureInfo.InvariantCulture)));
        }

        return rows;
    }

    /// <summary>音質の 3 択（はやさ優先／標準／音質優先）。</summary>
    public static IReadOnlyList<CpuFastChoice<string>> DecoderChoices { get; } =
    [
        new(DecoderFast, ViewModels.UiStrings.SettingsCpuFastQualityFast),
        new(DecoderStandard, ViewModels.UiStrings.SettingsCpuFastQualityStandard),
        new(DecoderOriginal, ViewModels.UiStrings.SettingsCpuFastQualityBest),
    ];
}
