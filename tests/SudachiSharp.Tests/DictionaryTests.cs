using System.Text;
using SudachiSharp.Dictionary;

namespace SudachiSharp.Tests;

public class BytesTests
{
    [Theory]
    [InlineData(new byte[] { 0x00 }, 0UL)]
    [InlineData(new byte[] { 0x7f }, 127UL)]
    [InlineData(new byte[] { 0x80, 0x01 }, 128UL)]
    [InlineData(new byte[] { 0xff, 0xff, 0xff, 0xff, 0x0f }, 0xffff_ffffUL)]
    [InlineData(new byte[] { 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0x01 }, ulong.MaxValue)]
    public void VarInt64(byte[] input, ulong expected)
    {
        int pos = 0;
        Assert.Equal(expected, Bytes.VarInt64(input, ref pos));
        Assert.Equal(input.Length, pos);
    }

    [Fact]
    public void VarInt64_Overflow()
    {
        var input = new byte[] { 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0x02 };
        Assert.Throws<InvalidDictionaryException>(() => { int pos = 0; Bytes.VarInt64(input, ref pos); });
    }

    // 期待値は sudachi.rs の StringPointer::encode をそのまま写した計算で作った値
    [Theory]
    [InlineData(0x0000_0000u, 0u, 0u)]
    [InlineData(0x2800_0064u, 5u, 100u)]          // 短い文字列: 上位5ビットが長さ、残りが位置
    [InlineData(0x9800_1234u, 19u, 0x1234u)]      // 上位5ビットだけで表せる最長
    [InlineData(0xa000_1600u, 20u, 0x1600u)]      // 20文字以上は長さの一部を下位側に入れる
    [InlineData(0xa800_1600u, 21u, 0x2c00u)]      // 位置は2単位で揃うので1ビット詰めて格納
    [InlineData(0xe0c8_0400u, 300u, 0x40000u)]
    [InlineData(0xffff_0fffu, 4114u, 0x7ff800u)]  // 表せる最長
    public void StringPointerDecode(uint encoded, uint length, uint offset)
    {
        Assert.Equal(new StringPointer(length, offset), StringPointer.Decode(encoded));
    }
}

/// <summary>
/// 実際の辞書を使うテスト。環境変数 SUDACHI_DICT にV1形式の system_core.dic のパスを入れて実行する。
/// 正解データ（data/word_infos.tsv）は tools/make_fixture.py で本家 sudachipy 0.7 から作ったもの。
/// </summary>
public class SystemDictionaryTests
{
    private static readonly Lazy<BinaryDictionary?> Dic = new(() =>
        Environment.GetEnvironmentVariable("SUDACHI_DICT") is { Length: > 0 } p ? BinaryDictionary.LoadSystem(p) : null);

    private static BinaryDictionary? Get()
    {
        // ponytail: 辞書が無ければ何もせず通す。CIで辞書を取得するようにしたら必須にする
        if (Dic.Value is null) Console.WriteLine("SUDACHI_DICT が未設定のため、辞書を使うテストを省略します");
        return Dic.Value;
    }

    [Fact]
    public void Description()
    {
        if (Get() is not { } dic) return;
        Assert.True(dic.Description.IsSystemDictionary);
        Assert.True(dic.Description.NumTotalEntries > 1_000_000);
        Assert.True(dic.Grammar.PosList.Count > 1000);
        Assert.Equal(Grammar.PosDepth, dic.Grammar.PosList[0].Count);
    }

    [Fact]
    public void WordInfosMatchReference()
    {
        if (Get() is not { } dic) return;
        var lex = dic.Lexicon;
        var lines = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "data", "word_infos.tsv"));
        Assert.NotEmpty(lines);
        foreach (var line in lines)
        {
            var f = line.Split('\t');
            var info = lex.GetWordInfo(uint.Parse(f[0]));
            var at = $"entry {f[0]} ({f[1]})";

            Assert.True(f[2] == info.PosId.ToString(), at);
            Assert.True(f[3] == string.Join(",", dic.Grammar.PosList[info.PosId]), at);
            Assert.True(f[4] == info.ReadingForm, at);
            Assert.True(f[5] == lex.GetHeadword(info.NormalizedFormId.EntryId), at);
            Assert.True(f[6] == lex.GetHeadword(info.DictionaryFormId.EntryId), at);
            Assert.True(f[7] == string.Join(",", info.AUnitSplit.Select(w => w.EntryId)), at);
            Assert.True(f[8] == string.Join(",", info.SynonymGroupIds), at);
        }
    }

    [Fact]
    public void LookupFindsAllPrefixes()
    {
        if (Get() is not { } dic) return;
        var input = Encoding.UTF8.GetBytes("東京都庁");
        var result = new List<LexiconEntry>();
        dic.Lexicon.Lookup(input, 0, result);

        var found = result.Select(e => (dic.Lexicon.GetHeadword(e.WordId.EntryId), e.End)).ToList();
        Assert.Contains(("東", 3), found);
        Assert.Contains(("東京", 6), found);
        Assert.Contains(("東京都", 9), found);
        Assert.Contains(("東京都庁", 12), found);
        Assert.Contains(result, e => e.WordId.EntryId == 7159592 && e.End == 9); // sudachipy の lookup("東京都")
        Assert.All(found, x => Assert.StartsWith(x.Item1, "東京都庁"));
    }

    [Fact]
    public void EntryIdsCoverAllEntries()
    {
        if (Get() is not { } dic) return;
        uint count = 0;
        foreach (var id in dic.Lexicon.EntryIds())
        {
            if (count++ % 100_000 == 0) dic.Lexicon.GetWordInfo(id); // 境界がずれていれば読めなくなる
        }
        Assert.Equal(dic.Description.NumTotalEntries, count);
    }
}
