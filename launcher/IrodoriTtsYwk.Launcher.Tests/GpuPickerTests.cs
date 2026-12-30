using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using IrodoriTtsYwk.Launcher.Contracts;
using IrodoriTtsYwk.Launcher.Services.Control;
using IrodoriTtsYwk.Launcher.Services.Gpu;
using IrodoriTtsYwk.Launcher.ViewModels;
using Xunit;

namespace IrodoriTtsYwk.Launcher.Tests;

/// <summary>
/// 主窓の「使う GPU」と、はじめに選んでおく GPU の決まり（両対応版・司令官の裁定 2026-12-24）。
/// </summary>
public sealed class GpuPickerTests
{
    private const long GiB = 1L << 30;

    private static GpuEntry Board(
        string name, long? vram, bool usable = true, string vendor = "nvidia", string? reasonCode = null,
        bool primary = false, bool shared = false, bool verified = true, bool current = false) =>
        new(
            "id-" + name, name, vendor, usable ? (vendor == "amd" ? "rocm" : "cuda") : null, vram, shared,
            usable, verified, reasonCode is null ? null : "理由", reasonCode, current, false, null, null)
        {
            OnPrimaryDisplay = primary,
        };

    // ---- はじめに選んでおく GPU ------------------------------------------------
    // 司令官の言葉（逐語）＝「VRAMが6GB以上のもので、もっともVRAMが少ないもの。／同一条件ならば
    // メインモニタと繋げられてないもの。／それでも同一条件が残るなら、どちらでもよい。」

    [Fact]
    public void VRAMが6GB以上でいちばん少ない板()
    {
        var pick = GpuCatalog.DefaultChoice(
        [
            Board("RTX 3090", 24 * GiB),
            Board("RTX 4060", 8 * GiB),
            Board("GTX 1650", 4 * GiB),
            Board("RTX 4070", 12 * GiB),
        ]);
        Assert.Equal("RTX 4060", pick!.Name);
    }

    [Fact]
    public void この機体ではRTX3090が選ばれる()
    {
        // 確かめた組み合わせ＝Radeon 8060S（内蔵・統合メモリ 63.8 GB）＋GeForce RTX 3090（OCuLink の外付け・23.8 GB）。
        var pick = GpuCatalog.DefaultChoice(
        [
            Board("AMD Radeon(TM) 8060S Graphics", 68_535_660_544, vendor: "amd", shared: true, primary: true),
            Board("NVIDIA GeForce RTX 3090", 25_589_252_096),
        ]);
        Assert.Equal("NVIDIA GeForce RTX 3090", pick!.Name);
    }

    [Fact]
    public void 同じVRAMならメインモニタに繋がっていない板()
    {
        var pick = GpuCatalog.DefaultChoice(
        [
            Board("A", 12 * GiB, primary: true),
            Board("B", 12 * GiB, primary: false),
        ]);
        Assert.Equal("B", pick!.Name);
    }

    [Fact]
    public void それでも同じなら一覧の先の板で回ごとに揺れない()
    {
        GpuEntry[] both = [Board("A", 12 * GiB), Board("B", 12 * GiB)];
        Assert.Equal("A", GpuCatalog.DefaultChoice(both)!.Name);
        Assert.Equal("A", GpuCatalog.DefaultChoice(both)!.Name);

        GpuEntry[] bothPrimary = [Board("A", 12 * GiB, primary: true), Board("B", 12 * GiB, primary: true)];
        Assert.Equal("A", GpuCatalog.DefaultChoice(bothPrimary)!.Name);
    }

    [Fact]
    public void 六GBと名乗る板は候補に入る()
    {
        // 「6 GB」の板は、Windows の数え方で 6 GiB にわずかに届かないことがある。
        var pick = GpuCatalog.DefaultChoice([Board("RTX 2060", 6_000_000_000), Board("RTX 3090", 24 * GiB)]);
        Assert.Equal("RTX 2060", pick!.Name);
    }

    [Fact]
    public void 六GB以上が1枚も無ければいちばん多い板()
    {
        var pick = GpuCatalog.DefaultChoice([Board("GTX 1650", 4 * GiB), Board("GTX 1660", 5 * GiB)]);
        Assert.Equal("GTX 1660", pick!.Name);
    }

    [Fact]
    public void 使えない板は候補にしないが部品を取得すれば使える板は候補()
    {
        var pick = GpuCatalog.DefaultChoice(
        [
            Board("古い板", 8 * GiB, usable: false, reasonCode: ControlContract.GpuUnsupportedGeneration),
            Board("RTX 4070", 12 * GiB, usable: false, reasonCode: ControlContract.GpuRuntimeNotInstalled),
            Board("RTX 3090", 24 * GiB),
        ]);
        Assert.Equal("RTX 4070", pick!.Name);

        Assert.Null(GpuCatalog.DefaultChoice([Board("古い板", 8 * GiB, usable: false, reasonCode: ControlContract.GpuUnsupportedVendor)]));
        Assert.Null(GpuCatalog.DefaultChoice([]));
    }

    [Theory]
    [InlineData(@"PCI\VEN_10DE&DEV_2204&SUBSYS_22041569&REV_A1", 0x10DEu, 0x2204u)]
    [InlineData(@"pci\ven_1002&dev_1586&subsys_801d2014&rev_c1", 0x1002u, 0x1586u)]
    public void メインモニタの板の素性を綴りから読む(string deviceId, uint vendor, uint device)
    {
        Assert.Equal((vendor, device), PrimaryDisplay.Parse(deviceId));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(@"MS\IDDBUS\1&79F5D87&0&01")]
    [InlineData(@"PCI\VEN_ZZZZ&DEV_2204")]
    public void 読めない綴りは決めない(string? deviceId)
    {
        Assert.Null(PrimaryDisplay.Parse(deviceId));
    }

