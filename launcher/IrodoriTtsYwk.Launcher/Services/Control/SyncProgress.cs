using System;

namespace IrodoriTtsYwk.Launcher.Services.Control;

/// <summary>
/// 呼ばれた糸でそのまま手を撃つ <see cref="IProgress{T}"/>。
/// <para>
/// <see cref="Progress{T}"/> は掴んだ糸（画面）へ投げるので、画面が塞がっている間は届かず、
/// 糸の無い試験では順も入れ替わる。制御の口へ出す数は、画面を待たずに順のとおりに数える。
/// </para>
/// </summary>
public sealed class SyncProgress<T>(Action<T> report) : IProgress<T>
{
    private readonly Action<T> _report = report ?? throw new ArgumentNullException(nameof(report));

    public void Report(T value) => _report(value);
}
