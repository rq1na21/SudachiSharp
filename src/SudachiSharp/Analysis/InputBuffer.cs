using System;
using System.Collections.Generic;
using System.Text;

namespace SudachiSharp.Analysis;

/// <summary>置換1件。範囲は現在のテキストのUTF-8バイト位置。</summary>
internal readonly record struct Edit(int Start, int End, string With);

/// <summary>
/// 解析対象のテキスト。正規化で書き換えた「現在のテキスト」と、元のテキストとの位置の対応を持つ。
/// 本家と同じく位置はUTF-8のバイト単位で扱う（辞書のトライや語の長さがUTF-8前提のため）。
/// </summary>
internal sealed class InputBuffer
{
    /// <summary>本家と同じ入力長の上限（UTF-8バイト）。</summary>
    public const int MaxLength = ushort.MaxValue / 4 * 3;
    private const int ReallyMaxLength = ushort.MaxValue;

    public string Original { get; }
    private readonly byte[] _orig;
    private int[]? _origByteToUtf16;

    private byte[] _mod;
    private int[] _m2o; // 現在のテキストのバイト位置 → 元のテキストのバイト位置（長さ +1）

    // Build() 後に使う
    public int[] Chars { get; private set; } = Array.Empty<int>();   // コードポイント
    public int[] C2B { get; private set; } = Array.Empty<int>();     // 文字位置 → バイト位置（長さ +1）
    private int[] _b2c = Array.Empty<int>();
    private bool[] _bow = Array.Empty<bool>();
    private CategoryType[] _cat = Array.Empty<CategoryType>();
    private int[] _catContinuity = Array.Empty<int>();

    public InputBuffer(string text)
    {
        Original = text;
        _orig = Encoding.UTF8.GetBytes(text);
        if (_orig.Length > MaxLength)
            throw new ArgumentException($"入力が長すぎます（{_orig.Length} バイト、上限 {MaxLength} バイト）。文に分けてから解析してください");
        _mod = _orig;
        _m2o = new int[_orig.Length + 1];
        for (int i = 0; i < _m2o.Length; i++) _m2o[i] = i;
    }

    public byte[] Bytes => _mod;

    private (int[] Cps, int[] Offsets)? _decoded; // 書き換えがあるまで使い回す

    /// <summary>現在のテキストのコードポイントと、各文字の開始バイト位置（末尾に全体の長さを足したもの）。</summary>
    public (int[] Cps, int[] Offsets) Decode()
    {
        if (_decoded is { } d) return d;
        var b = _mod;
        int n = 0;
        foreach (var x in b) if ((x & 0xc0) != 0x80) n++; // 先頭バイトの数 = 文字数
        var cps = new int[n];
        var offs = new int[n + 1];
        for (int i = 0, c = 0; i < b.Length; c++)
        {
            offs[c] = i;
            int x = b[i];
            int len = x < 0x80 ? 1 : x < 0xe0 ? 2 : x < 0xf0 ? 3 : 4;
            int cp = len switch { 1 => x, 2 => x & 0x1f, 3 => x & 0x0f, _ => x & 0x07 };
            for (int k = 1; k < len; k++) cp = (cp << 6) | (b[i + k] & 0x3f);
            cps[c] = cp;
            i += len;
        }
        offs[n] = b.Length;
        _decoded = (cps, offs);
        return (cps, offs);
    }

    /// <summary>置換をまとめて反映する。置換は位置順に並び、重ならないこと。</summary>
    public void Apply(List<Edit> edits)
    {
        if (edits.Count == 0) return;
        var target = new List<byte>(_mod.Length);
        var mapping = new List<int>(_mod.Length + 1);
        int start = 0;
        foreach (var e in edits)
        {
            for (int i = start; i < e.Start; i++) { target.Add(_mod[i]); mapping.Add(_m2o[i]); }
            start = e.End;
            if (e.With.Length == 0) continue;
            var with = Encoding.UTF8.GetBytes(e.With);
            target.AddRange(with);
            // 置換後の先頭バイトが置換前の範囲全体に対応する
            mapping.Add(_m2o[e.Start]);
            for (int i = 1; i < with.Length; i++) mapping.Add(_m2o[e.End]);
        }
        for (int i = start; i < _mod.Length; i++) { target.Add(_mod[i]); mapping.Add(_m2o[i]); }
        mapping.Add(_m2o[_mod.Length]);
        if (mapping.Count > 0) mapping[0] = 0;
        if (target.Count > ReallyMaxLength) throw new ArgumentException("正規化後の入力が長すぎます");
        _mod = target.ToArray();
        _m2o = mapping.ToArray();
        _decoded = null;
    }