    [Fact]
    public void 一覧はメインモニタの板に印を付ける()
    {
        var list = GpuCatalog.Build(
            [new ProbedRuntime("cu130", [new GpuInfo("GPU-1", "NVIDIA GeForce RTX 3090", 0, 24 * GiB, "196", null, "610.88", GpuSource.NvidiaSmi)], true)],
            [
                new GpuAdapterInfo("0x1", "NVIDIA GeForce RTX 3090", 24 * GiB, GpuCatalog.VendorNvidia, 0x2204, 1, 1),
                new GpuAdapterInfo("0x2", "AMD Radeon(TM) 8060S Graphics", 64 * GiB, GpuCatalog.VendorAmd, 0x1586, 2, 0xC1),
            ],
            null,
            null,
            primaryDisplay: (GpuCatalog.VendorAmd, 0x1586));

        Assert.False(list.Single(g => g.Vendor == "nvidia").OnPrimaryDisplay);
        Assert.True(list.Single(g => g.Vendor == "amd").OnPrimaryDisplay);
    }

    [Fact]
    public void 部品を入れる前は用意の無い世代のRadeonを取得すれば使えると見せない()
    {
        var list = GpuCatalog.Build(
            [new ProbedRuntime("cu130", [], true)],
            [
                new GpuAdapterInfo("0x2", "AMD Radeon(TM) 8060S Graphics", 64 * GiB, GpuCatalog.VendorAmd, 0x1586, 2, 0xC1),
                new GpuAdapterInfo("0x3", "AMD Radeon RX 7900 XTX", 24 * GiB, GpuCatalog.VendorAmd, 0x744C, 3, 0xC8),
                new GpuAdapterInfo("0x4", "AMD Radeon RX 6500 XT", 8 * GiB, GpuCatalog.VendorAmd, 0x743F, 4, 0xC1),
            ],
            null,
            null);

        // 確かめた世代（8060S）＝取得すれば使える・確かめてある。
        var strix = list.Single(g => g.Name.Contains("8060S", StringComparison.Ordinal));
        Assert.Equal(ControlContract.GpuRuntimeNotInstalled, strix.ReasonCode);
        Assert.True(strix.Verified);
        Assert.Equal("gfx1151", strix.Arch);
        Assert.Equal("rocm-gfx1151", strix.Variant);
        Assert.False(GpuPickerViewModel.IsExperimental(strix));

        // 試作の世代（RX 7900）＝取得すれば試せる・確かめていない（司令官の裁定 2026-12-24）。
        var navi31 = list.Single(g => g.Name.Contains("7900", StringComparison.Ordinal));
        Assert.Equal(ControlContract.GpuRuntimeNotInstalled, navi31.ReasonCode);
        Assert.False(navi31.Verified);
        Assert.Equal("gfx1100", navi31.Arch);
        Assert.Equal("rocm-gfx1100", navi31.Variant);
        Assert.True(GpuPickerViewModel.IsExperimental(navi31));
        Assert.Equal("AMD Radeon RX 7900 XTX（24 GB）（試作・動作未確認）　— はじめに、動かすための一式の取得が要ります", GpuPickerViewModel.LabelFor(navi31));

        // 表に無い世代（RX 6500 XT）＝まだ用意が無い（当て推量で落とさせない）。
        var old = list.Single(g => g.Name.Contains("6500", StringComparison.Ordinal));
        Assert.Equal(ControlContract.GpuUnsupportedGeneration, old.ReasonCode);
        Assert.Null(old.Variant);
    }

    [Fact]
    public void Radeonの世代の表()
    {
        // 実機で確かめたのは Radeon 8060S と RX 7600（2026-12-30）の世代。ほかの RX 7000／9000 は試作。
        Assert.Equal("rocm-gfx1151", RadeonGenerations.ForDevice(0x1586)!.Variant);
        Assert.True(RadeonGenerations.ForDevice(0x1586)!.Verified);

        Assert.Equal("gfx1100", RadeonGenerations.ForDevice(0x744C)!.Arch); // RX 7900 XTX / XT
        Assert.Equal("gfx1101", RadeonGenerations.ForDevice(0x747E)!.Arch); // RX 7800 XT / 7700 XT
        Assert.Equal("gfx1102", RadeonGenerations.ForDevice(0x7480)!.Arch); // RX 7600
        Assert.Equal("gfx1201", RadeonGenerations.ForDevice(0x7550)!.Arch); // RX 9070
        Assert.Equal("gfx1200", RadeonGenerations.ForDevice(0x7590)!.Arch); // RX 9060 XT
        Assert.Null(RadeonGenerations.ForDevice(0x743F));                    // RX 6500 XT
        Assert.Null(RadeonGenerations.ForDevice(0x150E));                    // Radeon 890M（表に無い）

        Assert.All(RadeonGenerations.All.Where(static g => g.Arch is not ("gfx1151" or "gfx1102")), static g => Assert.False(g.Verified));
        // 同じ番号が 2 つの世代に載っていない。
        var ids = RadeonGenerations.All.SelectMany(static g => g.DeviceIds).ToList();
        Assert.Equal(ids.Count, ids.Distinct().Count());

        Assert.Equal("gfx1151", RadeonGenerations.ForArch("gfx1151:xnack-")!.Arch);
        Assert.True(RadeonGenerations.IsExperimental("rocm-gfx1100"));
        Assert.False(RadeonGenerations.IsExperimental("rocm-gfx1151"));
        Assert.False(RadeonGenerations.IsExperimental("rocm-gfx1102"));
        Assert.False(RadeonGenerations.IsExperimental("cu130"));
        Assert.Contains("試作", RuntimeVariants.DisplayName("rocm-gfx1201"), StringComparison.Ordinal);
    }

