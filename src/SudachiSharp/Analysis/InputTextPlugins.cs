using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using SudachiSharp.Dictionary;

namespace SudachiSharp.Analysis;

internal interface IInputTextPlugin
{
    void Rewrite(InputBuffer input);
}

/// <summary>
/// 既定の正規化: rewrite.def の置換、小文字化、NFKC 正規化（本家 DefaultInputTextPlugin）。
/// 1文字ずつ正規化するので、文字をまたぐ合成（例: か + 結合濁点）は行わない。本家と同じ挙動。
/// </summary>
internal sealed class DefaultInputTextPlugin : IInputTextPlugin
{
    private readonly HashSet<int> _ignoreNormalize = new();
    private readonly Dictionary<int, int> _keyLengths = new(); // 先頭の文字 → 置換キーの最大文字数
    private readonly Dictionary<string, string> _replace = new(StringComparer.Ordinal);

    public DefaultInputTextPlugin(TextReader rewriteDef)
    {
        int lineNo = 0;
        for (string? line; (line = rewriteDef.ReadLine()) != null;)
        {
            lineNo++;
            line = line.Trim();
            if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal)) continue;
            var cols = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            var cps = CodePoints(cols[0]);
            if (cols.Length == 1)
            {
                if (cps.Length != 1) throw new InvalidDictionaryException($"rewrite.def {lineNo}行目: {cols[0]} は1文字ではありません");
                _ignoreNormalize.Add(cps[0]);
            }
            else if (cols.Length == 2)
            {
                if (_replace.ContainsKey(cols[0])) throw new InvalidDictionaryException($"rewrite.def {lineNo}行目: {cols[0]} が重複しています");
                _keyLengths[cps[0]] = Math.Max(_keyLengths.TryGetValue(cps[0], out var l) ? l : 0, cps.Length);
                _replace[cols[0]] = cols[1];
            }
            else throw new InvalidDictionaryException($"rewrite.def {lineNo}行目の形式が不正です");
        }
    }

    public void Rewrite(InputBuffer input)
    {
        var (cps, offs) = input.Decode();
        var edits = new List<Edit>();
        for (int i = 0; i < cps.Length; i++)
        {
            int cp = cps[i];

            // 1. rewrite.def の置換（長いキーを優先。現行の rewrite.def にはキー同士の前方一致は無い）
            if (_keyLengths.TryGetValue(cp, out int maxLen) && TryReplace(cps, i, maxLen, out int len, out string? with))
            {
                edits.Add(new Edit(offs[i], offs[i + len], with!));
                i += len - 1;
                continue;
            }

            // 2. 小文字化と NFKC
            var flags = CharFlags(cp);
            if (flags == 0) continue;
            bool lower = (flags & Upper) != 0;
            bool nfkc = (flags & NotNfkc) != 0 && !_ignoreNormalize.Contains(cp);
            if (!lower && !nfkc) continue;
            string s = char.ConvertFromUtf32(cp);
            if (lower) s = ToLower(cp, s);
            if (nfkc) s = s.Normalize(NormalizationForm.FormKC);
            // 本家と同じく、結果の先頭の文字が元と同じなら置換しない
            if (s.Length > 0 && char.ConvertToUtf32(s, 0) != cp) edits.Add(new Edit(offs[i], offs[i + 1], s));
        }
        input.Apply(edits);
    }

    private bool TryReplace(int[] cps, int start, int maxLen, out int len, out string? with)
    {
        for (len = Math.Min(maxLen, cps.Length - start); len > 0; len--)
        {
            var sb = new StringBuilder();
            for (int k = 0; k < len; k++) sb.Append(char.ConvertFromUtf32(cps[start + k]));
            if (_replace.TryGetValue(sb.ToString(), out with)) return true;
        }
        with = null;
        return false;
    }

    // 文字ごとの「大文字か」「NFKC で変わるか」の判定結果（BMP の範囲だけ覚える）。
    // 判定には文字列の生成が要るので、同じ文字を何度も判定しないようにする。
    // 複数スレッドから同時に書いても、書く値は同じなので問題ない
    private const byte Known = 1, Upper = 2, NotNfkc = 4;
    private static readonly byte[] BmpFlags = new byte[0x10000];

    /// <summary>Upper / NotNfkc の組み合わせ。どちらでもなければ 0。</summary>
    private static int CharFlags(int cp)
    {
        if (cp < 0x80) return cp >= 'A' && cp <= 'Z' ? Upper : 0;
        if (cp < 0x10000 && BmpFlags[cp] is var f and not 0) return f & ~Known;
        int r = (IsUppercase(cp) ? Upper : 0) | (IsNfkc(cp) ? 0 : NotNfkc);
        if (cp < 0x10000) BmpFlags[cp] = (byte)(r | Known);
        return r;
    }

    private static bool IsNfkc(int cp)
    {
        if (cp < 0x80) return true;
        return char.ConvertFromUtf32(cp).IsNormalized(NormalizationForm.FormKC);
    }

    /// <summary>Unicode の Uppercase 属性（Lu と Other_Uppercase）。Rust の char::is_uppercase に合わせる。</summary>
    internal static bool IsUppercase(int cp)
    {
        if (cp < 0x80) return cp >= 'A' && cp <= 'Z';
        if ((cp >= 0x2160 && cp <= 0x216f) || (cp >= 0x24b6 && cp <= 0x24cf)
            || (cp >= 0x1f130 && cp <= 0x1f149) || (cp >= 0x1f150 && cp <= 0x1f169) || (cp >= 0x1f170 && cp <= 0x1f189))
            return true;
        return CharUnicodeInfo.GetUnicodeCategory(char.ConvertFromUtf32(cp), 0) == UnicodeCategory.UppercaseLetter;
    }

    // Rust の to_lowercase は完全な大小文字対応表を使う。単純対応表と違うのは U+0130 だけ
    private static string ToLower(int cp, string s) => cp == 0x130 ? "i\u0307" : s.ToLowerInvariant();

    private static int[] CodePoints(string s)
    {
        var r = new List<int>();
        for (int i = 0; i < s.Length; i += char.IsSurrogatePair(s, i) ? 2 : 1) r.Add(char.ConvertToUtf32(s, i));
        return r.ToArray();
    }
}

