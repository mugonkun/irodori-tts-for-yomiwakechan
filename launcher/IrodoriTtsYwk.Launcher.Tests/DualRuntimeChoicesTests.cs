using System;
using System.IO;
using IrodoriTtsYwk.Launcher.Contracts;
using IrodoriTtsYwk.Launcher.Services.Gpu;
using IrodoriTtsYwk.Launcher.ViewModels;
using Xunit;

namespace IrodoriTtsYwk.Launcher.Tests;

/// <summary>
/// 両対応版（裁定 168-2 の乙）＝<b>素性（どのインストーラで入れたか）と、動かし方（どの実行系か）を切り離す</b>。
/// 台帳は全部入る。素性は印か導入先の名で決まり、動かし方は在る GPU から出る。
/// </summary>
public sealed class DualRuntimeChoicesTests : IDisposable
{
    private static readonly string[] Unified =
        ["models", "python-embed", "runtime-cpu", "runtime-cu126", "runtime-cu130", "runtime-rocm-gfx1151", "vc_redist"];

    private static readonly string[] CudaOnly = ["models", "runtime-cpu", "runtime-cu126", "runtime-cu130"];

    private static readonly string[] RadeonOnly = ["models", "runtime-cpu", "runtime-rocm-gfx1151"];

    private readonly string _root = Path.Combine(Path.GetTempPath(), "ywk-dual-" + Guid.NewGuid().ToString("N"));

    public DualRuntimeChoicesTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    // ---- 動かし方は在る GPU から ----------------------------------------------

    [Fact]
    public void 両対応の樹でRTXだけの機体はRTX用とCPUだけ()
    {
        var choices = ReleaseFlavors.RuntimeChoices(Unified, hasNvidia: true, hasAmd: false);
        Assert.Equal(["cu130", "cu126", "cpu"], choices);
        Assert.Equal("cu130", VariantRecommendation.Recommend(choices, new DriverProbe("610.88", 1, true)));
        Assert.Equal("cu126", VariantRecommendation.Recommend(choices, new DriverProbe("537.58", 1, true)));
    }

    [Fact]
    public void 両対応の樹でRadeonだけの機体はRadeon用とCPUだけ()
    {
        var choices = ReleaseFlavors.RuntimeChoices(Unified, hasNvidia: false, hasAmd: true);
        Assert.Equal(["rocm-gfx1151", "cpu"], choices);
        Assert.Equal("rocm-gfx1151", VariantRecommendation.Recommend(choices, DriverProbe.Unknown));
    }

    [Fact]
    public void 両対応の樹で両方在る機体は全部出て初めの選びはRTX()
    {
        var choices = ReleaseFlavors.RuntimeChoices(Unified, hasNvidia: true, hasAmd: true);
        Assert.Equal(["cu130", "cu126", "rocm-gfx1151", "cpu"], choices);

        // ドライバが読めていれば RTX 用（司令官の裁定待ち・返事までの初めの選び）。
        Assert.Equal("cu130", VariantRecommendation.Recommend(choices, new DriverProbe("610.88", 1, true)));

        // RTX のドライバが下限に届かない回は、CPU ではなく Radeon 用へ。
        Assert.Equal("rocm-gfx1151", VariantRecommendation.Recommend(choices, new DriverProbe("400.00", 1, true)));

        // NVIDIA の道具が答えない回（版が読めない）も Radeon 用へ。
        Assert.Equal("rocm-gfx1151", VariantRecommendation.Recommend(choices, new DriverProbe(null, 0, true, "読めない")));
    }

    [Fact]
    public void 両対応の樹でGPUを調べられなかった回は全部を出す()
    {
        Assert.Equal(
            ["cu130", "cu126", "rocm-gfx1151", "cpu"],
            ReleaseFlavors.RuntimeChoices(Unified, hasNvidia: null, hasAmd: null));
    }

    [Fact]
    public void 両対応の樹でどちらも居ない機体はCPUだけ()
    {
        Assert.Equal(["cpu"], ReleaseFlavors.RuntimeChoices(Unified, hasNvidia: false, hasAmd: false));
    }