    [Fact]
    public void 在るRadeonの世代の一式だけが選べる()
    {
        string[] ledgers =
        [
            "runtime-cpu", "runtime-cu126", "runtime-cu130", "runtime-rocm-gfx1151",
            "runtime-rocm-gfx1100", "runtime-rocm-gfx1101", "runtime-rocm-gfx1102", "runtime-rocm-gfx1200", "runtime-rocm-gfx1201",
        ];

        Assert.Equal(["rocm-gfx1100", "cpu"], ReleaseFlavors.RuntimeChoices(ledgers, false, true, ["rocm-gfx1100"]));
        Assert.Equal(
            ["cu130", "cu126", "rocm-gfx1201", "cpu"],
            ReleaseFlavors.RuntimeChoices(ledgers, true, true, ["rocm-gfx1201"]));

        // 在る Radeon に合う一式が無い（表に無い世代）＝Radeon 用は出さない。
        Assert.Equal(["cu130", "cu126", "cpu"], ReleaseFlavors.RuntimeChoices(ledgers, true, true, []));
        Assert.Equal(["cpu"], ReleaseFlavors.RuntimeChoices(ledgers, false, true, []));

        // 世代を見ていない呼び手は、今までどおり 8060S の一式。
        Assert.Equal(["rocm-gfx1151", "cpu"], ReleaseFlavors.RuntimeChoices(ledgers, false, true));

        // はじめの準備＝その板の世代の一式を選ぶ。
        var rx = Board("RX 7900 XT", 20 * GiB, vendor: "amd") with { Arch = "gfx1100" };
        Assert.Equal(
            "rocm-gfx1100",
            FirstRunViewModel.VariantForGpu(rx, ["cu130", "cu126", "rocm-gfx1100", "cpu"], DriverProbe.Unknown));
        Assert.Equal("rocm-gfx1100", VariantRecommendation.Recommend(["rocm-gfx1100", "cpu"], DriverProbe.Unknown));
    }

    // ---- はじめの準備が、決まりの板から動かし方を出す ---------------------------

    [Fact]
    public void 決まりの板がRTXならドライバの版でCUDA用を選ぶ()
    {
        string[] choices = ["cu130", "cu126", "rocm-gfx1151", "cpu"];
        var rtx = Board("RTX 3090", 24 * GiB);

        Assert.Equal("cu130", FirstRunViewModel.VariantForGpu(rtx, choices, new DriverProbe("610.88", 1, true)));
        Assert.Equal("cu126", FirstRunViewModel.VariantForGpu(rtx, choices, new DriverProbe("537.58", 1, true)));

        // はじめの準備の検分が版を読めていなくても、板が名乗る版（NVIDIA の道具が読んだ物）で決める。
        var withDriver = rtx with { DriverVersion = "537.58" };
        Assert.Equal("cu126", FirstRunViewModel.VariantForGpu(withDriver, choices, DriverProbe.Unknown));
    }

    [Fact]
    public void 決まりの板のドライバがどの下限にも届かない回は決めずに一覧からの勧めへ渡す()
    {
        string[] choices = ["cu130", "cu126", "cpu-fast", "cpu"];
        var old = new DriverProbe("474.11", 1, true);
        var gtx = Board("NVIDIA GeForce GTX 1060", 6 * GiB);
        Assert.Null(FirstRunViewModel.VariantForGpu(gtx, choices, old));
        Assert.Null(FirstRunViewModel.VariantForGpu(gtx with { DriverVersion = "474.11" }, choices, DriverProbe.Unknown));
        Assert.Equal("cpu-fast", VariantRecommendation.Recommend(choices, old, hasAvx2: true));
        Assert.Equal("cpu", VariantRecommendation.Recommend(choices, old, hasAvx2: false));
    }

    [Fact]
    public void 決まりの板がRadeonならRadeon用を選ぶ()
    {
        string[] choices = ["cu130", "cu126", "rocm-gfx1151", "cpu"];
        var radeon = Board("AMD Radeon(TM) 8060S Graphics", 64 * GiB, vendor: "amd");
        Assert.Equal("rocm-gfx1151", FirstRunViewModel.VariantForGpu(radeon, choices, new DriverProbe("610.88", 1, true)));

        Assert.Null(FirstRunViewModel.VariantForGpu(null, choices, DriverProbe.Unknown));
        Assert.Null(FirstRunViewModel.VariantForGpu(radeon, ["cu130", "cpu"], DriverProbe.Unknown));
        Assert.True(FirstRunViewModel.OffersBothFamilies(choices));
        Assert.False(FirstRunViewModel.OffersBothFamilies(["cu130", "cu126", "cpu"]));
        Assert.False(FirstRunViewModel.OffersBothFamilies(["rocm-gfx1151", "cpu"]));
    }

    // ---- 主窓の「使う GPU」 ----------------------------------------------------

    [Fact]
    public void 一行の字は名前とメモリと添え書き()
    {
        Assert.Equal("RTX 3090（24 GB）", GpuPickerViewModel.LabelFor(Board("RTX 3090", 24 * GiB)));

        // 統合メモリの板は、割り当ての数字を板の VRAM のようには出さない。
        Assert.Equal(
            "AMD Radeon(TM) 8060S Graphics",
            GpuPickerViewModel.LabelFor(Board("AMD Radeon(TM) 8060S Graphics", 64 * GiB, vendor: "amd", shared: true)));

        Assert.Equal(
            "RX 7900（24 GB）（試作・動作未確認）",
            GpuPickerViewModel.LabelFor(Board("RX 7900", 24 * GiB, vendor: "amd", verified: false)));
        Assert.Contains(
            "取得が要ります",
            GpuPickerViewModel.LabelFor(Board("RTX 3090", 24 * GiB, usable: false, reasonCode: ControlContract.GpuRuntimeNotInstalled)),
            StringComparison.Ordinal);
        Assert.EndsWith(
            "理由",
            GpuPickerViewModel.LabelFor(Board("古い板", 4 * GiB, usable: false, reasonCode: ControlContract.GpuUnsupportedGeneration)),
            StringComparison.Ordinal);

        // 板は名前で言う（CUDA／ROCm は出さない）。
        foreach (var text in new[] { UiStrings.GpuPickerNote, UiStrings.GpuPickerLabel, UiStrings.GpuPickerSwitchButton, UiStrings.GpuPickerAcquireButton })
        {
            Assert.DoesNotContain("CUDA", text, StringComparison.Ordinal);
            Assert.DoesNotContain("ROCm", text, StringComparison.Ordinal);
        }
    }

    private static GpuPickerViewModel Picker(IReadOnlyList<GpuEntry> entries, List<string> switched)
    {
        var vm = new GpuPickerViewModel();
        vm.Attach(
            (_, _) => Task.FromResult(entries),
            row =>
            {
                switched.Add(row.Id);
                return Task.FromResult<string?>("切り替えています");
            });
        return vm;
    }

