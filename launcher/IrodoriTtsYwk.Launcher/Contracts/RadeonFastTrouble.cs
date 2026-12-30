using System;
using System.Text.Json.Serialization;

namespace IrodoriTtsYwk.Launcher.Contracts;

/// <summary>
/// <b>速い動かし方で起きた事の覚え</b>（<c>settings.json</c> の <c>radeonFastTrouble</c>・司令官の指示 2026-12-30）。
/// <para>
/// 黄色の知らせを見て「安全な動かし方」へ替えた人は、アプリを開き直してから報告する。数がメモリの中だけだと、
/// その時にはもう無い＝報告が「安全・0 回」になり、速い方で起きた事が届かない。だから檔に残し、
/// 安全な動かし方の回の報告に 1 行添え、速い動かし方の回の報告はこの合計で書く。<b>動かし方か板が替わったら捨てる</b>。
/// </para>
/// </summary>
/// <param name="Variant">数えた動かし方（取得台帳の綴り）。</param>
/// <param name="GpuName">その時の板の名前（判らなければ null）。</param>
/// <param name="DisplayStops">画面のドライバが止まった数（覚え始めてからの合計）。</param>
/// <param name="Failures">読み上げの失敗の数（同）。</param>
/// <param name="LastAt">最後に増えた時刻。</param>
/// <param name="StartFailures">起こしたのに、使える状態に届く前に落ちた数（同・欠けた檔では 0）。</param>
public sealed record RadeonFastTrouble(
    [property: JsonPropertyName("variant")] string? Variant,
    [property: JsonPropertyName("gpuName")] string? GpuName,
    [property: JsonPropertyName("displayStops")] int DisplayStops,
    [property: JsonPropertyName("failures")] int Failures,
    [property: JsonPropertyName("lastAt")] DateTimeOffset LastAt,
    [property: JsonPropertyName("startFailures")] int StartFailures = 0)
{
    /// <summary>同じ動かし方・同じ板の覚えか。</summary>
    public bool Matches(string? variant, string? gpuName) =>
        string.Equals(Variant, variant, StringComparison.OrdinalIgnoreCase)
        && string.Equals(GpuName ?? string.Empty, gpuName ?? string.Empty, StringComparison.Ordinal);
}
