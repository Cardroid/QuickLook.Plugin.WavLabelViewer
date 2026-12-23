using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

using QuickLook.Common.Helpers;

namespace QuickLook.Plugin.WavLabelViewer;

public partial class ViewerPanel : UserControl
{
    private static readonly double[] Speeds = [0.5, 0.75, 1, 1.25, 1.5, 2];

    private readonly Settings _settings = Settings.Load();
    private readonly GraphView _graph;
    private readonly string _audioPath;
    private readonly string _labelMessage;
    private readonly CancellationTokenSource _cancel = new();
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };

    private LabelEditor _editor;
    private AudioData _audio;
    private Player _player;
    private KeyHook _hook;
    private double _playStart;
    private double? _playEnd;
    private bool _isUpdating;
    private bool _isSeeking;
    private bool _isEditing;
    private double _lastVolume = 0.7;
    private string _notice;

    public ViewerPanel(string audioPath, LabelFile labels, string message)
    {
        this._audioPath = audioPath;
        this._labelMessage = message;
        this.InitializeComponent();
        this.SetTheme(OSThemeHelper.AppsUseDarkTheme()); // InitializeComponent가 Resources를 채운 뒤에 색을 넣음

        this._graph = new GraphView(this._settings);
        this.GraphHost.Children.Insert(0, this._graph);
        if (labels != null)
        {
            this._editor = new LabelEditor(labels);
            this._editor.Changed += this.OnLabelsChanged;
            this._graph.SetEditor(this._editor);
            this._graph.SetDuration(this._editor.Duration);
        }

        this.InitializeControls();
        this.InitializeSettings();
        this.UpdateControls();
        if (audioPath != null)
            this.LoadAudio();
        else
            this.ShowMessage(message);
    }

    #region 화면 구성

    private void SetTheme(bool dark)
    {
        void Set(string key, string darkColor, string lightColor)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(dark ? darkColor : lightColor));
            brush.Freeze();
            this.Resources[key + "Brush"] = brush;
        }
        Set("Window", "#202020", "#f7f7f7");
        Set("Bar", "#272727", "#ffffff");
        Set("Line", "#3a3a3a", "#dcdcdc");
        Set("Text", "#f3f3f3", "#1b1b1b");
        Set("SubText", "#ababab", "#5f5f5f");
        Set("Hover", "#353535", "#ececec");
        Set("Press", "#404040", "#e0e0e0");
        Set("Track", "#5a5a5a", "#b9b9b9");
        Set("Accent", "#4cc2ff", "#0067c0");
        Set("OnAccent", "#00131f", "#ffffff");
        Set("Plot", "#111111", "#ffffff");
        Set("Popup", "#2c2c2c", "#ffffff");
        Set("Warn", "#ffc83d", "#8a5700");
        Set("Edit", "#26353d", "#d8e5f0");
    }

    private void InitializeControls()
    {
        foreach (var speed in Speeds)
            this.SpeedBox.Items.Add(speed.ToString("0.##", CultureInfo.InvariantCulture) + "×");
        this.SpeedBox.SelectedIndex = Array.IndexOf(Speeds, 1.0);
        this.LoopButton.IsChecked = this._settings.Loop;
        this.VolumeSlider.Value = this._settings.Volume;
        this.DetailButton.IsChecked = this._settings.ShowDetails;
        this.WaveformButton.IsChecked = this._settings.ShowWaveform;
        this.LabelButton.IsChecked = this._settings.ShowLabels;
        foreach (var button in this.SpectrogramButtons.Children.OfType<RadioButton>())
        {
            var type = (SpectrogramType)Enum.Parse(typeof(SpectrogramType), (string)button.Tag);
            button.IsChecked = type == this._settings.Spectrogram;
            button.Click += (_, _) =>
            {
                this._settings.Spectrogram = type;
                this._graph.UpdateSpectrogram();
                this._settings.Save();
            };
        }

        this.PlayButton.Click += (_, _) => this.TogglePlay();
        this.LoopButton.Click += (_, _) =>
        {
            this._settings.Loop = this.LoopButton.IsChecked == true;
            if (this._player != null)
                this._player.IsLooping = this._settings.Loop;
            this._settings.Save();
        };
        this.SpeedBox.SelectionChanged += (_, _) =>
        {
            if (this._player?.IsPlaying == true)
                this.Play(this._player.Position, this._playStart, this._playEnd);
        };
        this.VolumeSlider.ValueChanged += (_, _) => this.SetVolume();
        this.MuteButton.Click += (_, _) =>
        {
            if (this.VolumeSlider.Value > 0)
                this._lastVolume = this.VolumeSlider.Value;
            this.VolumeSlider.Value = this.VolumeSlider.Value > 0 ? 0 : this._lastVolume;
        };
        this.DetailButton.Click += (_, _) =>
        {
            this._settings.ShowDetails = this.DetailButton.IsChecked == true;
            this._settings.Save();
            this.UpdateControls();
        };

        this.SeekSlider.PreviewMouseLeftButtonDown += (_, _) => this._isSeeking = true;
        this.SeekSlider.AddHandler(MouseLeftButtonUpEvent, new MouseButtonEventHandler((_, _) => this.EndSeek()), true);
        this.SeekSlider.LostMouseCapture += (_, _) => this.EndSeek();
        this.SeekSlider.ValueChanged += (_, _) =>
        {
            if (this._isUpdating)
                return;
            // 끄는 동안에는 위치만 보여 주고 놓을 때 소리를 옮김
            if (this._isSeeking)
                this.ShowPosition(this.SeekSlider.Value * this.AudioDuration);
            else
                this.Seek(this.SeekSlider.Value * this.AudioDuration);
        };

        this.WaveformButton.Click += (_, _) =>
        {
            this._settings.ShowWaveform = this.WaveformButton.IsChecked == true;
            this._graph.Redraw();
            this._settings.Save();
        };
        this.LabelButton.Click += (_, _) =>
        {
            this._settings.ShowLabels = this.LabelButton.IsChecked == true;
            this._graph.Redraw();
            this._settings.Save();
        };
        this.ZoomOutButton.Click += (_, _) => this._graph.Zoom(1 / 0.6);
        this.ZoomInButton.Click += (_, _) => this._graph.Zoom(0.6);
        this.FitButton.Click += (_, _) => this._graph.ShowAll();
        this.SettingsButton.Click += (_, _) => this.SettingsPanel.Visibility = this.SettingsButton.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;

        this.EditButton.Click += (_, _) => this.BeginEdit();
        this.DoneButton.Click += (_, _) => this.EndEdit();
        this.UndoButton.Click += (_, _) => this._editor.Undo();
        this.RedoButton.Click += (_, _) => this._editor.Redo();
        this.SplitButton.Click += (_, _) => this._editor.Split(this._graph.Position);
        this.MergeButton.Click += (_, _) => this._editor.MergeNext();
        this.RenameButton.Click += (_, _) => this.BeginRename();
        this.DeleteButton.Click += (_, _) => this._editor.Delete();
        this.SaveButton.Click += (_, _) => this.SaveLabels();
        this.PlayRangeButton.Click += (_, _) => this.PlaySelection();

        this.NameBox.LostKeyboardFocus += (_, _) => this.EndRename(true);
        this.NameBox.PreviewKeyDown += (_, e) =>
        {
            // 한글 조합 중에는 Key가 ImeProcessed이므로 조합을 끝내는 Enter와 섞이지 않음
            if (e.Key is not (Key.Enter or Key.Escape))
                return;
            this.EndRename(e.Key == Key.Enter);
            e.Handled = true;
        };

        this._graph.SeekRequested += this.Seek;
        this._graph.RenameRequested += this.BeginRename;
        this._graph.ViewChanged += () => this.EndRename(true);
        this._graph.MouseDown += (_, _) => this.CloseSettings();
        this._timer.Tick += (_, _) => this.OnTick();
        this.PreviewKeyDown += this.OnKeyDown;
        this.Loaded += (_, _) => this._hook ??= new KeyHook(this.RouteKey);
    }

    private void InitializeSettings()
    {
        void Row(string name, FrameworkElement control)
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
            control.Width = 148;
            DockPanel.SetDock(control, Dock.Right);
            System.Windows.Automation.AutomationProperties.SetName(control, name);
            row.Children.Add(control);
            row.Children.Add(new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center });
            this.SettingRows.Children.Add(row);
        }
        void Choice<T>(string name, T current, Action<T> set, bool isSpectrogram, params (string text, T value)[] items)
        {
            var box = new ComboBox();
            foreach (var item in items)
                box.Items.Add(item.text);
            box.SelectedIndex = Array.FindIndex(items, i => Equals(i.value, current));
            box.SelectionChanged += (_, _) =>
            {
                set(items[box.SelectedIndex].value);
                if (isSpectrogram)
                    this._graph.UpdateSpectrogram();
                else
                    this._graph.Redraw();
                this._settings.Save();
            };
            Row(name, box);
        }

        var s = this._settings;
        Choice("파형 위치", s.SplitWaveform, v => s.SplitWaveform = v, false, ("위쪽에 따로", true), ("스펙트로그램에 겹치기", false));
        var opacity = new Slider { Minimum = 20, Maximum = 100, Value = s.WaveformOpacity };
        opacity.ValueChanged += (_, _) =>
        {
            s.WaveformOpacity = (int)opacity.Value;
            this._graph.Redraw();
        };
        Row("파형 진하기", opacity);
        Choice("색상", s.SpectrogramColor, v => s.SpectrogramColor = v, true, ("Inferno", SpectrogramColor.Inferno), ("회색조", SpectrogramColor.Gray));
        Choice("최대 주파수", s.MaxFrequency, v => s.MaxFrequency = v, true, ("전체", 0), ("16 kHz", 16000), ("8 kHz", 8000), ("5 kHz", 5000));
        Choice("FFT 크기", s.FFTSize, v => s.FFTSize = v, true, ("256", 256), ("512", 512), ("1024", 1024), ("2048", 2048), ("4096", 4096));
        Choice("멜 필터 수", s.MelBands, v => s.MelBands = v, true, ("40", 40), ("80", 80), ("128", 128));
        foreach (var (name, kind) in new[] { ("음원 파일 열기", FileKind.Audio), ("라벨 파일 열기", FileKind.Label) })
        {
            Choice(name, Routing.GetViewer(kind), v => Routing.SetViewer(kind, v), false,
                (Routing.GetName(kind, Viewer.WavLabelViewer), Viewer.WavLabelViewer), (Routing.GetName(kind, Viewer.QuickLook), Viewer.QuickLook));
        }
        ((FrameworkElement)this.SettingRows.Children[this.SettingRows.Children.Count - 1]).Margin = new Thickness();
    }

    private void CloseSettings()
    {
        this.SettingsButton.IsChecked = false;
        this.SettingsPanel.Visibility = Visibility.Collapsed;
    }

    private void ShowMessage(string text, double? progress = null)
    {
        this.MessageBar.Visibility = text == null ? Visibility.Collapsed : Visibility.Visible;
        this.MessageText.Text = text ?? string.Empty;
        this.ProgressTrack.Visibility = progress == null ? Visibility.Collapsed : Visibility.Visible;
        this.ProgressFill.Width = 220 * Math.Max(0, Math.Min(1, progress ?? 0));
    }

    public static string FormatTime(double time, int digits = 2)
    {
        var scale = (long)Math.Pow(10, digits);
        var units = (long)Math.Round(Math.Max(0, time) * scale);
        var seconds = units / scale;
        var fraction = (units % scale).ToString(CultureInfo.InvariantCulture).PadLeft(digits, '0');
        return seconds < 3600 ? $"{seconds / 60}:{seconds % 60:00}.{fraction}" : $"{seconds / 3600}:{seconds / 60 % 60:00}:{seconds % 60:00}.{fraction}";
    }

    private static Visibility Show(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;

    private void UpdateControls()
    {
        var hasAudio = this._audioPath != null;
        var hasLabels = this._editor != null;
        this.PlayerRow.Visibility = Show(hasAudio);
        this.DetailRow.Visibility = Show(hasAudio && this._settings.ShowDetails);
        this.DetailIcon.Text = this._settings.ShowDetails ? "\uE70E" : "\uE70D";
        this.PlayerRow.IsEnabled = this._audio != null;
        this.WaveformButton.IsEnabled = this.SpectrogramButtons.IsEnabled = hasAudio;
        this.LabelButton.IsEnabled = this.EditButton.IsEnabled = hasLabels;
        this.EditButton.ToolTip = hasLabels ? null : "같은 이름의 라벨 파일이 없습니다";
        this.EditButton.Visibility = Show(!this._isEditing);
        this.EditRow.Visibility = Show(this._isEditing);

        var selected = this._editor?.Selected;
        var isPoint = selected != null && this._editor.Tiers[this._editor.SelectedTier].IsPointAt(this._editor.SelectedIndex);
        if (this._isEditing)
        {
            this.UndoButton.IsEnabled = this._editor.CanUndo;
            this.RedoButton.IsEnabled = this._editor.CanRedo;
            this.RenameButton.IsEnabled = this.DeleteButton.IsEnabled = selected != null;
            this.MergeButton.IsEnabled = this._editor.CanMerge;
            this.SplitButton.IsEnabled = this._editor.CanSplit(this._graph.Position);
            this.SaveButton.IsEnabled = this._editor.IsDirty;
            this.DirtyText.Visibility = this._editor.IsDirty ? Visibility.Visible : Visibility.Hidden;
        }

        this.PlayRangeButton.Visibility = Show(selected != null && !isPoint && this._audio != null);
        this.StatusText.Inlines.Clear();
        if (selected != null)
        {
            this.StatusText.Inlines.Add(new Run(selected.Text.Length > 0 ? selected.Text : "(빈 라벨)") { FontWeight = FontWeights.SemiBold, Foreground = (Brush)this.FindResource("TextBrush") });
            this.StatusText.Inlines.Add(isPoint
                ? $"   {selected.Start:0.000}s"
                : $"   {selected.Start:0.000}s ~ {selected.End:0.000}s ({(selected.End - selected.Start) * 1000:0} ms)");
        }
        else if (this._notice != null)
            this.StatusText.Inlines.Add(this._notice);
        else if (hasLabels)
            this.StatusText.Inlines.Add($"{Path.GetFileName(this._editor.File.Path)} · {(this._editor.File.Format == LabelFormat.Htk ? "HTK" : this._editor.File.Format.ToString())}");
        else
            this.StatusText.Inlines.Add(this._labelMessage ?? "라벨 파일 없음");
        this.HintText.Text = this._isEditing ? "경계를 끌어 이동 · 더블클릭으로 이름 바꾸기 · Space 재생" : this._audioPath == null ? "휠 확대 · 끌어서 이동" : "휠 확대 · 끌어서 이동 · 클릭하면 재생 위치 이동 · Space 재생";
    }

    #endregion

    #region 음원 읽기

    private async void LoadAudio()
    {
        var token = this._cancel.Token;
        try
        {
            var audio = await Task.Run(() => AudioData.Open(this._audioPath));
            if (token.IsCancellationRequested)
            {
                audio.Dispose();
                return;
            }

            this._audio = audio;
            this._player = new Player(audio) { IsLooping = this._settings.Loop, Volume = this._settings.Volume };
            this._player.Finished += this.OnFinished;
            this.UpdateDuration();
            this._graph.SetAudio(audio);
            this.UpdateControls();
            this.ShowPosition(0);
            this.LoadTags();

            var load = Task.Run(() => audio.Load(token));
            var started = DateTime.UtcNow;
            while (await Task.WhenAny(load, Task.Delay(200)) != load)
            {
                if (token.IsCancellationRequested)
                    return;
                // 짧은 파일에서 안내가 깜빡이지 않게 조금 기다린 뒤 보여 줌
                if (DateTime.UtcNow - started > TimeSpan.FromMilliseconds(500))
                    this.ShowMessage("음원을 읽는 중입니다. 재생은 바로 할 수 있습니다.", audio.TotalFrames == 0 ? 0 : audio.Frames / (double)audio.TotalFrames);
                this._graph.Redraw();
            }
            await load;
            if (token.IsCancellationRequested)
                return;
            this.UpdateDuration();
            this._graph.Redraw();
            this.ShowPosition(this._graph.Position);
            this.ShowMessage(null);
        }
        catch (Exception e)
        {
            if (!token.IsCancellationRequested)
                this.ShowMessage("음원을 읽지 못했습니다. " + e.Message);
        }
    }

    private double AudioDuration => this._audio?.Duration ?? 0;

    private void UpdateDuration()
    {
        var duration = Math.Max(this._audio.Duration, this._editor?.File.Duration ?? 0);
        if (this._editor != null)
            this._editor.Duration = duration;
        this._graph.SetDuration(duration);
        this.UpdateFacts();
    }

    private TagLib.File _tags;

    private void UpdateFacts()
    {
        var a = this._audio;
        var bits = this._tags?.Properties?.BitsPerSample ?? 0;
        var rate = this._tags?.Properties?.AudioBitrate ?? 0;
        var facts = new (string, string)[]
        {
            ("형식", Path.GetExtension(this._audioPath).TrimStart('.').ToUpperInvariant()),
            ("샘플레이트", $"{a.SampleRate / 1000.0:0.###} kHz"),
            ("채널", a.SourceChannels switch { 1 => "모노", 2 => "스테레오", _ => $"{a.SourceChannels}채널" }),
            bits > 0 ? ("비트", $"{bits} bit") : ("비트레이트", rate > 0 ? $"{rate} kbps" : "-"),
            ("길이", FormatTime(a.Duration)),
            ("파일 크기", FormatSize(new FileInfo(this._audioPath).Length)),
        };
        this.FactGrid.Children.Clear();
        foreach (var (name, value) in facts)
        {
            var item = new StackPanel { Margin = new Thickness(0, 4, 16, 4) };
            item.Children.Add(new TextBlock { Text = name, FontSize = 11, Foreground = (Brush)this.FindResource("SubTextBrush") });
            item.Children.Add(new TextBlock { Text = value });
            this.FactGrid.Children.Add(item);
        }
    }

    private static string FormatSize(long size) => size < 1 << 20 ? $"{size / 1024.0:0.#} KB" : $"{size / 1048576.0:0.#} MB";

    private async void LoadTags()
    {
        this.SongTitle.Text = Path.GetFileName(this._audioPath);
        this.SongArtist.Text = "곡 정보 없음";
        try
        {
            var (file, cover) = await Task.Run(() =>
            {
                using var tags = TagLib.File.Create(this._audioPath);
                BitmapImage image = null;
                if (tags.Tag.Pictures.FirstOrDefault()?.Data?.Data is { Length: > 0 } data)
                {
                    try
                    {
                        image = new BitmapImage();
                        image.BeginInit();
                        image.CacheOption = BitmapCacheOption.OnLoad;
                        image.DecodePixelWidth = 336;
                        image.StreamSource = new MemoryStream(data);
                        image.EndInit();
                        image.Freeze();
                    }
                    catch (Exception)
                    {
                        image = null; // 표지가 깨졌어도 나머지 정보는 보여 줌
                    }
                }
                return (tags, image);
            });
            if (this._cancel.IsCancellationRequested)
                return;

            this._tags = file;
            this.CoverImage.Source = cover;
            if (!string.IsNullOrWhiteSpace(file.Tag.Title))
                this.SongTitle.Text = file.Tag.Title;
            var info = new[] { file.Tag.JoinedPerformers, file.Tag.Album }.Where(t => !string.IsNullOrWhiteSpace(t)).ToArray();
            if (info.Length > 0)
                this.SongArtist.Text = string.Join(" · ", info);
            this.UpdateFacts();
        }
        catch (Exception)
        {
            // 태그가 없거나 지원하지 않는 형식이면 파일 이름만 보여 줌
        }
    }

    #endregion

    #region 재생

    private void TogglePlay()
    {
        if (this._player == null)
            return;
        if (this._player.IsPlaying)
        {
            var position = this._player.Position;
            this.StopPlayback();
            this.ShowPosition(position);
        }
        else
            this.Play(this._graph.Position >= this.AudioDuration - 0.02 ? 0 : this._graph.Position, 0, null);
    }

    private void PlaySelection()
    {
        if (this._editor?.Selected is { } label && this._player != null && label.Start < this.AudioDuration)
            this.Play(label.Start, label.Start, label.End);
    }

    private void Play(double from, double start, double? end)
    {
        this._playStart = start;
        this._playEnd = end;
        try
        {
            this._player.Play(from, start, end, Speeds[this.SpeedBox.SelectedIndex]);
            this._timer.Start();
        }
        catch (Exception e)
        {
            this.OnFinished(e);
        }
        this.UpdatePlayIcon();
    }

    private void StopPlayback()
    {
        this._player?.Stop();
        this._timer.Stop();
        this.UpdatePlayIcon();
    }

    private void OnFinished(Exception error)
    {
        this.StopPlayback();
        if (error != null)
        {
            this._notice = "소리를 재생하지 못했습니다. " + error.Message;
            this.UpdateControls();
            return;
        }
        this.ShowPosition(Math.Min(this._playEnd ?? double.MaxValue, this.AudioDuration));
    }

    private void UpdatePlayIcon()
    {
        var playing = this._player?.IsPlaying == true;
        this.PlayIcon.Text = playing ? "\uE769" : "\uE768";
        this.PlayButton.ToolTip = playing ? "일시 정지" : "재생";
    }

    private void OnTick()
    {
        if (this._player?.IsPlaying != true || this._isSeeking)
            return;
        var position = this._player.Position;
        this._graph.Follow(position);
        this.ShowPosition(position);
    }

    private void EndSeek()
    {
        if (!this._isSeeking)
            return;
        this._isSeeking = false;
        this.Seek(this.SeekSlider.Value * this.AudioDuration);
    }

    private void Seek(double time)
    {
        time = Math.Max(0, Math.Min(this.AudioDuration, time));
        if (this._player?.IsPlaying == true)
            this.Play(time, 0, null);
        this.ShowPosition(time);
    }

    private void ShowPosition(double time)
    {
        this._graph.Position = time;
        this._isUpdating = true;
        this.SeekSlider.Value = this.AudioDuration > 0 ? time / this.AudioDuration : 0;
        this._isUpdating = false;
        this.TimeText.Text = $"{FormatTime(time)} / {FormatTime(this.AudioDuration)}";
        if (this._isEditing)
            this.SplitButton.IsEnabled = this._editor.CanSplit(time);
    }

    private void SetVolume()
    {
        this._settings.Volume = this.VolumeSlider.Value;
        if (this._player != null)
            this._player.Volume = this.VolumeSlider.Value;
        this.MuteIcon.Text = this.VolumeSlider.Value == 0 ? "\uE74F" : "\uE767";
    }

    #endregion

    #region 편집

    private void OnLabelsChanged()
    {
        this._notice = null;
        this._graph.Redraw();
        this.UpdateControls();
    }

    private void BeginEdit()
    {
        this._isEditing = this._graph.IsEditing = true;
        this._settings.ShowLabels = true;
        this.LabelButton.IsChecked = true;
        this.UpdateControls();
        this._graph.Redraw();
        this._graph.Focus();
    }

    private void EndEdit()
    {
        this.EndRename(true);
        if (this._editor.IsDirty)
        {
            if (!this.AskSave())
                this._editor.UndoAll();
            else if (!this.SaveLabels())
                return;
        }
        this._isEditing = this._graph.IsEditing = false;
        this.UpdateControls();
        this._graph.Redraw();
    }

    private bool AskSave() => ConfirmDialog.Show(this, "라벨 변경 내용을 저장할까요?", $"{Path.GetFileName(this._editor.File.Path)} 파일에 덮어씁니다.", "저장", "저장 안 함");

    private bool SaveLabels()
    {
        this.EndRename(true);
        if (this._editor.File.IsChangedOnDisk
            && !ConfirmDialog.Show(this, "다른 프로그램이 라벨 파일을 바꿨습니다", "저장하면 그 변경 내용이 사라집니다.", "덮어쓰기", "취소"))
            return false;
        try
        {
            this._editor.Save();
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            ConfirmDialog.Show(this, "라벨을 저장하지 못했습니다", e.Message, "확인", "닫기");
            return false;
        }
    }

    private void BeginRename()
    {
        if (!this._isEditing || this._editor.Selected == null)
            return;
        var rect = this._graph.GetLabelRect(this._editor.SelectedTier, this._editor.SelectedIndex);
        Canvas.SetLeft(this.NameBox, rect.X);
        Canvas.SetTop(this.NameBox, rect.Y + 1);
        this.NameBox.Width = rect.Width;
        this.NameBox.Text = this._editor.Selected.Text;
        this.NameBox.Visibility = Visibility.Visible;
        this.NameBox.Focus();
        this.NameBox.SelectAll();
    }

    private void EndRename(bool accept)
    {
        if (this.NameBox.Visibility != Visibility.Visible)
            return;
        this.NameBox.Visibility = Visibility.Collapsed;
        if (accept)
            this._editor.Rename(this.NameBox.Text);
        this._graph.Focus();
    }

    /// <summary>QuickLook이 쓰는 키를 누를 때마다 어디로 보낼지 정하고, Space면 재생하거나 멈춤</summary>
    private KeyRoute RouteKey(int key)
    {
        if (ConfirmDialog.IsOpen)
            return KeyRoute.Window;
        if (Window.GetWindow(this) is not { IsVisible: true } window)
            return KeyRoute.QuickLook;

        var isForeground = KeyHook.IsForeground(new WindowInteropHelper(window).Handle);
        if (isForeground && Keyboard.FocusedElement is (TextBox or ComboBoxItem or ComboBox { IsDropDownOpen: true }))
            return KeyRoute.Window;

        if (key == KeyHook.Space && this._audioPath != null && !KeyHook.HasModifiers)
        {
            // 고정한 창이 떠 있을 때 탐색기에서 누른 Space는 다른 파일을 여는 데 씀
            var isPinned = window.GetType().GetProperty("Pinned")?.GetValue(window) is true;
            if (isForeground || !isPinned && KeyHook.IsFileListFocused())
            {
                this.Dispatcher.BeginInvoke(new Action(this.TogglePlay)); // 후크가 늦게 끝나면 모든 키 입력이 늦어짐
                return isForeground ? KeyRoute.None : KeyRoute.Window;
            }
        }

        // 편집 중에도 Esc는 QuickLook이 받아 창을 닫음
        return isForeground && this._isEditing && key != KeyHook.Escape ? KeyRoute.Window : KeyRoute.QuickLook;
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (!this._isEditing || this.NameBox.IsKeyboardFocusWithin || this.SpeedBox.IsDropDownOpen || Keyboard.FocusedElement is ComboBox or ComboBoxItem)
            return;

        var modifiers = Keyboard.Modifiers;
        var key = e.Key == Key.System ? e.SystemKey : e.Key == Key.ImeProcessed ? e.ImeProcessedKey : e.Key;
        e.Handled = true;

        if ((modifiers & ModifierKeys.Alt) != 0 && key is (Key.Left or Key.Right))
        {
            if (this._editor.Selected is not { } label)
                return;
            var isEnd = (modifiers & ModifierKeys.Shift) == 0;
            var time = (isEnd ? label.End : label.Start) + (key == Key.Right ? 0.005 : -0.005);
            var name = $"nudge{this._editor.SelectedTier}:{this._editor.SelectedIndex}:{isEnd}";
            this._editor.MoveBoundary(this._editor.SelectedTier, this._editor.SelectedIndex, isEnd, time, name, true);
        }
        else if (modifiers == ModifierKeys.Control && key == Key.Z)
            this._editor.Undo();
        else if (modifiers == ModifierKeys.Control && key == Key.Y || modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && key == Key.Z)
            this._editor.Redo();
        else if (modifiers == ModifierKeys.Control && key == Key.S)
        {
            if (this._editor.IsDirty)
                this.SaveLabels();
        }
        else if (modifiers == ModifierKeys.None && key == Key.S)
            this._editor.Split(this._graph.Position);
        else if (modifiers == ModifierKeys.None && key == Key.M)
            this._editor.MergeNext();
        else if (modifiers == ModifierKeys.None && key == Key.F2)
            this.BeginRename();
        else if (modifiers == ModifierKeys.None && key == Key.Delete)
            this._editor.Delete();
        else
            e.Handled = false;
    }

    #endregion

    /// <summary>미리보기가 닫히거나 다른 파일로 바뀔 때 부름</summary>
    public void Close()
    {
        this.StopPlayback();
        if (this._isEditing)
        {
            this.EndRename(true);
            // 창이 닫히는 중이라 되돌릴 수 없으므로 저장에 실패하면 다시 물음
            while (this._editor.IsDirty && this.AskSave() && !this.SaveLabels())
            {
            }
        }
        this._hook?.Dispose();
        this._cancel.Cancel();
        this._player?.Dispose();
        this._audio?.Dispose();
        this._settings.Save();
    }
}
