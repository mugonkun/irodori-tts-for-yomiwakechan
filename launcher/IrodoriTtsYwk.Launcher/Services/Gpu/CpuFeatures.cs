using System.Runtime.Intrinsics.X86;

namespace IrodoriTtsYwk.Launcher.Services.Gpu;

/// <summary>
/// この機体の CPU が持つ命令。CPU（高速）の読み上げ器（irodori-cpu）は AVX2 を下限に組んであるので、
/// 無い機体には選ばせない（<see cref="Contracts.AppPaths.CanOfferCpuFast"/>）。判定を使う純関数は値を引数で受ける＝試験はこの機体の CPU に依らない。
/// </summary>
public static class CpuFeatures
{
    /// <summary>AVX2 が使えるか（OS が対応していない回も偽）。</summary>
    public static bool HasAvx2 { get; } = Avx2.IsSupported;
}
