using System.Text.Json;

namespace SudachiSharp.Tests;

/// <summary>
/// 本家 sudachipy 0.7 の解析結果（tools/make_tokenize_fixture.py で作成）と、A/B/C の全モードで一致するかを見る。
/// 辞書の指定方法は <see cref="TestDictionary"/>。SUDACHI_EXTRA_FIXTURE に別の正解データを指定すると、それも比較する。
/// </summary>
public class TokenizerTests
{
    [Fact]
    public void MatchesReference() => Compare(TestDictionary.Get(), TestDictionary.DataPath("tokenize.jsonl"));

    [Fact]
    public void MatchesReferenceWithUserDictionaries() =>
        Compare(TestDictionary.GetWithUser(), TestDictionary.DataPath("tokenize_user.jsonl"));

    [Fact]
    public void UserDictionaryFeatures()
    {
        if (TestDictionary.GetWithUser() is not { } dic) return;
        var sudachi = dic.Tokenize("徳島すだち", SplitMode.A).Single(m => m.Surface == "すだち");
        Assert.Equal(new[] { "被子植物門", "双子葉植物綱", "ムクロジ目", "ミカン科", "ミカン属", "スダチ" }, sudachi.PartOfSpeech);
        Assert.Equal("徳島県産", sudachi.UserData);
        Assert.Equal(1, sudachi.WordId.DictId);
        // 後に読み込んだ辞書（user2）の語が優先される
        Assert.Equal(2, dic.Tokenize("スダチシャープ").Single().WordId.DictId);
    }

    [Fact]
    public void RejectsWrongDictionaryKind()
    {
        if (Environment.GetEnvironmentVariable("SUDACHI_DICT") is not { Length: > 0 } system) return;
        Assert.Throws<SudachiSharp.Dictionary.InvalidDictionaryException>(() => SudachiDictionary.Load(TestDictionary.DataPath("user1.dic")));
        Assert.Throws<SudachiSharp.Dictionary.InvalidDictionaryException>(() => SudachiDictionary.Load(system, system));

        // 別のシステム辞書向けに作ったユーザー辞書（記録された署名の1文字を変えたもの）は読み込まない
        var user = File.ReadAllBytes(TestDictionary.DataPath("user1.dic"));
        int at = System.Text.Encoding.ASCII.GetString(user).IndexOf("20261015", StringComparison.Ordinal);
        Assert.True(at > 0);
        user[at] = (byte)'3';
        var e = Assert.Throws<SudachiSharp.Dictionary.InvalidDictionaryException>(
            () => SudachiDictionary.Load(File.ReadAllBytes(system), user));
        Assert.Contains("作り直して", e.Message);
    }

    [Fact]
    public void MatchesExtraReference()
    {
        if (Environment.GetEnvironmentVariable("SUDACHI_EXTRA_FIXTURE") is { Length: > 0 } p) Compare(TestDictionary.Get(), p);
    }

    [Fact]
    public void ParallelMatchesSequential()
    {
        // 解析の作業領域はスレッドごとに使い回すので、同時に使っても結果が混ざらないことを見る
        if (TestDictionary.Get() is not { } dic) return;
        var lines = File.ReadAllLines(TestDictionary.DataPath("sentences.txt"));
        var texts = Enumerable.Range(0, 50).SelectMany(_ => lines).ToArray();
        string Run(string t) => string.Join("|", dic.Tokenize(t, SplitMode.A).Select(m => $"{m.Surface}/{m.PartOfSpeechId}/{m.NormalizedForm}"));
        var expected = texts.Select(Run).ToArray();
        var actual = new string[texts.Length];
        Parallel.For(0, texts.Length, new ParallelOptions { MaxDegreeOfParallelism = 8 }, i => actual[i] = Run(texts[i]));
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void EmptyAndOffsets()
    {
        if (TestDictionary.Get() is not { } dic) return;
        Assert.Empty(dic.Tokenize(""));
        const string text = "徳島（とくしま）に😀行った";
        foreach (var m in dic.Tokenize(text))
            Assert.Equal(m.Surface, text.Substring(m.Begin, m.End - m.Begin));
    }

    private static void Compare(SudachiDictionary? dic, string fixture)
    {
        if (dic is null) return;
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
