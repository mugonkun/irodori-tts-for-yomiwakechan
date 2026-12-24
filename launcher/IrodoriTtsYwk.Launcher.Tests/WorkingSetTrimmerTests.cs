using System;
using IrodoriTtsYwk.Launcher.Services;
using Xunit;

namespace IrodoriTtsYwk.Launcher.Tests;

/// <summary>裁定 170＝起動の時にだけ触ったメモリを Windows に返す。</summary>
public sealed class WorkingSetTrimmerTests
{
    [Fact]
    public void 止められていなければ自分のメモリを返せる()
    {
        if (!WorkingSetTrimmer.Enabled)
        {
            return; // 試験を回す環境が YWK_TRIM_WORKING_SET=0 の時
        }

        Assert.True(WorkingSetTrimmer.TrimNow());
    }

    [Fact]
    public void 止める名はwrapperと同じ()
    {
        // server/ywk_server.py の trim_working_set() が読む名と揃える（片方だけ止まる事故を作らない）。
        Assert.Equal("YWK_TRIM_WORKING_SET", WorkingSetTrimmer.SwitchVariable);
    }
}
