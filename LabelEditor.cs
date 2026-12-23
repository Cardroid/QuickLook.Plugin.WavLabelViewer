using System;
using System.Collections.Generic;
using System.Linq;

namespace QuickLook.Plugin.WavLabelViewer;

/// <summary>라벨 편집과 실행 취소. 화면과 무관하게 동작함</summary>
public sealed class LabelEditor(LabelFile file)
{
    private const double MinLength = 0.005;

    private sealed class State
    {
        public List<LabelTier> Tiers;
        public int Tier;
        public int Index;
        public int Version;
    }

    private readonly Stack<State> _undo = new();
    private readonly Stack<State> _redo = new();
    private int _version;
    private int _lastVersion;
    private int _savedVersion;

    private string _moveKey;
    private DateTime _moveTime;
    private bool _moveJoined;

    public event Action Changed;

    /// <summary>라벨을 옮길 수 있는 끝 시간</summary>
    public double Duration { get; set; } = file.Duration;

    public LabelFile File { get; } = file;
    public List<LabelTier> Tiers => this.File.Tiers;
    public int SelectedTier { get; private set; } = -1;
    public int SelectedIndex { get; private set; } = -1;
    public Label Selected => this.SelectedIndex < 0 ? null : this.Tiers[this.SelectedTier].Labels[this.SelectedIndex];

    public bool IsDirty => this._version != this._savedVersion;
    public bool CanUndo => this._undo.Count > 0;
    public bool CanRedo => this._redo.Count > 0;
    public bool CanMerge => this.Selected != null && !this.Tiers[this.SelectedTier].IsPointAt(this.SelectedIndex)
        && this.SelectedIndex + 1 < this.Tiers[this.SelectedTier].Labels.Count && !this.Tiers[this.SelectedTier].IsPointAt(this.SelectedIndex + 1);

    public void Select(int tier, int index)
    {
        this.SelectedTier = index < 0 ? -1 : tier;
        this.SelectedIndex = index;
        this.Changed?.Invoke();
    }

    /// <summary>경계를 옮김. 같은 key로 이어서 부르면 실행 취소 한 번으로 묶임</summary>
    public void MoveBoundary(int tierIndex, int index, bool isEnd, double time, string key, bool mergeOnlyRecent = false)
    {
        var tier = this.Tiers[tierIndex];
        var label = tier.Labels[index];
        var isPoint = tier.IsPointAt(index);
        var step = isEnd && !isPoint ? 1 : -1;
        var neighbor = index + step >= 0 && index + step < tier.Labels.Count ? tier.Labels[index + step] : null;
        var current = isEnd ? label.End : label.Start;

        if (this.File.Format == LabelFormat.TextGrid && !isPoint && neighbor == null)
            return; // TextGrid의 구간은 층의 처음과 끝을 빈틈없이 채워야 함

        var isContinued = key == this._moveKey && (!mergeOnlyRecent || DateTime.UtcNow - this._moveTime < TimeSpan.FromSeconds(1));
        var joined = isContinued ? this._moveJoined : !isPoint && neighbor != null && (isEnd ? neighbor.Start : neighbor.End) == current;

        double low, high;
        if (isPoint)
        {
            low = tier.IsPoint && neighbor != null ? neighbor.Start + 0.001 : 0;
            high = tier.IsPoint && index + 1 < tier.Labels.Count ? tier.Labels[index + 1].Start - 0.001 : this.Duration;
        }
        else if (isEnd)
        {
            low = label.Start + MinLength;
            high = neighbor == null ? this.Duration : joined ? neighbor.End - MinLength : neighbor.Start;
        }
        else
        {
            low = neighbor == null ? 0 : joined ? neighbor.Start + MinLength : neighbor.End;
            high = label.End - MinLength;
        }

        // 이미 범위를 벗어난 라벨(겹친 라벨, 아주 짧은 라벨)은 갑자기 튀지 않게 함
        time = Math.Max(Math.Min(low, current), Math.Min(Math.Max(high, current), time));
        if (time == current)
            return;

        if (!isContinued)
            this.Push();
        this._moveKey = key;
        this._moveTime = DateTime.UtcNow;
        this._moveJoined = joined;

        if (isEnd || isPoint)
            label.End = time;
        if (!isEnd || isPoint)
            label.Start = time;
        if (joined && isEnd)
            neighbor.Start = time;
        else if (joined)
            neighbor.End = time;

        this.SelectedTier = tierIndex;
        this.SelectedIndex = index;
        this.Changed?.Invoke();
    }

