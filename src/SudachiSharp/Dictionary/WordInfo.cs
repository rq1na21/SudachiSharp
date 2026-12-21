using System.Collections.Generic;

namespace SudachiSharp.Dictionary;

/// <summary>辞書に載っている語の情報。</summary>
internal sealed record WordInfo(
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
