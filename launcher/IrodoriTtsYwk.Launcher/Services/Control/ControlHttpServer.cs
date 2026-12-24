using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace IrodoriTtsYwk.Launcher.Services.Control;

/// <summary>読んだ要求 1 件（<b>純データ</b>＝道案内の試験はソケット無しで回る）。</summary>
public sealed record ControlRequest(
    string Method,
    string Path,
    string Query,
    IReadOnlyDictionary<string, string> Headers,
    byte[] Body);

/// <summary>
/// 契約 ⑽ の口の待ち受け（<c>127.0.0.1:18089</c>）。
/// <para>
/// <b>小さな HTTP/1.1 を自前で話す</b>（<see cref="TcpListener"/>）。<c>HttpListener</c> は使わない＝
/// http.sys の URL 予約が要る構成が在り、<b>管理者でない利用者の機体で黙って開けない</b>形を作りたくない。
/// 話すのは 5 つの口だけ・1 接続 1 要求（<c>Connection: close</c>）・本文は 64 KiB まで。
/// </para>
/// <para>
/// <b>守りは ⑷ 4-5 と同じ</b>＝<c>Origin</c>／<c>Referer</c> の付いた要求は 403（ブラウザは
/// cross-origin の POST に必ず <c>Origin</c> を付け、デスクトップのアプリは付けない）・
/// <c>Host</c> が <c>127.0.0.1</c> でなければ 403（名前を引き直させる攻めを塞ぐ）・
/// POST は <c>application/json</c> だけ・CORS のヘッダは 1 つも返さない。
/// </para>
/// </summary>
public sealed class ControlHttpServer : IDisposable
{
    public const int MaxHeaderBytes = 16 * 1024;
    public const int MaxBodyBytes = 64 * 1024;

    private static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(5);
    private static readonly string[] SelectKeys = ["id", "drain_seconds"];
    private static readonly string[] SleepKeys = ["drain_seconds"];
    private static readonly string[] NoKeys = [];

    private readonly ControlCoordinator _coordinator;
    private readonly CancellationTokenSource _stop = new();
    private TcpListener? _listener;

    public ControlHttpServer(ControlCoordinator coordinator)
    {
        _coordinator = coordinator ?? throw new ArgumentNullException(nameof(coordinator));
    }

    /// <summary>開いた番号（開けていなければ null）。</summary>
    public int? Port { get; private set; }

    /// <summary>
    /// 開ける。<b>掴めなければ偽を返すだけで、別の番号へは逃げない</b>（契約 ⑽ 10-1）。
    /// <paramref name="port"/> に 0 を渡すと OS が空きを選ぶ（試験用）。
    /// </summary>
    public bool TryStart(int port, out string? failure)
    {
        failure = null;
        try
        {
            var listener = new TcpListener(IPAddress.Loopback, port);
            listener.Start();
            _listener = listener;
            Port = ((IPEndPoint)listener.LocalEndpoint).Port;
            _coordinator.Port = Port;
            _ = Task.Run(() => AcceptLoopAsync(listener, _stop.Token));
            return true;
        }
        catch (SocketException ex)
        {
            failure = ex.SocketErrorCode.ToString();
            Port = null;
            _coordinator.Port = null;
            return false;
        }
    }

    /// <summary>掴めなかった回に画面へ出す 1 行。</summary>
    public static string BindFailureMessage(int port) =>
        "ほかのソフトが、このアプリの操作用のつなぎ口（" + port.ToString(CultureInfo.InvariantCulture)
        + "）を使っています。読み上げは今までどおり使えますが、読み分けちゃん2 からの GPU の切り替えと休止は使えません。";

    public void Dispose()
    {
        _stop.Cancel();
        try
        {
            _listener?.Stop();
        }
        catch (SocketException)
        {
        }

        _stop.Dispose();
    }

    // ---- 待ち受け -----------------------------------------------------------

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (ObjectDisposedException)
            {
                return;
            }
            catch (SocketException)
            {
                if (token.IsCancellationRequested)
                {
                    return;
                }

                continue;
            }