/// <summary>連続する長音記号（ー、- など）を1つの「ー」にまとめる（本家 ProlongedSoundMarkPlugin）。</summary>
internal sealed class ProlongedSoundMarkPlugin : IInputTextPlugin
{
    private readonly HashSet<int> _marks = new() { 'ー', '-', '⁓', '〜', '〰' };
    private const string Replacement = "ー";

    public void Rewrite(InputBuffer input)
    {
        var (cps, offs) = input.Decode();
        var edits = new List<Edit>();
        for (int i = 0; i < cps.Length;)
        {
            int j = i;
            while (j < cps.Length && _marks.Contains(cps[j])) j++;
            if (j - i >= 2) edits.Add(new Edit(offs[i], offs[j], Replacement));
            i = Math.Max(j, i + 1);
        }
        input.Apply(edits);
    }
}

/// <summary>
/// 漢字の直後の括弧書きの読み仮名（例: 「徳島（とくしま）」の「（とくしま）」）を解析対象から外す
/// （本家 IgnoreYomiganaPlugin）。
/// </summary>
internal sealed class IgnoreYomiganaPlugin : IInputTextPlugin
{
    private readonly CharacterCategory _categories;
    private readonly HashSet<int> _left = new() { '(', '（' };
    private readonly HashSet<int> _right = new() { ')', '）' };
    private const int MaxYomiganaLength = 4;

    public IgnoreYomiganaPlugin(CharacterCategory categories) => _categories = categories;

    public void Rewrite(InputBuffer input)
    {
        var (cps, offs) = input.Decode();
        var edits = new List<Edit>();
        for (int i = 0; i + 1 < cps.Length; i++)
        {
            if ((_categories.Get(cps[i]) & CategoryType.KANJI) == 0 || !_left.Contains(cps[i + 1])) continue;
            int j = i + 2;
            while (j < cps.Length && (_categories.Get(cps[j]) & (CategoryType.HIRAGANA | CategoryType.KATAKANA)) != 0) j++;
            int n = j - (i + 2);
            if (n < 1 || n > MaxYomiganaLength || j >= cps.Length || !_right.Contains(cps[j])) continue;
            edits.Add(new Edit(offs[i + 1], offs[j + 1], ""));
            i = j;
        }
        input.Apply(edits);
    }
}
