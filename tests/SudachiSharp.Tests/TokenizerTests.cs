using System.Text.Json;

namespace SudachiSharp.Tests;

/// <summary>
/// 本家 sudachipy 0.7 の解析結果（tools/make_tokenize_fixture.py で作成）と、A/B/C の全モードで一致するかを見る。
/// 環境変数 SUDACHI_DICT が必要。SUDACHI_EXTRA_FIXTURE に別の正解データを指定すると、それも比較する。
/// </summary>
public class TokenizerTests
{
    private static readonly Lazy<SudachiDictionary?> Dic = new(() =>
        Environment.GetEnvironmentVariable("SUDACHI_DICT") is { Length: > 0 } p ? SudachiDictionary.Load(p) : null);

    [Fact]
    public void MatchesReference() =>
        Compare(Path.Combine(AppContext.BaseDirectory, "data", "tokenize.jsonl"));

    [Fact]
    public void MatchesExtraReference()
    {
        if (Environment.GetEnvironmentVariable("SUDACHI_EXTRA_FIXTURE") is { Length: > 0 } p) Compare(p);
    }

    [Fact]
    public void EmptyAndOffsets()
    {
        if (Dic.Value is not { } dic) return;
        Assert.Empty(dic.Tokenize(""));
        const string text = "徳島（とくしま）に😀行った";
        foreach (var m in dic.Tokenize(text))
            Assert.Equal(m.Surface, text.Substring(m.Begin, m.End - m.Begin));
    }

    private static void Compare(string fixture)
    {
        if (Dic.Value is not { } dic) return;
        var mismatches = new List<string>();
        int count = 0;
        foreach (var line in File.ReadLines(fixture))
        {
            count++;
            using var json = JsonDocument.Parse(line);
            var text = json.RootElement.GetProperty("text").GetString()!;
            var mode = Enum.Parse<SplitMode>(json.RootElement.GetProperty("mode").GetString()!);
            var expected = json.RootElement.GetProperty("tokens").EnumerateArray().Select(t => Format(
                t[0].GetString()!, t[1].GetInt32(), t[2].GetInt32(), t[3].GetString()!, t[4].GetString()!,
                t[5].GetString()!, t[6].GetBoolean(), t[7].GetInt64())).ToList();
            var actual = dic.Tokenize(text, mode).Select(m => Format(
                m.Surface, CodePointIndex(text, m.Begin), m.PartOfSpeechId, m.NormalizedForm, m.DictionaryForm,
                m.ReadingForm, m.IsOov, m.IsOov ? -1 : m.WordId.Raw)).ToList();
            if (!expected.SequenceEqual(actual))
                mismatches.Add($"[{mode}] {text}\n  期待: {string.Join(" | ", expected)}\n  実際: {string.Join(" | ", actual)}");
        }
        Assert.True(count > 0);
        Assert.True(mismatches.Count == 0, $"{count} 件中 {mismatches.Count} 件が不一致\n" + string.Join("\n", mismatches.Take(20)));
    }

    private static string Format(string surface, int begin, int pos, string norm, string dict, string reading, bool oov, long id) =>
        $"{surface}@{begin}/{pos}/{norm}/{dict}/{reading}/{(oov ? "OOV" : id.ToString())}";

    private static int CodePointIndex(string s, int utf16Index)
    {
        int n = 0;
        for (int i = 0; i < utf16Index; i += char.IsSurrogatePair(s, i) ? 2 : 1) n++;
        return n;
    }
}
