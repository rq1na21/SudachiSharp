using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SudachiSharp.Dictionary;

namespace SudachiSharp.Analysis;

/// <summary>文字種。char.def で定義する。</summary>
[Flags]
internal enum CategoryType : uint
{
    None = 0,
    DEFAULT = 1 << 0,
    SPACE = 1 << 1,
    KANJI = 1 << 2,
    SYMBOL = 1 << 3,
    NUMERIC = 1 << 4,
    ALPHA = 1 << 5,
    HIRAGANA = 1 << 6,
    KATAKANA = 1 << 7,
    KANJINUMERIC = 1 << 8,
    GREEK = 1 << 9,
    CYRILLIC = 1 << 10,
    USER1 = 1 << 11,
    USER2 = 1 << 12,
    USER3 = 1 << 13,
    USER4 = 1 << 14,
    /// <summary>未知語の先頭になれない文字。</summary>
    NOOOVBOW = 1u << 30,
    /// <summary>未知語の末尾になれない文字。</summary>
    NOOOVEOW = 1u << 31,
    ALL = 0x3fff_ffff,
}

/// <summary>文字（コードポイント）から文字種を引く表。</summary>
internal sealed class CharacterCategory
{
    private readonly int[] _boundaries;
    private readonly CategoryType[] _categories; // _categories[i] は [_boundaries[i-1], _boundaries[i]) の文字種

    private CharacterCategory(int[] boundaries, CategoryType[] categories)
    {
        _boundaries = boundaries;
        _categories = categories;
    }

    public CategoryType Get(int codePoint)
    {
        int i = Array.BinarySearch(_boundaries, codePoint);
        return _categories[i >= 0 ? i + 1 : ~i];
    }

    public static CategoryType ParseType(string s) =>
        Enum.TryParse<CategoryType>(s, false, out var t) && s != nameof(CategoryType.None)
            ? t
            : throw new InvalidDictionaryException($"未知の文字種です: {s}");

    /// <summary>char.def の「0x」で始まる行（文字範囲と文字種）を読む。</summary>
    public static CharacterCategory Parse(TextReader reader)
    {
        var ranges = new List<(int Begin, int End, CategoryType Cats)>();
        for (string? line; (line = reader.ReadLine()) != null;)
        {
            line = line.Trim();
            if (!line.StartsWith("0x", StringComparison.Ordinal)) continue;
            var cols = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (cols.Length < 2) throw new InvalidDictionaryException($"char.def の形式が不正です: {line}");
            var r = cols[0].Split(new[] { ".." }, StringSplitOptions.None);
            int begin = Convert.ToInt32(r[0], 16);
            int end = (r.Length > 1 ? Convert.ToInt32(r[1], 16) : begin) + 1;
            var cats = CategoryType.None;
            foreach (var c in cols.Skip(1).TakeWhile(c => !c.StartsWith("#", StringComparison.Ordinal)))
                cats |= ParseType(c);
            ranges.Add((begin, end, cats));
        }

        var boundaries = ranges.SelectMany(r => new[] { r.Begin, r.End }).Distinct().OrderBy(x => x).ToArray();
        var categories = new CategoryType[boundaries.Length + 1];
        categories[0] = categories[boundaries.Length] = CategoryType.DEFAULT;
        for (int i = 1; i < boundaries.Length; i++)
        {
            var c = CategoryType.None;
            foreach (var r in ranges)
                if (r.Begin <= boundaries[i - 1] && boundaries[i] <= r.End) c |= r.Cats;
            categories[i] = c == CategoryType.None ? CategoryType.DEFAULT : c;
        }
        return new CharacterCategory(boundaries, categories);
    }
}
