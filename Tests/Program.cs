using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

using NAudio.Wave;

using QuickLook.Plugin.WavLabelViewer;

internal static class Program
{
    private static readonly string Folder = Path.Combine(Path.GetTempPath(), "WavLabelViewer.Tests." + Guid.NewGuid().ToString("N"));
    private static int _failures;

    private static void Check(string name, bool ok)
    {
        Console.WriteLine((ok ? "OK    " : "FAIL  ") + name);
        if (!ok)
            _failures++;
    }

    private static string Write(string name, string text, Encoding encoding = null)
    {
        var path = Path.Combine(Folder, name);
        File.WriteAllText(path, text, encoding ?? new UTF8Encoding(false));
        return path;
    }

    private static bool Fails(string name, string text)
    {
        try
        {
            LabelFile.Load(Write(name, text));
            return false;
        }
        catch (FormatException)
        {
            return true;
        }
    }

    private static int Main()
    {
        Directory.CreateDirectory(Folder);
        try
        {
            Formats();
            Editing();
            Audio();
        }
        finally
        {
            Directory.Delete(Folder, true);
        }
        Console.WriteLine(_failures == 0 ? "모두 통과" : $"{_failures}개 실패");
        return _failures;
    }

    private const string LongGrid = "File type = \"ooTextFile\"\nObject class = \"TextGrid\"\n\nxmin = 0 \nxmax = 2 \ntiers? <exists> \nsize = 2 \nitem []: \n"
        + "    item [1]:\n        class = \"IntervalTier\" \n        name = \"단어 1\" \n        xmin = 0 \n        xmax = 2 \n        intervals: size = 2 \n"
        + "        intervals [1]:\n            xmin = 0 \n            xmax = 0.71234567890123 \n            text = \"\" \n"
        + "        intervals [2]:\n            xmin = 0.71234567890123 \n            xmax = 2 \n            text = \"그는 \"\"3\"\" xmin = 5\" \n"
        + "    item [2]:\n        class = \"TextTier\" \n        name = \"점\" \n        xmin = 0 \n        xmax = 2 \n        points: size = 1 \n"
        + "        points [1]:\n            number = 1.5 \n            mark = \"H*\" \n";

    private const string ShortGrid = "File type = \"ooTextFile\"\nObject class = \"TextGrid\"\n\n0\n2\n<exists>\n1\n\"IntervalTier\"\n\"w\"\n0\n2\n2\n0\n1\n\"a\"\n1\n2\n\"b\"\n";

