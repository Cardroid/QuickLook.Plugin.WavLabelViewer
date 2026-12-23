using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace QuickLook.Plugin.WavLabelViewer;

public sealed class Label
{
    public double Start;
    public double End;
    public string Text = string.Empty;

    /// <summary>Audacity 라벨 아래에 붙는 주파수 범위 줄. 저장할 때 그대로 돌려 씀</summary>
    public string Extra;

    public Label Clone() => (Label)this.MemberwiseClone();
}

public sealed class LabelTier
{
    public string Name;
    public bool IsPoint;
    public double Min;
    public double Max;
    public List<Label> Labels = [];

    public bool IsPointAt(int index) => this.IsPoint || this.Labels[index].Start == this.Labels[index].End;

    public LabelTier Clone() => new() { Name = this.Name, IsPoint = this.IsPoint, Min = this.Min, Max = this.Max, Labels = this.Labels.ConvertAll(l => l.Clone()) };
}

public enum LabelFormat
{
    Htk,
    Audacity,
    TextGrid,
}

public sealed class LabelFile
{
    private const double HtkUnit = 10_000_000.0; // HTK는 100ns 단위의 정수를 씀

    public string Path { get; private set; }
    public LabelFormat Format { get; private set; }
    public List<LabelTier> Tiers { get; set; } = [];

    private Encoding _encoding;
    private string _newLine = "\n";
    private string _separator = " ";
    private int _decimals = 6;
    private bool _isShortTextGrid;
    private double _min;
    private double _max;
    private DateTime _lastWrite;

    public double Duration => this.Tiers.SelectMany(t => t.Labels).Select(l => l.End).Concat(this.Tiers.Select(t => t.Max)).DefaultIfEmpty(0).Max();

    public bool IsChangedOnDisk => File.Exists(this.Path) && File.GetLastWriteTimeUtc(this.Path) != this._lastWrite;

    public static LabelFile Load(string path)
    {
        var file = new LabelFile { Path = path, _lastWrite = File.GetLastWriteTimeUtc(path) };
        var text = file.Decode(File.ReadAllBytes(path));
        file._newLine = text.Contains("\r\n") ? "\r\n" : "\n";

        if (System.IO.Path.GetExtension(path).Equals(".TextGrid", StringComparison.OrdinalIgnoreCase) || text.Contains("ooTextFile"))
            file.ParseTextGrid(text);
        else
            file.ParseLines(text);
        return file;
    }