    [Fact]
    public async Task 一枚だけの人には選ぶ欄を出さず名前だけ()
    {
        var vm = Picker([Board("RTX 3090", 24 * GiB, current: true)], []);
        await vm.RefreshAsync();

        Assert.False(vm.HasChoice);
        Assert.False(vm.HasList);
        Assert.Equal("いま使っている GPU：RTX 3090", vm.CurrentText);
        Assert.False(vm.CanSwitch);
    }

    [Fact]
    public async Task 切り替えの途中の板をいま使っていると言わない()
    {
        var vm = Picker([Board("A", 8 * GiB, current: true), Board("B", 12 * GiB)], []);
        await vm.RefreshAsync();
        Assert.True(vm.CanPick);

        // 口は、行き先の板を起こし始めた時点で current を行き先にする。画面は載り切るまで言わない。
        vm.ApplyControl(ControlContract.StateSwitching, null, "id-B", "id-B");
        Assert.Equal("切り替え中　A → B", vm.CurrentText);
        Assert.False(vm.CanPick);
        vm.ApplyControl(ControlContract.StateSwitching, "id-B", "id-B", "id-B");
        Assert.Equal("切り替え中　A → B", vm.CurrentText);

        vm.ApplyControl(ControlContract.StateReady, "id-B", "id-B");
        Assert.Equal("いま使っている GPU：B", vm.CurrentText);
        Assert.True(vm.CanPick);
    }

    [Fact]
    public async Task 切り替えられなかった回は何も載っていないと言う()
    {
        var vm = Picker([Board("A", 8 * GiB, current: true), Board("B", 12 * GiB)], []);
        vm.ReportAction = static () => Task.FromResult<string?>("コピーしました");
        await vm.RefreshAsync();

        vm.ApplyControl(ControlContract.StateSwitching, null, "id-B", "id-B");
        vm.ApplyControl(ControlContract.StateFailed, null, "id-B");

        Assert.Equal("A → B に切り替えられませんでした。いまは、どの GPU でも動いていません。", vm.CurrentText);
        Assert.Equal(UiStrings.GpuPickerSwitchFailed, vm.Message);
        Assert.True(vm.ReportVisible);

        // 元の板を選んで〔切り替える〕で戻せる。
        vm.Selected = vm.Rows.Single(r => r.Name == "A");
        Assert.True(vm.CanSwitch);
    }

    [Fact]
    public async Task 試作の板と取得が要る板は押す前に知らせる()
    {
        var vm = Picker(
        [
            Board("Radeon 8060S", 64 * GiB, vendor: "amd", shared: true, current: true),
            Board("RX 7900 XT", 20 * GiB, vendor: "amd", usable: false, reasonCode: ControlContract.GpuRuntimeNotInstalled, verified: false),
            Board("RTX 3090", 24 * GiB, usable: false, reasonCode: ControlContract.GpuRuntimeNotInstalled),
        ], []);
        vm.ReportAction = static () => Task.FromResult<string?>("コピーしました");
        await vm.RefreshAsync();

        Assert.Equal(UiStrings.GpuPickerNote, vm.SelectedNote);
        Assert.False(vm.SelectedIsExperimental);
        Assert.False(vm.ReportVisible);

        vm.Selected = vm.Rows.Single(r => r.Name == "RTX 3090");
        Assert.Equal(UiStrings.GpuPickerAcquireNote, vm.SelectedNote);
        Assert.False(vm.SelectedIsExperimental);

        vm.Selected = vm.Rows.Single(r => r.Name == "RX 7900 XT");
        Assert.True(vm.SelectedIsExperimental);
        Assert.True(vm.ReportVisible);
        Assert.Contains("動作を確認できていません", vm.SelectedNote, StringComparison.Ordinal);
        Assert.Contains("結果をお知らせ", vm.SelectedNote, StringComparison.Ordinal);
        Assert.Contains(UiStrings.GpuPickerAcquireNote, vm.SelectedNote, StringComparison.Ordinal);

        vm.ReportCommand.Execute(null);
        Assert.Equal("コピーしました", vm.Message);
    }

    [Fact]
    public async Task 選んだだけでは切り替えず押して初めて切り替える()
    {
        var switched = new List<string>();
        var vm = Picker(
        [
            Board("Radeon 8060S", 64 * GiB, vendor: "amd", shared: true, current: true),
            Board("RTX 3090", 24 * GiB),
            Board("古い板", 4 * GiB, usable: false, reasonCode: ControlContract.GpuUnsupportedGeneration),
        ], switched);
        await vm.RefreshAsync();

        Assert.True(vm.HasChoice);
        Assert.Equal("id-Radeon 8060S", vm.Selected!.Id);
        Assert.False(vm.CanSwitch); // いまの板を選んでいる間は押せない

        vm.Selected = vm.Rows.Single(r => r.Name == "RTX 3090");
        Assert.Empty(switched);
        Assert.True(vm.CanSwitch);
        Assert.Equal(UiStrings.GpuPickerSwitchButton, vm.SwitchText);

        await vm.SwitchCommand.ExecuteAsync();
        Assert.Equal(["id-RTX 3090"], switched);
        Assert.Equal("切り替えています", vm.Message);

        // 使えない板は並ぶが、選べない。
        var old = vm.Rows.Single(r => r.Name == "古い板");
        Assert.False(old.Selectable);
        vm.Selected = old;
        Assert.False(vm.CanSwitch);
    }

    [Fact]
    public async Task 切り替えの最中と休止へ向かう間は押せない()
    {
        var vm = Picker([Board("A", 8 * GiB, current: true), Board("B", 12 * GiB)], []);
        await vm.RefreshAsync();
        vm.Selected = vm.Rows.Single(r => r.Name == "B");
        Assert.True(vm.CanSwitch);

        vm.ApplyControl(ControlContract.StateSwitching, null, "id-B");
        Assert.False(vm.CanSwitch);
        vm.ApplyControl(ControlContract.StateSuspending, null, "id-B");
        Assert.False(vm.CanSwitch);

        // 切り替えが済んだ＝いまの板が B になり、B を選んでいる間は押せない。
        vm.ApplyControl(ControlContract.StateReady, "id-B", "id-B");
        Assert.Equal(UiStrings.GpuPickerSwitched, vm.Message);
        Assert.Equal("いま使っている GPU：B", vm.CurrentText);
        Assert.False(vm.CanSwitch);
        vm.Selected = vm.Rows.Single(r => r.Name == "A");
        Assert.True(vm.CanSwitch);
    }

