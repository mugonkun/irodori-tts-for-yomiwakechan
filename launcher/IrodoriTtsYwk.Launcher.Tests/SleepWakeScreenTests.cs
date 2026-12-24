using System.Threading.Tasks;
using IrodoriTtsYwk.Launcher.Contracts;
using IrodoriTtsYwk.Launcher.Services.Control;
using IrodoriTtsYwk.Launcher.Services.Gpu;
using IrodoriTtsYwk.Launcher.ViewModels;
using Xunit;

namespace IrodoriTtsYwk.Launcher.Tests;

/// <summary>
/// ランチャの画面の<b>休止と再開</b>（両対応版・司令官の裁定 2026-12-24）。
/// 言葉は「休止」「再開」・休止はその場で 1 段ひらいて確かめる・再開は 1 押し・処理中は押せない・
/// 押した後は経過の秒数（残りの秒数や割合は出さない）。
/// </summary>
public sealed class SleepWakeScreenTests
{
    private static StatusViewModel Vm(out int sleeps)
    {
        var count = 0;
        var vm = new StatusViewModel(static () => Task.CompletedTask, static () => Task.CompletedTask)
        {
            SleepAction = () =>
            {
                count++;
                return Task.CompletedTask;
            },
        };
        sleeps = 0;
        _counter = () => count;
        return vm;
    }

    private static System.Func<int> _counter = static () => 0;

    // ---- 帯（純関数） -------------------------------------------------------

    [Fact]
    public void 休止中は名乗りと理由と再開の1手()
    {
        var line = BandText.For(
            ServerState.Stopped, null, new BandContext(UserStopped: true, ControlState: ControlContract.StateSleeping));

        Assert.Equal(BandSeverity.Neutral, line.Severity);
        Assert.Equal("休止中", line.Headline);
        Assert.Equal(BandText.SleepingWhy, line.Reason);
        Assert.Equal("再開（VRAM を確保）", line.ActionLabel);
        Assert.Equal(BandActionKind.Wake, line.Action);
    }

    [Fact]
    public void 休止へ向かう間は経過の秒数だけで1手は出さない()
    {
        var line = BandText.For(
            ServerState.Ready, null, new BandContext(ControlState: ControlContract.StateSuspending, ElapsedSeconds: 3));

        Assert.Equal("休止の処理中…（経過 3 秒）", line.Headline);
        Assert.Equal(BandActionKind.None, line.Action);
        Assert.Null(line.ActionLabel);

        // 子が止まった後（Stopped）も、済むまでは同じ名乗りのまま（「止まっています」と出さない）。
        var stopped = BandText.For(
            ServerState.Stopped, null,
            new BandContext(UserStopped: true, ControlState: ControlContract.StateSuspending, ElapsedSeconds: 4));
        Assert.Equal("休止の処理中…（経過 4 秒）", stopped.Headline);
        Assert.Equal(BandActionKind.None, stopped.Action);
    }

    [Fact]
    public void 切り替えの間は切り替えていると名乗る()
    {
        var line = BandText.For(
            ServerState.Listening, null, new BandContext(ControlState: ControlContract.StateSwitching, ElapsedSeconds: 12));

        Assert.Equal("GPU を切り替えています…（経過 12 秒）", line.Headline);
        Assert.Equal(BandActionKind.None, line.Action);
    }

    [Fact]
    public void 再開の途中は今までの準備の名乗り()
    {
        var line = BandText.For(
            ServerState.Listening, null, new BandContext(ControlState: ControlContract.StateLoading, ElapsedSeconds: 7));
        Assert.Equal("準備しています…（7 秒）", line.Headline);
    }

    [Fact]
    public void 再開を押した直後は止まっていますと出さない()
    {
        var line = BandText.For(
            ServerState.Stopped, null,
            new BandContext(UserStopped: true, ControlState: ControlContract.StateLoading, ElapsedSeconds: 1));
        Assert.Equal("準備しています…（1 秒）", line.Headline);
        Assert.Equal(BandActionKind.None, line.Action);

        var resuming = BandText.For(
            ServerState.Stopped, null,
            new BandContext(UserStopped: true, ControlState: ControlContract.StateLoading, ElapsedSeconds: 1, Resuming: true));
        Assert.Equal("再開の準備中…（経過 1 秒）", resuming.Headline);
        Assert.Equal("声を読み込んでいます。再開には 30 秒〜1 分ほどかかります。", resuming.Reason);

        var vm = Vm(out _);
        vm.ApplyState(ServerState.Ready, null);
        vm.ApplyControl(ControlContract.StateSuspending);
        Assert.Equal("休止の処理中…", vm.StateText);
        vm.ApplyState(ServerState.Stopped, null);
        vm.ApplyControl(ControlContract.StateSleeping);
        Assert.Equal("休止中", vm.StateText);

        // 休止中から読み込みへ＝再開。初めての起動の字（「初めてのとき…数分」）は出さない。
        vm.ApplyControl(ControlContract.StateLoading);
        Assert.Equal("再開の準備中…", vm.StateText);
        Assert.True(vm.PreparingTicker.IsRunning);
        Assert.StartsWith("再開の準備中…", vm.BandStateText, System.StringComparison.Ordinal);
        Assert.Equal(BandText.ResumingWhy, vm.BandReasonText);
        Assert.False(vm.HasBandAction);

        vm.ApplyState(ServerState.Starting, null);
        Assert.StartsWith("再開の準備中…", vm.BandStateText, System.StringComparison.Ordinal);
        vm.ApplyState(ServerState.Listening, null);
        Assert.StartsWith("再開の準備中…", vm.BandStateText, System.StringComparison.Ordinal);
        Assert.Equal(BandText.ResumingWhy, vm.BandReasonText);
        Assert.DoesNotContain("初めて", vm.BandReasonText, System.StringComparison.Ordinal);

        vm.ApplyState(ServerState.Ready, null);
        vm.ApplyControl(ControlContract.StateReady);
        Assert.Equal("使えます", vm.BandStateText);
    }

