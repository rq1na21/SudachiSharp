using System;
using System.Collections.Generic;

namespace SudachiSharp.Dictionary;

/// <summary>辞書内のブロック（名前・開始位置・長さ）。</summary>
internal readonly record struct BlockInfo(string Name, long Start, long Size);

/// <summary>V1辞書の先頭にある説明部。辞書の種類と各ブロックの位置を持つ。</summary>
internal sealed class Description
{
    private static readonly byte[] Magic = "SudachiBinaryDic"u8.ToArray();

    // V0（旧形式）のヘッダに書かれていたバージョン番号。見つけたら分かりやすく断る。
    private static readonly ulong[] V0Versions =
    {
        0x7366d3f18bd111e7, 0xce9f011a92394434, // system v1, v2
        0xa50f31188bd211e7, 0x9fdeb5a90168d868, 0xca9811756ff64fb0, // user v1-v3
    };

    public DateTimeOffset CreationTime { get; }
    public ulong Flags { get; }
    public string Comment { get; }
    public string Signature { get; }
    /// <summary>ユーザー辞書の場合、対応するシステム辞書の署名。システム辞書では空。</summary>
    public string Reference { get; }
    public uint NumIndexedEntries { get; }
    public uint NumTotalEntries { get; }
    public IReadOnlyList<BlockInfo> Blocks { get; }

    public bool IsSystemDictionary => Reference.Length == 0;
    public bool IsUserDictionary => !IsSystemDictionary;
    /// <summary>コストを読み込み時に計算する必要があるか（ユーザー辞書で使う）。</summary>
    public bool IsRuntimeCosts => (Flags & 1) != 0;

    private Description(ReadOnlySpan<byte> b)
    {
        if (b.Length < 24) throw new InvalidDictionaryException("辞書ファイルが短すぎます");
        if (Array.IndexOf(V0Versions, Bytes.U64(b, 0)) >= 0)
            throw new InvalidDictionaryException("旧形式（V0）の辞書です。V1形式の辞書を使ってください");
        if (!b.Slice(0, Magic.Length).SequenceEqual(Magic))
            throw new InvalidDictionaryException("Sudachiの辞書ファイルではありません");
        ulong version = Bytes.U64(b, 16);
        if (version != 1) throw new InvalidDictionaryException($"未対応の辞書バージョンです: {version}");

        int pos = 24;
        CreationTime = DateTimeOffset.FromUnixTimeSeconds((long)Bytes.U64(b, pos)); pos += 8;
        Flags = Bytes.U64(b, pos); pos += 8;
        Comment = Bytes.Utf8String(b, ref pos);
        Signature = Bytes.Utf8String(b, ref pos);
        Reference = Bytes.Utf8String(b, ref pos);
        NumIndexedEntries = Bytes.VarInt32(b, ref pos);
        NumTotalEntries = Bytes.VarInt32(b, ref pos);

        uint count = Bytes.VarInt32(b, ref pos);
        var blocks = new List<BlockInfo>((int)count);
        for (uint i = 0; i < count; i++)
        {
            string name = Bytes.Utf8String(b, ref pos);
            long start = checked((long)Bytes.VarInt64(b, ref pos));
            long size = checked((long)Bytes.VarInt64(b, ref pos));
            if (start + size > b.Length)
                throw new InvalidDictionaryException($"ブロック {name} がファイルの範囲外です");
            blocks.Add(new BlockInfo(name, start, size));
        }
        Blocks = blocks;
    }

    internal static Description Parse(ReadOnlySpan<byte> bytes) => new(bytes);

    /// <summary>名前でブロックを探す。無ければnull。</summary>
    public BlockInfo? Find(string name)
    {
        foreach (var block in Blocks)
            if (block.Name == name) return block;
        return null;
    }

    internal BlockInfo Get(string name) =>
        Find(name) ?? throw new InvalidDictionaryException($"辞書に {name} ブロックがありません");
}