    [Fact]
    public async Task 部品の取得が要る板は釦の字が変わる()
    {
        var vm = Picker(
        [
            Board("Radeon 8060S", 64 * GiB, vendor: "amd", shared: true, current: true),
            Board("RTX 3090", 24 * GiB, usable: false, reasonCode: ControlContract.GpuRuntimeNotInstalled),
        ], []);
        await vm.RefreshAsync();

        Assert.True(vm.HasChoice);
        vm.Selected = vm.Rows.Single(r => r.Name == "RTX 3090");
        Assert.True(vm.Selected.NeedsAcquisition);
        Assert.True(vm.CanSwitch);
        Assert.Equal(UiStrings.GpuPickerAcquireButton, vm.SwitchText);
    }

    [Fact]
    public async Task 休止中は次に使う板を名乗る()
    {
        var vm = Picker([Board("A", 8 * GiB), Board("B", 12 * GiB)], []);
        await vm.RefreshAsync();
        vm.ApplyControl(ControlContract.StateSleeping, null, "id-B");
        Assert.Equal("いま使っている GPU：B", vm.CurrentText);
    }

    // ---- 終わりの行「CPU（高速）」（司令官の裁定 2026-12-29「足してください」） ----------------

    private static GpuPickerViewModel PickerWithCpu(
        IReadOnlyList<GpuEntry> entries, Func<CpuFastPick?> cpuFast, List<GpuPickRow>? switched = null)
    {
        var vm = new GpuPickerViewModel();
        vm.Attach(
            (_, _) => Task.FromResult(entries),
            row =>
            {
                switched?.Add(row);
                return Task.FromResult<string?>(null);
            },
            cpuFast);
        return vm;
    }

    private static readonly CpuFastPick Ready = new(NeedsAcquisition: false, Selected: false);

    [Fact]
    public async Task CPU高速は出せる回だけ終わりに1行()
    {
        CpuFastPick? pick = Ready;
        var vm = PickerWithCpu(
            [Board("A", 8 * GiB, current: true), Board("古い板", 4 * GiB, usable: false, reasonCode: ControlContract.GpuUnsupportedGeneration)],
            () => pick);
        await vm.RefreshAsync();
        Assert.Equal(["A", "古い板", "CPU（高速）"], vm.Rows.Select(static r => r.Name));
        var cpu = vm.Rows[^1];
        Assert.True(cpu is { RunsOnCpuFast: true, Entry: null, Selectable: true, NeedsAcquisition: false });
        Assert.Equal("CPU（高速）　— GPU は使いません", cpu.Label);
        Assert.DoesNotContain(vm.Rows.SkipLast(1), static r => r.RunsOnCpuFast);

        // 出せなくなったら消える。
        pick = null;
        await vm.RefreshAsync();
        Assert.Equal(["A", "古い板"], vm.Rows.Select(static r => r.Name));
        Assert.False(vm.HasChoice);
    }

    [Fact]
    public async Task 板が1枚の人もCPU高速が出せるなら選ぶ欄が出て_選んだだけでは切り替えない()
    {
        var switched = new List<GpuPickRow>();
        var vm = PickerWithCpu([Board("A", 8 * GiB, current: true)], static () => Ready, switched);
        await vm.RefreshAsync();
        Assert.True(vm.HasChoice);
        Assert.True(vm.HasList);
        Assert.Equal("A", vm.Selected!.Name);
        Assert.False(vm.CanSwitch);

        vm.Selected = vm.Rows[^1];
        Assert.Empty(switched);
        Assert.True(vm.CanSwitch);
        Assert.Equal(UiStrings.GpuPickerSwitchButton, vm.SwitchText);
        Assert.Equal(UiStrings.GpuPickerCpuNote, vm.SelectedNote);
        Assert.False(vm.SelectedIsExperimental);

        await vm.SwitchCommand.ExecuteAsync();
        Assert.True(Assert.Single(switched).RunsOnCpuFast);

        // 進んでいる間は、板と同じく触れない・押せない。
        vm.ApplyControl(ControlContract.StateSwitching, "id-A", "id-A", null, switchingToCpuFast: true);
        Assert.False(vm.CanPick);
        Assert.False(vm.CanSwitch);
    }

    [Fact]
    public async Task 板が無い機体では_CPU高速で動いていない間だけ選ぶ欄を出す()
    {
        var vm = PickerWithCpu([], static () => Ready);
        await vm.RefreshAsync();
        vm.ApplyControl(ControlContract.StateReady, null, null, runsOnCpu: true); // 従来の CPU
        Assert.True(vm.HasList);
        Assert.True(vm.CanSwitch);
        Assert.Equal(UiStrings.GpuPickerOnCpu, vm.CurrentText);

        var raised = new List<string?>();
        vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
        vm.ApplyControl(ControlContract.StateReady, null, null, runsOnCpu: true, runsOnCpuFast: true);
        Assert.False(vm.HasList);
        Assert.False(vm.CanSwitch);
        Assert.Contains(nameof(vm.HasList), raised);
    }