    [Fact]
    public void 口の状態が無ければ帯は今までどおり()
    {
        Assert.Equal(BandText.Ready, BandText.For(ServerState.Ready, null).Headline);
        Assert.Equal(
            BandText.StoppedByUser,
            BandText.For(ServerState.Stopped, null, new BandContext(UserStopped: true)).Headline);
        Assert.Equal(
            BandText.StoppedByUser,
            BandText.For(
                ServerState.Stopped, null,
                new BandContext(UserStopped: true, ControlState: ControlContract.StateStopped)).Headline);
    }

    [Fact]
    public void 休止中に落ちた回は失敗の説明が勝つ()
    {
        // sleeping は子が Stopped の回にだけ名乗る＝Failed の理由を隠さない。
        var line = BandText.For(
            ServerState.Failed, "サーバが異常終了した（終了コード 1）。",
            new BandContext(ControlState: ControlContract.StateSleeping));
        Assert.Equal(BandSeverity.Bad, line.Severity);
    }

    // ---- 画面の手 -----------------------------------------------------------

    [Fact]
    public void 休止の釦は声が載っている間だけ出る()
    {
        var vm = Vm(out _);
        Assert.False(vm.SleepButtonVisible);

        vm.ApplyState(ServerState.Starting, null);
        Assert.False(vm.SleepButtonVisible);
        vm.ApplyState(ServerState.Listening, null);
        Assert.False(vm.SleepButtonVisible);

        vm.ApplyState(ServerState.Ready, null);
        Assert.True(vm.SleepButtonVisible);
        vm.ApplyState(ServerState.Warming, null);
        Assert.True(vm.SleepButtonVisible);

        vm.ApplyState(ServerState.Failed, "なにか");
        Assert.False(vm.SleepButtonVisible);
    }

    [Fact]
    public void 手が差さっていなければ釦は出ない()
    {
        var vm = new StatusViewModel(static () => Task.CompletedTask, static () => Task.CompletedTask);
        vm.ApplyState(ServerState.Ready, null);
        Assert.False(vm.CanSleep);
        Assert.False(vm.SleepButtonVisible);
    }

    [Fact]
    public async Task 休止はその場で1段ひらいて確かめてから頼む()
    {
        var vm = Vm(out _);
        vm.ApplyState(ServerState.Ready, null);

        vm.OpenSleepConfirm();
        Assert.True(vm.SleepConfirmOpen);
        Assert.False(vm.SleepButtonVisible);
        Assert.Equal(0, _counter());

        vm.SleepConfirmOpen = false; // 〔やめる〕
        Assert.True(vm.SleepButtonVisible);
        Assert.Equal(0, _counter());

        vm.OpenSleepConfirm();
        await vm.ConfirmSleepAsync();
        Assert.False(vm.SleepConfirmOpen);
        Assert.Equal(1, _counter());
    }

    [Fact]
    public void 処理中は休止の釦も確かめの段も出ない()
    {
        var vm = Vm(out _);
        vm.ApplyState(ServerState.Ready, null);
        vm.OpenSleepConfirm();

        vm.ApplyControl(ControlContract.StateSuspending);
        Assert.False(vm.SleepConfirmOpen);
        Assert.False(vm.SleepButtonVisible);
        Assert.StartsWith("休止の処理中…", vm.BandStateText, System.StringComparison.Ordinal);
        Assert.False(vm.HasBandAction);
        Assert.True(vm.PreparingTicker.IsRunning);

        vm.ApplyState(ServerState.Stopped, null);
        Assert.True(vm.PreparingTicker.IsRunning);
        Assert.StartsWith("休止の処理中…", vm.BandStateText, System.StringComparison.Ordinal);

        vm.ApplyControl(ControlContract.StateSleeping);
        Assert.False(vm.PreparingTicker.IsRunning);
        Assert.Equal("休止中", vm.BandStateText);
        Assert.Equal(BandActionKind.Wake, vm.BandAction);
        Assert.Equal(UiStrings.WakeButton, vm.BandActionText);
        Assert.False(vm.SleepButtonVisible);
    }

    [Fact]
    public void 使えなくなったら開いていた確かめの段は畳まれる()
    {
        var vm = Vm(out _);
        vm.ApplyState(ServerState.Ready, null);
        vm.OpenSleepConfirm();

        vm.ApplyState(ServerState.Failed, "サーバが異常終了した。");
        Assert.False(vm.SleepConfirmOpen);
    }

