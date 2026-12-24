using System;
using System.Collections.Generic;
using System.Linq;

namespace IrodoriTtsYwk.Launcher.Contracts;

/// <summary>Radeon の 1 世代＝動かすための一式（取得台帳）を 1 つ持つ単位。</summary>
/// <param name="Arch">AMD の世代の名（<c>gfx1151</c>）。torch の <c>gcnArchName</c> の頭と同じ。</param>
/// <param name="Variant">取得台帳の変種名（<c>rocm-gfx1151</c>）。</param>
/// <param name="Cards">この世代の板の呼び名（画面に出せる日本語）。</param>
/// <param name="Verified">配布版が実機で確かめた世代か。偽＝<b>試作</b>。</param>
/// <param name="DeviceIds">この世代の板の PCI のデバイス番号（ベンダ <c>0x1002</c>）。</param>
public sealed record RadeonGeneration(
    string Arch, string Variant, string Cards, bool Verified, IReadOnlyList<uint> DeviceIds);

/// <summary>
/// <b>どの Radeon を、どの一式で動かすかの表</b>（両対応版・司令官の裁定 2026-12-24）。
/// <para>
/// 司令官の言葉（逐語）＝「RX 7000／9000／試作として搭載。／もう手に入らないから、持ってる人に
/// 使ってもらうしかない。」＝RX 7000／9000 は<b>試作</b>として載せる。開発者の手元に実機が無く、
/// <b>1 度も動かしていない</b>。実機で確かめたのは Radeon 8060S（<c>gfx1151</c>）だけである。
/// </para>
/// <para>
/// <b>なぜ PCI のデバイス番号の表が要るか</b>＝動かすための一式を取得する前は、板の世代を torch に
/// 聞けない。Windows が教えてくれるのは PCI の素性だけなので、そこから世代を決める。
/// 表に無い番号の Radeon は「まだ用意が在りません」と出す（当て推量で 1.4 GiB を落とさせない）。
/// </para>
/// <para>
/// <b>出所</b>＝デバイス番号は公開の PCI ID の表（<c>https://pci-ids.ucw.cz/v2.2/pci.ids</c>・
/// Version 2026.12.24・ベンダ 1002）。世代の名は AMD の配布の対応表（TheRock <c>RELEASES.md</c>・
/// 写しは <c>research/lab/rights-v3/originals/therock-RELEASES-2026-09-14.md</c>）と、
/// torch 2.13.0+rocm10.0.0 の <c>Provides-Extra: device-gfx…</c>。同じ表が、世代ごとの台帳
/// （<c>ledger/runtime-rocm-gfx*.json</c> の <c>experimental</c>）にも書いてある。
/// </para>
/// </summary>
public static class RadeonGenerations
{
    /// <summary>AMD の PCI のベンダ番号。</summary>
    public const uint VendorAmd = 0x1002;

    public static readonly IReadOnlyList<RadeonGeneration> All =
    [
        // 実機で確かめた世代（Radeon 8060S＝Strix Halo）。
        new("gfx1151", RuntimeVariants.RocmGfx1151, "Radeon 8060S / 8050S（Ryzen AI Max）", Verified: true, [0x1586]),

        // ---- ここから試作（実機で未確認）----
        new("gfx1100", "rocm-gfx1100", "Radeon RX 7900 XTX / 7900 XT / 7900 GRE", Verified: false,
            [0x744C, 0x7448, 0x7449, 0x744A, 0x744B, 0x745E]),
        new("gfx1101", "rocm-gfx1101", "Radeon RX 7800 XT / 7700 XT", Verified: false,
            [0x747E, 0x7470, 0x7460, 0x7461]),
        new("gfx1102", "rocm-gfx1102", "Radeon RX 7600 / 7600 XT", Verified: false,
            [0x7480, 0x7483, 0x7487, 0x7489, 0x748B, 0x7499, 0x749F, 0x73F0]),
        new("gfx1200", "rocm-gfx1200", "Radeon RX 9060 XT / 9050", Verified: false, [0x7590]),
        new("gfx1201", "rocm-gfx1201", "Radeon RX 9070 XT / 9070 / 9070 GRE", Verified: false, [0x7550, 0x7551]),
    ];

    /// <summary>取得台帳の変種名の一覧（確かめた世代が先）。</summary>
    public static IReadOnlyList<string> Variants { get; } = All.Select(static g => g.Variant).ToArray();

    /// <summary>PCI のデバイス番号から世代を引く（表に無ければ null）。</summary>
    public static RadeonGeneration? ForDevice(uint deviceId) =>
        All.FirstOrDefault(g => g.DeviceIds.Contains(deviceId));

    /// <summary>世代の名（<c>gfx1151</c>・<c>gfx1151:xnack-</c> の形も可）から引く。</summary>
    public static RadeonGeneration? ForArch(string? arch)
    {
        if (string.IsNullOrWhiteSpace(arch))
        {
            return null;
        }

        var head = arch.Split(':')[0].Trim();
        return All.FirstOrDefault(g => string.Equals(g.Arch, head, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>取得台帳の変種名から引く。</summary>
    public static RadeonGeneration? ForVariant(string? variant) =>
        string.IsNullOrWhiteSpace(variant)
            ? null
            : All.FirstOrDefault(g => string.Equals(g.Variant, variant.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>その変種が試作か（Radeon 用で、実機で確かめていない世代）。</summary>
    public static bool IsExperimental(string? variant) => ForVariant(variant) is { Verified: false };
}
