using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using IrodoriTtsYwk.Launcher.Contracts;
using IrodoriTtsYwk.Launcher.Services.Gpu;
using IrodoriTtsYwk.Launcher.Services.Logging;
using IrodoriTtsYwk.Launcher.Services.Server;
using IrodoriTtsYwk.Launcher.ViewModels;
using Xunit;

namespace IrodoriTtsYwk.Launcher.Tests;

/// <summary>
/// v2.0.12＝<b>2026-12-22 の事故</b>の手当て（裁定 2026-12-23「道連れで、その後は代替エンジンに。」
/// 「親の見張りを足す」）。
/// <para>
/// 事故＝このアプリが未処理の例外で落ち、起こした <c>python.exe</c> だけが残った。残った個体は
/// <c>/health</c> に 200 を返し続け、合成だけが 500 になった。ここで釘付けするのは 4 つ＝
/// ⑴ <b>道連れの箱</b>（Job Object）⑵ 入れられなかった回も起動は続き、理由がログに 1 行出る
/// ⑶ 前の回の残りが口を塞いでいた回の<b>名指しの文</b> ⑷ 未処理の例外が檔に残る。
/// </para>
/// <para><b>実機・実 GPU には触れない</b>（子は <c>cmd.exe</c> だけ）。</para>
/// </summary>
public sealed class V2012ChildProcessJobTests
{
    [Fact]
    public async Task 箱を閉じると中の子が終わる()
    {
        using var child = StartLongRunningChild();
        try
        {
            var job = new ChildProcessJob();
            Assert.Null(job.Assign(child));
            Assert.False(child.HasExited);

            // ハンドルが閉じる＝このアプリが消えたときに OS がする事と同じ。
            job.Dispose();

            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await child.WaitForExitAsync(limit.Token);
            Assert.True(child.HasExited);
        }
        finally
        {
            KillQuietly(child);
        }
    }

    [Fact]
    public async Task 子が起こした孫も一緒に終わる()
    {
        // cmd が ping を子に持つ形＝Job に入れた後で起きた孫は自動で同じ Job に入る。
        using var child = StartLongRunningChild();
        try
        {
            using var job = new ChildProcessJob();
            Assert.Null(job.Assign(child));

            var grandchildren = await WaitForChildrenAsync(child.Id);
            job.Dispose();

            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await child.WaitForExitAsync(limit.Token);
            foreach (var pid in grandchildren)
            {
                Assert.True(await GoneAsync(pid), "孫 pid " + pid + " が残った");
            }
        }
        finally
        {
            KillQuietly(child);
        }
    }

    [Fact]
    public void 同じ子を2度入れても失敗にならない()
    {
        using var child = StartLongRunningChild();
        try
        {
            using var job = new ChildProcessJob();
            Assert.Null(job.Assign(child));
            Assert.Null(job.Assign(child)); // 起こす口と ServerProcess の両方が呼ぶ
        }
        finally
        {
            KillQuietly(child);
        }
    }

    [Fact]
    public void もう終わった子は理由なしで通す()
    {
        using var child = Process.Start(Cmd("exit 0"))!;
        child.WaitForExit(5000);

        using var job = new ChildProcessJob();
        Assert.Null(job.Assign(child));
    }

    [Fact]
    public void 畳んだ箱は理由を返すだけで投げない()
    {
        using var child = StartLongRunningChild();
        try
        {
            var job = new ChildProcessJob();
            job.Dispose();
            Assert.NotNull(job.Assign(child));
            Assert.False(child.HasExited);
        }
        finally
        {
            KillQuietly(child);
        }
    }

    [Fact]
    public void 起きていないProcessを渡されても投げない()
    {
        using var never = new Process { StartInfo = Cmd("exit 0") };
        using var job = new ChildProcessJob();
        Assert.NotNull(job.Assign(never));
    }

