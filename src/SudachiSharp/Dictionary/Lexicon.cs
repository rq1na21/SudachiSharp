using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace SudachiSharp.Dictionary;

/// <summary>前方一致検索の結果。<see cref="End"/> は入力UTF-8バイト列での終了位置。</summary>
internal readonly record struct LexiconEntry(WordId WordId, int End);

/// <summary>語の解析用パラメータ（左連接ID・右連接ID・コスト）。</summary>
internal readonly record struct WordParam(short LeftId, short RightId, short Cost);

/// <summary>見出し語のトライ、語IDの表、語の情報、文字列領域をまとめたもの。</summary>
internal sealed class Lexicon
{
    private const int EntriesInitialOffset = 32;
    private const int AlignmentBits = 3; // 語の情報は8バイト境界に並び、entryId = byteOffset >> 3

    private readonly ReadOnlyMemory<byte> _trie;
    private readonly ReadOnlyMemory<byte> _wordIdTable;
    private readonly ReadOnlyMemory<byte> _entries;
    private readonly byte[]? _writableEntries; // 読み込み時にコストを計算する辞書だけ、語の情報を複製して書き換える
    private readonly ReadOnlyMemory<byte> _strings;
    private readonly byte _dictId;

    public uint NumTotalEntries { get; }
    /// <summary>この辞書の辞書ID（0=システム辞書, 1〜14=ユーザー辞書）。</summary>
    public byte DictId => _dictId;

    internal Lexicon(byte dictId, Description d, ReadOnlyMemory<byte> trie, ReadOnlyMemory<byte> wordIdTable,
        ReadOnlyMemory<byte> entries, ReadOnlyMemory<byte> strings)
    {
        _dictId = dictId;
        _trie = trie;
        _wordIdTable = wordIdTable;
        if (d.IsRuntimeCosts)
        {
            _writableEntries = entries.ToArray();
            _entries = _writableEntries;
        }
        else _entries = entries;
        _strings = strings;
        NumTotalEntries = d.NumTotalEntries;
    }

    /// <summary>コストが未設定（short.MinValue）の語に、計算したコストを書き込む。</summary>
    internal void SetCost(uint entryId, short cost)
    {
        if (_writableEntries == null) throw new InvalidOperationException("この辞書のコストは書き換えられません");
        System.Buffers.Binary.BinaryPrimitives.WriteInt16LittleEndian(_writableEntries.AsSpan(EntryOffset(entryId) + 4), cost);
    }

    /// <summary>
    /// <paramref name="input"/> の <paramref name="offset"/> から始まる、辞書に載っている語をすべて
    /// <paramref name="result"/> に追加する。順序は終了位置の昇順、同じ位置なら語IDの昇順。
    /// </summary>
    public void Lookup(ReadOnlySpan<byte> input, int offset, List<LexiconEntry> result)
    {
        var trie = MemoryMarshal.Cast<byte, uint>(_trie.Span);
        var ids = _wordIdTable.Span;
        uint nodePos = TrieOffset(trie[0]);
        for (int i = offset; i < input.Length; i++)
        {
            uint k = input[i];
            nodePos ^= k;
            uint unit = trie[(int)nodePos];
            if (TrieLabel(unit) != k) return;
            nodePos ^= TrieOffset(unit);
            if (((unit >> 8) & 1) == 0) continue;

            // 葉: 値は語IDの表での位置。そこに「件数」と「差分で圧縮した語ID」が並ぶ
            int pos = (int)(trie[(int)nodePos] & 0x7fff_ffff);
            uint n = Bytes.VarInt32(ids, ref pos);
            uint entryId = 0;
            for (uint j = 0; j < n; j++)
            {
                entryId += Bytes.VarInt32(ids, ref pos);
                result.Add(new LexiconEntry(new WordId(_dictId, entryId), i + 1));
            }
        }
    }

    private static uint TrieLabel(uint unit) => unit & ((1u << 31) | 0xff);
    private static uint TrieOffset(uint unit) => (unit >> 10) << (int)((unit & (1u << 9)) >> 6);

    public WordParam GetWordParam(uint entryId)
    {
        var b = _entries.Span;
        int o = EntryOffset(entryId);
        return new WordParam(Bytes.I16(b, o), Bytes.I16(b, o + 2), Bytes.I16(b, o + 4));
    }

