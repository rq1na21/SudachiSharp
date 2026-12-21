using System;
using System.IO;

namespace SudachiSharp.Dictionary;

/// <summary>V1形式の辞書ファイル1つ（システム辞書またはユーザー辞書）。</summary>
internal sealed class BinaryDictionary
{
    public Description Description { get; }
    public Grammar Grammar { get; }
    public Lexicon Lexicon { get; }

    private BinaryDictionary(ReadOnlyMemory<byte> bytes, byte dictId)
    {
        // 辞書はリトルエンディアンで、トライと連接コスト表はそのまま配列として読んでいる
        if (!BitConverter.IsLittleEndian) throw new PlatformNotSupportedException("ビッグエンディアン環境には未対応です");

        Description = Description.Parse(bytes.Span);
        ReadOnlyMemory<byte> Slice(BlockInfo b) => bytes.Slice(checked((int)b.Start), checked((int)b.Size));
        var d = Description;

        Grammar = new Grammar(Slice(d.Get("POS")), d.Find("ConnMatrix") is { } m ? Slice(m) : (ReadOnlyMemory<byte>?)null);
        Lexicon = new Lexicon(dictId, d,
            Slice(d.Get("TrieIndex")), Slice(d.Get("WordPointers")),
            Slice(d.Get("Entries")), Slice(d.Get("Strings")));
    }

    /// <summary>システム辞書をファイルから読み込む。</summary>
    // ponytail: ファイル全体をメモリに読む。サーバーで複数プロセスが共有したくなったら MemoryMappedFile 版を足す
    public static BinaryDictionary LoadSystem(string path) => LoadSystem(File.ReadAllBytes(path));

    /// <summary>システム辞書をバイト列から読み込む（Unity の TextAsset などから渡せる）。</summary>
    public static BinaryDictionary LoadSystem(ReadOnlyMemory<byte> bytes)
    {
        var dic = new BinaryDictionary(bytes, 0);
        if (!dic.Description.IsSystemDictionary) throw new InvalidDictionaryException("システム辞書ではありません");
        if (!dic.Grammar.HasConnectionMatrix) throw new InvalidDictionaryException("システム辞書に連接コスト表がありません");
        return dic;
    }

    /// <summary>ユーザー辞書を読み込む。<paramref name="dictId"/> は 1〜14（読み込む順に振る）。</summary>
    internal static BinaryDictionary LoadUser(ReadOnlyMemory<byte> bytes, byte dictId)
    {
        var dic = new BinaryDictionary(bytes, dictId);
        if (!dic.Description.IsUserDictionary) throw new InvalidDictionaryException("ユーザー辞書ではありません");
        return dic;
    }
}
