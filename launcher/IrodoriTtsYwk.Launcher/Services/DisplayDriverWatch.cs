using System;
using System.Collections.Generic;
using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace IrodoriTtsYwk.Launcher.Services;

/// <summary>画面のドライバが止まって復旧した 1 回（System の記録・provider <c>Display</c>・EventID 4101）。</summary>
/// <param name="At">記録の時刻。</param>
/// <param name="Driver">ドライバの名（記録の最初のデータ＝<c>amdwddmg</c>・<c>nvlddmkm</c> など。読めなければ空）。</param>
public sealed record DisplayDriverStop(DateTimeOffset At, string Driver);

/// <summary>Windows の記録を読む口（試験は偽物を差す）。</summary>
public interface IDisplayDriverStopSource
{
    /// <summary>
    /// <paramref name="since"/> より後の記録（どのメーカーの物も）。<b>投げない</b>＝読めなければ空を返し、
    /// <see cref="Available"/> を偽にする。
    /// </summary>
    IReadOnlyList<DisplayDriverStop> ReadSince(DateTimeOffset since);

    /// <summary>直前の読みが通ったか＝「0 回」と「読めなかった」を分ける（読めない物を 0 と報告しない）。</summary>
    bool Available { get; }
}

/// <summary>
/// 実物＝System の記録を引く。管理者でなくても読める。
/// </summary>
/// <param name="log">読めなかった事を記録に残す手（<b>1 度だけ</b>・呼ぶのは読んだ糸）。</param>
public sealed class WindowsDisplayDriverStops(Action<string>? log = null) : IDisplayDriverStopSource
{
    private int _reported;

    public bool Available { get; private set; }

    /// <summary>引く条件（<b>純関数</b>）。時刻は UTC で綴る。</summary>
    public static string Query(DateTimeOffset since) =>
        "*[System[Provider[@Name='Display'] and (EventID=4101) and TimeCreated[@SystemTime>='"
        + since.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture)
        + "']]]";

    /// <summary>記録 1 件を 1 回分にする（<b>純関数</b>）＝ドライバの名は最初のデータ。無ければ空。</summary>
    public static DisplayDriverStop ToStop(DateTime at, IEnumerable<object?> data) =>
        new(new DateTimeOffset(at), data.FirstOrDefault()?.ToString()?.Trim() ?? string.Empty);

    public IReadOnlyList<DisplayDriverStop> ReadSince(DateTimeOffset since)
    {
        try
        {
            var found = new List<DisplayDriverStop>();
            using var reader = new EventLogReader(new EventLogQuery("System", PathType.LogName, Query(since)));
            while (reader.ReadEvent() is { } record)
            {
                using (record)
                {
                    if (record.TimeCreated is DateTime at)
                    {
                        found.Add(ToStop(at, record.Properties.Select(static p => p.Value)));
                    }
                }
            }

            Available = true;
            return found;
        }
#pragma warning disable CA1031 // 検出のための読みで、読み上げも画面も止めない
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Available = false;
            if (Interlocked.Exchange(ref _reported, 1) == 0)
            {
                log?.Invoke("画面のドライバの記録を読めませんでした（" + ex.GetType().Name + "）。");
            }

            return [];
        }
    }
}

/// <summary>
/// <b>Radeon で読み上げている間に、画面のドライバが止まった回を数える</b>（司令官の指示 2026-12-30＝
/// 速い動かし方に寄せる代わりに、問題が出たら検出して利用者の報告で回収できるように）。
/// <para>
/// 使えている間は 60 秒おきに読む。<b>止まった・落ちた回にも、もう 1 度読む</b>＝ドライバが止まると
/// 読み上げ側も道連れで落ちやすく、次の 60 秒を待つといちばん要る 1 回を取りこぼす。
/// </para>
/// <para>
/// 数えるのは読み上げ側が動いていた間の物だけ（止めている間にゲームで起きた物は入れない）。
/// <b>同じ動かし方で起こし直した回は、前に見つけた物を捨てない</b>＝落ちて、もう一度動かしてから
/// 報告する人の数が 0 に戻らないように。動かし方が替わったら 0 から数え直す。
/// </para>
/// <para>呼ぶのは 1 本の糸（画面の糸）から。記録を読む所だけを別の糸へ出す。</para>
/// </summary>
public sealed class DisplayDriverWatch
{
    /// <summary>読む間隔。</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(60);

    /// <summary>落ちた直後の読みから、念押しの読みまで＝記録は復旧した後に書かれるので、少し遅れて載る。</summary>
    public static readonly TimeSpan LastLookDelay = TimeSpan.FromSeconds(5);

    private string? _key;
    private int _generation;
    private DateTimeOffset? _since;
    private bool _open;
    private DateTimeOffset? _lastLook;
    private CancellationTokenSource? _loop;
    private List<DisplayDriverStop>? _stops;

    /// <summary>記録の読み手（差されるまでは何も読まない＝窓の無い試験で実機の記録を読まない）。</summary>
    public IDisplayDriverStopSource? Source { get; set; }

    /// <summary>待ち方（試験の継ぎ目）。</summary>
    public Func<TimeSpan, CancellationToken, Task> Delay { get; set; } = Task.Delay;

