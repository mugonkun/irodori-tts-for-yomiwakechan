using System.Collections.Generic;
using IrodoriTtsYwk.Launcher.Services.Gpu;
using Xunit;

namespace IrodoriTtsYwk.Launcher.Tests;

/// <summary>
/// 〔結果の知らせ方〕に載せる Radeon のドライバの版（<see cref="DisplayDriverRegistry"/>）。
/// 版の無い報告は、画面の暗転やドライバの時間切れの切り分けに使えない。
/// </summary>
public class DisplayDriverRegistryTests
{
    private static readonly IReadOnlyList<DisplayDriverInfo> Drivers =
    [
        new("MS Idd Device", "10.50.47.889", null),
        new("AMD Radeon(TM) 8060S Graphics", "32.0.32031.5009", "26.12.1"),
        new("NVIDIA GeForce RTX 3090", "32.0.16.1088", null),
        new("AMD Radeon RX 7600", "32.0.32031.5009", "26.12.1"),
        new("AMD Radeon RX 6600", "31.0.24033.1003", null),
        new("AMD Radeon RX 5700", null, "24.9.1"),
    ];

    [Fact]
    public void 短いまとめには_AMDのソフトの版を載せる()
    {
        Assert.Equal("26.12.1", DisplayDriverRegistry.ShortVersion(Drivers, "AMD Radeon RX 7600"));
    }

    [Fact]
    public void AMDのソフトの版が無ければ_Windowsの版を載せる()
    {
        Assert.Equal("31.0.24033.1003", DisplayDriverRegistry.ShortVersion(Drivers, "AMD Radeon RX 6600"));
    }

    [Fact]
    public void 保存するファイルには_両方の版を載せる()
    {
        Assert.Equal("26.12.1（32.0.32031.5009）", DisplayDriverRegistry.FullVersion(Drivers, "AMD Radeon RX 7600"));
        Assert.Equal("31.0.24033.1003", DisplayDriverRegistry.FullVersion(Drivers, "AMD Radeon RX 6600"));
        Assert.Equal("24.9.1", DisplayDriverRegistry.FullVersion(Drivers, "AMD Radeon RX 5700"));
    }

    [Fact]
    public void 板の名前は_前後の空白と大文字小文字を気にせず合わせる()
    {
        Assert.Equal("26.12.1", DisplayDriverRegistry.ShortVersion(Drivers, "  amd radeon rx 7600 "));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("AMD Radeon RX 7600 XT")]
    public void 同じ名前の板が無ければ_載せない(string? name)
    {
        Assert.Null(DisplayDriverRegistry.ShortVersion(Drivers, name));
        Assert.Null(DisplayDriverRegistry.FullVersion(Drivers, name));
    }

    [Fact]
    public void この機体の控えは_例外なく読める()
    {
        // 中身は機体ごとに違うので、形だけを確かめる（名前の無い行を返さない）。
        var found = DisplayDriverRegistry.Read();
        Assert.All(found, driver => Assert.False(string.IsNullOrWhiteSpace(driver.Description)));
    }
}