    [Fact]
    public void 起こす口を通った子は本物の箱に入っている()
    {
        // **配線そのもの**を見る＝`ProcessRunner` から `ChildProcessJob.Shared.Assign` を外すと落ちる。
        using var child = new Process { StartInfo = Cmd("ping -n 60 127.0.0.1 >nul") };
        try
        {
            Assert.True(ProcessRunner.StartWithoutHardErrorBox(child));
            Assert.True(ChildProcessJob.Shared.Contains(child));
        }
        finally
        {
            KillQuietly(child);
        }
    }

    [Fact]
    public void 口を通っていない子は箱に入っていない()
    {
        using var child = StartLongRunningChild();
        try
        {
            using var job = new ChildProcessJob();
            Assert.False(job.Contains(child));       // 箱がまだ無い
            Assert.False(ChildProcessJob.Shared.Contains(child));
            Assert.Null(job.Assign(child));
            Assert.True(job.Contains(child));
        }
        finally
        {
            KillQuietly(child);
        }
    }

    internal static Process StartLongRunningChild() =>
        Process.Start(Cmd("ping -n 60 127.0.0.1 >nul"))!;

    internal static ProcessStartInfo Cmd(string command)
    {
        var info = new ProcessStartInfo
        {
            FileName = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe"),
            WorkingDirectory = Path.GetTempPath(),
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        info.ArgumentList.Add("/c");
        info.ArgumentList.Add(command);
        return info;
    }

    internal static void KillQuietly(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (InvalidOperationException)
        {
        }
        catch (System.ComponentModel.Win32Exception)
        {
        }
        catch (AggregateException)
        {
        }
    }

    /// <summary>親 pid が <paramref name="parent"/> の PING.EXE を待って数える（cmd が起こすまで少し掛かる）。</summary>
    internal static async Task<IReadOnlyList<int>> WaitForChildrenAsync(int parent)
    {
        for (var attempt = 0; attempt < 50; attempt++)
        {
            var found = new List<int>();
            foreach (var candidate in Process.GetProcessesByName("PING"))
            {
                using (candidate)
                {
                    if (ParentOf(candidate) == parent)
                    {
                        found.Add(candidate.Id);
                    }
                }
            }

            if (found.Count > 0)
            {
                return found;
            }

            await Task.Delay(100);
        }

        throw new Xunit.Sdk.XunitException("cmd.exe が ping を起こさなかった。");
    }

    private static int? ParentOf(Process process)
    {
        try
        {
            var info = new ProcessBasicInformation();
            return NtQueryInformationProcess(process.Handle, 0, ref info, System.Runtime.InteropServices.Marshal.SizeOf(info), out _) == 0
                ? (int)info.InheritedFromUniqueProcessId
                : null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    private static async Task<bool> GoneAsync(int pid)
    {
        for (var attempt = 0; attempt < 50; attempt++)
        {
            try
            {
                using var process = Process.GetProcessById(pid);
                if (process.HasExited)
                {
                    return true;
                }
            }
            catch (ArgumentException)
            {
                return true; // その pid のプロセスはもう無い
            }
            catch (InvalidOperationException)
            {
                return true;
            }

            await Task.Delay(100);
        }

        return false;
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct ProcessBasicInformation
    {
        public IntPtr Reserved1;
        public IntPtr PebBaseAddress;
        public IntPtr Reserved2a;
        public IntPtr Reserved2b;
        public IntPtr UniqueProcessId;
        public IntPtr InheritedFromUniqueProcessId;
    }

    [System.Runtime.InteropServices.DllImport("ntdll.dll")]
    private static extern int NtQueryInformationProcess(
        IntPtr processHandle,
        int processInformationClass,
        ref ProcessBasicInformation processInformation,
        int processInformationLength,
        out int returnLength);
}

/// <summary>v2.0.12＝<see cref="ServerProcess"/> の側の配線（道連れ・親の見張り・塞がりの名指し）。</summary>
public sealed class V2012ServerProcessTests
{
    [Fact]
    public async Task 起こした子は道連れの箱へ渡される()
    {
        var assigned = new List<int>();
        await using var server = new ServerProcess(
            new FixedPort(free: true),
            new FixedProbe(null),
            TimeSpan.FromMilliseconds(20),
            TimeSpan.FromMilliseconds(50),
            null,
            _ => V2012ChildProcessJobTests.Cmd("ping -n 30 127.0.0.1 >nul"),
            assignToJob: process =>
            {
                assigned.Add(process.Id);
                return null;
            });

        var lines = Capture(server);
        var result = await server.StartAsync(Request(18097), CancellationToken.None);

        Assert.Single(assigned);
        Assert.Equal(result.ProcessId, assigned[0]);
        Assert.DoesNotContain(lines, line => line.Contains("繋ぎ留められませんでした", StringComparison.Ordinal));
    }

    [Fact]
    public async Task 箱に入れられなくても起動は続き理由が1行出る()
    {
        await using var server = new ServerProcess(
            new FixedPort(free: true),
            new FixedProbe(null),
            TimeSpan.FromMilliseconds(20),
            TimeSpan.FromMilliseconds(50),
            null,
            _ => V2012ChildProcessJobTests.Cmd("ping -n 30 127.0.0.1 >nul"),
            assignToJob: _ => "AssignProcessToJobObject が失敗しました（5）。");

        var lines = Capture(server);
        var result = await server.StartAsync(Request(18096), CancellationToken.None);

        // 子は起きた（ready に誰も答えないので期限で終わる＝箱のせいで断ってはいない）。
        Assert.NotNull(result.ProcessId);
        Assert.DoesNotContain("繋ぎ留め", result.FailureReason ?? string.Empty, StringComparison.Ordinal);
        Assert.Single(lines, line =>
            line.Contains("繋ぎ留められませんでした（AssignProcessToJobObject", StringComparison.Ordinal));
    }

    [Fact]
    public void 子の環境にこのアプリのpidが載る()
    {
        var info = ServerProcess.BuildStartInfo(Request(18095));

        Assert.Equal(
            Environment.ProcessId.ToString(CultureInfo.InvariantCulture),
            info.Environment[ServerEnvironment.ParentPid]);
        Assert.Equal("YWK_PARENT_PID", ServerEnvironment.ParentPid);
    }

    [Fact]
    public async Task 前の回の残りが塞いでいたら名指しで断る()
    {
        var leftover = new StatusResponse { Engine = "irodori-ywk", Pid = 12345 };
        await using var server = new ServerProcess(
            new FixedPort(free: false), new FixedProbe(leftover), inspectParent: _ => ParentState.Gone);

        var result = await server.StartAsync(Request(18088), CancellationToken.None);

        Assert.False(result.Ok);
        Assert.Equal(ServerBindFailure.LeftoverMessage(18088, 12345), result.FailureReason);
        Assert.Null(result.ProcessId); // 起こしていない・殺してもいない
    }

    [Fact]
    public async Task 持ち主が生きている個体には終了を勧めない()
    {
        // もう一方の版を開いたまま・別の窓＝同じ名乗りを返すが、その python は健全である。
        var owned = new StatusResponse { Engine = "irodori-ywk", Pid = 12345 };
        var asked = new List<int>();
        await using var server = new ServerProcess(
            new FixedPort(free: false),
            new FixedProbe(owned),
            inspectParent: pid =>
            {
                asked.Add(pid);
                return ParentState.Alive;
            });

        var result = await server.StartAsync(Request(18088), CancellationToken.None);

        Assert.Equal([12345], asked);
        Assert.Equal(ServerBindFailure.LiveOwnerMessage(18088, 12345), result.FailureReason);
        Assert.DoesNotContain("終了", result.FailureReason!, StringComparison.Ordinal);
        Assert.DoesNotContain("残", result.FailureReason!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 持ち主を確かめられない回は断定しない()
    {
        var unknown = new StatusResponse { Engine = "irodori-ywk", Pid = 12345 };
        await using var server = new ServerProcess(
            new FixedPort(free: false), new FixedProbe(unknown), inspectParent: _ => ParentState.Unknown);

        var result = await server.StartAsync(Request(18088), CancellationToken.None);

        Assert.Equal(ServerBindFailure.UncertainMessage(18088, 12345), result.FailureReason);
    }

    [Fact]
    public async Task ほかのソフトが塞いでいたら今までの文のまま()
    {
        foreach (var status in new StatusResponse?[] { null, new StatusResponse { Engine = "something-else", Pid = 12345 } })
        {
            await using var server = new ServerProcess(
                new FixedPort(free: false),
                new FixedProbe(status),
                inspectParent: _ => throw new Xunit.Sdk.XunitException("名乗りが違う相手の親は見ない"));

            var result = await server.StartAsync(Request(18088), CancellationToken.None);

            Assert.Equal(ServerBindFailure.Message(18088), result.FailureReason);
        }
    }

    [Fact]
    public async Task 訊けない相手でも今までの文で断る()
    {
        await using var throwing = new ServerProcess(new FixedPort(free: false), new ThrowingProbe());
        var first = await throwing.StartAsync(Request(18088), CancellationToken.None);
        Assert.Equal(ServerBindFailure.Message(18088), first.FailureReason);

        // 答えない相手（HTTP を話さないソフト）を待ち続けない。
        await using var hanging = new ServerProcess(new FixedPort(free: false), new HangingProbe());
        var watch = Stopwatch.StartNew();
        var second = await hanging.StartAsync(Request(18088), CancellationToken.None);
        Assert.Equal(ServerBindFailure.Message(18088), second.FailureReason);
        Assert.True(
            watch.Elapsed < ServerProcess.OccupiedPortProbeTimeout + TimeSpan.FromSeconds(3),
            "塞がりの問い合わせが " + watch.Elapsed + " 掛かった");
    }

    [Fact]
    public void 名乗りが同じだけでは残りと決めない()
    {
        var ours = new StatusResponse { Engine = "irodori-ywk", Pid = 12345 };

        // 残りと名指しするのは、親がもう居ない回だけ。
        Assert.Equal(
            ServerBindFailure.LeftoverMessage(18088, 12345),
            ServerBindFailure.Describe(18088, ours, _ => ParentState.Gone));
        Assert.Equal(
            ServerBindFailure.LiveOwnerMessage(18088, 12345),
            ServerBindFailure.Describe(18088, ours, _ => ParentState.Alive));
        Assert.Equal(
            ServerBindFailure.UncertainMessage(18088, 12345),
            ServerBindFailure.Describe(18088, ours, _ => ParentState.Unknown));

        // pid が読めない古い個体＝親を調べようが無い＝断定しない。
        Assert.Equal(
            ServerBindFailure.UncertainMessage(18088, null),
            ServerBindFailure.Describe(
                18088,
                new StatusResponse { Engine = "irodori-ywk" },
                _ => throw new Xunit.Sdk.XunitException("pid が無いのに親を見た")));

        // 名乗りが違う・答えない＝今までの文。
        foreach (var other in new StatusResponse?[] { null, new StatusResponse(), new StatusResponse { Engine = "Irodori-YWK" } })
        {
            Assert.Equal(
                ServerBindFailure.Message(18088),
                ServerBindFailure.Describe(18088, other, _ => ParentState.Gone));
        }
    }

    [Fact]
    public void 持ち主が居る回の帯は閉じる相手を言い終了を勧めない()
    {
        var band = BandText.For(ServerState.Failed, ServerBindFailure.LiveOwnerMessage(18088, 12345));

        Assert.StartsWith("もう一方の版（RTX（CUDA）／Radeon（ROCm））か、このアプリの別の窓が開いています。", band.Reason, StringComparison.Ordinal);
        Assert.Contains("そちらを閉じてから", band.Reason, StringComparison.Ordinal);
        Assert.DoesNotContain("python.exe", band.Reason, StringComparison.Ordinal);
        Assert.DoesNotContain("終了", band.Reason, StringComparison.Ordinal);
        Assert.DoesNotContain("18088", band.Reason, StringComparison.Ordinal);
        Assert.Equal(BandActionKind.OpenGuide, band.Action);
    }

    [Fact]
    public void 確かめられない回の帯はもう一方の版を先に訊く()
    {
        var band = BandText.For(ServerState.Failed, ServerBindFailure.UncertainMessage(18088, 12345));

        Assert.StartsWith("このアプリの読み上げの用意が、すでに動いています。", band.Reason, StringComparison.Ordinal);
        var ask = band.Reason!.IndexOf("開いていませんか", StringComparison.Ordinal);
        var kill = band.Reason.IndexOf("python.exe（番号 12345）", StringComparison.Ordinal);
        Assert.True(ask >= 0 && kill > ask, band.Reason);
        Assert.DoesNotContain("18088", band.Reason, StringComparison.Ordinal);

        var noPid = BandText.For(ServerState.Failed, ServerBindFailure.UncertainMessage(18088, null));
        Assert.DoesNotContain("番号", noPid.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void 残りの文は帯で言い直され番号だけが残る()
    {
        var band = BandText.For(ServerState.Failed, ServerBindFailure.LeftoverMessage(18088, 12345));

        Assert.StartsWith("前に動かした読み上げの用意が、終わらずに残っています。", band.Reason, StringComparison.Ordinal);
        Assert.Contains("python.exe（番号 12345）", band.Reason, StringComparison.Ordinal);
        Assert.DoesNotContain("18088", band.Reason, StringComparison.Ordinal);
        Assert.DoesNotContain("ほかのソフト", band.Reason, StringComparison.Ordinal);
        Assert.Equal(BandActionKind.OpenGuide, band.Action);
        Assert.False(string.IsNullOrWhiteSpace(band.ActionLabel));
    }

    [Fact]
    public void pidが読めない残りは番号なしで言う()
    {
        var band = BandText.For(ServerState.Failed, ServerBindFailure.LeftoverMessage(18088, null));

        Assert.Contains("python.exe を終了してから", band.Reason, StringComparison.Ordinal);
        Assert.DoesNotContain("番号", band.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void ほかのソフトの文は今までどおり()
    {
        var band = BandText.For(ServerState.Failed, ServerBindFailure.Message(18088));

        Assert.StartsWith(
            "ほかのソフトが、このアプリのつなぎ口（18088）を使っています。", band.Reason, StringComparison.Ordinal);
    }

    private static List<string> Capture(ServerProcess server)
    {
        var lines = new List<string>();
        server.LogLine += (_, e) =>
        {
            lock (lines)
            {
                lines.Add(e.Event.Line);
            }
        };
        return lines;
    }

    private static ServerStartRequest Request(int port) =>
        new(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe"),
            Path.GetTempPath(),
            "127.0.0.1",
            port,
            new Dictionary<string, string>(StringComparer.Ordinal),
            TimeSpan.FromMilliseconds(300))
        {
            Variant = RuntimeVariants.Cpu,
        };

    private sealed class FixedPort(bool free) : IPortProbe
    {
        public bool IsFree(string host, int port) => free;
    }

    private sealed class FixedProbe(StatusResponse? status) : IReadinessProbe
    {
        public Task<ReadinessSample> ProbeAsync(Uri baseAddress, CancellationToken cancellationToken) =>
            Task.FromResult(new ReadinessSample(status is not null, false, false, status, null));
    }

    private sealed class ThrowingProbe : IReadinessProbe
    {
        public Task<ReadinessSample> ProbeAsync(Uri baseAddress, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("boom");
    }

    private sealed class HangingProbe : IReadinessProbe
    {
        public Task<ReadinessSample> ProbeAsync(Uri baseAddress, CancellationToken cancellationToken) =>
            new TaskCompletionSource<ReadinessSample>().Task;
    }
}

/// <summary>
/// v2.0.12（検分の是正）＝つなぎ口を塞いでいる個体に<b>持ち主が居るか</b>（<see cref="ProcessParent"/>）。
/// </summary>
public sealed class V2012ProcessParentTests
{
    [Fact]
    public async Task 親が生きている子はAlive()
    {
        using var parent = V2012ChildProcessJobTests.StartLongRunningChild();
        try
        {
            var children = await V2012ChildProcessJobTests.WaitForChildrenAsync(parent.Id);

            Assert.Equal(ParentState.Alive, ProcessParent.Inspect(children[0]));
        }
        finally
        {
            V2012ChildProcessJobTests.KillQuietly(parent);
        }
    }

    [Fact]
    public async Task 親が先に消えた子はGone()
    {
        // cmd が ping を 2 つ起こす＝裏の長い 1 つと、表の短い 1 つ。表が終われば cmd は消え、裏が残る。
        using var parent = Process.Start(V2012ChildProcessJobTests.Cmd(
            "start /b ping -n 60 127.0.0.1 >nul & ping -n 3 127.0.0.1 >nul"))!;
        var orphans = new List<int>();
        try
        {
            orphans.AddRange(await V2012ChildProcessJobTests.WaitForChildrenAsync(parent.Id));
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await parent.WaitForExitAsync(limit.Token);

            var survivors = new List<int>();
            for (var attempt = 0; attempt < 50 && survivors.Count == 0; attempt++)
            {
                foreach (var candidate in Process.GetProcessesByName("PING"))
                {
                    using (candidate)
                    {
                        if (ProcessParent.Inspect(candidate.Id) == ParentState.Gone)
                        {
                            survivors.Add(candidate.Id);
                        }
                    }
                }

                if (survivors.Count == 0)
                {
                    await Task.Delay(100);
                }
            }

            orphans.AddRange(survivors);
            Assert.NotEmpty(survivors);
        }
        finally
        {
            V2012ChildProcessJobTests.KillQuietly(parent);
            foreach (var pid in orphans)
            {
                try
                {
                    using var orphan = Process.GetProcessById(pid);
                    if (string.Equals(orphan.ProcessName, "PING", StringComparison.OrdinalIgnoreCase))
                    {
                        orphan.Kill();
                    }
                }
                catch (ArgumentException)
                {
                }
                catch (InvalidOperationException)
                {
                }
                catch (System.ComponentModel.Win32Exception)
                {
                }
            }
        }
    }

    [Fact]
    public void 居ないpidや妙なpidはUnknownで投げない()
    {
        Assert.Equal(ParentState.Unknown, ProcessParent.Inspect(0));
        Assert.Equal(ParentState.Unknown, ProcessParent.Inspect(-1));

        using var gone = Process.Start(V2012ChildProcessJobTests.Cmd("exit 0"))!;
        gone.WaitForExit(5000);
        var pid = gone.Id;
        gone.Dispose();
        _ = ProcessParent.Inspect(pid); // もう居ない pid（使い回されていても）で投げない
    }
}

/// <summary>v2.0.12＝未処理の例外をログの檔に残す（<see cref="CrashLog"/>）。</summary>
public sealed class V2012CrashLogTests
{
    [Fact]
    public void 頭の1行に出どころと型と文が載りスタックが続く()
    {
        var lines = CrashLog.Format("画面の糸", Thrown(new DllNotFoundException("Dll was not found.")));

        Assert.StartsWith(
            "未処理の例外（画面の糸）：System.DllNotFoundException: Dll was not found.",
            lines[0],
            StringComparison.Ordinal);
        Assert.Contains(lines, line => line.TrimStart().StartsWith("at ", StringComparison.Ordinal));
    }

    [Fact]
    public void 内側の例外も続けて書く()
    {
        var inner = Thrown(new IOException("内側"));
        var lines = CrashLog.Format("プロセス全体", Thrown(new InvalidOperationException("外側", inner)));

        Assert.Contains(lines, line => line.Contains("System.InvalidOperationException: 外側", StringComparison.Ordinal));
        Assert.Contains(lines, line => line.Contains("内側の例外：System.IO.IOException: 内側", StringComparison.Ordinal));
    }

    [Fact]
    public void 文の改行は1行に畳む()
    {
        var lines = CrashLog.Format("x", new InvalidOperationException("一行目\r\n二行目"));

        Assert.Contains("一行目 二行目", lines[0], StringComparison.Ordinal);
        Assert.DoesNotContain("\n", lines[0], StringComparison.Ordinal);
    }

    [Fact]
    public void 例外でない物も1行にして残す()
    {
        Assert.Equal(["未処理の例外（プロセス全体）：ただの文字列"], CrashLog.Format("プロセス全体", "ただの文字列"));
        Assert.Equal(["未処理の例外（?）：（中身なし）"], CrashLog.Format(" ", null));
    }

    [Fact]
    public void 行は上限で打ち切る()
    {
        Exception chain = new InvalidOperationException("0");
        for (var depth = 1; depth < 200; depth++)
        {
            chain = new InvalidOperationException(depth.ToString(CultureInfo.InvariantCulture), chain);
        }

        var lines = CrashLog.Format("x", chain);

        Assert.True(lines.Count <= CrashLog.MaxLines + 1, "行数 " + lines.Count);
        Assert.Equal("  （以下略）", lines[^1]);
    }

    [Fact]
    public void 檔に残り同じ例外は2度書かない()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ywk-crashlog-" + Guid.NewGuid().ToString("N"));
        try
        {
            var when = new DateTimeOffset(2026, 12, 1, 12, 34, 56, TimeSpan.FromHours(9));
            var file = new LauncherLogFile(dir, () => when);
            var log = new CrashLog(file);
            var exception = Thrown(new DllNotFoundException("Dll was not found."));

            log.Write("画面の糸", exception);
            log.Write("プロセス全体", exception); // 同じ物が 2 つ目の受け口にも上がる

            var text = File.ReadAllLines(LauncherLogFile.PathFor(dir, when));
            Assert.Single(text, line => line.Contains("未処理の例外（", StringComparison.Ordinal));
            Assert.StartsWith("12:34:56 未処理の例外（画面の糸）：System.DllNotFoundException", text[0], StringComparison.Ordinal);
            Assert.True(text.Length > 1, "スタックが残っていない");
        }
        finally
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task 掴まれている檔にはやり直して1度に書く()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ywk-crashlog-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var when = new DateTimeOffset(2026, 12, 1, 12, 34, 56, TimeSpan.FromHours(9));
            var path = LauncherLogFile.PathFor(dir, when);
            var file = new LauncherLogFile(dir, () => when);

            // 別の書き手が檔を掴んでいる（見張りの行を足している瞬間）。少しして離す。
            var holder = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.None);
            var release = Task.Run(async () =>
            {
                await Task.Delay(60);
                holder.Dispose();
            });

            Assert.True(file.AppendBlock(["頭の 1 行", "  at 2 行目", " ", "3 行目"], attempts: 40));
            await release;

            Assert.Equal(
                ["12:34:56 頭の 1 行", "12:34:56 at 2 行目", "12:34:56 3 行目"],
                File.ReadAllLines(path));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void 書けない置き場でも投げない()
    {
        var log = new CrashLog(new LauncherLogFile(Path.Combine("Z:\\", "no", "such", "place", "<>|")));

        log.Write("画面の糸", new InvalidOperationException("x"));
    }

    private static Exception Thrown(Exception exception)
    {
        try
        {
            throw exception;
        }
        catch (Exception caught)
        {
            return caught;
        }
    }
}
