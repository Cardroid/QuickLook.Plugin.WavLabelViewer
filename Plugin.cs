using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;

using QuickLook.Common.Helpers;
using QuickLook.Common.Plugin;
using QuickLook.Common.Plugin.MoreMenu;

namespace QuickLook.Plugin.WavLabelViewer;

public class Plugin : IViewer, IMoreMenuExtended
{
    private static readonly string[] LabelExtensions = [".textgrid", ".lab", ".txt"];

    private static readonly string DllLocation = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);

    private ViewerPanel _panel;

    public int Priority => 0;

    public void Init() => AppDomain.CurrentDomain.AssemblyResolve += AssemblyResolve;

    public IEnumerable<IMenuItem> MenuItems => Routing.GetMenuItems();

    public bool CanHandle(string path) => GetKind(path) is { } kind && Routing.GetViewer(kind) == Viewer.WavLabelViewer;

    /// <returns>이 플러그인이 열 수 없는 파일이면 null</returns>
    public static FileKind? GetKind(string path)
    {
        if (!File.Exists(path))
            return null;

        // 열 수 없는 음원은 QuickLook 기본 플레이어에 맡김
        if (AudioData.IsAudio(path))
            return AudioData.CanOpen(path) ? FileKind.Audio : null;

        var extension = Path.GetExtension(path).ToLowerInvariant();
        if (!LabelExtensions.Contains(extension))
            return null;

        // 일반 텍스트 파일까지 가로채지 않도록 .txt는 같은 이름의 음원이 있을 때만 확인
        if (extension == ".txt" && FindAudio(path) == null)
            return null;
        return TryLoadLabels(path, out _) != null ? FileKind.Label : null;
    }

    public void Prepare(string path, ContextObject context)
    {
        var max = WindowHelper.GetCurrentDesktopSize();
        context.PreferredSize = new Size(max.Width * 0.75, max.Height * 0.75);
    }

    public void View(string path, ContextObject context)
    {
        string audioPath, message = null;
        LabelFile labels = null;

        if (AudioData.IsAudio(path))
        {
            audioPath = path;
            foreach (var candidate in LabelExtensions.SelectMany(e => FindSibling(path, e)))
            {
                labels = TryLoadLabels(candidate, out var error);
                if (labels != null)
                    break;
                // 같은 이름의 .txt는 라벨이 아닌 메모일 수 있으므로 알리지 않음
                if (!candidate.EndsWith(".txt"))
                    message ??= $"{Path.GetFileName(candidate)}: {error}";
            }
            if (labels != null)
                message = null;
        }
        else
        {
            labels = LabelFile.Load(path);
            audioPath = FindAudio(path);
            if (audioPath == null)
                message = "같은 이름의 음원 파일이 없어 라벨만 표시합니다.";
        }

        this._panel = new ViewerPanel(audioPath, labels, message);
        context.ViewerContent = this._panel;
        context.Title = Path.GetFileName(path);
        context.IsBusy = false;
    }

    public void Cleanup()
    {
        // 저장 확인 창이 떠 있는 동안 다시 불려도 한 번만 처리
        var panel = this._panel;
        this._panel = null;
        panel?.Close();
    }

    /// <summary>저장할 때 파일 이름의 대소문자가 바뀌지 않게 디스크에 있는 이름을 그대로 가져옴</summary>
    private static string[] FindSibling(string path, string extension)
    {
        var sibling = Path.ChangeExtension(path, extension);
        return File.Exists(sibling) ? Directory.GetFiles(Path.GetDirectoryName(sibling), Path.GetFileName(sibling)) : [];
    }

    private static string FindAudio(string path)
        => AudioData.Extensions.Select(e => Path.ChangeExtension(path, e)).FirstOrDefault(p => File.Exists(p) && AudioData.CanOpen(p));

    private static LabelFile TryLoadLabels(string path, out string error)
    {
        error = null;
        try
        {
            var labels = LabelFile.Load(path);
            if (labels.Tiers.Any(t => t.Labels.Count > 0))
                return labels;
            error = "라벨이 없습니다.";
        }
        catch (Exception e) when (e is FormatException or IOException or UnauthorizedAccessException)
        {
            error = e.Message;
        }
        return null;
    }

    private static Assembly AssemblyResolve(object sender, ResolveEventArgs e)
    {
        var path = Path.Combine(DllLocation, new AssemblyName(e.Name).Name + ".dll");
        return File.Exists(path) ? Assembly.LoadFrom(path) : null;
    }
}
