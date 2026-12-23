using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Windows;

using QuickLook.Common.Commands;
using QuickLook.Common.Helpers;
using QuickLook.Common.Plugin.MoreMenu;

namespace QuickLook.Plugin.WavLabelViewer;

public enum FileKind
{
    Audio,
    Label,
}

public enum Viewer
{
    WavLabelViewer,
    /// <summary>음원은 미디어 플레이어, 라벨은 텍스트 뷰어</summary>
    QuickLook,
}

/// <summary>음원과 라벨 파일을 이 플러그인과 QuickLook 기본 뷰어 중 어디로 열지 정함</summary>
public static class Routing
{
    // 열려 있는 화면의 Settings가 닫힐 때 옛 값으로 덮어쓰지 않게 따로 저장
    public static Viewer GetViewer(FileKind kind)
        => Enum.TryParse(SettingHelper.Get<string>(kind + "Viewer", null, Settings.DOMAIN), out Viewer viewer) ? viewer : Viewer.WavLabelViewer;

    /// <summary>설정을 저장하고, 지금 보는 파일에 해당하면 고른 뷰어로 다시 엶</summary>
    public static void SetViewer(FileKind kind, Viewer viewer)
    {
        try
        {
            SettingHelper.Set(kind + "Viewer", viewer, Settings.DOMAIN);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // 파일에 남기지 못해도 QuickLook을 끌 때까지는 적용됨
        }

        // 누른 메뉴나 목록이 닫힌 뒤에 화면을 바꿈
        Application.Current?.Dispatcher.BeginInvoke(new Action(() =>
        {
            if (Plugin.GetKind(PreviewedPath) == kind)
                WindowManagerType.GetMethod("ReloadPreview")?.Invoke(WindowManager, null);
        }));
    }

    /// <summary>창 제목 줄의 "⋯" 메뉴에 넣을 항목. 기본 뷰어로 연 창에도 나타남</summary>
    public static IEnumerable<IMenuItem> GetMenuItems()
    {
        if (Plugin.GetKind(PreviewedPath) is not { } kind)
            return null;

        var target = GetViewer(kind) == Viewer.WavLabelViewer ? Viewer.QuickLook : Viewer.WavLabelViewer;
        return [new MoreMenuItem {
            Icon = "\uE8AB",
            Header = $"{(kind == FileKind.Audio ? "음원을" : "라벨을")} 항상 {GetName(kind, target)}로 열기",
            Command = new RelayCommand(() => SetViewer(kind, target)),
        }];
    }

    public static string GetName(FileKind kind, Viewer viewer)
        => viewer == Viewer.WavLabelViewer ? "WavLabelViewer" : kind == FileKind.Audio ? "미디어 플레이어" : "텍스트 뷰어";

    // 플러그인에 공개된 방법이 없어 QuickLook 내부를 직접 읽음. 이름이 바뀐 버전에서는 메뉴가 나타나지 않고 설정은 다음에 열 때 적용됨
    private static readonly Type WindowManagerType = Type.GetType("QuickLook.ViewWindowManager, QuickLook");

    private static object WindowManager => WindowManagerType?.GetMethod("GetInstance", BindingFlags.Static | BindingFlags.Public)?.Invoke(null, null);

    private static string PreviewedPath
        => WindowManagerType?.GetField("_invokedPath", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(WindowManager) as string;
}
