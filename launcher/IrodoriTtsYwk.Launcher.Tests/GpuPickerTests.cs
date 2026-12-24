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
/// 設定の「使う GPU」と、はじめに選んでおく GPU の決まり（両対応版・司令官の裁定 2026-12-24）。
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
            ],
            null,
            null);

        Assert.Equal(ControlContract.GpuRuntimeNotInstalled, list.Single(g => g.Name.Contains("8060S", StringComparison.Ordinal)).ReasonCode);
        Assert.Equal(ControlContract.GpuUnsupportedGeneration, list.Single(g => g.Name.Contains("7900", StringComparison.Ordinal)).ReasonCode);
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

    // ---- 設定の「使う GPU」 ----------------------------------------------------

    [Fact]
    public void 一行の字は名前とメモリと添え書き()
    {
        Assert.Equal("RTX 3090（24 GB）", GpuPickerViewModel.LabelFor(Board("RTX 3090", 24 * GiB)));

        // 統合メモリの板は、割り当ての数字を板の VRAM のようには出さない。
        Assert.Equal(
            "AMD Radeon(TM) 8060S Graphics",
            GpuPickerViewModel.LabelFor(Board("AMD Radeon(TM) 8060S Graphics", 64 * GiB, vendor: "amd", shared: true)));

        Assert.EndsWith("動作は未確認", GpuPickerViewModel.LabelFor(Board("RX 7900", 24 * GiB, vendor: "amd", verified: false)), StringComparison.Ordinal);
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

        vm.Selected = vm.Rows.Single(r => r.Entry.Name == "RTX 3090");
        Assert.Empty(switched);
        Assert.True(vm.CanSwitch);
        Assert.Equal(UiStrings.GpuPickerSwitchButton, vm.SwitchText);

        await vm.SwitchCommand.ExecuteAsync();
        Assert.Equal(["id-RTX 3090"], switched);
        Assert.Equal("切り替えています", vm.Message);

        // 使えない板は並ぶが、選べない。
        var old = vm.Rows.Single(r => r.Entry.Name == "古い板");
        Assert.False(old.Selectable);
        vm.Selected = old;
        Assert.False(vm.CanSwitch);
    }

    [Fact]
    public async Task 切り替えの最中と休止へ向かう間は押せない()
    {
        var vm = Picker([Board("A", 8 * GiB, current: true), Board("B", 12 * GiB)], []);
        await vm.RefreshAsync();
        vm.Selected = vm.Rows.Single(r => r.Entry.Name == "B");
        Assert.True(vm.CanSwitch);

        vm.ApplyControl(ControlContract.StateSwitching, null, "id-B");
        Assert.False(vm.CanSwitch);
        vm.ApplyControl(ControlContract.StateSuspending, null, "id-B");
        Assert.False(vm.CanSwitch);

        // 切り替えが済んだ＝いまの板が B になり、B を選んでいる間は押せない。
        vm.ApplyControl(ControlContract.StateSwitching, null, "id-B");
        vm.ApplyControl(ControlContract.StateReady, "id-B", "id-B");
        Assert.Equal(UiStrings.GpuPickerSwitched, vm.Message);
        Assert.Equal("いま使っている GPU：B", vm.CurrentText);
        Assert.False(vm.CanSwitch);
        vm.Selected = vm.Rows.Single(r => r.Entry.Name == "A");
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
        vm.Selected = vm.Rows.Single(r => r.Entry.Name == "RTX 3090");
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
}