    public bool CanSplit(double time) => this.FindSplit(time).index >= 0;

    private (int tier, int index) FindSplit(double time)
    {
        var tier = this.SelectedTier >= 0 ? this.SelectedTier : this.Tiers.FindIndex(t => !t.IsPoint);
        if (tier < 0 || this.Tiers[tier].IsPoint)
            return (-1, -1);
        return (tier, this.Tiers[tier].Labels.FindIndex(l => time > l.Start + MinLength && time < l.End - MinLength));
    }

    public void Split(double time)
    {
        var (tier, index) = this.FindSplit(time);
        if (index < 0)
            return;
        this.Push();
        var labels = this.Tiers[tier].Labels;
        labels.Insert(index + 1, new Label { Start = time, End = labels[index].End });
        labels[index].End = time;
        this.Select(tier, index + 1);
    }

    public void MergeNext()
    {
        if (!this.CanMerge)
            return;
        this.Push();
        var labels = this.Tiers[this.SelectedTier].Labels;
        var next = labels[this.SelectedIndex + 1];
        this.Selected.Text = string.Join(" ", new[] { this.Selected.Text, next.Text }.Where(t => t.Length > 0));
        this.Selected.End = Math.Max(this.Selected.End, next.End);
        labels.RemoveAt(this.SelectedIndex + 1);
        this.Changed?.Invoke();
    }

    public void Rename(string text)
    {
        // 줄 단위 형식에서 줄바꿈과 탭은 파일을 깨뜨림
        text = text.Replace("\r", "").Replace('\n', ' ').Replace('\t', ' ').Trim();
        if (this.Selected == null || this.Selected.Text == text)
            return;
        this.Push();
        this.Selected.Text = text;
        this.Changed?.Invoke();
    }

    public void Delete()
    {
        if (this.Selected == null)
            return;
        if (this.File.Format == LabelFormat.TextGrid && !this.Tiers[this.SelectedTier].IsPoint)
        {
            this.Rename(string.Empty); // 구간을 빼면 TextGrid에 빈틈이 생기므로 이름만 비움
            return;
        }
        this.Push();
        this.Tiers[this.SelectedTier].Labels.RemoveAt(this.SelectedIndex);
        this.Select(-1, -1);
    }

    public void Undo() => this.Restore(this._undo, this._redo);

    public void Redo() => this.Restore(this._redo, this._undo);

    public void UndoAll()
    {
        while (this.CanUndo && this.IsDirty)
            this.Undo();
        while (this.CanRedo && this.IsDirty)
            this.Redo();
    }

    public void Save()
    {
        this.File.Save();
        this._savedVersion = this._version;
        this._moveKey = null;
        this.Changed?.Invoke();
    }

    private State Capture() => new() { Tiers = this.Tiers.ConvertAll(t => t.Clone()), Tier = this.SelectedTier, Index = this.SelectedIndex, Version = this._version };

    private void Push()
    {
        this._undo.Push(this.Capture());
        this._redo.Clear();
        this._version = ++this._lastVersion;
        this._moveKey = null;
    }

    private void Restore(Stack<State> from, Stack<State> to)
    {
        if (from.Count == 0)
            return;
        to.Push(this.Capture());
        var state = from.Pop();
        this.File.Tiers = state.Tiers;
        this._version = state.Version;
        this._moveKey = null;
        this.SelectedTier = state.Tier;
        this.SelectedIndex = state.Index;
        this.Changed?.Invoke();
    }
}