    private static void Formats()
    {
        // 읽고 그대로 저장하면 내용이 바뀌지 않아야 함
        void RoundTrip(string name, string text, LabelFormat format, Encoding encoding = null)
        {
            var path = Write(name, text, encoding);
            var before = File.ReadAllBytes(path);
            var file = LabelFile.Load(path);
            file.Save();
            Check($"{name} 형식 {format}, 저장해도 같음", file.Format == format && File.ReadAllBytes(path).SequenceEqual(before));
        }

        RoundTrip("htk.lab", "0 10000000 sil\n10000000 15000001 a b\n", LabelFormat.Htk);
        RoundTrip("crlf.lab", "0 10000000 sil\r\n10000000 15000000 a\r\n", LabelFormat.Htk);
        RoundTrip("audacity.lab", "0.000000\t0.400000\t안녕\n1.250000\t1.250000\t점\n", LabelFormat.Audacity);
        RoundTrip("spectral.txt", "0.500000\t1.000000\ta\n\\\t100.000000\t2000.000000\n", LabelFormat.Audacity);
        RoundTrip("long.TextGrid", LongGrid, LabelFormat.TextGrid);
        RoundTrip("digits.TextGrid", LongGrid.Replace("0.71234567890123", "0.29650000000000004").Replace("xmax = 2 ", "xmax = 5.824263038548753 "), LabelFormat.TextGrid);
        RoundTrip("short.TextGrid", ShortGrid, LabelFormat.TextGrid);
        RoundTrip("utf16.TextGrid", LongGrid, LabelFormat.TextGrid, Encoding.BigEndianUnicode);
        RoundTrip("bom.TextGrid", LongGrid, LabelFormat.TextGrid, new UTF8Encoding(true));
        RoundTrip("cp949.lab", "0 10000000 안녕하세요\n", LabelFormat.Htk, Encoding.GetEncoding(949));

        var grid = LabelFile.Load(Write("a.TextGrid", LongGrid));
        Check("TextGrid 층과 따옴표", grid.Tiers.Count == 2 && grid.Tiers[0].Name == "단어 1" && grid.Tiers[0].Labels[1].Text == "그는 \"3\" xmin = 5"
            && grid.Tiers[1].IsPoint && grid.Tiers[1].Labels[0].Start == 1.5);
        Check("HTK 100ns 단위", LabelFile.Load(Write("b.lab", "0  15000000\ta\n")).Tiers[0].Labels[0].End == 1.5);
        Check("시간 없는 .lab은 거부", Fails("c.lab", "hello world this\n"));
        Check("중간 줄이 깨진 라벨은 거부", Fails("d.lab", "0 100 a\n200 b\n"));
        Check("중간에 끊긴 TextGrid는 거부", Fails("e.TextGrid", LongGrid.Substring(0, 420)));

        var legacy = LabelFile.Load(Write("f.lab", "0 10000000 가\n", Encoding.GetEncoding(949)));
        legacy.Tiers[0].Labels[0].Text = "ʃ가";
        legacy.Save();
        Check("원래 인코딩에 없는 글자는 UTF-8로 저장", LabelFile.Load(legacy.Path).Tiers[0].Labels[0].Text == "ʃ가");
    }

    private static void Editing()
    {
        LabelEditor Htk(string text) => new(LabelFile.Load(Write("edit.lab", text)));
        List<Label> L(LabelEditor e, int tier = 0) => e.Tiers[tier].Labels;

        var editor = Htk("0 10000000 a\n10000000 20000000 b\n25000000 30000000 c\n");
        editor.MoveBoundary(0, 0, true, 1.2, "1");
        Check("맞닿은 경계는 함께 이동", L(editor)[0].End == 1.2 && L(editor)[1].Start == 1.2);
        editor.MoveBoundary(0, 0, true, 5, "1");
        Check("이웃 라벨을 넘지 않음", Math.Abs(L(editor)[0].End - 1.995) < 1e-9 && L(editor)[1].End == 2);
        editor.Undo();
        Check("이어진 이동은 실행 취소 한 번", L(editor)[0].End == 1 && !editor.CanUndo && !editor.IsDirty);
        editor.Redo();
        Check("다시 실행", Math.Abs(L(editor)[0].End - 1.995) < 1e-9 && editor.IsDirty);
        editor.Undo();

        editor.MoveBoundary(0, 1, true, 3, "2");
        editor.MoveBoundary(0, 1, true, 2.2, "2");
        Check("떨어진 이웃에 닿아도 이웃은 그대로", L(editor)[1].End == 2.2 && L(editor)[2].Start == 2.5);

        editor.Select(0, 0);
        editor.Split(0.4);
        Check("나누기", L(editor).Count == 4 && L(editor)[0].End == 0.4 && L(editor)[1].End == 1 && editor.SelectedIndex == 1);
        editor.Rename("x\ty\n");
        editor.Select(0, 0);
        editor.MergeNext();
        Check("합치기와 줄바꿈 제거", L(editor).Count == 3 && L(editor)[0].Text == "a x y" && L(editor)[0].End == 1);
        editor.Delete();
        Check("삭제", L(editor).Count == 2 && editor.Selected == null);
        editor.Save();
        Check("저장한 내용", !editor.IsDirty && File.ReadAllText(editor.File.Path) == "10000000 22000000 b\n25000000 30000000 c\n");
        editor.Undo();
        Check("저장 뒤 실행 취소는 다시 변경 상태", editor.IsDirty);
        editor.UndoAll();
        Check("저장 안 함은 저장한 상태로 돌아감", !editor.IsDirty && L(editor).Count == 2);

        var grid = new LabelEditor(LabelFile.Load(Write("edit.TextGrid", LongGrid)));
        grid.MoveBoundary(0, 0, false, 0.3, "1");
        grid.MoveBoundary(0, 1, true, 1.5, "2");
        Check("TextGrid 층의 처음과 끝은 고정", !grid.IsDirty);
        grid.Select(0, 1);
        grid.Delete();
        Check("TextGrid 구간 삭제는 이름만 비움", L(grid).Count == 2 && L(grid)[1].Text == "");
        grid.MoveBoundary(1, 0, false, 1.7, "3");
        Check("점 라벨 이동", L(grid, 1)[0].Start == 1.7 && L(grid, 1)[0].End == 1.7);

        var overlap = new LabelEditor(LabelFile.Load(Write("o.txt", "0.0\t2.0\ta\n1.0\t3.0\tb\n")));
        overlap.MoveBoundary(0, 0, true, 1.9, "1");
        Check("겹친 라벨이 튀지 않음", L(overlap)[0].End == 1.9 && L(overlap)[1].Start == 1);
    }

