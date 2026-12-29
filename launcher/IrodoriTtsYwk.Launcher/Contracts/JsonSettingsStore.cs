using System;
using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;
using System.Threading;
using System.Threading.Tasks;

namespace IrodoriTtsYwk.Launcher.Contracts;

/// <summary>settings.json の読み書き（契約 ⑻）。</summary>
public interface ISettingsStore
{
    /// <summary>実際に読み書きする檔。</summary>
    string Path { get; }

    /// <summary>
    /// 読む。<b>檔が無ければ既定値・壊れていても既定値</b>（例外を投げない＝設定 1 檔で起動不能に
    /// しない）。壊れていた理由は <see cref="LastLoadError"/> に 1 行で残り、UI が告げる。
    /// </summary>
    LauncherSettings Load();

    /// <summary>原子的に書く（<c>.tmp</c> へ書いてから差し替え）。</summary>
    void Save(LauncherSettings settings);

    /// <summary>
    /// <see cref="Save"/> と同じ檔を、<b>呼び手の糸を檔で待たせずに</b>書く。中身は呼んだ瞬間の値で固める
    /// （書いている間に呼び手が設定を動かしてよい）。後から呼ばれた保存が先に済んでいたら、古い中身では上書きしない。
    /// 書けなければ返した Task が失敗する。
    /// </summary>
    Task SaveAsync(LauncherSettings settings);

    /// <summary>直前の <see cref="Load"/> が既定値に落ちた理由（正常なら null）。</summary>
    string? LastLoadError { get; }
}

