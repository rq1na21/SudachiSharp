using System.Collections.Generic;

namespace SudachiSharp.Dictionary;

/// <summary>
/// 辞書をまたいで語を識別するID。上位4ビットが辞書ID（0=システム, 1〜14=ユーザー, 15=未知語など）、
/// 下位28ビットが辞書内のエントリID。
/// </summary>
public readonly record struct WordId(uint Raw)
{
    public const uint EntryMask = 0x0fff_ffff;

    public WordId(byte dictId, uint entryId) : this(((uint)(dictId & 0xf) << 28) | (entryId & EntryMask)) { }

    public byte DictId => (byte)(Raw >> 28);
    public uint EntryId => Raw & EntryMask;
    public bool IsSystem => DictId == 0;
    public bool IsOov => DictId == 0xf;

    public override string ToString() => $"({(IsOov ? -1 : DictId)}, {EntryId})";
}

/// <summary>辞書に載っている語の情報。</summary>
public sealed record WordInfo(
    WordId WordId,
    string Headword,
    short IndexFormLength,
    short PosId,
    string ReadingForm,
    WordId NormalizedFormId,
    WordId DictionaryFormId,
    IReadOnlyList<WordId> CUnitSplit,
    IReadOnlyList<WordId> BUnitSplit,
    IReadOnlyList<WordId> AUnitSplit,
    IReadOnlyList<WordId> WordStructure,
    IReadOnlyList<int> SynonymGroupIds,
    string UserData);
