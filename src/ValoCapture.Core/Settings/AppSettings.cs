using System.Text.Json;
using ValoCapture.Core.Game;
using ValoCapture.Core.Recording;
using ValoCapture.Core.Sessions;

namespace ValoCapture.Core.Settings;

/// <summary>アプリの設定。%APPDATA%\ValoCapture\settings.json に保存する。</summary>
public sealed class AppSettings
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public string RecordingsRoot { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "ValoCapture");

    public List<string> TargetQueues { get; set; } = [QueueIds.Competitive];

    public int Framerate { get; set; } = 60;
    public int BitrateKbps { get; set; } = 15_000;

    /// <summary>出力解像度。幅か高さが 0 以下なら録画対象の解像度のまま。</summary>
    public int OutputWidth { get; set; } = 1920;
    public int OutputHeight { get; set; } = 1080;
    public bool CaptureMicrophone { get; set; }

    /// <summary>true なら VALORANT のゲーム画面だけを録画する。false ならモニター全体。</summary>
    public bool CaptureGameWindow { get; set; } = true;

    /// <summary>モニター全体を録画するときのモニター（\\.\DISPLAY1 など）。null ならメインモニター。</summary>
    public string? MonitorDeviceName { get; set; }

    /// <summary>ゲーム音を録音する再生デバイスの ID。null なら Windows の既定のデバイス。</summary>
    public string? OutputDeviceId { get; set; }

    /// <summary>マイクの録音デバイスの ID。null なら Windows の既定のデバイス。</summary>
    public string? InputDeviceId { get; set; }

    /// <summary>録画に入れるゲーム音・マイクの音量（%）。100 で元の大きさ。</summary>
    public int SystemAudioVolumePercent { get; set; } = 100;
    public int MicrophoneVolumePercent { get; set; } = 100;

    /// <summary>録画全体の容量の上限（GB）。超えたら古い試合から削除する（ブックマークは残す）。0 なら無制限。</summary>
    public int StorageLimitGb { get; set; }
    public long DefaultOffsetMs { get; set; } = SessionOrchestrator.CalibratedOffsetMs;

    /// <summary>クリップを Discord 用に書き出すときのサイズの上限（MB）。無料は 20、Nitro Basic は 50、Nitro は 1000。</summary>
    public int DiscordUploadLimitMb { get; set; } = 20;

    /// <summary>ビューアの再生音量（0〜1）。</summary>
    public double Volume { get; set; } = 0.8;

    /// <summary>ビューアの左（試合一覧）・右（イベント）のペインを折りたたんでいるか。</summary>
    public bool LeftPaneCollapsed { get; set; }
    public bool RightPaneCollapsed { get; set; }

    /// <summary>ビューアのウィンドウの位置と大きさ（最大化しているときは元に戻したときの位置）。null なら画面に合わせて決める。</summary>
    public WindowBounds? WindowBounds { get; set; }
    public bool WindowMaximized { get; set; }

    /// <summary>起動時と 1 日 1 回、新しいバージョンを確認してダウンロードしておくか（適用はユーザーの操作で行う）。</summary>
    public bool CheckForUpdates { get; set; } = true;

    /// <summary>前回起動したバージョン。今のバージョンと違えば更新されたとみなして起動時に知らせる。</summary>
    public string? LastRunVersion { get; set; }

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ValoCapture", "settings.json");

    /// <summary>旧名（ValoRecorder）のときの設定ファイル。新しい場所にまだ設定がなければこちらを読む。</summary>
    public static string LegacyPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ValoRecorder", "settings.json");

    /// <summary>設定を読む。ファイルがない・壊れている場合は既定値。</summary>
    public static AppSettings Load(string? path = null)
    {
        path ??= !File.Exists(DefaultPath) && File.Exists(LegacyPath) ? LegacyPath : DefaultPath;
        try
        {
            return File.Exists(path)
                ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path)) ?? new()
                : new();
        }
        catch (JsonException) { return new(); }
    }

    public void Save(string? path = null)
    {
        path ??= DefaultPath;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(this, JsonOptions));
    }

    /// <summary>音量（%）を倍率にする。手で書き換えた極端な値は 0〜400% に収める。</summary>
    private static double VolumeScale(int percent) => Math.Clamp(percent, 0, 400) / 100.0;

    public RecorderSettings ToRecorderSettings() => new()
    {
        Framerate = Framerate,
        BitrateKbps = BitrateKbps,
        OutputSize = OutputWidth > 0 && OutputHeight > 0 ? (OutputWidth, OutputHeight) : null,
        CaptureGameWindow = CaptureGameWindow,
        MonitorDeviceName = MonitorDeviceName,
        CaptureMicrophone = CaptureMicrophone,
        SystemAudioDeviceId = OutputDeviceId,
        MicrophoneDeviceId = InputDeviceId,
        SystemAudioVolume = VolumeScale(SystemAudioVolumePercent),
        MicrophoneVolume = VolumeScale(MicrophoneVolumePercent),
    };
}