/// <summary>
/// <see cref="ISettingsStore"/> の実装。<b>テストの継ぎ目は public コンストラクタ</b>
/// （本体 yomiwakechan2 の流儀＝InternalsVisibleTo は使わない）＝檔のパスを渡して往復を試せる。
/// </summary>
public sealed class JsonSettingsStore : ISettingsStore
{
    /// <summary>
    /// 台帳・設定・voices.json で共有する JSON の作法＝
    /// 日本語を <c>\uXXXX</c> に潰さない（話者名が日本語＝契約 ⑷ 4-1）・読みは緩め
    /// （欄が増えても落ちない＝契約 ⑻「欄を足すのは schema を上げない」）。
    /// </summary>
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All),
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        PropertyNameCaseInsensitive = true,
    };

    private readonly object _gate = new();

    /// <summary>保存を頼まれた順の番号（最後に配った分）。</summary>
    private long _lastTicket;

    /// <summary>檔に載っている中身の番号（<see cref="_gate"/> の中でだけ触る）。</summary>
    private long _writtenTicket;

    public JsonSettingsStore(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        Path = path;
    }

    public string Path { get; }

    public string? LastLoadError { get; private set; }

    public LauncherSettings Load()
    {
        lock (_gate)
        {
            LastLoadError = null;
            try
            {
                if (!File.Exists(Path))
                {
                    return new LauncherSettings();
                }

                var text = File.ReadAllText(Path);
                if (string.IsNullOrWhiteSpace(text))
                {
                    LastLoadError = "settings.json が空だったので既定値で起動した。";
                    return new LauncherSettings();
                }

                var parsed = JsonSerializer.Deserialize<LauncherSettings>(text, JsonOptions);
                if (parsed is null)
                {
                    LastLoadError = "settings.json が null だったので既定値で起動した。";
                    return new LauncherSettings();
                }

                return Sanitize(parsed);
            }
            catch (JsonException ex)
            {
                LastLoadError = "settings.json が読めないので既定値で起動した：" + ex.Message;
                return new LauncherSettings();
            }
            catch (IOException ex)
            {
                LastLoadError = "settings.json が開けないので既定値で起動した：" + ex.Message;
                return new LauncherSettings();
            }
            catch (UnauthorizedAccessException ex)
            {
                LastLoadError = "settings.json が開けないので既定値で起動した：" + ex.Message;
                return new LauncherSettings();
            }
        }
    }

    public void Save(LauncherSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var ticket = Interlocked.Increment(ref _lastTicket);
        Write(JsonSerializer.Serialize(Sanitize(settings), JsonOptions), ticket);
    }

    public Task SaveAsync(LauncherSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var ticket = Interlocked.Increment(ref _lastTicket);
        var json = JsonSerializer.Serialize(Sanitize(settings), JsonOptions);
        return Task.Run(() => Write(json, ticket));
    }

    private void Write(string json, long ticket)
    {
        lock (_gate)
        {
            // 後から頼まれた保存がもう済んでいる＝こちらの中身は古い。
            if (ticket < _writtenTicket)
            {
                return;
            }

            var dir = System.IO.Path.GetDirectoryName(Path);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            // 原子的な着地＝別檔に全部書き切ってから 1 手で差し替える（途中で落ちても
            // 元の settings.json は無傷）。取得台帳の .part→Rename と同じ作法。
            var temp = Path + ".tmp";
            File.WriteAllText(temp, json);
            File.Move(temp, Path, overwrite: true);
            _writtenTicket = ticket;
        }
    }

    /// <summary>
    /// 壊れた値を既定へ寄せる（**純関数的**＝渡された物を直して返す）。
    /// 0 のポート・負の待ち・空の変種で起動不能にならないための最後の砦。
    /// </summary>
    public static LauncherSettings Sanitize(LauncherSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        if (settings.Schema <= 0)
        {
            settings.Schema = 1;
        }

        if (string.IsNullOrWhiteSpace(settings.Variant))
        {
            settings.Variant = RuntimeVariants.Cu130;
        }

        if (settings.Port is < 1 or > 65535)
        {
            settings.Port = LauncherSettings.DefaultPort;
        }

        if (settings.ReadyTimeoutSeconds < 0)
        {
            settings.ReadyTimeoutSeconds = 0;
        }

        if (settings.EmptyCacheInterval < 0)
        {
            settings.EmptyCacheInterval = 0;
        }

        // 裁定 160／163＝GPU メモリの上限は 0（制限しない）か 5〜1024 GiB の整数。負・1024 超は「制限しない」に戻し、
        // 1〜4 は 5 に上げる（4 GiB では参照つきの長い読み上げが落ちる＝8 時間ソークの生きている確保の峰 4,123 MiB・裁定 162／
        // 3 GiB では読み込み自体が失敗する＝暖機のピーク 3.09 GiB・裁定 160）。
        if (settings.GpuMemoryLimitGiB is < 0 or > 1024)
        {
            settings.GpuMemoryLimitGiB = 0;
        }
        else if (settings.GpuMemoryLimitGiB is > 0 and < LauncherSettings.MinGpuMemoryLimitGiB)
        {
            settings.GpuMemoryLimitGiB = LauncherSettings.MinGpuMemoryLimitGiB;
        }

        settings.CpuFastThreads = CpuFastOptions.NormalizeThreads(settings.CpuFastThreads);
        settings.CpuFastDecoder = CpuFastOptions.NormalizeDecoder(settings.CpuFastDecoder);

        if (settings.UiScale is < 0.5 or > 3.0 || double.IsNaN(settings.UiScale))
        {
            settings.UiScale = 1.0;
        }

        if (settings.LastTestNumSteps is < 1 or > 120)
        {
            settings.LastTestNumSteps = 40;
        }

        // 発話テストの 2 欄＝長すぎる文は上限で切る（null＝未保存と、空＝空で保存した、は区別したまま通す）。
        settings.LastTestVoiceCaption = LauncherSettings.CutTestCaption(settings.LastTestVoiceCaption);
        settings.LastTestInstructions = LauncherSettings.CutTestCaption(settings.LastTestInstructions);

        settings.WarmupStages ??= [];
        settings.WarmupVoices ??= [];
        settings.VoiceOrder ??= [];

        // 焼き印の表（裁定 91・変種ごと）＝空の鍵と空の値を落とし、鍵の大小を問わない比較子で組み直す。
        // System.Text.Json は既定の比較子で表を作り直すので、ここを通さないと "CU126" が引けない。
        settings.RuntimeLedgers = LauncherSettings.CopyMap(settings.RuntimeLedgers);
        settings.InstalledAppVersions = LauncherSettings.CopyMap(settings.InstalledAppVersions);

        return settings;
    }
}