    /// <summary>語の情報をすべて読む。</summary>
    public WordInfo GetWordInfo(uint entryId)
    {
        var b = _entries.Span;
        int o = EntryOffset(entryId);
        if (o + 32 > b.Length) throw new ArgumentOutOfRangeException(nameof(entryId));

        // 固定部（32バイト）: [0..6) パラメータ, 以下は語の情報
        short posId = Bytes.I16(b, o + 6);
        var headword = StringPointer.Decode(Bytes.U32(b, o + 8));
        var reading = StringPointer.Decode(Bytes.U32(b, o + 12));
        uint normalized = Bytes.U32(b, o + 16);
        uint dictionaryForm = Bytes.U32(b, o + 20);
        short indexFormLength = Bytes.I16(b, o + 24);
        sbyte cLen = (sbyte)b[o + 26], bLen = (sbyte)b[o + 27], aLen = (sbyte)b[o + 28];
        sbyte wsLen = (sbyte)b[o + 29], synLen = (sbyte)b[o + 30], userDataFlag = (sbyte)b[o + 31];

        // 可変部。長さ -1 は「一つ前（C→B→A→語構成）と同じ」の意味で、本体は省略されている
        int pos = o + 32;
        var c = ReadRefs(b, ref pos, cLen);
        var bu = bLen < 0 ? c : ReadRefs(b, ref pos, bLen);
        var a = aLen < 0 ? bu : ReadRefs(b, ref pos, aLen);
        var ws = wsLen < 0 ? a : ReadRefs(b, ref pos, wsLen);
        var syn = synLen > 0 ? new int[synLen] : Array.Empty<int>();
        for (int i = 0; i < syn.Length; i++, pos += 4) syn[i] = (int)Bytes.U32(b, pos);
        string userData = userDataFlag == 1 ? Bytes.Utf16StringWithLength(b, ref pos) : string.Empty;

        return new WordInfo(
            new WordId(_dictId, entryId),
            GetString(headword),
            indexFormLength,
            posId,
            GetString(reading),
            ResolveRef(normalized),
            ResolveRef(dictionaryForm),
            c, bu, a, ws, syn, userData);
    }

    /// <summary>見出し語だけを読む（正規化形・辞書形の解決に使う）。</summary>
    public string GetHeadword(uint entryId) =>
        GetString(StringPointer.Decode(Bytes.U32(_entries.Span, EntryOffset(entryId) + 8)));

    /// <summary>辞書に入っている全エントリのIDを、格納順に列挙する。</summary>
    public IEnumerable<uint> EntryIds()
    {
        int offset = EntriesInitialOffset;
        for (uint i = 0; i < NumTotalEntries; i++)
        {
            yield return (uint)(offset >> AlignmentBits);
            offset += EntrySize(offset);
        }
    }

    private int EntrySize(int o)
    {
        var b = _entries.Span;
        int size = 32 + 4 * ((sbyte)b[o + 26] + Math.Max(0, (int)(sbyte)b[o + 27]) + Math.Max(0, (int)(sbyte)b[o + 28])
                             + Math.Max(0, (int)(sbyte)b[o + 29]) + (sbyte)b[o + 30]);
        if (b[o + 31] == 1) size += 2 + 2 * Bytes.I16(b, o + size);
        return (size + 7) & ~7;
    }

    private int EntryOffset(uint entryId) => checked((int)(entryId << AlignmentBits));

    private WordId[] ReadRefs(ReadOnlySpan<byte> b, ref int pos, sbyte len)
    {
        if (len <= 0) return Array.Empty<WordId>();
        var r = new WordId[len];
        for (int i = 0; i < len; i++, pos += 4) r[i] = ResolveRef(Bytes.U32(b, pos));
        return r;
    }

    // 辞書内の参照は上位4ビットが 0=システム辞書, 1=この辞書自身。辞書IDを当てはめて WordId にする
    private WordId ResolveRef(uint raw) =>
        (raw >> 28) == 0 ? new WordId(raw) : new WordId(_dictId, raw & WordId.EntryMask);

    private string GetString(StringPointer p) =>
        Bytes.Utf16String(_strings.Span, checked((int)p.Offset * 2), (int)p.Length);
}

/// <summary>
/// 文字列領域内の位置と長さを32ビットに詰めた値。長い文字列ほど位置の下位ビットを揃えて、
/// 空いたビットに長さを入れる方式（sudachi.rs の StringPointer と同じ）。
/// </summary>
internal readonly record struct StringPointer(uint Length, uint Offset)
{
    private const int BaseLengthOffset = 27; // 上位5ビットが基本の長さ
    private const uint MaxSimpleLength = 31 - 12; // 19文字までは上位5ビットだけで表せる
    private const int MaxVariableLengthBits = 12;

    public static StringPointer Decode(uint encoded)
    {
        uint baseValue = encoded >> BaseLengthOffset;
        uint extraBits = baseValue > MaxSimpleLength ? baseValue - MaxSimpleLength : 0;
        uint nonFixed = (encoded & 0x07ff_0000) >> (int)(16 + MaxVariableLengthBits - extraBits);
        uint implicitBit = (1u << MaxVariableLengthBits) >> (int)(13 - extraBits);
        uint length = baseValue - extraBits + (nonFixed | implicitBit);
        int alignment = (int)(extraBits > 0 ? extraBits - 1 : 0);
        uint offset = (encoded & (0x07ff_ffffu >> alignment)) << alignment;
        return new StringPointer(length, offset);
    }
}