    [Fact]
    public async Task 一式か声のデータが無い回は準備から()
    {
        var pick = new CpuFastPick(NeedsAcquisition: true, Selected: false);
        var switched = new List<GpuPickRow>();
        var vm = PickerWithCpu([Board("A", 8 * GiB)], () => pick, switched);
        await vm.RefreshAsync();
        vm.ApplyControl(ControlContract.StateReady, "id-A", "id-A");
        vm.Selected = vm.Rows[^1];
        Assert.Contains("取得が要ります", vm.Selected.Label, StringComparison.Ordinal);
        Assert.Equal(UiStrings.GpuPickerAcquireButton, vm.SwitchText);
        Assert.Contains(UiStrings.GpuPickerAcquireNote, vm.SelectedNote, StringComparison.Ordinal);
        await vm.SwitchCommand.ExecuteAsync();
        Assert.True(Assert.Single(switched).NeedsAcquisition);

        // 準備の途中で閉じた回＝設定はもう CPU（高速）だが、同じ釦でやり直せる。
        pick = new CpuFastPick(NeedsAcquisition: true, Selected: true);
        await vm.RefreshAsync();
        vm.ApplyControl(ControlContract.StateStopped, null, null, runsOnCpu: true, runsOnCpuFast: true);
        Assert.True(vm.Selected!.RunsOnCpuFast);
        Assert.True(vm.CanSwitch);

        // 準備が済めば、いまの行＝押せない。
        pick = new CpuFastPick(NeedsAcquisition: false, Selected: true);
        await vm.RefreshAsync();
        Assert.False(vm.CanSwitch);
    }

    [Fact]
    public async Task CPU高速で動いている回はその行が選ばれていて_板へ戻れる()
    {
        // 開いた時から CPU（高速）。
        var vm = PickerWithCpu(
            [Board("A", 8 * GiB), Board("B", 12 * GiB)], static () => new CpuFastPick(false, Selected: true));
        await vm.RefreshAsync();
        Assert.True(vm.Selected!.RunsOnCpuFast);
        Assert.Equal(UiStrings.GpuPickerOnCpu, vm.CurrentText);
        Assert.False(vm.CanSwitch);
        vm.ApplyControl(ControlContract.StateReady, null, null, runsOnCpu: true, runsOnCpuFast: true);
        Assert.Equal(UiStrings.GpuPickerOnCpu, vm.CurrentText);
        Assert.False(vm.CanSwitch);

        vm.Selected = vm.Rows.Single(static r => r.Name == "B");
        Assert.True(vm.CanSwitch);
        vm.ApplyControl(ControlContract.StateSwitching, null, "id-B", "id-B", runsOnCpu: true, runsOnCpuFast: true);
        Assert.Equal("切り替え中　CPU（高速） → B", vm.CurrentText);
        vm.ApplyControl(ControlContract.StateReady, "id-B", "id-B");
        Assert.Equal("いま使っている GPU：B", vm.CurrentText);
        Assert.Equal(UiStrings.GpuPickerSwitched, vm.Message);
        Assert.Equal("B", vm.Selected!.Name);
        Assert.False(vm.CanSwitch);
    }

    [Fact]
    public async Task CPU高速への切り替えの間と後の字()
    {
        var vm = PickerWithCpu([Board("A", 8 * GiB, current: true)], static () => Ready);
        await vm.RefreshAsync();
        vm.Selected = vm.Rows[^1];

        // 口の「次に使う板」はまだ A＝行き先を A と取り違えない。
        vm.ApplyControl(ControlContract.StateSwitching, "id-A", "id-A", null, switchingToCpuFast: true);
        Assert.Equal("切り替え中　A → CPU（高速）", vm.CurrentText);
        vm.ApplyControl(
            ControlContract.StateSwitching, null, null, null, runsOnCpu: true, runsOnCpuFast: true, switchingToCpuFast: true);
        Assert.Equal("切り替え中　A → CPU（高速）", vm.CurrentText);
        vm.ApplyControl(ControlContract.StateReady, null, null, runsOnCpu: true, runsOnCpuFast: true);
        Assert.Equal(UiStrings.GpuPickerOnCpu, vm.CurrentText);
        Assert.Equal(UiStrings.GpuPickerSwitched, vm.Message);
        Assert.True(vm.Selected!.RunsOnCpuFast);
        Assert.False(vm.CanSwitch);

        // CPU から板へ移れなかった回＝戻り先は「前の GPU」ではない。
        vm.Selected = vm.Rows[0];
        vm.ApplyControl(ControlContract.StateSwitching, null, "id-A", "id-A");
        vm.ApplyControl(ControlContract.StateFailed, null, "id-A");
        Assert.Equal(UiStrings.GpuPickerSwitchFailedFromCpu, vm.Message);
        vm.Selected = vm.Rows[^1];
        Assert.True(vm.CanSwitch);
    }

    [Fact]
    public async Task ほかの画面から替えた回も_いまの行が選ばれる()
    {
        var vm = PickerWithCpu([Board("A", 8 * GiB, current: true), Board("B", 12 * GiB)], static () => Ready);
        await vm.RefreshAsync();
        vm.ApplyControl(ControlContract.StateLoading, null, null, runsOnCpu: true, runsOnCpuFast: true);
        Assert.True(vm.Selected!.RunsOnCpuFast);
        vm.ApplyControl(ControlContract.StateReady, "id-A", "id-A");
        Assert.Equal("A", vm.Selected!.Name);

        // 利用者が選んである別の行は動かさない。
        vm.Selected = vm.Rows.Single(static r => r.Name == "B");
        vm.ApplyControl(ControlContract.StateReady, null, null, runsOnCpu: true, runsOnCpuFast: true);
        Assert.Equal("B", vm.Selected!.Name);
    }

    [Fact]
    public async Task はじめの調べが届かなかった回にCPU高速を勝手に選ばない()
    {
        // 起動した直後の調べが時間切れ＝板は Windows の一覧だけで載る（id も違い、選べない）。
        IReadOnlyList<GpuEntry> entries =
            [Board("RTX 3090", 24 * GiB, usable: false, reasonCode: ControlContract.GpuProbeFailed) with { Id = "adapter-1" }];
        var vm = new GpuPickerViewModel();
        vm.Attach((_, _) => Task.FromResult(entries), static _ => Task.FromResult<string?>(null), static () => Ready);
        await vm.RefreshAsync();
        Assert.Null(vm.Selected);
        Assert.False(vm.CanSwitch);
        Assert.True(vm.HasList); // CPU（高速）へは、自分で選べば移れる

        // 使えるようになって数え直した＝いまの板が選ばれている。
        entries = [Board("RTX 3090", 24 * GiB, current: true)];
        vm.ApplyControl(ControlContract.StateReady, "id-RTX 3090", "id-RTX 3090");
        await vm.RefreshAsync(refresh: true);
        Assert.Equal("RTX 3090", vm.Selected!.Name);
        Assert.False(vm.CanSwitch);

        // 利用者が自分で選んだ CPU（高速）は、数え直しても残る。
        vm.Selected = vm.Rows[^1];
        await vm.RefreshAsync(refresh: true);
        Assert.True(vm.Selected!.RunsOnCpuFast);
    }

