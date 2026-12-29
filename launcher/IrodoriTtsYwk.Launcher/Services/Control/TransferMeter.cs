using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using IrodoriTtsYwk.Launcher.Contracts;

namespace IrodoriTtsYwk.Launcher.Services.Control;

/// <summary>ダウンロードの段階 1 つの、いまの数（<see cref="TransferMeter.Read"/>）。</summary>
/// <param name="DoneBytes">済んだバイト（その段階の合計・<b>戻らない</b>）。</param>
/// <param name="TotalBytes">
/// 分母＝<b>この回に本当に落とす量</b>（もう在る檔は入らない）。長さの分からない檔が混ざる間・落とす物が
/// 1 つも無い間は null。
/// </param>
/// <param name="BytesPerSecond">直近の速さ。<b>測り始めてすぐと、止まっている間は null</b>（0 とは言わない）。</param>
/// <param name="EtaSeconds">残りの秒（速さが言えない間は null・済んでいれば 0）。</param>
public sealed record TransferReading(long DoneBytes, long? TotalBytes, long? BytesPerSecond, int? EtaSeconds)
{
    /// <summary>0〜1。分母が無ければ null。</summary>
    public double? Fraction => TotalBytes is > 0 ? Math.Clamp((double)DoneBytes / TotalBytes.Value, 0, 1) : null;

    public TimeSpan? Eta => EtaSeconds is int seconds ? TimeSpan.FromSeconds(seconds) : null;
}

/// <summary>
/// ダウンロードの段階 1 つを、<b>檔をまたいで 1 本に数える</b>（<c>docs/design/preparation-status.md</c>）。
/// <para>
/// 取り手は 2 檔を並べて落とし、報せの口は 1 つしか無い＝そのまま写すと、数が檔の間を行き来して戻る。
/// ここは檔ごとに覚えて足す。取り直しで 0 から落とし直す檔は、<b>済んだ分を据え置き</b>（合計が戻らない）、
/// 本当に落ちてきた分だけを「進んだ」と数える（落とし直しの間も、止まっているとは言わない）。
/// </para>
/// <para>
/// <b>もう在る檔は、分母にも済んだ分にも入れない</b>（2026-12-30・本体の席の要求）＝この回に落とす量だけを言う。
/// 在ると思った檔が壊れていて取り直しになった回は、その時に足す。途中まで落としてあった檔は丸ごと数え、
/// 前の回の分は初めから済んだ側に入れる。
/// </para>
/// <para>
/// <b>速さと残りは、落ち着くまで言わない</b>（同上）＝v4 の取り手は 64 MB ほどをまとめて書くので、最初の数 KB や
/// 止まった直後の 1 通から割ると、65 秒で済む物に「あと 41 時間」と出た。
/// </para>
/// </summary>
public sealed class TransferMeter
{
    /// <summary>速さを測る幅。</summary>
    public static readonly TimeSpan SpeedWindow = TimeSpan.FromSeconds(10);

    /// <summary>落ち始めて（動き直して）から、これだけ見るまでは速さを言わない。</summary>
    public static readonly TimeSpan MinimumObservation = TimeSpan.FromSeconds(5);

    /// <summary>これだけ 1 バイトも来なければ「止まっている」＝速さを言わず、動き出したら測り直す。</summary>
    public static readonly TimeSpan StalledAfter = TimeSpan.FromSeconds(3);

    /// <summary>
    /// 速さを言うのに要る、届いた回数。まとめて届く取り手では、2 回だけでは大きさの違う 1 通に振り回される
    /// （実機の記録＝67 MB の次に 13 MB が来て、残り 1 分が 13 分に見えた）。
    /// </summary>
    private const int MinimumArrivals = 3;

    /// <summary>これより長い残りは、測れていないのと同じに扱う（画面の 1 行も 12 時間までしか言わない）。</summary>
    private const double LongestEtaSeconds = 12 * 3600;

    private sealed class Part
    {
        public long? Total;

        /// <summary>いまの檔の長さ（取り直しで戻る）。</summary>
        public long Raw;

        /// <summary>済んだ分（戻らない）。</summary>
        public long Done;

        /// <summary>本文が流れている最中か（続きから始めた位置と、落ちてきた分とを取り違えない）。</summary>
        public bool Streaming;

        /// <summary>1 度でも本文が流れたか。</summary>
        public bool Started;

        public bool Finished;

        /// <summary>もう在るので落とさない檔（分母にも済んだ分にも入れない）。</summary>
        public bool Present;
    }

    private readonly object _gate = new();
    private readonly Func<DateTimeOffset> _clock;
    private readonly Dictionary<string, Part> _parts = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _keysByName = new(StringComparer.Ordinal);
    private readonly Queue<(DateTimeOffset At, long Moved)> _samples = new();