    public void Save()
    {
        var text = this.Format == LabelFormat.TextGrid ? this.WriteTextGrid() : this.WriteLines();
        text = text.Replace("\n", this._newLine);

        // 원래 인코딩으로 쓸 수 없는 글자가 새로 들어오면 물음표로 바뀌므로 UTF-8로 저장
        if (this._encoding.GetString(this._encoding.GetBytes(text)) != text)
            this._encoding = new UTF8Encoding(false);

        // 쓰는 도중 실패해도 원본이 남도록 임시 파일에 쓴 뒤 바꿈
        var temp = this.Path + ".tmp" + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(temp, text, this._encoding);
            if (File.Exists(this.Path))
                File.Replace(temp, this.Path, null);
            else
                File.Move(temp, this.Path);
        }
        finally
        {
            File.Delete(temp);
        }
        this._lastWrite = File.GetLastWriteTimeUtc(this.Path);
    }

    private string Decode(byte[] bytes)
    {
        foreach (var encoding in new Encoding[] { new UTF8Encoding(true), Encoding.Unicode, Encoding.BigEndianUnicode })
        {
            var bom = encoding.GetPreamble();
            if (bytes.Length >= bom.Length && bytes.Take(bom.Length).SequenceEqual(bom))
            {
                this._encoding = encoding;
                return encoding.GetString(bytes, bom.Length, bytes.Length - bom.Length);
            }
        }

        try
        {
            this._encoding = new UTF8Encoding(false, true);
            return this._encoding.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            this._encoding = Encoding.Default;
            return this._encoding.GetString(bytes);
        }
    }

    private static bool TryParseTime(string s, out double value)
        => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && !double.IsNaN(value) && !double.IsInfinity(value);

    #region HTK, Audacity

    private static readonly Regex LineRegex = new(@"^[ \t]*([^ \t]+)([ \t]+)([^ \t]+)(?:[ \t](.*))?$", RegexOptions.Compiled);

    private void ParseLines(string text)
    {
        var labels = new List<Label>();
        var isSeconds = System.IO.Path.GetExtension(this.Path).Equals(".txt", StringComparison.OrdinalIgnoreCase);
        var decimals = 0;
        var number = 0;

        foreach (var raw in text.Split('\n'))
        {
            number++;
            var line = raw.TrimEnd('\r');
            if (string.IsNullOrWhiteSpace(line))
                continue;

            if (line[0] == '\\' && labels.Count > 0)
            {
                labels[labels.Count - 1].Extra = line;
                continue;
            }

            var match = LineRegex.Match(line);
            if (!match.Success || !TryParseTime(match.Groups[1].Value, out var start) || !TryParseTime(match.Groups[3].Value, out var end) || end < start)
                throw new FormatException($"{number}번째 줄에서 시작과 끝 시간을 읽을 수 없습니다.");

            if (labels.Count == 0)
                this._separator = match.Groups[2].Value.Contains("\t") ? "\t" : " ";

            // Audacity와 초 단위 .lab은 소수점이 있고 HTK는 정수만 씀
            foreach (var time in new[] { match.Groups[1].Value, match.Groups[3].Value })
            {
                var dot = time.IndexOf('.');
                if (dot < 0)
                    continue;
                isSeconds = true;
                decimals = Math.Max(decimals, time.Length - dot - 1);
            }

            labels.Add(new Label { Start = start, End = end, Text = match.Groups[4].Value.Trim() });
        }

        if (!isSeconds)
        {
            foreach (var label in labels)
            {
                label.Start /= HtkUnit;
                label.End /= HtkUnit;
            }
        }

        this.Format = isSeconds ? LabelFormat.Audacity : LabelFormat.Htk;
        this._decimals = decimals < 3 ? 6 : Math.Min(decimals, 15);
        this.Tiers.Add(new LabelTier { Name = "라벨", Labels = [.. labels.OrderBy(l => l.Start)] });
    }

    private string WriteLines()
    {
        string Time(double t) => this.Format == LabelFormat.Htk
            ? ((long)Math.Round(t * HtkUnit)).ToString(CultureInfo.InvariantCulture)
            : t.ToString("F" + this._decimals, CultureInfo.InvariantCulture);

        var sb = new StringBuilder();
        foreach (var label in this.Tiers[0].Labels)
        {
            sb.Append(Time(label.Start)).Append(this._separator).Append(Time(label.End));
            if (label.Text.Length > 0 || this._separator == "\t")
                sb.Append(this._separator).Append(label.Text);
            sb.Append('\n');
            if (label.Extra != null)
                sb.Append(label.Extra).Append('\n');
        }
        return sb.ToString();
    }

    #endregion

    #region TextGrid

    // 긴 형식의 "xmin =", "intervals [1]:" 같은 표시를 건너뛰면 짧은 형식과 값의 순서가 같음
    private static readonly Regex TokenRegex = new("\"(?:[^\"]|\"\")*\"|<[a-z]+>|![^\n]*|[^\\s\"]+", RegexOptions.Compiled);

    private void ParseTextGrid(string text)
    {
        var tokens = TokenRegex.Matches(text).Cast<Match>().Select(m => m.Value)
            .Where(t => t[0] is '"' or '<' || TryParseTime(t, out _)).ToList();
        var index = 0;

        string Next() => index < tokens.Count ? tokens[index++] : throw new FormatException("TextGrid 파일이 중간에 끝났습니다.");
        double Number() => TryParseTime(Next(), out var value) ? value : throw new FormatException("TextGrid의 숫자를 읽을 수 없습니다.");
        string String()
        {
            var token = Next();
            return token[0] == '"' ? token.Substring(1, token.Length - 2).Replace("\"\"", "\"") : throw new FormatException("TextGrid의 문자열을 읽을 수 없습니다.");
        }

        if (tokens.Count < 2 || String() != "ooTextFile" || String() != "TextGrid")
            throw new FormatException("TextGrid 텍스트 파일이 아닙니다.");

        this.Format = LabelFormat.TextGrid;
        this._isShortTextGrid = !Regex.IsMatch(text, @"xmin\s*=");
        this._min = Number();
        this._max = Number();
        if (Next() != "<exists>")
            return;

        var tierCount = (int)Number();
        for (int t = 0; t < tierCount; t++)
        {
            var kind = String();
            var tier = new LabelTier { IsPoint = kind == "TextTier", Name = String(), Min = Number(), Max = Number() };
            if (!tier.IsPoint && kind != "IntervalTier")
                throw new FormatException($"TextGrid 층 종류 {kind}는 지원하지 않습니다.");

            var count = (int)Number();
            for (int i = 0; i < count; i++)
            {
                var start = Number();
                tier.Labels.Add(new Label { Start = start, End = tier.IsPoint ? start : Number(), Text = String() });
            }
            this.Tiers.Add(tier);
        }
    }

    private string WriteTextGrid()
    {
        var sb = new StringBuilder();

        void Line(int depth, string name, string value)
        {
            if (this._isShortTextGrid)
                sb.Append(value).Append('\n');
            else
                sb.Append(' ', depth * 4).Append(name).Append(" = ").Append(value).Append(" \n");
        }
        void Header(int depth, string text)
        {
            if (!this._isShortTextGrid)
                sb.Append(' ', depth * 4).Append(text).Append('\n');
        }
        // 고치지 않은 시간의 끝자리가 바뀌지 않게, 다시 읽었을 때 같은 값이 되는 가장 짧은 표기를 씀
        static string Number(double v)
        {
            var text = new[] { "G15", "G16", "G17" }.Select(f => v.ToString(f, CultureInfo.InvariantCulture))
                .FirstOrDefault(t => double.Parse(t, CultureInfo.InvariantCulture) == v) ?? v.ToString("G17", CultureInfo.InvariantCulture);
            return decimal.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture); // 지수 표기를 없앰
        }
        static string Quote(string s) => "\"" + s.Replace("\"", "\"\"") + "\"";

        sb.Append("File type = \"ooTextFile\"\nObject class = \"TextGrid\"\n\n");
        Line(0, "xmin", Number(this._min));
        Line(0, "xmax", Number(this._max));
        sb.Append(this._isShortTextGrid ? "<exists>\n" : "tiers? <exists> \n");
        Line(0, "size", this.Tiers.Count.ToString());
        Header(0, "item []: ");

        for (int t = 0; t < this.Tiers.Count; t++)
        {
            var tier = this.Tiers[t];
            var item = tier.IsPoint ? "points" : "intervals";
            Header(1, $"item [{t + 1}]:");
            Line(2, "class", tier.IsPoint ? "\"TextTier\"" : "\"IntervalTier\"");
            Line(2, "name", Quote(tier.Name));
            Line(2, "xmin", Number(tier.Min));
            Line(2, "xmax", Number(tier.Max));
            Line(2, item + ": size", tier.Labels.Count.ToString());
            for (int i = 0; i < tier.Labels.Count; i++)
            {
                var label = tier.Labels[i];
                Header(2, $"{item} [{i + 1}]:");
                Line(3, tier.IsPoint ? "number" : "xmin", Number(label.Start));
                if (!tier.IsPoint)
                    Line(3, "xmax", Number(label.End));
                Line(3, tier.IsPoint ? "mark" : "text", Quote(label.Text));
            }
        }
        return sb.ToString();
    }

    #endregion
}
