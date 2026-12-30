using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using IrodoriTtsYwk.Launcher.Contracts;
using IrodoriTtsYwk.Launcher.Services.Gpu;

namespace IrodoriTtsYwk.Launcher.Services.Control;

/// <summary>
/// 1 つの実行系（変種）で torch／nvidia-smi が見た GPU の組。
/// </summary>
/// <param name="Variant">取得台帳の変種名（<c>cu130</c>・<c>cu126</c>・<c>rocm-gfx1151</c>）。</param>
/// <param name="Gpus">その実行系から見えた GPU。</param>
/// <param name="Probed">列挙が答えたか（偽＝落ちた・期限切れ＝「見えなかった」と「居ない」を分ける）。</param>
public sealed record ProbedRuntime(string Variant, IReadOnlyList<GpuInfo> Gpus, bool Probed);

/// <summary>
/// GPU の一覧を組む（契約 ⑽ 10-3・<b>純関数</b>）。
/// <para>
/// 材料は 2 つ＝⑴ 実行系ごとの列挙（<b>使える GPU</b>＝UUID が取れる）⑵ OS のアダプタ一覧
/// （<b>使えない GPU も含めて全部</b>）。⑴ に居る板は使える・⑵ にしか居ない板は理由つきで使えない。
/// </para>
/// </summary>
public static class GpuCatalog
{
    public const uint VendorNvidia = 0x10DE;
    public const uint VendorAmd = 0x1002;
    public const uint VendorAmdAlt = 0x1022;
    public const uint VendorIntel = 0x8086;

    /// <summary>これ未満の専用メモリの板は載らない（bf16 の常駐が 3.1〜3.2 GiB＝<c>docs/acceptance.md</c>）。</summary>
    public const long MinimumVramBytes = 3_500L * 1024 * 1024;

    /// <summary>配布版が実機で確かめた Radeon の世代（<see cref="RadeonGenerations"/> の表のとおり）。</summary>
    public static readonly string[] VerifiedRocmArchs =
        RadeonGenerations.All.Where(static g => g.Verified).Select(static g => g.Arch).ToArray();

