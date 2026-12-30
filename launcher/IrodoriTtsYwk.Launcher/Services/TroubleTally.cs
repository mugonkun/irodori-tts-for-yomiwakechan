using System;

namespace IrodoriTtsYwk.Launcher.Services;

/// <summary>
/// 不具合の数を、<b>数えた回の動かし方（速い／安全の別と板を含む）と組で</b>持つ（司令官の指示 2026-12-30）。
/// 設定は走っている間にも替わるので、報告が「今の設定」で名乗ると、速い方で起きた事が安全な方の物になる。
/// </summary>
public sealed class TroubleTally
{
    /// <summary>数えている（最後に数えた）動かし方。<b>null＝まだ 1 度も起こしていない</b>。</summary>
    public string? Variant { get; private set; }

    /// <summary>その回が速い動かし方か（null＝その区別の無い動かし方）。</summary>
    public bool? FastPath { get; private set; }

    /// <summary>その回の板の名前。</summary>
    public string? GpuName { get; private set; }

    /// <summary>
    /// 読み上げの失敗の数＝5xx の応答と、使えている間に読み上げ側が落ちた回。
    /// 同じ動かし方で起こし直しても 0 に戻さない（<see cref="DisplayDriverWatch"/> と同じ扱い）。
    /// </summary>
    public int Failures { get; private set; }

    /// <summary>組の名（<see cref="DisplayDriverWatch.Begin"/> の鍵）。</summary>
    public string Key => Variant + "/" + FastPath + "/" + GpuName;

    public void Begin(string variant, bool? fastPath, string? gpuName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(variant);
        var before = Key;
        (Variant, FastPath, GpuName) = (variant, fastPath, gpuName);
        if (!string.Equals(before, Key, StringComparison.Ordinal))
        {
            Failures = 0;
        }
    }

    public void AddFailure() => Failures++;
}
