using System;
using System.IO;
using System.Reflection;

using NWaves.FeatureExtractors.Options;
using NWaves.Windows;

using QuickLook.Common.Helpers;

namespace QuickLook.Plugin.WavLabelViewer;

public class Settings
{
    private Settings()
    {
    }

    public const string DOMAIN = $"QuickLook.Plugin.{nameof(WavLabelViewer)}";

    public static readonly Settings Default = new();

    public static string Version => Assembly.GetAssembly(typeof(Settings)).GetName().Version.ToString();
    private string ConfigVersion;

    public bool UseAxesLock { get; set; } = true;

    public bool ShowWaveform { get; set; } = true;
    public bool ShowSpectrogram { get; set; } = true;
    public bool ShowLabels { get; set; } = true;

    public int FFTSize { get; set; } = 1024;
    public int HopSize { get; set; } = 256;
    public WindowType WindowType { get; set; } = WindowType.Hamming;
    public NonLinearityType NonLinearityType { get; set; } = NonLinearityType.None;
    public SpectrumType SpectrumType { get; set; } = SpectrumType.MagnitudeNormalized;

    public static Settings Load()
    {
        Settings settings = new() {
            ConfigVersion = SettingHelper.Get(nameof(ConfigVersion), Default.ConfigVersion, DOMAIN),
            UseAxesLock = SettingHelper.Get(nameof(UseAxesLock), Default.UseAxesLock, DOMAIN),
            ShowWaveform = SettingHelper.Get(nameof(ShowWaveform), Default.ShowWaveform, DOMAIN),
            ShowSpectrogram = SettingHelper.Get(nameof(ShowSpectrogram), Default.ShowSpectrogram, DOMAIN),
            ShowLabels = SettingHelper.Get(nameof(ShowLabels), Default.ShowLabels, DOMAIN),
            FFTSize = SettingHelper.Get(nameof(FFTSize), Default.FFTSize, DOMAIN),
            HopSize = SettingHelper.Get(nameof(HopSize), Default.HopSize, DOMAIN),
            WindowType = GetEnum(nameof(WindowType), Default.WindowType),
            NonLinearityType = GetEnum(nameof(NonLinearityType), Default.NonLinearityType),
            SpectrumType = GetEnum(nameof(SpectrumType), Default.SpectrumType),
        };

        return settings;
    }

    // SettingHelper.Get은 문자열을 enum으로 변환하지 못하고 항상 기본값을 반환함
    private static T GetEnum<T>(string id, T failsafe) where T : struct
        => Enum.TryParse(SettingHelper.Get(id, failsafe.ToString(), DOMAIN), out T value) ? value : failsafe;

    public void Save()
    {
        SettingHelper.Set(nameof(this.ConfigVersion), Version, DOMAIN);
        SettingHelper.Set(nameof(this.UseAxesLock), this.UseAxesLock, DOMAIN);
        SettingHelper.Set(nameof(this.ShowWaveform), this.ShowWaveform, DOMAIN);
        SettingHelper.Set(nameof(this.ShowSpectrogram), this.ShowSpectrogram, DOMAIN);
        SettingHelper.Set(nameof(this.ShowLabels), this.ShowLabels, DOMAIN);
        SettingHelper.Set(nameof(this.FFTSize), this.FFTSize, DOMAIN);
        SettingHelper.Set(nameof(this.HopSize), this.HopSize, DOMAIN);
        SettingHelper.Set(nameof(this.WindowType), this.WindowType, DOMAIN);
        SettingHelper.Set(nameof(this.NonLinearityType), this.NonLinearityType, DOMAIN);
        SettingHelper.Set(nameof(this.SpectrumType), this.SpectrumType, DOMAIN);
    }

    public static void Update()
    {
        var configPath = Path.Combine(SettingHelper.LocalDataPath, DOMAIN + ".config");

        if (File.Exists(configPath))
        {
            var settings = Load();
            if (settings.ConfigVersion == null || settings.ConfigVersion != Version)
                settings.Save();
        }
        else
            Default.Save();
    }
}