    public void Build(CharacterCategory categories)
    {
        var (cps, offs) = Decode();
        int n = cps.Length;
        Chars = cps;
        C2B = offs;
        _cat = new CategoryType[n];
        _bow = new bool[_mod.Length];
        _b2c = new int[_mod.Length + 1];

        // ラテン文字・ギリシャ文字・キリル文字は、同じ文字種が続く途中から語を始めない
        const CategoryType nonStarting = CategoryType.ALPHA | CategoryType.GREEK | CategoryType.CYRILLIC;
        var prev = CategoryType.None;
        for (int c = 0; c < n; c++)
        {
            var cat = categories.Get(cps[c]);
            _cat[c] = cat;
            for (int b = offs[c]; b < offs[c + 1]; b++) _b2c[b] = c;
            _bow[offs[c]] = (cat & nonStarting) == 0 || (cat & prev) == 0;
            prev = cat;
        }
        _b2c[_mod.Length] = n;

        // 各文字から、共通の文字種が続く文字数
        _catContinuity = new int[n];
        int length = 1;
        for (int s = 0; s < n; s++)
        {
            if (length > 1) { _catContinuity[s] = --length; continue; }
            var common = _cat[s];
            length = 1;
            while (s + length < n)
            {
                common &= _cat[s + length];
                if (common == CategoryType.None) break;
                length++;
            }
            _catContinuity[s] = length;
        }
    }

    public int CharCount => Chars.Length;
    public bool CanBow(int byteOffset) => _bow[byteOffset];
    public int ByteToChar(int byteOffset) => _b2c[byteOffset];
    public CategoryType CatAt(int charOffset) => _cat[charOffset];
    public int CatContinuousLength(int charOffset) => _catContinuity[charOffset];
    public int CharDistance(int charOffset, int count) => Math.Min(charOffset + count, Chars.Length) - charOffset;

    /// <summary>範囲内の全文字に共通する文字種。</summary>
    public CategoryType CatOfRange(int begin, int end)
    {
        if (begin >= end) return CategoryType.None;
        var c = (CategoryType)uint.MaxValue;
        for (int i = begin; i < end; i++) c &= _cat[i];
        return c;
    }

    public bool CanOovBow(int charOffset) =>
        (_cat[charOffset] & CategoryType.NOOOVBOW) == 0
        && (charOffset == 0 || (_cat[charOffset - 1] & CategoryType.NOOOVEOW) == 0);

    /// <summary>次に語を始められる位置までの文字数。</summary>
    public int WordCandidateLength(int charOffset)
    {
        for (int i = charOffset + 1; i < Chars.Length; i++)
            if (CanBow(C2B[i])) return i - charOffset;
        return Chars.Length - charOffset;
    }

    /// <summary>現在のテキストの文字範囲を文字列にする。</summary>
    public string CurrentSlice(int beginChar, int endChar) =>
        Encoding.UTF8.GetString(_mod, C2B[beginChar], C2B[endChar] - C2B[beginChar]);

    /// <summary>現在のテキストのバイト範囲に対応する、元のテキストの部分文字列。</summary>
    public string OriginalSlice(int beginByte, int endByte)
    {
        int b = _m2o[beginByte], e = _m2o[endByte];
        return Encoding.UTF8.GetString(_orig, b, e - b);
    }

    /// <summary>現在のテキストのバイト位置を、元の文字列（UTF-16）での位置に変換する。</summary>
    public int ToOriginalUtf16Index(int byteOffset)
    {
        if (_origByteToUtf16 == null)
        {
            var map = new int[_orig.Length + 1];
            int u = 0;
            for (int i = 0; i < _orig.Length;)
            {
                int x = _orig[i];
                int len = x < 0x80 ? 1 : x < 0xe0 ? 2 : x < 0xf0 ? 3 : 4;
                for (int k = 0; k < len; k++) map[i + k] = u;
                u += len == 4 ? 2 : 1;
                i += len;
            }
            map[_orig.Length] = u;
            _origByteToUtf16 = map;
        }
        return _origByteToUtf16[_m2o[byteOffset]];
    }
}