    [Fact]
    public void 片方の台帳しか無い樹は今までどおりでGPUを見ない()
    {
        // RTX 版の樹に AMD の板しか無くても、選択肢は今までの RTX 版の 3 つ。
        Assert.Equal(["cu130", "cu126", "cpu"], ReleaseFlavors.RuntimeChoices(CudaOnly, hasNvidia: false, hasAmd: true));
        Assert.Equal(["rocm-gfx1151", "cpu"], ReleaseFlavors.RuntimeChoices(RadeonOnly, hasNvidia: true, hasAmd: false));

        Assert.False(ReleaseFlavors.HasBothFamilies(CudaOnly));
        Assert.False(ReleaseFlavors.HasBothFamilies(RadeonOnly));
        Assert.True(ReleaseFlavors.HasBothFamilies(Unified));
    }

    [Fact]
    public void Radeon用しか選べない回の勧めは今までどおりRadeon用()
    {
        Assert.Equal(
            "rocm-gfx1151",
            VariantRecommendation.Recommend(["rocm-gfx1151", "cpu"], new DriverProbe("610.88", 1, true)));
    }

    // ---- 素性は印か導入先の名から ----------------------------------------------

    private string Tree(string name, string[] ledgers, string? marker)
    {
        var dir = Path.Combine(_root, name);
        Directory.CreateDirectory(Path.Combine(dir, "ledger"));
        foreach (var ledger in ledgers)
        {
            File.WriteAllText(Path.Combine(dir, "ledger", ledger + ".json"), "{}");
        }

        if (marker is not null)
        {
            File.WriteAllText(Path.Combine(dir, ReleaseFlavors.MarkerFileName), marker);
        }

        return dir;
    }

    [Theory]
    [InlineData("radeon\n", ReleaseFlavor.Radeon)]
    [InlineData(" CUDA ", ReleaseFlavor.Cuda)]
    public void 印が在ればそれが素性(string marker, ReleaseFlavor expected)
    {
        var dir = Tree("app", Unified, marker);
        Assert.True(ReleaseFlavors.TryDetectFromMarker(dir, out var flavor));
        Assert.Equal(expected, flavor);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("both")]
    public void 印が無い読めない知らない語なら決めない(string? marker)
    {
        var dir = Tree("app", Unified, marker);
        Assert.False(ReleaseFlavors.TryDetectFromMarker(dir, out _));
    }

    [Fact]
    public void 両方の台帳が在る樹では台帳は素性を語らない()
    {
        var unified = Tree("unified", Unified, null);
        Assert.False(ReleaseFlavors.TryDetectFrom(Path.Combine(unified, "ledger"), out _));

        // 片方しか無い旧い形の樹は、今までどおり台帳で決まる。
        var radeon = Tree("old-radeon", RadeonOnly, null);
        Assert.True(ReleaseFlavors.TryDetectFrom(Path.Combine(radeon, "ledger"), out var flavor));
        Assert.Equal(ReleaseFlavor.Radeon, flavor);

        var cuda = Tree("old-cuda", CudaOnly, null);
        Assert.True(ReleaseFlavors.TryDetectFrom(Path.Combine(cuda, "ledger"), out flavor));
        Assert.Equal(ReleaseFlavor.Cuda, flavor);
    }

    [Fact]
    public void 両対応の樹は導入先の名で素性が決まる()
    {
        // 乙＝導入先の名は今の 2 つのまま（irodori-tts-ywk-cuda／-radeon）。
        var radeon = Tree("irodori-tts-ywk-radeon", Unified, null);
        Assert.True(ReleaseFlavors.TryDetectFromDirectoryName(radeon, out var flavor));
        Assert.Equal(ReleaseFlavor.Radeon, flavor);

        var cuda = Tree("irodori-tts-ywk-cuda", Unified, null);
        Assert.True(ReleaseFlavors.TryDetectFromDirectoryName(cuda, out flavor));
        Assert.Equal(ReleaseFlavor.Cuda, flavor);
    }

    // ---- 題に版の名札を付けない -------------------------------------------------

    [Fact]
    public void 窓の題は版の名札なし()
    {
        foreach (var flavor in new[] { ReleaseFlavor.Cuda, ReleaseFlavor.Radeon })
        {
            Assert.Equal("irodori-TTS for 読み分けちゃん", ReleaseFlavors.AppTitle(flavor));
            Assert.Equal("はじめの準備", ReleaseFlavors.WizardTitle(flavor));
            Assert.DoesNotContain("ROCm", AboutViewModel.VersionText(flavor), StringComparison.Ordinal);
            Assert.DoesNotContain("CUDA", AboutViewModel.VersionText(flavor), StringComparison.Ordinal);
        }
    }
}
