using System;
using System.IO;

using QuickLook.Common.Helpers;

namespace QuickLook.Plugin.WavLabelViewer;

public sealed class Settings
{
    public const string DOMAIN = $"QuickLook.Plugin.{nameof(WavLabelViewer)}";

    public bool ShowWaveform { get; set; } = true;
    public bool ShowLabels { get; set; } = true;
    public bool SplitWaveform { get; set; } = true;
    public int WaveformOpacity { get; set; } = 60;

    public SpectrogramType Spectrogram { get; set; } = SpectrogramType.Mel;
    public SpectrogramColor SpectrogramColor { get; set; } = SpectrogramColor.Inferno;
    public int FFTSize { get; set; } = 1024;
    public int MelBands { get; set; } = 80;

    /// <summary>0이면 음원이 담을 수 있는 최대 주파수까지 표시</summary>
    public int MaxFrequency { get; set; } = 0;

    public double Volume { get; set; } = 1;
    public bool Loop { get; set; }
    public bool ShowDetails { get; set; }

    public static Settings Load()
    {
        var settings = new Settings {
            // 처음에는 QuickLook 기본 플레이어에서 쓰던 음량과 반복 설정을 이어받음
            Volume = SettingHelper.Get("VolumeDouble", 1d, "QuickLook.Plugin.VideoViewer"),
            Loop = SettingHelper.Get("ShouldLoop", false, "QuickLook.Plugin.VideoViewer"),
        };

        foreach (var property in typeof(Settings).GetProperties())
        {
            // SettingHelper.Get은 문자열을 enum으로 변환하지 못하므로 직접 변환
            var text = SettingHelper.Get<string>(property.Name, null, DOMAIN);
            if (text == null)
                continue;
            try
            {
                property.SetValue(settings, property.PropertyType.IsEnum
                    ? Enum.Parse(property.PropertyType, text)
                    : Convert.ChangeType(text, property.PropertyType));
            }
            catch (Exception e) when (e is FormatException or ArgumentException or OverflowException or InvalidCastException)
            {
                // 읽을 수 없는 값은 기본값을 씀
            }
        }

        // 설정 파일을 직접 고쳐 계산할 수 없는 값이 들어온 경우
        if (settings.FFTSize is not (256 or 512 or 1024 or 2048 or 4096))
            settings.FFTSize = 1024;
        settings.MelBands = Math.Max(20, Math.Min(256, settings.MelBands));
        settings.Volume = Math.Max(0, Math.Min(1, settings.Volume));
        return settings;
    }

    public void Save()
    {
        try
        {
            foreach (var property in typeof(Settings).GetProperties())
                SettingHelper.Set(property.Name, property.GetValue(this), DOMAIN);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // 설정을 남기지 못해도 미리보기는 계속 쓸 수 있어야 함
        }
    }
}