    /// <summary>落ち始めた（動き直した）時。</summary>
    private DateTimeOffset _observedFrom;

    /// <summary>最後にバイトが届いた時。</summary>
    private DateTimeOffset _lastArrival;

    /// <summary>落ち始めて（動き直して）から届いた回数。</summary>
    private int _arrivals;

    private long _moved;
    private DateTimeOffset? _completedAt;

    public TransferMeter(Func<DateTimeOffset>? clock = null) => _clock = clock ?? (static () => DateTimeOffset.UtcNow);

    /// <summary>落とす物が在るか（並べた檔がぜんぶもう在る回・まだ 1 つも知らない回は偽）。</summary>
    public bool HasWork
    {
        get
        {
            lock (_gate)
            {
                return Wanted().Any();
            }
        }
    }

    /// <summary>落とす量が全部済んだのを見てからの間（まだ済んでいない・落とす物が無かった回は null）。</summary>
    public TimeSpan? SinceCompleted
    {
        get
        {
            lock (_gate)
            {
                NoteCompletion();
                return _completedAt is { } at ? _clock() - at : null;
            }
        }
    }

    /// <summary>
    /// これから落とす檔を先に並べる（分母を最初から全部の合計にする）。<b>もう在る檔</b>（着地先に台帳どおりの長さで
    /// 在る）は数えない＝<b>檔を見に行くので、画面の糸では呼ばない</b>。
    /// </summary>
    public void Expect(IEnumerable<DownloadRequest> requests)
    {
        ArgumentNullException.ThrowIfNull(requests);
        lock (_gate)
        {
            foreach (var request in requests)
            {
                var key = DownloadProgress.KeyFor(request);
                _keysByName.TryAdd(request.DisplayName, key);
                var part = PartFor(key);
                part.Total = request.ExpectedSize;
                part.Present = !part.Started && IsPresent(request);
            }
        }
    }