    [Fact]
    public void 確かめの1行は空く量が判るときだけ数を添える()
    {
        Assert.Equal(UiStrings.SleepConfirmLine, StatusViewModel.DescribeSleepConfirm(null));
        Assert.Equal(UiStrings.SleepConfirmLine, StatusViewModel.DescribeSleepConfirm([]));
        Assert.Equal(
            UiStrings.SleepConfirmLine,
            StatusViewModel.DescribeSleepConfirm([new OsGpuMemoryRow("0x1", "GPU", 50_000_000, null, null)]));

        var line = StatusViewModel.DescribeSleepConfirm(
        [
            new OsGpuMemoryRow("0x1", "GPU", 4_400_000_000, null, null),
            new OsGpuMemoryRow("0x2", "GPU", 100_000_000, null, null),
        ]);
        Assert.Equal("GPU のメモリを約 4.5 GB 空けます。再開には 30 秒〜1 分かかります。", line);
        Assert.Contains("別の声で読みます", UiStrings.SleepConfirmEstimate, System.StringComparison.Ordinal);
        Assert.StartsWith("読み分けちゃん2 で使っているときは", UiStrings.SleepConfirmEstimate, System.StringComparison.Ordinal);
    }

    [Fact]
    public void 確かめをひらいている間は理由の1行が同じ場所を譲る()
    {
        var vm = Vm(out _);
        vm.ApplyState(ServerState.Ready, null);
        vm.ApplyRuntimeStamp("動かすための一式が新しくなっています。");
        Assert.True(vm.HasBandReason);
        Assert.True(vm.ReasonVisible);

        vm.OpenSleepConfirm();
        Assert.False(vm.ReasonVisible);
        vm.SleepConfirmOpen = false;
        Assert.True(vm.ReasonVisible);
    }

    [Fact]
    public void 再開の案内は使える間だけ出て呼ばれ始めたら消える()
    {
        var vm = Vm(out _);
        vm.ShowWakeHint();
        Assert.False(vm.WakeHintVisible); // まだ使える状態ではない

        vm.ApplyState(ServerState.Ready, null);
        vm.ShowWakeHint();
        Assert.True(vm.WakeHintVisible);

        vm.ApplyHost(fieldPresent: true, busy: false);
        Assert.True(vm.WakeHintVisible);
        vm.ApplyHost(fieldPresent: true, busy: true); // 読み分けちゃん2 がまた呼び始めた
        Assert.False(vm.WakeHintVisible);

        vm.ShowWakeHint();
        vm.DismissWakeHint(); // ［×］
        Assert.False(vm.WakeHintVisible);

        vm.ShowWakeHint();
        vm.ApplyControl(ControlContract.StateSuspending);
        Assert.False(vm.WakeHintVisible);
    }

    [Fact]
    public void 休止へ向かう間は使われていますと出さない()
    {
        Assert.Equal(string.Empty, BandText.HostLine(ServerState.Ready, true, true, true, controlBusy: true));
        Assert.Equal(BandText.HostBusy, BandText.HostLine(ServerState.Ready, true, true, true));

        var vm = Vm(out _);
        vm.ApplyState(ServerState.Ready, null);
        vm.ApplyHost(fieldPresent: true, busy: true);
        Assert.Equal(BandText.HostBusy, vm.BandHostText);
        vm.ApplyControl(ControlContract.StateSuspending);
        Assert.True(vm.IsControlBusy);
        Assert.Equal(string.Empty, vm.BandHostText);
    }

    [Fact]
    public void 言葉は休止と再開()
    {
        Assert.Equal("休止（VRAM を解放）", UiStrings.SleepButton);
        Assert.Equal("再開（VRAM を確保）", UiStrings.WakeButton);
        Assert.Contains("［ソフト再検出 ↻］", UiStrings.WakeHostHint, System.StringComparison.Ordinal);
        Assert.Contains("「ステータス」", UiStrings.WakeHostHint, System.StringComparison.Ordinal);
    }

    // ---- 出所 ---------------------------------------------------------------

    [Fact]
    public void 画面から頼んだ休止の出所はlauncher_ui()
    {
        var tracker = new ControlStateTracker();
        tracker.NoteLocalStart(null);
        tracker.OnServerState(ServerState.Ready, null);

        var changes = 0;
        tracker.Changed += (_, _) => changes++;

        Assert.True(tracker.TryBegin(
            ControlContract.KindSleep, null, ControlContract.PhaseDraining, out _, ControlContract.ByLauncherUi));
        Assert.Equal(ControlContract.StateSuspending, tracker.State);
        Assert.True(changes > 0);

        tracker.OnServerState(ServerState.Stopped, null);
        tracker.Finish(null);

        var snapshot = tracker.Snapshot("v", new ControlMemory(null, null), new ControlServer(18088, null));
        Assert.Equal(ControlContract.StateSleeping, snapshot.State);
        Assert.Equal(ControlContract.ByLauncherUi, snapshot.ChangedBy);
    }
}