    /// <summary>見つけた物（古い順）。<b>null＝まだ 1 度も読めていない</b>（0 回とは言わない）。</summary>
    public IReadOnlyList<DisplayDriverStop>? Stops => _stops;

    /// <summary>数が増えた。</summary>
    public event EventHandler? Increased;

    /// <summary>AMD のドライバの物だけ・<paramref name="since"/> より後だけに絞る（<b>純関数</b>）。</summary>
    public static IEnumerable<DisplayDriverStop> OnlyAmd(IEnumerable<DisplayDriverStop> stops, DateTimeOffset since)
    {
        ArgumentNullException.ThrowIfNull(stops);
        return stops.Where(s => s.At > since && s.Driver.StartsWith("amd", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>読み上げ側を起こす。</summary>
    /// <param name="key">動かし方（<b>null＝Radeon ではない</b>＝数えない・前の数も捨てる）。</param>
    /// <param name="now">起こした時刻。</param>
    public void Begin(string? key, DateTimeOffset now)
    {
        StopLoop();
        if (key is null || !string.Equals(_key, key, StringComparison.Ordinal))
        {
            _generation++;
            _stops = null;
        }

        _key = key;
        _lastLook = null;
        _since = key is null ? null : now;
        _open = key is not null;
    }

    /// <summary>使える状態になった＝すぐ 1 度読み、あとは 60 秒おき（もう回っていれば何もしない）。</summary>
    public void Watch()
    {
        if (_since is null || Source is null || _loop is not null)
        {
            return;
        }

        _open = true;
        _loop = new CancellationTokenSource();
        _ = LoopAsync(_loop.Token);
    }

    /// <summary>止まった・落ちた＝最後にもう 1 度読んで終える。</summary>
    public Task EndAsync()
    {
        StopLoop();
        if (!_open || _since is not DateTimeOffset since)
        {
            return Task.CompletedTask;
        }

        _open = false;
        return LastLookAsync(since);
    }

    /// <summary>
    /// いますぐ 1 度読み直す（報告を作る直前）。<paramref name="limit"/> までに読めなければ、待たずに手元の値で進む。
    /// 読み上げ側が動いていない間は読まない＝止めている間に起きた物を数えない（落ちた直後の念押しの間だけは読む）。
    /// </summary>
    public Task RefreshAsync(TimeSpan limit) =>
        (_open ? _since : _lastLook) is DateTimeOffset since
            ? Task.WhenAny(CheckAsync(since), Task.Delay(limit))
            : Task.CompletedTask;

    /// <summary>
    /// アプリを閉じる直前の 1 度＝<b>その場で待つ</b>（<paramref name="limit"/> まで。画面の糸はもう続きを回せない）。
    /// 間に合わない・読めない回は、何もせずに返る。
    /// </summary>
    public void ReadBeforeClose(TimeSpan limit)
    {
        if (Source is not { } source || (_open ? _since : _lastLook) is not DateTimeOffset since)
        {
            return;
        }

        try
        {
            var reading = Task.Run(() => (Read: source.ReadSince(since), Ok: source.Available));
            if (reading.Wait(limit) && reading.Result.Ok)
            {
                Merge(reading.Result.Read, since);
            }
        }
        catch (AggregateException)
        {
            // 読めなかった＝閉じるのを止めない
        }
    }

    /// <summary>アプリが閉じる。</summary>
    public void Close()
    {
        StopLoop();
        _open = false;
        Source = null;
    }

    /// <summary>1 度読む。増えていれば <see cref="Increased"/> を上げる。</summary>
    public async Task CheckAsync(DateTimeOffset since)
    {
        if (Source is not { } source)
        {
            return;
        }

        var generation = _generation;
        var (read, ok) = await Task.Run(() => (source.ReadSince(since), source.Available)).ConfigureAwait(true);
        if (ok && generation == _generation) // 読めた・読んでいる間に動かし方が替わっていない
        {
            Merge(read, since);
        }
    }

    private void Merge(IReadOnlyList<DisplayDriverStop> read, DateTimeOffset since)
    {
        var known = _stops ?? [];
        var merged = known.Union(OnlyAmd(read, since)).OrderBy(static s => s.At).ToList();
        _stops = merged;
        if (merged.Count > known.Count)
        {
            Increased?.Invoke(this, EventArgs.Empty);
        }
    }

    private async Task LoopAsync(CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested && _since is DateTimeOffset since)
            {
                await CheckAsync(since).ConfigureAwait(true);
                await Delay(Interval, token).ConfigureAwait(true);
            }
        }
        catch (OperationCanceledException)
        {
            // 止まった・動かし方が替わった
        }
    }

    private async Task LastLookAsync(DateTimeOffset since)
    {
        var generation = _generation;
        _lastLook = since;
        await CheckAsync(since).ConfigureAwait(true);
        await Delay(LastLookDelay, CancellationToken.None).ConfigureAwait(true);
        if (generation == _generation)
        {
            await CheckAsync(since).ConfigureAwait(true);
        }

        if (_lastLook == since)
        {
            _lastLook = null;
        }
    }

    private void StopLoop()
    {
        _loop?.Cancel();
        _loop?.Dispose();
        _loop = null;
    }
}
