using System;
using System.Collections.Generic;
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

            // 2. 小文字化と NFKC（変換表で引く。rewrite.def で正規化しない文字は小文字化だけ）
            if (!CharTable.TryGetValue(cp, out var t)) continue;
            var s = _ignoreNormalize.Contains(cp) ? t.Ignored : t.Normal;
            if (s != null) edits.Add(new Edit(offs[i], offs[i + 1], s));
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

    /// <summary>
    /// 文字ごとの小文字化と NFKC の結果。変わらない文字は入っていない（null は置換しない）。
    /// 本家と同じ Rust の unicode-normalization と標準ライブラリから tools/gen_char_table で作った表で、
    /// .NET の正規化（ICU）を使わないので、InvariantGlobalization の環境でも同じ結果になる。
    /// </summary>
    private static readonly Dictionary<int, (string? Normal, string? Ignored)> CharTable = LoadCharTable();

    private static Dictionary<int, (string?, string?)> LoadCharTable()
    {
        string? Parse(string col) => col == "-" ? null
            : string.Concat(col.Split(',').Select(h => char.ConvertFromUtf32(Convert.ToInt32(h, 16))));
        var table = new Dictionary<int, (string?, string?)>();
        using var reader = new StreamReader(typeof(DefaultInputTextPlugin).Assembly.GetManifestResourceStream("SudachiSharp.chartable.txt")!);
        for (string? line; (line = reader.ReadLine()) != null;)
        {
            var cols = line.Split(' ');
            table[Convert.ToInt32(cols[0], 16)] = (Parse(cols[1]), Parse(cols[2]));
        }
        return table;
    }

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
