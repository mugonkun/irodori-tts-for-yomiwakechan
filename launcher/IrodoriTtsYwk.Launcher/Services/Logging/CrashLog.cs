using System;
using System.Collections.Generic;
using System.Threading;

namespace IrodoriTtsYwk.Launcher.Services.Logging;

/// <summary>
/// <b>未処理の例外をログの檔に残す</b>（2026-12-22 の事故）。
/// <para>
/// このアプリは未処理の例外の受け口を 1 つも持っていなかった＝ペンの糸の
/// <c>DllNotFoundException</c> で落ちた回、<c>launcher-&lt;日&gt;.log</c> は 2 秒ごとの見張りの行で
/// 終わっていて、何が起きたかは Windows のイベントログを掘るまで分からなかった。
/// </para>
/// <para>
/// <b>握り潰さない</b>＝書くだけで、落ちる物は落とす（司令官の軸＝「落ちた事がはっきり表に出る」）。
/// 起こした子は <see cref="Server.ChildProcessJob"/> が道連れにする。
/// </para>
/// <para><b>投げない</b>＝ここで上げると、元の例外の上に 2 つ目が重なる。</para>
/// </summary>
public sealed class CrashLog
{
    /// <summary>1 件あたりの行の上限（内側の例外が深い回に檔を膨らませない）。</summary>
    public const int MaxLines = 80;

    private readonly LauncherLogFile _file;
    private object? _lastLogged;

    public CrashLog(LauncherLogFile file)
    {
        ArgumentNullException.ThrowIfNull(file);
        _file = file;
    }

    /// <summary>
    /// 檔に落とす行（<b>純関数</b>）。頭の 1 行に出どころ・型・文、続けてスタック、内側の例外。
    /// </summary>
    /// <param name="source">どの受け口が拾ったか（例＝「画面の糸」）。</param>
    /// <param name="exception">拾った物。<see cref="Exception"/> でなければ文字列にして 1 行。</param>
    public static IReadOnlyList<string> Format(string source, object? exception)
    {
        var lines = new List<string>();
        var head = "未処理の例外（" + (string.IsNullOrWhiteSpace(source) ? "?" : source.Trim()) + "）：";

        if (exception is not Exception ex)
        {
            lines.Add(head + (exception?.ToString() ?? "（中身なし）"));
            return lines;
        }

        var current = ex;
        var depth = 0;
        while (current is not null && lines.Count < MaxLines)
        {
            lines.Add((depth == 0 ? head : "  内側の例外：")
                + current.GetType().FullName + ": " + OneLine(current.Message));

            if (!string.IsNullOrEmpty(current.StackTrace))
            {
                foreach (var frame in current.StackTrace.Split('\n'))
                {
                    var trimmed = frame.Trim();
                    if (trimmed.Length == 0)
                    {
                        continue;
                    }

                    if (lines.Count >= MaxLines)
                    {
                        break;
                    }

                    lines.Add("    " + trimmed);
                }
            }

            current = current.InnerException;
            depth++;
        }

        if (current is not null)
        {
            lines.Add("  （以下略）");
        }

        return lines;
    }

    /// <summary>
    /// 1 件書く。<b>同じ例外を 2 度書かない</b>＝画面の糸の例外は、<c>DispatcherUnhandledException</c> の
    /// 後に <c>AppDomain.UnhandledException</c> にも上がる。
    /// </summary>
    public void Write(string source, object? exception)
    {
        try
        {
            if (exception is not null
                && ReferenceEquals(Interlocked.Exchange(ref _lastLogged, exception), exception))
            {
                return;
            }

            foreach (var line in Format(source, exception))
            {
                // Append は前後の空白を落とす＝檔では字下げ無しの「at …」が並ぶ。
                _file.Append(line);
            }
        }
        catch (Exception)
        {
            // 記録のために落ち方を変えない
        }
    }

    private static string OneLine(string? text) =>
        string.IsNullOrEmpty(text)
            ? string.Empty
            : string.Join(' ', text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries));
}
