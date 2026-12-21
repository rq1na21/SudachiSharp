using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;

namespace SudachiSharp.Dictionary;

/// <summary>品詞表と連接コスト表。</summary>
internal sealed class Grammar
{
    /// <summary>品詞は6階層（例: 名詞,固有名詞,一般,*,*,*）。</summary>
    public const int PosDepth = 6;

    private readonly ReadOnlyMemory<byte> _matrix; // i16 の2次元配列（right * NumLeft + left）

    private readonly List<IReadOnlyList<string>> _posList;
    /// <summary>品詞の一覧。ユーザー辞書を読み込むと、その辞書独自の品詞が後ろに加わる。</summary>
    public IReadOnlyList<IReadOnlyList<string>> PosList => _posList;
    public int NumLeft { get; }
    public int NumRight { get; }

    internal Grammar(ReadOnlyMemory<byte> posBlock, ReadOnlyMemory<byte>? matrixBlock)
    {
        var b = posBlock.Span;
        int count = Bytes.I16(b, 0);
        int pos = 2;
        var list = new IReadOnlyList<string>[count];
        for (int i = 0; i < count; i++)
        {
            var parts = new string[PosDepth];
            for (int j = 0; j < PosDepth; j++) parts[j] = Bytes.Utf16StringWithLength(b, ref pos);
            list[i] = parts;
        }
        _posList = new List<IReadOnlyList<string>>(list);

        // 連接コスト表はシステム辞書だけが持つ
        if (matrixBlock is { } m)
        {
            NumLeft = Bytes.I16(m.Span, 0);
            NumRight = Bytes.I16(m.Span, 2);
            int size = NumLeft * NumRight * 2;
            if (m.Length < 4 + size) throw new InvalidDictionaryException("連接コスト表が途中で切れています");
            _matrix = m.Slice(4, size);
        }
    }

    public bool HasConnectionMatrix => NumLeft > 0;

    internal void AppendPos(IEnumerable<IReadOnlyList<string>> pos) => _posList.AddRange(pos);

    /// <summary>品詞（6階層）の ID を返す。<paramref name="parts"/> の <paramref name="start"/> から6つを使う。</summary>
    public int PosId(IReadOnlyList<string> parts, int start = 0)
    {
        for (int i = 0; i < PosList.Count; i++)
        {
            int j = 0;
            while (j < PosDepth && PosList[i][j] == parts[start + j]) j++;
            if (j == PosDepth) return i;
        }
        var pos = string.Join(",", Enumerable.Range(start, PosDepth).Select(k => parts[k]));
        throw new InvalidDictionaryException($"辞書に品詞 {pos} がありません");
    }

    /// <summary>連接コスト表（right * NumLeft + left の順）。速さが要る所で使う。</summary>
    internal ReadOnlySpan<short> Matrix => MemoryMarshal.Cast<byte, short>(_matrix.Span);

    /// <summary>左の語の右連接ID と 右の語の左連接ID から連接コストを引く。</summary>
    public short ConnectionCost(int left, int right) =>
        MemoryMarshal.Cast<byte, short>(_matrix.Span)[right * NumLeft + left];
}
