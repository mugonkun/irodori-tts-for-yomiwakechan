using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;
using System.Windows.Interop;
using IrodoriTtsYwk.Launcher.Audio;
using IrodoriTtsYwk.Launcher.Contracts;
using IrodoriTtsYwk.Launcher.Services.Http;
using IrodoriTtsYwk.Launcher.Services.Server;
using IrodoriTtsYwk.Launcher.ViewModels;
using Xunit;

namespace IrodoriTtsYwk.Launcher.Tests;

/// <summary>
/// 発話テストの「人物像」「演技指示」を settings.json に覚える（司令官の指示 2026-12-29）。
/// 初期の文・復元・空の復元・切り詰め・壊れた檔・書く合図・設定の〔適用〕との同居。
/// </summary>
public sealed class TryCaptionMemoryTests : IDisposable
{
    private readonly string _dir = Path.Combine(
        Path.GetTempPath(), "ywk-try-caption-" + Guid.NewGuid().ToString("N"));

    public TryCaptionMemoryTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
            // 掃除は best effort
        }
    }

    private string SettingsPath => Path.Combine(_dir, "settings.json");

    private LauncherSettings LoadText(string json, out JsonSettingsStore store)
    {
        File.WriteAllText(SettingsPath, json);
        store = new JsonSettingsStore(SettingsPath);
        return store.Load();
    }

    private static TryViewModel Create(
        LauncherSettings settings, ISettingsStore? store = null, IWrapperClient? client = null) =>
        new(() => client, new QuietPlayer(), settings, store) { Input = "あ。" };

    // ---------------- 起動時の文 ----------------

    [Fact]
    public void 一度も保存していなければ初期の文が入っている()
    {
        var vm = Create(new LauncherSettings());
        Assert.Equal("若い女性", vm.VoiceCaption);
        Assert.Equal("ハキハキしゃべる", vm.Instructions);
    }

    [Fact]
    public void 欄の無い古い檔もnullも初期の文で始まりほかの欄は生きる()
    {
        foreach (var json in new[]
        {
            "{\"schema\":1,\"port\":18096}",
            "{\"schema\":1,\"port\":18096,\"lastTestVoiceCaption\":null,\"lastTestInstructions\":null}",
        })
        {
            var settings = LoadText(json, out var store);
            Assert.Null(store.LastLoadError);
            Assert.Equal(18096, settings.Port);
            Assert.Null(settings.LastTestVoiceCaption);
            Assert.Null(settings.LastTestInstructions);

            var vm = Create(settings);
            Assert.Equal(UiStrings.TryVoiceCaptionDefault, vm.VoiceCaption);
            Assert.Equal(UiStrings.TryInstructionsDefault, vm.Instructions);
        }
    }

    [Theory]
    [InlineData("低い\r\n男性の声😀", "ゆっくり")]
    [InlineData("", "")] // 空にした人には、空のまま返す
    [InlineData("", "ゆっくり")]
    public async Task 残した文は次の起動で戻る(string voice, string how)
    {
        var store = new JsonSettingsStore(SettingsPath);
        var vm = Create(new LauncherSettings(), store);
        vm.VoiceCaption = voice;
        vm.Instructions = how;
        await vm.SaveCaptionsAsync();

        var again = new JsonSettingsStore(SettingsPath);
        var next = Create(again.Load(), again);
        Assert.Null(again.LastLoadError);
        Assert.Equal(voice, next.VoiceCaption);
        Assert.Equal(how, next.Instructions);

        using var json = JsonDocument.Parse(File.ReadAllText(SettingsPath));
        Assert.Equal(1, json.RootElement.GetProperty("schema").GetInt32());
        Assert.Equal(voice, json.RootElement.GetProperty("lastTestVoiceCaption").GetString());
        Assert.Equal(how, json.RootElement.GetProperty("lastTestInstructions").GetString());
    }

    // ---------------- 長すぎる文・壊れた檔 ----------------

    [Fact]
    public async Task 長すぎる文は2048字で切る()
    {
        var full = new string('あ', 2048);
        var settings = LoadText(
            JsonSerializer.Serialize(new { lastTestVoiceCaption = full + "い", lastTestInstructions = full }), out _);
        Assert.Equal(full, settings.LastTestVoiceCaption);
        Assert.Equal(full, settings.LastTestInstructions);

        // 2 つ組の真ん中では切らない。
        Assert.Equal(new string('a', 2047), LauncherSettings.CutTestCaption(new string('a', 2047) + "😀"));

        // 画面から残す時も同じ。切った後の文と同じなら、もう書かない。
        var store = new FakeStore();
        var vm = Create(new LauncherSettings(), store);
        vm.VoiceCaption = full + "いい";
        await vm.SaveCaptionsAsync();
        Assert.Equal(full, Assert.Single(store.Saved).LastTestVoiceCaption);
        await vm.SaveCaptionsAsync();
        Assert.Single(store.Saved);
    }

    [Theory]
    [InlineData("123")]
    [InlineData("true")]
    [InlineData("[\"a\",{\"b\":[1]}]")]
    [InlineData("{\"a\":{\"b\":1}}")]
    [InlineData("\"\\uD83D\"")] // 片割れだけの綴り
    public void 文字列でない値は未保存と読みほかの欄は生きる(string junk)
    {
        var settings = LoadText(
            "{\"lastTestVoiceCaption\":" + junk + ",\"lastTestInstructions\":\"ゆっくり\",\"port\":18097}", out var store);

        Assert.Null(store.LastLoadError);
        Assert.Null(settings.LastTestVoiceCaption);
        Assert.Equal("ゆっくり", settings.LastTestInstructions);
        Assert.Equal(18097, settings.Port);
        Assert.Equal(UiStrings.TryVoiceCaptionDefault, Create(settings).VoiceCaption);
    }

    // ---------------- 書く合図 ----------------

    [Fact]
    public async Task 変わっていなければ書かない()
    {
        var store = new FakeStore();
        var settings = new LauncherSettings();
        var vm = Create(settings, store);

        await vm.SaveCaptionsAsync();
        vm.VoiceCaption = "低い声";
        vm.VoiceCaption = UiStrings.TryVoiceCaptionDefault; // 書いて戻した
        await vm.SaveCaptionsAsync();
        await vm.SynthesizeAsync();
        Assert.Empty(store.Saved);
        Assert.Null(settings.LastTestVoiceCaption);

        // 片方だけ変えた回＝触っていない欄は未保存のまま。
        vm.VoiceCaption = "低い声";
        Assert.Empty(store.Saved); // 打鍵では書かない
        await vm.SaveCaptionsAsync();
        await vm.SaveCaptionsAsync();
        var saved = Assert.Single(store.Saved);
        Assert.Equal("低い声", saved.LastTestVoiceCaption);
        Assert.Null(saved.LastTestInstructions);

        // 残した後に初期の文へ戻したのは、変えた回である。
        vm.VoiceCaption = UiStrings.TryVoiceCaptionDefault;
        await vm.SaveCaptionsAsync();
        Assert.Equal(2, store.Saved.Count);
        Assert.Equal(UiStrings.TryVoiceCaptionDefault, settings.LastTestVoiceCaption);
    }

    [Fact]
    public async Task しゃべらせるを押した回に残す()
    {
        var store = new FakeStore();
        using var client = Client();
        var vm = Create(new LauncherSettings(), store, client);
        vm.Instructions = "ゆっくり";

        await vm.SynthesizeAsync();

        Assert.True(vm.HasAudio);
        Assert.Equal("ゆっくり", Assert.Single(store.Saved).LastTestInstructions);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task 書けなくても読み上げは通り次の合図で書き直す(bool throwsInline)
    {
        var store = new FakeStore { Fail = true, ThrowInline = throwsInline };
        using var client = Client();
        var vm = Create(new LauncherSettings(), store, client);
        string? logged = null;
        vm.Log = line => logged = line;
        vm.VoiceCaption = "低い声";

        await vm.SynthesizeAsync();
        await vm.SaveCaptionsAsync();
        Assert.True(vm.HasAudio);
        Assert.Equal(UiStrings.TryPlaying, vm.Message);
        Assert.Empty(store.Saved);
        Assert.Contains("保存できませんでした", logged, StringComparison.Ordinal);

        // 文は同じでも、まだ檔に届いていないので書き直す。
        store.Fail = false;
        await vm.SaveCaptionsAsync();
        Assert.Equal("低い声", Assert.Single(store.Saved).LastTestVoiceCaption);
        await vm.SaveCaptionsAsync();
        Assert.Single(store.Saved);
    }

    /// <summary>本物のタブで切り替える（窓は出さない＝見えない HWND に載せる）。</summary>
    [Fact]
    public void 別のタブへ移った回に残す() => OnSta(() =>
    {
        var store = new FakeStore();
        var vm = Create(new LauncherSettings(), store);
        var tabs = new TabControl();
        tabs.Items.Add(new TabItem { Content = new Views.TryView { DataContext = vm } });
        tabs.Items.Add(new TabItem { Content = new TextBlock() });

        using var source = new HwndSource(new HwndSourceParameters("ywk-try-caption") { WindowStyle = 0 });
        source.RootVisual = tabs;
        tabs.UpdateLayout();
        Assert.True(((Views.TryView)((TabItem)tabs.Items[0]!).Content).IsVisible);

        vm.VoiceCaption = "低い声";
        Assert.Empty(store.Saved);
        tabs.SelectedIndex = 1;
        tabs.UpdateLayout();
        Assert.Equal("低い声", Assert.Single(store.Saved).LastTestVoiceCaption);

        // 戻って、何も変えずにまた離れる＝書かない。
        tabs.SelectedIndex = 0;
        tabs.UpdateLayout();
        tabs.SelectedIndex = 1;
        tabs.UpdateLayout();
        Assert.Single(store.Saved);
    });

    // ---------------- 終了 ----------------

    [Fact]
    public async Task 閉じぎわの保存は待てて落ちても遅くても終われる()
    {
        Assert.True(ShutdownSequence.WaitForSettingsSave(null, TimeSpan.Zero));
        Assert.False(ShutdownSequence.WaitForSettingsSave(
            Task.FromException(new IOException("書けません")), TimeSpan.FromSeconds(1)));

        var gate = new TaskCompletionSource();
        var store = new FakeStore { Gate = gate.Task };
        var vm = Create(new LauncherSettings(), store);
        vm.VoiceCaption = "低い声";
        var saving = vm.SaveCaptionsAsync();
        Assert.False(ShutdownSequence.WaitForSettingsSave(saving, TimeSpan.FromMilliseconds(20)));

        // 書いている途中の保存は、変わっていない回の返り値にも乗る＝閉じる側が待てる。
        Assert.Same(saving, vm.SaveCaptionsAsync());
        gate.SetResult();
        await saving;
        Assert.True(ShutdownSequence.WaitForSettingsSave(saving, TimeSpan.Zero));
    }

    /// <summary>UI の糸で待っても、待ち合って止まらない（書き終わりが UI の糸を要らない）。</summary>
    [Fact]
    public void 画面の糸で待っても止まらない() => OnSta(() =>
    {
        SynchronizationContext.SetSynchronizationContext(
            new System.Windows.Threading.DispatcherSynchronizationContext());
        var store = new JsonSettingsStore(SettingsPath);
        var vm = Create(new LauncherSettings(), store);
        vm.VoiceCaption = "低い声";
        Assert.True(ShutdownSequence.WaitForSettingsSave(vm.SaveCaptionsAsync(), TimeSpan.FromSeconds(20)));
        Assert.Equal("低い声", store.Load().LastTestVoiceCaption);
    });

    // ---------------- 書き手の順番 ----------------

    [Fact]
    public async Task 後から頼んだ保存が必ず残る()
    {
        var store = new JsonSettingsStore(SettingsPath);
        var settings = new LauncherSettings();
        for (var i = 0; i < 50; i++)
        {
            settings.LastTestVoiceCaption = "文 " + i;
            settings.Port = 18000;
            var background = store.SaveAsync(settings);
            settings.Port = 18100 + i;
            store.Save(settings); // 〔適用〕など、画面の糸の保存
            await background;
            Assert.Equal(18100 + i, store.Load().Port);
        }

        Assert.False(File.Exists(SettingsPath + ".tmp"));
    }

    [Fact]
    public async Task 書けない場所では失敗を返す()
    {
        Directory.CreateDirectory(SettingsPath); // 檔の名の所にフォルダが在る
        var store = new JsonSettingsStore(SettingsPath);
        await Assert.ThrowsAnyAsync<Exception>(() => store.SaveAsync(new LauncherSettings()));

        var vm = Create(new LauncherSettings(), store);
        vm.VoiceCaption = "低い声";
        await vm.SaveCaptionsAsync(); // 画面の側へは投げない
    }

    // ---------------- 設定の〔適用〕・写し ----------------

    [Fact]
    public async Task 設定の適用は新しい文を巻き戻さない()
    {
        var ledger = Path.Combine(_dir, "app", "ledger");
        Directory.CreateDirectory(ledger);
        foreach (var name in new[] { "runtime-cu130", "runtime-cpu", "models", "python-embed" })
        {
            File.WriteAllText(Path.Combine(ledger, name + ".json"), "{}");
        }

        var paths = new AppPaths(
            Path.Combine(_dir, "install"), Path.Combine(_dir, "app"), Path.Combine(_dir, "runtime"),
            Path.Combine(_dir, "data"), developerMode: true);
        var store = new JsonSettingsStore(paths.SettingsPath);
        var live = new LauncherSettings { LastTestVoiceCaption = "古い文", LastTestInstructions = "古い指示" };
        var screen = new SettingsViewModel(live, store, paths, null, new DriverRequirement());
        var vm = Create(live, store);

        screen.Port = 18099; // 編集中（写しは古い文のまま）
        vm.VoiceCaption = "新しい文";
        vm.Instructions = string.Empty;
        await vm.SaveCaptionsAsync();
        screen.Apply();

        Assert.Equal(UiStrings.SettingsSaved, screen.Message);
        var written = new JsonSettingsStore(paths.SettingsPath).Load();
        Assert.Equal(18099, written.Port);
        Assert.Equal("新しい文", written.LastTestVoiceCaption);
        Assert.Equal(string.Empty, written.LastTestInstructions);
    }

    [Fact]
    public void 写しは2欄を保つ()
    {
        var copy = new LauncherSettings { LastTestVoiceCaption = "低い声", LastTestInstructions = string.Empty }.Clone();
        Assert.Equal("低い声", copy.LastTestVoiceCaption);
        Assert.Equal(string.Empty, copy.LastTestInstructions);
        Assert.Null(new LauncherSettings().Clone().LastTestVoiceCaption);

        // 是正（2026-12-29）＝「新しくなった分だけ取り直す」の切が、写しで既定（入）に戻っていた。
        Assert.False(new LauncherSettings { DifferentialUpdate = false }.Clone().DifferentialUpdate);
        Assert.True(new LauncherSettings { DifferentialUpdate = true }.Clone().DifferentialUpdate);
    }

    // ---------------- 道具 ----------------

    private static WrapperClient Client() =>
        new(new Uri("http://127.0.0.1:18099/"), new SpeechHandler());

    private static void OnSta(Action body)
    {
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                body();
            }
            catch (Exception ex)
            {
                failure = ExceptionDispatchInfo.Capture(ex);
            }
            finally
            {
                System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        failure?.Throw();
    }

    private sealed class FakeStore : ISettingsStore
    {
        public System.Collections.Generic.List<LauncherSettings> Saved { get; } = [];

        public bool Fail { get; set; }

        public bool ThrowInline { get; set; }

        public Task Gate { get; set; } = Task.CompletedTask;

        public string Path => "settings.json";

        public string? LastLoadError => null;

        public LauncherSettings Load() => new();

        public void Save(LauncherSettings settings) => Saved.Add(settings.Clone());

        public Task SaveAsync(LauncherSettings settings)
        {
            if (Fail)
            {
                var error = new IOException("書けません");
                return ThrowInline ? throw error : Task.FromException(error);
            }

            Save(settings);
            return Gate;
        }
    }

    private sealed class SpeechHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(WavTests.MakeWav(24000, new short[2400])),
            });
    }

    private sealed class QuietPlayer : IAudioPlayer
    {
        public bool IsPlaying => false;

        public PlaybackResult Play(byte[] wav) => new(true, 0.1, null, null);

        public PlaybackResult PlayFile(string path) => new(true, 0.1, null, null);

        public void Stop()
        {
        }

        public void Dispose()
        {
        }
    }
}