    [Fact]
    public async Task 板が1枚も見えない回に仮に選んだCPU高速は_板が見えたら引きずらない()
    {
        IReadOnlyList<GpuEntry> entries = [];
        var vm = new GpuPickerViewModel();
        vm.Attach((_, _) => Task.FromResult(entries), static _ => Task.FromResult<string?>(null), static () => Ready);
        await vm.RefreshAsync();
        Assert.True(vm.Selected!.RunsOnCpuFast);

        entries = [Board("A", 8 * GiB, current: true)];
        await vm.RefreshAsync(refresh: true);
        Assert.Equal("A", vm.Selected!.Name);
        Assert.False(vm.CanSwitch);
    }

    [Theory]
    [InlineData(ControlContract.StateStopped)]
    [InlineData(ControlContract.StateSleeping)]
    [InlineData(ControlContract.StateLoading)]
    [InlineData(ControlContract.StateWarming)]
    [InlineData(ControlContract.StateReady)]
    public async Task CPU高速から離れたら_板が判らなくてもCPUの行をいまの行と言わない(string state)
    {
        var vm = PickerWithCpu([Board("A", 8 * GiB)], static () => Ready);
        await vm.RefreshAsync();
        vm.ApplyControl(ControlContract.StateStopped, null, null, runsOnCpu: true, runsOnCpuFast: true);
        Assert.True(vm.Selected!.RunsOnCpuFast);
        Assert.False(vm.CanSwitch);

        // 設定 › 詳細 で GPU へ替えた。どの板で動くかは、まだ（起こした後も）判らない。
        vm.ApplyControl(state, null, null);
        Assert.Null(vm.Selected); // 選んでいない CPU の行を、押せる形で残さない
        Assert.False(vm.CanSwitch);

        vm.Selected = vm.Rows[^1];
        Assert.True(vm.CanSwitch); // CPU（高速）へ戻れる

        // 「次に使う板」が判る回は、その板が選ばれる。
        vm.ApplyControl(ControlContract.StateStopped, null, null, runsOnCpu: true, runsOnCpuFast: true);
        vm.ApplyControl(state, null, "id-A");
        Assert.Equal("A", vm.Selected!.Name);
        Assert.False(vm.CanSwitch);
    }

    [Fact]
    public void 切り替えの間の帯は_CPUが絡む回にGPUの切り替えと言わない()
    {
        static StatusViewModel Vm(string variant)
        {
            var vm = new StatusViewModel(static () => Task.CompletedTask, static () => Task.CompletedTask);
            vm.ApplySettings(new LauncherSettings { Variant = variant });
            return vm;
        }

        var toCpu = Vm("cu130");
        Assert.False(toCpu.RunsOnCpuFast);
        toCpu.ApplyControl(ControlContract.StateSwitching, switchingToCpu: true);
        Assert.StartsWith(BandText.SwitchingWithCpu, toCpu.StateText, StringComparison.Ordinal);
        Assert.Contains(BandText.SwitchingWithCpu.TrimEnd('…'), toCpu.BandStateText, StringComparison.Ordinal);

        var fromCpu = Vm(RuntimeVariants.CpuFast);
        Assert.True(fromCpu.RunsOnCpuFast);
        fromCpu.ApplyControl(ControlContract.StateSwitching);
        Assert.Equal(BandText.SwitchingWithCpu, fromCpu.StateText);

        var gpus = Vm("cu130");
        gpus.ApplyControl(ControlContract.StateSwitching);
        Assert.Equal(BandText.Switching, gpus.StateText);
    }

    [Fact]
    public void CPU高速を選んで結果を写すと_GPUは使わないと書く()
    {
        Assert.Contains("GPU: （使いません）", GpuReport.Short("v2.2.0", null, RuntimeVariants.CpuFast, null, []), StringComparison.Ordinal);
        Assert.Contains("GPU: （不明）", GpuReport.Short("v2.2.0", null, "cu130", null, []), StringComparison.Ordinal);
    }

    [Fact]
    public void 旧世代のRadeonは試作で_安全な動かし方ではモデルがfp32_復号はCPU()
    {
        Assert.Equal("gfx1030", RadeonGenerations.ForDevice(0x73BF)!.Arch); // RX 6800 / 6900 XT
        Assert.Equal("gfx1031", RadeonGenerations.ForDevice(0x73DF)!.Arch); // RX 6700 XT
        Assert.Equal("gfx1032", RadeonGenerations.ForDevice(0x73FF)!.Arch); // RX 6600
        Assert.Equal("gfx1010", RadeonGenerations.ForDevice(0x731F)!.Arch); // RX 5700 / 5600 XT
        Assert.Null(RadeonGenerations.ForDevice(0x743F));                   // RX 6500 XT / 6400 は載せていない

        foreach (var variant in new[] { "rocm-gfx1030", "rocm-gfx1031", "rocm-gfx1032", "rocm-gfx1010" })
        {
            Assert.True(RadeonGenerations.IsExperimental(variant));
            Assert.True(RadeonGenerations.IsLegacy(variant));
            Assert.True(ServerEnvironment.CodecOnCpu(variant, safeMode: true));
            Assert.True(ServerEnvironment.ModelInFp32(variant, safeMode: true));

            // 既定は、ほかの世代と同じ速い形（司令官の指示 2026-12-30）。
            Assert.False(ServerEnvironment.CodecOnCpu(variant));
            Assert.False(ServerEnvironment.ModelInFp32(variant));
        }

        Assert.False(RadeonGenerations.IsLegacy("rocm-gfx1151"));
        Assert.False(RadeonGenerations.IsLegacy("rocm-gfx1201"));
        Assert.False(ServerEnvironment.ModelInFp32("rocm-gfx1201", safeMode: true));
        Assert.False(ServerEnvironment.ModelInFp32("rocm-gfx1151", safeMode: true));
        Assert.False(ServerEnvironment.ModelInFp32("cu130", safeMode: true));
    }