            _ = Task.Run(() => ServeAsync(client, token), CancellationToken.None);
        }
    }

    private async Task ServeAsync(TcpClient client, CancellationToken token)
    {
        using (client)
        {
            try
            {
                client.NoDelay = true;
                using var stream = client.GetStream();
                using var readCts = CancellationTokenSource.CreateLinkedTokenSource(token);
                readCts.CancelAfter(ReadTimeout);

                ControlReply reply;
                try
                {
                    var (request, early) = await ReadRequestAsync(stream, readCts.Token).ConfigureAwait(false);
                    reply = early ?? await RouteAsync(request!, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!token.IsCancellationRequested)
                {
                    return; // 読みの期限切れ＝黙って切る
                }
                catch (Exception ex) when (ex is not IOException and not SocketException)
                {
                    reply = ControlReply.Error(
                        500, ControlContract.ErrorServer, "操作用の口の中で失敗しました（" + ex.GetType().Name + "）。");
                }

                await WriteAsync(stream, reply, token).ConfigureAwait(false);

                // **読み残しを捨ててから閉じる**＝本文を読まずに断った回（413 など）にそのまま閉じると、
                // OS が接続を切り捨てて、相手は断りの応答を受け取れない。送る側を先に閉じ、短い間だけ捨てる。
                if (reply.Status >= 400)
                {
                    await DiscardRestAsync(client, stream, token).ConfigureAwait(false);
                }
            }
            catch (IOException)
            {
            }
            catch (SocketException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
            catch (OperationCanceledException)
            {
            }
        }
    }

    private static async Task DiscardRestAsync(TcpClient client, Stream stream, CancellationToken token)
    {
        client.Client.Shutdown(SocketShutdown.Send);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
        cts.CancelAfter(TimeSpan.FromSeconds(1));
        var scratch = new byte[8192];
        long discarded = 0;
        while (discarded < 4L * 1024 * 1024)
        {
            var read = await stream.ReadAsync(scratch, cts.Token).ConfigureAwait(false);
            if (read == 0)
            {
                return;
            }

            discarded += read;
        }
    }

    private static async Task<(ControlRequest? Request, ControlReply? Early)> ReadRequestAsync(
        Stream stream, CancellationToken token)
    {
        var buffer = new byte[MaxHeaderBytes + MaxBodyBytes];
        var filled = 0;
        var headerEnd = -1;
        while (headerEnd < 0)
        {
            if (filled >= MaxHeaderBytes)
            {
                return (null, ControlReply.Error(431, ControlContract.ErrorTooLarge, "要求のヘッダが大きすぎます。"));
            }

            var read = await stream.ReadAsync(buffer.AsMemory(filled, MaxHeaderBytes - filled), token)
                .ConfigureAwait(false);
            if (read == 0)
            {
                throw new IOException("closed before the request was complete");
            }

            filled += read;
            headerEnd = IndexOfHeaderEnd(buffer, filled);
        }

        var head = Encoding.ASCII.GetString(buffer, 0, headerEnd);
        var lines = head.Split("\r\n");
        var requestLine = lines[0].Split(' ');
        if (requestLine.Length != 3 || !requestLine[2].StartsWith("HTTP/1.", StringComparison.Ordinal))
        {
            return (null, ControlReply.Error(400, ControlContract.ErrorInvalidBody, "要求の形が読めません。"));
        }

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 1; i < lines.Length; i++)
        {
            var colon = lines[i].IndexOf(':', StringComparison.Ordinal);
            if (colon > 0)
            {
                headers[lines[i][..colon].Trim()] = lines[i][(colon + 1)..].Trim();
            }
        }

        if (headers.ContainsKey("Transfer-Encoding"))
        {
            return (null, ControlReply.Error(400, ControlContract.ErrorInvalidBody, "この形の本文は受け付けません。"));
        }

        var length = 0;
        if (headers.TryGetValue("Content-Length", out var rawLength)
            && (!int.TryParse(rawLength, NumberStyles.None, CultureInfo.InvariantCulture, out length) || length < 0))
        {
            return (null, ControlReply.Error(400, ControlContract.ErrorInvalidBody, "本文の長さが読めません。"));
        }

        if (length > MaxBodyBytes)
        {
            return (null, ControlReply.Error(413, ControlContract.ErrorTooLarge, "本文が大きすぎます。"));
        }

        var bodyStart = headerEnd + 4;
        var have = filled - bodyStart;
        while (have < length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(bodyStart + have, length - have), token)
                .ConfigureAwait(false);
            if (read == 0)
            {
                throw new IOException("closed before the body was complete");
            }

            have += read;
        }

        var body = new byte[length];
        Array.Copy(buffer, bodyStart, body, 0, length);

        var target = requestLine[1];
        var mark = target.IndexOf('?', StringComparison.Ordinal);
        var path = mark < 0 ? target : target[..mark];
        var query = mark < 0 ? string.Empty : target[(mark + 1)..];
        return (new ControlRequest(requestLine[0].ToUpperInvariant(), path, query, headers, body), null);
    }

    private static int IndexOfHeaderEnd(byte[] buffer, int filled)
    {
        for (var i = 0; i + 3 < filled; i++)
        {
            if (buffer[i] == '\r' && buffer[i + 1] == '\n' && buffer[i + 2] == '\r' && buffer[i + 3] == '\n')
            {
                return i;
            }
        }

        return -1;
    }

    private static async Task WriteAsync(Stream stream, ControlReply reply, CancellationToken token)
    {
        var body = JsonSerializer.SerializeToUtf8Bytes(reply.Body, reply.Body.GetType(), ControlContract.Json);
        var head = "HTTP/1.1 " + reply.Status.ToString(CultureInfo.InvariantCulture) + " " + ReasonPhrase(reply.Status)
                   + "\r\nContent-Type: application/json; charset=utf-8"
                   + "\r\nContent-Length: " + body.Length.ToString(CultureInfo.InvariantCulture)
                   + "\r\nCache-Control: no-store"
                   + "\r\nConnection: close\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(head), token).ConfigureAwait(false);
        await stream.WriteAsync(body, token).ConfigureAwait(false);
        await stream.FlushAsync(token).ConfigureAwait(false);
    }

    private static string ReasonPhrase(int status) => status switch
    {
        200 => "OK",
        202 => "Accepted",
        400 => "Bad Request",
        403 => "Forbidden",
        404 => "Not Found",
        405 => "Method Not Allowed",
        409 => "Conflict",
        413 => "Payload Too Large",
        415 => "Unsupported Media Type",
        431 => "Request Header Fields Too Large",
        _ => status >= 500 ? "Internal Server Error" : "Error",
    };

    // ---- 道案内（ソケットを知らない） ---------------------------------------

    /// <summary>要求 1 件を口へ振り分ける。</summary>
    public async Task<ControlReply> RouteAsync(ControlRequest request, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(request);

        // いちばん先に見て、何もせずに断る（⑷ 4-5 と同じ順）。
        if (request.Headers.ContainsKey("Origin") || request.Headers.ContainsKey("Referer"))
        {
            return ControlReply.Error(
                403, ControlContract.ErrorBrowserOrigin, "ブラウザからの要求は受け付けません。");
        }

        if (request.Headers.TryGetValue("Host", out var host) && !IsLoopbackHost(host))
        {
            return ControlReply.Error(403, ControlContract.ErrorBadHost, "127.0.0.1 で繋いでください。");
        }

        var isGet = request.Method == "GET";
        var isPost = request.Method == "POST";

        switch (request.Path)
        {
            case "/ywk/control":
                return isGet ? ControlReply.Ok(_coordinator.Snapshot()) : MethodNotAllowed();

            case "/ywk/gpus":
                if (!isGet)
                {
                    return MethodNotAllowed();
                }

                return await _coordinator.ListGpusAsync(WantsRefresh(request.Query), token).ConfigureAwait(false);

            case "/ywk/gpu/select":
            {
                if (!isPost)
                {
                    return MethodNotAllowed();
                }

                if (ReadBody(request, SelectKeys, out var body) is { } refused)
                {
                    return refused;
                }

                if (!body.TryGetValue("id", out var id) || id.ValueKind == JsonValueKind.Null)
                {
                    return ControlReply.Error(400, ControlContract.ErrorInvalidBody, "id が要ります。", "id");
                }

                if (id.ValueKind != JsonValueKind.String)
                {
                    return ControlReply.Error(400, ControlContract.ErrorTypeError, "id は文字列です。", "id");
                }

                if (ReadDrain(body, out var drain) is { } badDrain)
                {
                    return badDrain;
                }

                return await _coordinator.SelectAsync(id.GetString() ?? string.Empty, drain, token)
                    .ConfigureAwait(false);
            }

            case "/ywk/sleep":
            {
                if (!isPost)
                {
                    return MethodNotAllowed();
                }

                if (ReadBody(request, SleepKeys, out var body) is { } refused)
                {
                    return refused;
                }

                return ReadDrain(body, out var drain) is { } badDrain ? badDrain : _coordinator.Sleep(drain);
            }

            case "/ywk/wake":
                if (!isPost)
                {
                    return MethodNotAllowed();
                }

                return ReadBody(request, NoKeys, out _) is { } wakeRefused ? wakeRefused : _coordinator.Wake();

            default:
                return ControlReply.Error(404, ControlContract.ErrorNotFound, "その口はありません。");
        }
    }

    private static ControlReply MethodNotAllowed() =>
        ControlReply.Error(405, ControlContract.ErrorMethodNotAllowed, "その口では使えない呼び方です。");

    /// <summary><c>127.0.0.1</c>（番号つきでもよい）だけを通す。</summary>
    public static bool IsLoopbackHost(string? host)
    {
        if (string.IsNullOrWhiteSpace(host))
        {
            return false;
        }

        var text = host.Trim();
        var colon = text.LastIndexOf(':');
        var name = colon < 0 ? text : text[..colon];
        return name == "127.0.0.1";
    }

    private static bool WantsRefresh(string query)
    {
        foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = pair.Split('=', 2);
            if (parts[0] == "refresh")
            {
                return parts.Length == 2
                       && (parts[1].Equals("true", StringComparison.OrdinalIgnoreCase) || parts[1] == "1");
            }
        }

        return false;
    }

    /// <summary>
    /// POST の本文を読む（JSON の object だけ・白名簿の外の鍵は 400）。<b>空の本文は <c>{}</c> と読む。</b>
    /// 返りが非 null なら、それが断りの応答である。
    /// </summary>
    private static ControlReply? ReadBody(
        ControlRequest request, string[] allowed, out Dictionary<string, JsonElement> body)
    {
        body = new Dictionary<string, JsonElement>(StringComparer.Ordinal);

        if (!request.Headers.TryGetValue("Content-Type", out var contentType)
            || !contentType.Split(';')[0].Trim().Equals("application/json", StringComparison.OrdinalIgnoreCase))
        {
            return ControlReply.Error(
                415, ControlContract.ErrorJsonOnly, "Content-Type は application/json にしてください。");
        }

        if (request.Body.Length == 0)
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(request.Body);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return ControlReply.Error(400, ControlContract.ErrorInvalidBody, "本文は JSON の object にしてください。");
            }

            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (Array.IndexOf(allowed, property.Name) < 0)
                {
                    return ControlReply.Error(
                        400, ControlContract.ErrorUnknownField, "知らない欄です。", Clip(property.Name));
                }

                body[property.Name] = property.Value.Clone();
            }
        }
        catch (JsonException)
        {
            return ControlReply.Error(400, ControlContract.ErrorInvalidBody, "本文の JSON が読めません。");
        }

        return null;
    }

    /// <summary><c>drain_seconds</c>（任意・0〜60 の整数・省けば 15）。</summary>
    private static ControlReply? ReadDrain(Dictionary<string, JsonElement> body, out int drain)
    {
        drain = ControlContract.DefaultDrainSeconds;
        if (!body.TryGetValue("drain_seconds", out var raw) || raw.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (raw.ValueKind != JsonValueKind.Number || !raw.TryGetInt32(out var value))
        {
            return ControlReply.Error(
                400, ControlContract.ErrorTypeError, "drain_seconds は整数です。", "drain_seconds");
        }

        if (value < 0 || value > ControlContract.MaxDrainSeconds)
        {
            return ControlReply.Error(
                400, ControlContract.ErrorOutOfRange, "drain_seconds は 0 から 60 です。", "drain_seconds");
        }

        drain = value;
        return null;
    }

    private static string Clip(string name) => name.Length <= 64 ? name : name[..64];
}