    private static bool IsPresent(DownloadRequest request)
    {
        try
        {
            var file = new FileInfo(request.DestinationPath);
            return file.Exists && request.ExpectedSize is long size && file.Length == size;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    /// <summary>取り手の報せ 1 通。</summary>
    /// <returns>本当に進んだか（バイトが落ちてきた・檔が 1 つ済んだ）。</returns>
    public bool Report(DownloadProgress progress)
    {
        ArgumentNullException.ThrowIfNull(progress);
        lock (_gate)
        {
            var key = progress.FileKey
                ?? (_keysByName.TryGetValue(progress.DisplayName, out var known) ? known : progress.DisplayName);
            var part = PartFor(key);
            part.Total ??= progress.TotalBytes;
            if (progress.Phase is DownloadPhase.Connecting or DownloadPhase.Downloading)
            {
                part.Present = false; // 在ると思った檔が使えず、落とすことになった
            }

            switch (progress.Phase)
            {
                case DownloadPhase.Connecting:
                    // 途中の檔が在る回は、ここで続きの位置が来る（落ちてきた分ではない）。
                    // 前の試行で流れていた檔なら、間引かれて報せの来なかった終わりの分＝落ちてきた分である。
                    part.Streaming = false;
                    if (part.Started && progress.BytesReceived > part.Raw)
                    {
                        return Advance(part, progress.BytesReceived);
                    }

                    Rebase(part, progress.BytesReceived);
                    return false;

                case DownloadPhase.Downloading:
                    if (!part.Streaming || progress.BytesReceived < part.Raw)
                    {
                        part.Streaming = true;
                        part.Started = true;
                        Rebase(part, progress.BytesReceived);
                        Observe();
                        return false;
                    }

                    return Advance(part, progress.BytesReceived);

                // 済んだ檔の検めは 0 で来る＝数ではない。落とした直後の検めは、間引かれた終わりの分を運ぶ。
                case DownloadPhase.Verifying or DownloadPhase.Committing when progress.BytesReceived > 0:
                    return part.Streaming && Advance(part, progress.BytesReceived);

                case DownloadPhase.CacheHit or DownloadPhase.Done:
                    part.Present = progress.Phase is DownloadPhase.CacheHit && !part.Started;
                    if (part.Streaming)
                    {
                        Advance(part, progress.BytesReceived);
                    }

                    return Finish(part, progress.BytesReceived);

                case DownloadPhase.Failed:
                    part.Streaming = false;
                    return false;

                default:
                    return false;
            }
        }
    }

    /// <summary>檔ごとの報せを持たない取り手（v4 の声のデータ）の、済んだ量と全体。</summary>
    /// <returns>本当に進んだか。</returns>
    public bool Report(string key, long doneBytes, long? totalBytes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        lock (_gate)
        {
            var part = PartFor(key);
            part.Total = totalBytes ?? part.Total;
            if (!part.Streaming)
            {
                part.Streaming = true;
                Rebase(part, doneBytes);
                Observe();
                return false;
            }

            return Advance(part, doneBytes);
        }
    }

    /// <summary>全部済んだ（取り手が「通った」と返した）。</summary>
    public bool CompleteAll()
    {
        lock (_gate)
        {
            var moved = false;
            foreach (var part in Wanted())
            {
                moved |= Finish(part, part.Raw);
            }

            return moved;
        }
    }

    public TransferReading Read()
    {
        lock (_gate)
        {
            var done = Wanted().Sum(static p => p.Done);
            var total = TotalUnlocked();
            var speed = SpeedUnlocked();
            int? eta = null;
            if (total is long all)
            {
                // 残りは「いま手元に在る長さ」から数える＝落とし直しの間に、残りを短く言わない。
                var left = Math.Max(all - Wanted().Sum(static p => p.Raw), 0);
                eta = left == 0
                    ? 0
                    : speed is > 0 && left / speed.Value <= LongestEtaSeconds
                        ? (int)Math.Ceiling(left / speed.Value)
                        : null;
            }

            return new TransferReading(
                total is long cap ? Math.Min(done, cap) : done, total, speed is double s ? (long)s : null, eta);
        }
    }

    private IEnumerable<Part> Wanted() => _parts.Values.Where(static p => !p.Present);

    private long? TotalUnlocked()
    {
        if (Wanted().Any(static p => p.Total is null))
        {
            return null;
        }

        var total = Wanted().Sum(static p => p.Total!.Value);
        return total > 0 ? total : null;
    }

    private void NoteCompletion()
    {
        if (TotalUnlocked() is not long total || Wanted().Sum(static p => p.Done) < total)
        {
            _completedAt = null;
        }
        else
        {
            _completedAt ??= _clock();
        }
    }

    /// <summary>動き始めを覚える（最初の 1 度だけ）。</summary>
    private void Observe()
    {
        if (_samples.Count == 0)
        {
            _observedFrom = _lastArrival = _clock();
            _samples.Enqueue((_observedFrom, _moved));
        }
    }

    /// <summary>
    /// 直近の速さ。<b>最後に届いた時まで</b>で割る＝まとめて届く取り手でも、次のまとまりを待っている間に
    /// 速さが下がって見えたり、届いた瞬間に跳ねたりしない（待ちが <see cref="StalledAfter"/> を超えれば言わない）。
    /// </summary>
    private double? SpeedUnlocked()
    {
        var now = _clock();
        if (_arrivals < MinimumArrivals
            || now - _observedFrom < MinimumObservation
            || now - _lastArrival > StalledAfter)
        {
            return null;
        }

        while (_samples.Count > 2 && now - _samples.ElementAt(1).At >= SpeedWindow)
        {
            _samples.Dequeue();
        }

        var first = _samples.Peek();
        var span = (_lastArrival - first.At).TotalSeconds;
        return span > 0 && _moved > first.Moved ? (_moved - first.Moved) / span : null;
    }

    private Part PartFor(string key)
    {
        if (!_parts.TryGetValue(key, out var part))
        {
            _parts[key] = part = new Part();
        }

        return part;
    }

    private static void Rebase(Part part, long raw)
    {
        part.Raw = Cap(part, raw);
        part.Done = Math.Max(part.Done, part.Raw);
    }

    private bool Advance(Part part, long raw)
    {
        var next = Cap(part, raw);
        var delta = next - part.Raw;
        Rebase(part, next);
        if (delta <= 0)
        {
            return false;
        }

        _moved += delta;
        var now = _clock();
        if (now - _lastArrival > StalledAfter)
        {
            // 止まった後に動き出した＝ここから測り直す。この 1 通の分は、いつ落ちてきた物か分からないので使わない。
            _samples.Clear();
            _observedFrom = now;
            _arrivals = -1; // この 1 通は数えない
        }

        _arrivals++;

        _lastArrival = now;
        _samples.Enqueue((now, _moved));
        NoteCompletion();
        return true;
    }

    private bool Finish(Part part, long bytes)
    {
        part.Total ??= bytes;
        part.Streaming = false;
        part.Raw = part.Total.Value;
        part.Done = part.Total.Value;
        var first = !part.Finished;
        part.Finished = true;
        NoteCompletion();
        return first;
    }

    private static long Cap(Part part, long raw) =>
        part.Total is long total ? Math.Clamp(raw, 0, total) : Math.Max(raw, 0);
}