    private static void Audio()
    {
        const int rate = 16000;
        var path = Path.Combine(Folder, "t.wav");
        using (var writer = new WaveFileWriter(path, new WaveFormat(rate, 16, 1)))
        {
            for (int i = 0; i < rate * 2; i++)
                writer.WriteSample(i < rate ? 0 : 0.5f * (float)Math.Sin(2 * Math.PI * 200 * i / rate));
        }

        using var audio = AudioData.Open(path);
        audio.Load(CancellationToken.None);
        var buffer = new float[8];
        audio.ReadMono(rate + 20 - 4, buffer, 8);
        Check("샘플 위치", audio.Frames == rate * 2 && Math.Abs(buffer[4] - 0.5) < 0.001);
        audio.ReadMono(-4, buffer, 8);
        audio.ReadMono(rate * 2 - 4, buffer, 8);
        Check("파일 밖은 0", buffer.Skip(4).All(v => v == 0) && Math.Abs(audio.Peak - 0.5) < 0.001);

        float[] ReadAll(PlaybackSource source, int limit = int.MaxValue)
        {
            var all = new List<float>();
            var part = new float[1000];
            int n;
            while (all.Count < limit && (n = source.Read(part, 0, part.Length)) > 0)
                all.AddRange(part.Take(n));
            return [.. all];
        }

        foreach (var speed in new[] { 0.5, 1, 1.5, 2 })
        {
            var output = ReadAll(new PlaybackSource(audio, 0, 0, null, speed));
            var tone = output.Skip((int)(rate / speed) + 2000).Take(4000).ToArray();
            var crossings = tone.Zip(tone.Skip(1), (a, b) => a < 0 && b >= 0).Count(c => c);
            var onset = Array.FindIndex(output, v => Math.Abs(v) > 0.1f) / (double)rate;
            Check($"{speed}배속: 길이 {output.Length / (double)rate:0.00}s, 200Hz 유지({crossings / 0.25:0}Hz), 소리 시작 {onset:0.00}s",
                Math.Abs(output.Length / (double)rate - 2 / speed) < 0.06 && Math.Abs(crossings - 50) <= 1 && Math.Abs(onset * speed - 1) < 0.03);
        }

        var range = ReadAll(new PlaybackSource(audio, rate, rate, rate + rate / 10, 1));
        Check("구간 재생 길이", range.Length == rate / 10);
        var loop = new PlaybackSource(audio, rate, rate, rate + rate / 10, 1) { IsLooping = true };
        Check("구간 반복과 위치", ReadAll(loop, rate).Length >= rate && loop.ToFrame(rate / 10 + 50) == rate + 50);
    }
}