    [Fact]
    public void 結果の短いまとめは暖機の秒数を拾い_パスを含まない()
    {
        string[] log =
        [
            "INFO warmup shot 1/2 kind=no_ref key=2s seconds=2 ms=900",
            "something else",
            "INFO warmup shot 1/3 kind=no_ref key=2s seconds=2 ms=2140",
            "INFO warmup shot 2/3 kind=no_ref key=6s seconds=6 ms=1380",
            "INFO warmup shot 3/3 kind=voice key=a seconds=- ms=1290",
            @"loaded C:\Users\someone\AppData\x",
        ];

        Assert.Equal([2.14, 1.38, 1.29], IrodoriTtsYwk.Launcher.Services.Control.GpuReport.WarmupSeconds(log));
        var text = IrodoriTtsYwk.Launcher.Services.Control.GpuReport.Short("v2.1.0", null, "rocm-gfx1031", null, log);
        Assert.Contains("暖機: 2.1/1.4/1.3 秒", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Users", text, StringComparison.Ordinal);
        Assert.True(text.Length <= 140, text.Length.ToString());
    }

    [Fact]
    public void 試作の板で前回起こせなかったら_自動では起こさない()
    {
        var settings = new LauncherSettings { Variant = "rocm-gfx1031", GpuName = "AMD Radeon RX 6700 XT" };
        Assert.False(settings.HeldAfterFailure());

        settings.FailedGpuVariant = "rocm-gfx1031";
        settings.FailedGpuName = "AMD Radeon RX 6700 XT";
        Assert.True(settings.HeldAfterFailure());
        Assert.True(settings.Clone().HeldAfterFailure());

        // 板を替えたら、覚えは効かない。
        settings.GpuName = "AMD Radeon RX 7800 XT";
        settings.Variant = "rocm-gfx1101";
        Assert.False(settings.HeldAfterFailure());

        // 確かめた板には使わない（1 度の事故で止めたままにしない）。
        var verified = new LauncherSettings
        {
            Variant = "rocm-gfx1151", GpuName = "AMD Radeon(TM) 8060S Graphics",
            FailedGpuVariant = "rocm-gfx1151", FailedGpuName = "AMD Radeon(TM) 8060S Graphics",
        };
        Assert.False(verified.HeldAfterFailure());
        var cuda = new LauncherSettings { Variant = "cu130", GpuName = "x", FailedGpuVariant = "cu130", FailedGpuName = "x" };
        Assert.False(cuda.HeldAfterFailure());

        // 帯＝理由と〔もう一度試す〕。利用者が止めた回は、ふつうの「止まっています」。
        var held = BandText.For(ServerState.Stopped, null, new BandContext(HeldAfterFailure: true));
        Assert.Equal(BandText.HeldAfterFailureHint, held.Reason);
        Assert.Equal(BandActionKind.Start, held.Action);
        var stopped = BandText.For(ServerState.Stopped, null, new BandContext(HeldAfterFailure: true, UserStopped: true));
        Assert.NotEqual(BandText.HeldAfterFailureHint, stopped.Reason);
    }

    [Fact]
    public void Radeon8050Sは使えるが_確かめたとは言わない_試作でもない()
    {
        Assert.True(GpuCatalog.IsVerifiedBoard("gfx1151", "AMD Radeon(TM) 8060S Graphics"));
        Assert.True(GpuCatalog.IsVerifiedBoard("gfx1151:xnack-", "AMD Radeon(TM) 8060S Graphics"));
        Assert.False(GpuCatalog.IsVerifiedBoard("gfx1151", "AMD Radeon(TM) 8050S Graphics"));
        Assert.False(GpuCatalog.IsVerifiedBoard("gfx1100", "AMD Radeon RX 7900 XTX"));

        var entry = new GpuEntry(
            "gpu-x", "AMD Radeon(TM) 8050S Graphics", "amd", "rocm", null, true, Usable: true, Verified: false,
            null, null, false, false, null, "gfx1151");
        Assert.False(GpuPickerViewModel.IsExperimental(entry));
        Assert.EndsWith(UiStrings.GpuPickerUnverifiedSuffix, GpuPickerViewModel.LabelFor(entry), StringComparison.Ordinal);
    }

    [Fact]
    public void 覚えてある板が居なくなった事を_Windowsの一覧の名前で決める()
    {
        string[] radeonOnly = ["MS Idd Device", "AMD Radeon(TM) 8060S Graphics"];
        Assert.True(GpuResolver.SavedBoardIsGone(radeonOnly, "NVIDIA GeForce RTX 3090"));
        Assert.False(GpuResolver.SavedBoardIsGone(radeonOnly, "AMD Radeon(TM) 8060S Graphics"));
        Assert.False(GpuResolver.SavedBoardIsGone(radeonOnly, " amd radeon(tm) 8060s graphics "));

        // 名前を覚えていない・Windows の一覧が読めなかった回は、決めない（今までどおり先へ進む）。
        Assert.False(GpuResolver.SavedBoardIsGone(radeonOnly, null));
        Assert.False(GpuResolver.SavedBoardIsGone([], "NVIDIA GeForce RTX 3090"));
    }

    [Fact]
    public void 選んである板が居ない回の帯は_板の名前で言い_使うGPUの一覧を開く()
    {
        var line = BandText.For(
            ServerState.Failed,
            GpuResolver.NotFoundMessage("NVIDIA GeForce RTX 3090", "GPU-1"),
            new BandContext(GpuName: "NVIDIA GeForce RTX 3090"));
        Assert.Contains("NVIDIA GeForce RTX 3090", line.Reason, StringComparison.Ordinal);
        Assert.Contains("使う GPU", line.Reason, StringComparison.Ordinal);
        Assert.DoesNotContain("CUDA", line.Headline + line.Reason, StringComparison.Ordinal);
        Assert.DoesNotContain("ROCm", line.Headline + line.Reason, StringComparison.Ordinal);
        Assert.Equal(BandText.GpuReselectButton, line.ActionLabel);
        Assert.Equal(BandActionKind.PickGpu, line.Action);
    }
}
