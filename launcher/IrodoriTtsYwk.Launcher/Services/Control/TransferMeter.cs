using System;
using System.Collections.Generic;
using System.Linq;
using IrodoriTtsYwk.Launcher.Contracts;

namespace IrodoriTtsYwk.Launcher.Services.Control;

/// <summary>ダウンロードの段階 1 つの、いまの数（<see cref="TransferMeter.Read"/>）。</summary>
/// <param name="DoneBytes">済んだバイト（その段階の合計・<b>戻らない</b>）。</param>
/// <param name="TotalBytes">分母（長さの分からない檔が混ざる間は null）。</param>
/// <param name="BytesPerSecond">直近数秒の速さ（まだ測れなければ null・止まっていれば 0）。</param>
/// <param name="EtaSeconds">残りの秒（分からなければ null）。</param>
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
/// </summary>
public sealed class TransferMeter
{
    /// <summary>速さを測る幅。</summary>
    public static readonly TimeSpan SpeedWindow = TimeSpan.FromSeconds(5);

    /// <summary>これより短い間しか見ていない速さは出さない（最初の 1 報で桁違いの数を出さない）。</summary>
    private static readonly TimeSpan MinimumSpan = TimeSpan.FromMilliseconds(500);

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
    }

    private readonly object _gate = new();
    private readonly Func<DateTimeOffset> _clock;
    private readonly Dictionary<string, Part> _parts = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _keysByName = new(StringComparer.Ordinal);
    private readonly Queue<(DateTimeOffset At, long Moved)> _samples = new();
    private long _moved;

    public TransferMeter(Func<DateTimeOffset>? clock = null) => _clock = clock ?? (static () => DateTimeOffset.UtcNow);

    /// <summary>これから落とす檔を先に並べる（分母を最初から全部の合計にする）。</summary>
    public void Expect(IEnumerable<DownloadRequest> requests)
    {
        ArgumentNullException.ThrowIfNull(requests);
        lock (_gate)
        {
            foreach (var request in requests)
            {
                var key = DownloadProgress.KeyFor(request);
                _keysByName.TryAdd(request.DisplayName, key);
                PartFor(key).Total = request.ExpectedSize;
            }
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
                        if (_samples.Count == 0)
                        {
                            _samples.Enqueue((_clock(), _moved));
                        }

                        return false;
                    }

                    return Advance(part, progress.BytesReceived);

                // 済んだ檔の検めは 0 で来る＝数ではない。落とした直後の検めは、間引かれた終わりの分を運ぶ。
                case DownloadPhase.Verifying or DownloadPhase.Committing when progress.BytesReceived > 0:
                    return part.Streaming && Advance(part, progress.BytesReceived);

                case DownloadPhase.CacheHit or DownloadPhase.Done:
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
                if (_samples.Count == 0)
                {
                    _samples.Enqueue((_clock(), _moved));
                }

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
            foreach (var part in _parts.Values)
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
            var done = _parts.Values.Sum(static p => p.Done);
            long? total = _parts.Count == 0 || _parts.Values.Any(static p => p.Total is null)
                ? null
                : _parts.Values.Sum(static p => p.Total!.Value);

            var speed = SpeedUnlocked();
            int? eta = null;
            if (total is long all)
            {
                // 残りは「いま手元に在る長さ」から数える＝落とし直しの間に、残りを短く言わない。
                var left = Math.Max(all - _parts.Values.Sum(static p => p.Raw), 0);
                eta = left == 0
                    ? 0
                    : speed is > 0 && left / speed.Value < int.MaxValue
                        ? (int)Math.Ceiling(left / speed.Value)
                        : null;
            }

            return new TransferReading(
                total is long cap ? Math.Min(done, cap) : done, total, speed is double s ? (long)s : null, eta);
        }
    }

    private double? SpeedUnlocked()
    {
        if (_samples.Count == 0)
        {
            return null;
        }

        var now = _clock();
        while (_samples.Count > 1 && now - _samples.ElementAt(1).At >= SpeedWindow)
        {
            _samples.Dequeue();
        }

        var first = _samples.Peek();
        var span = now - first.At;
        if (span < MinimumSpan)
        {
            return null;
        }

        // 長く止まった後に動き出した回は、止まっていた間で薄めない。
        return (_moved - first.Moved) / Math.Min(span.TotalSeconds, SpeedWindow.TotalSeconds);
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
        _samples.Enqueue((_clock(), _moved));
        return true;
    }

    private static bool Finish(Part part, long bytes)
    {
        part.Total ??= bytes;
        part.Streaming = false;
        part.Raw = part.Total.Value;
        part.Done = part.Total.Value;
        var first = !part.Finished;
        part.Finished = true;
        return first;
    }

    private static long Cap(Part part, long raw) =>
        part.Total is long total ? Math.Clamp(raw, 0, total) : Math.Max(raw, 0);
}