    /// <summary>
    /// その板を「実機で確かめた」と言ってよいか（<b>純関数</b>）。
    /// <para>
    /// 確かめた世代（gfx1151）でも、実機で動かしたのは <b>Radeon 8060S</b> だけである。同じ世代の 8050S は
    /// 同じ部品で動く見込みが高いが、報告が無い（司令官の裁定 2026-12-24＝「対応の見込みが高いが報告無し」）。
    /// ＝使える板として出すが、「確かめた」とは言わない（試作の札は付けない）。
    /// gfx1102 も同じ＝動かしたのは <b>無印の RX 7600</b> だけ（2026-12-30）で、7600 XT などは未確認と書く。
    /// </para>
    /// </summary>
    public static bool IsVerifiedBoard(string? arch, string? name)
    {
        var head = arch?.Split(':')[0].Trim();
        if (head is null || !VerifiedRocmArchs.Contains(head, StringComparer.OrdinalIgnoreCase))
        {
            return false;
        }

        return name is not null
               && (head.Equals("gfx1102", StringComparison.OrdinalIgnoreCase)
                   ? IsPlainRx7600(name)
                   : name.Contains("8060S", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>無印の RX 7600 か（<b>純関数</b>）＝7600 XT・7600S・7600M・7600M XT・PRO W7600 は偽。</summary>
    public static bool IsPlainRx7600(string? name) =>
        name is not null
        && System.Text.RegularExpressions.Regex.IsMatch(
            name, @"\bRX\s*7600\b(?!\s*(?:XT|M|S)\b)",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase
            | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>統合メモリの世代（内蔵 GPU）＝「VRAM」は共有の割り当て分であって板の VRAM ではない。</summary>
    public static readonly string[] SharedMemoryArchs =
        ["gfx1033", "gfx1035", "gfx1036", "gfx1037", "gfx1103", "gfx1150", "gfx1151", "gfx1152", "gfx1153"];

    public static string VendorName(uint vendorId) => vendorId switch
    {
        VendorNvidia => "nvidia",
        VendorAmd or VendorAmdAlt => "amd",
        VendorIntel => "intel",
        _ => "other",
    };

    /// <summary>使える GPU の id（UUID から。<b>不透明な文字列として渡す</b>）。</summary>
    public static string IdForUuid(string uuid) => "gpu-" + GpuResolver.NormalizeUuid(uuid);

    /// <summary>
    /// 使えない GPU の id（OS の素性から）。同じ型の板が複数在るときは <paramref name="ordinal"/> で分ける。
    /// LUID は再起動で変わるので使わない。
    /// </summary>
    public static string IdForAdapter(GpuAdapterInfo adapter, int ordinal)
    {
        ArgumentNullException.ThrowIfNull(adapter);
        return string.Format(
            CultureInfo.InvariantCulture,
            "adapter-{0:x4}{1:x4}{2:x8}{3:x2}-{4}",
            adapter.VendorId, adapter.DeviceId, adapter.SubSysId, adapter.Revision, ordinal);
    }

    public static string RuntimeOf(string variant) =>
        RuntimeVariants.IsRocm(variant) ? "rocm" : "cuda";

    /// <summary>
    /// 一覧を組む。<paramref name="selectedUuid"/>／<paramref name="currentId"/> は
    /// <c>GET /ywk/control</c> の写し（正はあちら）。
    /// </summary>
    public static IReadOnlyList<GpuEntry> Build(
        IReadOnlyList<ProbedRuntime> runtimes,
        IReadOnlyList<GpuAdapterInfo> adapters,
        string? selectedUuid,
        string? currentId,
        (uint VendorId, uint DeviceId)? primaryDisplay = null)
    {
        ArgumentNullException.ThrowIfNull(runtimes);
        ArgumentNullException.ThrowIfNull(adapters);

        bool OnPrimary(GpuAdapterInfo? adapter) =>
            adapter is not null && primaryDisplay is { } primary
            && adapter.VendorId != 0
            && adapter.VendorId == primary.VendorId && adapter.DeviceId == primary.DeviceId;

        var entries = new List<GpuEntry>();
        var unclaimed = adapters.ToList();
        var claimed = new List<GpuAdapterInfo>();

        foreach (var runtime in runtimes)
        {
            if (RuntimeVariants.IsCpu(runtime.Variant))
            {
                continue; // CPU は一覧に出さない（ここは GPU の一覧＝契約 ⑽。CPU（高速）も出さない）
            }

            foreach (var gpu in runtime.Gpus)
            {
                // **Radeon 用の一式は世代ごと**＝別の世代の一式から見えた板は、その一式では動かない。
                // 板の世代（gcnArchName）と、一式の世代が合う回だけ採る。
                if (RuntimeVariants.IsRocm(runtime.Variant)
                    && RadeonGenerations.ForVariant(runtime.Variant) is { } own
                    && RadeonGenerations.ForArch(gpu.GcnArch) is { } seen
                    && !string.Equals(own.Arch, seen.Arch, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var id = IdForUuid(gpu.Uuid);
                if (entries.Any(e => e.Id == id))
                {
                    continue; // cu130 と cu126 の両方から見えた同じ板
                }

                var adapter = Claim(unclaimed, gpu.Name);
                if (adapter is not null)
                {
                    claimed.Add(adapter);
                }
                var arch = string.IsNullOrWhiteSpace(gpu.GcnArch) ? null : gpu.GcnArch!.Split(':')[0].Trim();
                var isRocm = RuntimeVariants.IsRocm(runtime.Variant);
                var shared = arch is not null && SharedMemoryArchs.Contains(arch, StringComparer.OrdinalIgnoreCase);
                long? vram = adapter is { DedicatedVideoMemoryBytes: > 0 }
                    ? adapter.DedicatedVideoMemoryBytes
                    : gpu.TotalMemoryBytes > 0 ? gpu.TotalMemoryBytes : null;

                var tooSmall = !shared && vram is long bytes && bytes < MinimumVramBytes;
                var verified = !isRocm || IsVerifiedBoard(arch, gpu.Name);

                entries.Add(new GpuEntry(
                    id,
                    gpu.Name,
                    adapter is not null ? VendorName(adapter.VendorId) : isRocm ? "amd" : "nvidia",
                    RuntimeOf(runtime.Variant),
                    vram,
                    shared,
                    Usable: !tooSmall,
                    Verified: verified,
                    Reason: tooSmall ? "GPU のメモリが足りません（4 GB 以上が要ります）。" : null,
                    ReasonCode: tooSmall ? ControlContract.GpuVramTooSmall : null,
                    Current: false,
                    Selected: false,
                    gpu.DriverVersion,
                    arch)
                {
                    Uuid = gpu.Uuid,
                    Variant = runtime.Variant,
                    PciBusId = gpu.PciBusId,
                    OnPrimaryDisplay = OnPrimary(adapter),
                });
            }
        }

        // **使える板の「写し」を落とす**（実機で見つけた・2026-12-24）。Windows は、遠隔操作などの
        // 仮想ディスプレイ（MS Idd Device）を、絵を描いている GPU と**同じ名前・同じ PCI の素性**の
        // アダプタとしてもう 1 枚ずつ並べる（この機体では 8060S が 4 枚に見えた）。使える板と素性が
        // 同じ残りは、同じ板の写しである（同じ型の板が本当に 2 枚在れば、実行系からも 2 枚見える）。
        unclaimed.RemoveAll(a => claimed.Any(c => SameDevice(c, a)));

        // OS にしか見えない板＝使えない。理由は「どの実行系が在って、そこから見えたか」で決まる。
        var ordinals = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var adapter in unclaimed)
        {
            var key = IdForAdapter(adapter, 0);
            ordinals.TryGetValue(key, out var ordinal);
            ordinals[key] = ordinal + 1;

            var vendor = VendorName(adapter.VendorId);
            var (code, reason) = WhyUnusable(vendor, runtimes);

            // **Radeon は世代ごとに一式が違う**＝PCI のデバイス番号の表（<see cref="RadeonGenerations"/>）で
            // 世代を決める。表に無い Radeon は「まだ用意が在りません」（当て推量で 1.4 GiB を落とさせない）。
            // 表に在る世代は、その世代の一式が入っているか・そこから見えたかで理由が決まる。
            RadeonGeneration? generation = null;
            if (vendor == "amd")
            {
                generation = adapter.VendorId == RadeonGenerations.VendorAmd
                    ? RadeonGenerations.ForDevice(adapter.DeviceId)
                    : null;
                if (generation is null && adapter.VendorId != 0)
                {
                    code = ControlContract.GpuUnsupportedGeneration;
                    reason = "この Radeon は、まだ用意が在りません。";
                }
                else if (generation is not null)
                {
                    var own = runtimes.FirstOrDefault(
                        r => string.Equals(r.Variant, generation.Variant, StringComparison.OrdinalIgnoreCase));
                    (code, reason) = own switch
                    {
                        null => (ControlContract.GpuRuntimeNotInstalled, "Radeon を動かす部品が、まだ入っていません。"),
                        { Probed: false } => (ControlContract.GpuProbeFailed, "GPU を調べられませんでした。"),
                        _ => (ControlContract.GpuUnsupportedGeneration,
                            "この GPU を、動かすための一式から見つけられませんでした。"),
                    };
                }
            }

            entries.Add(new GpuEntry(
                IdForAdapter(adapter, ordinal),
                adapter.Name,
                vendor,
                Runtime: null,
                adapter.DedicatedVideoMemoryBytes > 0 ? adapter.DedicatedVideoMemoryBytes : null,
                SharedMemory: generation is not null
                              && SharedMemoryArchs.Contains(generation.Arch, StringComparer.OrdinalIgnoreCase),
                Usable: false,
                // 取得すれば使える板の「確かめた世代か」＝Radeon は表のとおり・RTX は確かめてある。
                Verified: generation is null
                    ? vendor == "nvidia"
                    : generation.Verified && IsVerifiedBoard(generation.Arch, adapter.Name),
                reason,
                code,
                Current: false,
                Selected: false,
                DriverVersion: null,
                Arch: generation?.Arch)
            {
                Variant = generation?.Variant,
                OnPrimaryDisplay = OnPrimary(adapter),
            });
        }

        var selectedId = string.IsNullOrWhiteSpace(selectedUuid) ? null : IdForUuid(selectedUuid);
        return entries
            .Select(e => e with { Current = e.Id == currentId, Selected = e.Id == selectedId })
            .OrderBy(static e => e.Usable ? 0 : 1)
            .ThenBy(static e => BusKey(e.PciBusId))
            .ThenBy(static e => e.Name, StringComparer.Ordinal)
            .ThenBy(static e => e.Id, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>これ以上の VRAM の板を「はじめの選び」の候補にする（司令官の裁定＝6GB 以上）。</summary>
    /// <remarks>「6 GB」の板は、Windows の数え方で 6 GiB にわずかに届かないことがある＝5.5 GiB を境にする。</remarks>
    public const long DefaultChoiceMinimumBytes = 5_632L * 1024 * 1024;

    /// <summary>
    /// <b>はじめに選んでおく GPU</b>（<b>純関数</b>・司令官の裁定 2026-12-24 夜）。
    /// <para>
    /// 司令官の言葉（逐語）＝「VRAMが6GB以上のもので、もっともVRAMが少ないもの。／同一条件ならば
    /// メインモニタと繋げられてないもの。／それでも同一条件が残るなら、どちらでもよい。」
    /// メーカーや実行系（CUDA／ROCm）では選ばない。
    /// </para>
    /// <para>
    /// 候補＝使える板と、部品を取得すれば使える板（はじめの準備の時点では、部品はまだ 1 つも無い）。
    /// 統合メモリの板は、割り当ての数字をそのまま VRAM として数える（決まりに但し書きは無い）。
    /// 6GB 以上の候補が 1 枚も無い回は、候補の中で VRAM がいちばん多い物。
    /// 3 つ目（どちらでもよい）は、回ごとに揺れないよう<b>一覧の並びの先</b>の物にする。
    /// </para>
    /// </summary>
    public static GpuEntry? DefaultChoice(IReadOnlyList<GpuEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var candidates = entries
            .Where(static e => e.Usable || e.ReasonCode == ControlContract.GpuRuntimeNotInstalled)
            .ToList();
        if (candidates.Count == 0)
        {
            return null;
        }

        var roomy = candidates.Where(static e => e.VramTotal is long bytes && bytes >= DefaultChoiceMinimumBytes).ToList();
        if (roomy.Count == 0)
        {
            // 決まりの外＝6GB 以上が 1 枚も無い。いちばん多い物（同じなら一覧の先）。
            return candidates.OrderByDescending(static e => e.VramTotal ?? 0).First();
        }

        var least = roomy.Min(static e => e.VramTotal!.Value);
        var tied = roomy.Where(e => e.VramTotal == least).ToList();
        return tied.FirstOrDefault(static e => !e.OnPrimaryDisplay) ?? tied[0];
    }

    /// <summary>使えない理由（<b>純関数</b>）。</summary>
    public static (string Code, string Reason) WhyUnusable(string vendor, IReadOnlyList<ProbedRuntime> runtimes)
    {
        ArgumentNullException.ThrowIfNull(runtimes);

        if (vendor is not ("nvidia" or "amd"))
        {
            return (ControlContract.GpuUnsupportedVendor, "この GPU には対応していません（RTX か Radeon が要ります）。");
        }

        var matching = runtimes
            .Where(r => !RuntimeVariants.IsCpu(r.Variant)
                        && RuntimeVariants.IsRocm(r.Variant) == (vendor == "amd"))
            .ToList();

        if (matching.Count == 0)
        {
            return (ControlContract.GpuRuntimeNotInstalled,
                vendor == "amd"
                    ? "Radeon を動かす部品が、まだ入っていません。"
                    : "RTX を動かす部品が、まだ入っていません。");
        }

        if (matching.All(static r => !r.Probed))
        {
            return (ControlContract.GpuProbeFailed, "GPU を調べられませんでした。");
        }

        return (ControlContract.GpuUnsupportedGeneration,
            vendor == "amd"
                ? "この世代の Radeon には対応していません。"
                : "この GPU には対応していません（ドライバが古いか、対応していない世代です）。");
    }

    /// <summary>PCI の素性が同じか（素性を読めていない＝0 の回は、名前で見る）。</summary>
    private static bool SameDevice(GpuAdapterInfo left, GpuAdapterInfo right) =>
        left.VendorId == 0 && left.DeviceId == 0
            ? Normalize(left.Name) == Normalize(right.Name)
            : left.VendorId == right.VendorId && left.DeviceId == right.DeviceId
              && left.SubSysId == right.SubSysId && left.Revision == right.Revision;

    /// <summary>名前が同じ OS のアダプタを 1 枚取り出す（同じ型が 2 枚なら 1 枚ずつ）。</summary>
    private static GpuAdapterInfo? Claim(List<GpuAdapterInfo> unclaimed, string name)
    {
        var wanted = Normalize(name);
        var index = unclaimed.FindIndex(a => Normalize(a.Name) == wanted);
        if (index < 0)
        {
            return null;
        }

        var found = unclaimed[index];
        unclaimed.RemoveAt(index);
        return found;
    }

    private static string Normalize(string? name) =>
        string.Join(' ', (name ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .ToUpperInvariant();

    private static long BusKey(string? pciBusId) =>
        long.TryParse(pciBusId, NumberStyles.Integer, CultureInfo.InvariantCulture, out var bus)
            ? bus
            : long.MaxValue;
}
