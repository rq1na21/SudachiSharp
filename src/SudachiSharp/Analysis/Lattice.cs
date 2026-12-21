using System;
using System.Collections.Generic;
using SudachiSharp.Dictionary;

namespace SudachiSharp.Analysis;

/// <summary>ラティスの節点。位置は現在のテキストの文字単位。</summary>
internal readonly record struct Node(int Begin, int End, ushort LeftId, ushort RightId, short Cost, WordId WordId)
{
    public static WordId Oov(int posId) => new(0xf, (uint)posId);
    public static readonly WordId Eos = new(0xffff_fff1);
}

/// <summary>
/// ある位置から始まる語として、どの長さのものを作ったかの記録（ビット i が長さ i+1）。
/// 未知語を作るかどうかの判定に使う。
/// </summary>
internal readonly record struct CreatedWords(ulong Bits)
{
    public bool IsEmpty => Bits == 0;
    public CreatedWords Add(int length) => new(Bits | (1UL << Math.Min(Math.Max(length - 1, 0), 63)));
}

/// <summary>ラティス（単語の候補を並べたグラフ）と、最小コスト経路の探索（ビタビ）。</summary>
internal sealed class Lattice
{
    private struct VNode
    {
        public int TotalCost;
        public ushort RightId;
    }

    private Grammar _grammar = null!;
    // 位置ごとのリストは呼び出しをまたいで使い回す（本家と同じ。毎回作るとメモリの確保が大きい）
    private readonly List<List<VNode>> _ends = new();
    private readonly List<List<Node>> _endsFull = new();
    private readonly List<List<(int End, int Index)>> _prev = new();
    private (int End, int Index) _eos;
    private int _size;

    public void Reset(int length, Grammar grammar)
    {
        _grammar = grammar;
        _size = length + 1;
        for (int i = 0; i < _size; i++)
        {
            if (i < _ends.Count)
            {
                _ends[i].Clear();
                _endsFull[i].Clear();
                _prev[i].Clear();
            }
            else
            {
                _ends.Add(new List<VNode>());
                _endsFull.Add(new List<Node>());
                _prev.Add(new List<(int, int)>());
            }
        }
        _ends[0].Add(new VNode { TotalCost = 0, RightId = 0 }); // BOS
    }

    public bool HasPreviousNode(int i) => i < _size && _ends[i].Count > 0;

    public void Insert(Node node)
    {
        var (prev, cost) = Connect(node);
        _ends[node.End].Add(new VNode { TotalCost = cost, RightId = node.RightId });
        _prev[node.End].Add(prev);
        _endsFull[node.End].Add(node);
    }

    private ((int, int) Prev, int Cost) Connect(Node r)
    {
        int min = int.MaxValue;
        (int, int) prev = (-1, -1);
        var ends = _ends[r.Begin];
        // 右の語の左連接IDが同じ行を、左の語の右連接IDで引く
        var row = _grammar.Matrix.Slice(r.LeftId * _grammar.NumLeft, _grammar.NumLeft);
        for (int i = 0; i < ends.Count; i++)
        {
            var l = ends[i];
            if (l.TotalCost == int.MaxValue) continue; // 文頭とつながっていない
            int cost = l.TotalCost + row[l.RightId] + r.Cost;
            if (cost < min) { min = cost; prev = (r.Begin, i); }
        }
        return (prev, min);
    }

    public void ConnectEos()
    {
        var (prev, cost) = Connect(new Node(_size - 1, _size - 1, 0, 0, 0, Node.Eos));
        if (cost == int.MaxValue) throw new InvalidOperationException("文頭から文末までつながる経路がありません");
        _eos = prev;
    }

    /// <summary>最小コスト経路（文頭側から順）。各要素は節点と、そこまでの累積コスト。</summary>
    public List<(Node Node, int TotalCost)> BestPath()
    {
        var result = new List<(Node, int)>();
        for (var idx = _eos; ; idx = _prev[idx.End][idx.Index])
        {
            result.Add((_endsFull[idx.End][idx.Index], _ends[idx.End][idx.Index].TotalCost));
            if (_prev[idx.End][idx.Index].End == 0) break;
        }
        result.Reverse();
        return result;
    }

    /// <summary>指定の範囲にちょうど収まる節点のうち、語のコストが最小のもの。</summary>
    public (Node Node, int TotalCost)? MinimumNode(int begin, int end)
    {
        if (end >= _size) return null;
        var list = _endsFull[end];
        int best = -1;
        for (int i = 0; i < list.Count; i++)
            if (list[i].Begin == begin && (best < 0 || list[i].Cost < list[best].Cost)) best = i;
        return best < 0 ? null : (list[best], _ends[end][best].TotalCost);
    }
}

internal interface IOovProvider
{
    /// <summary><paramref name="offset"/> から始まる未知語の候補を <paramref name="result"/> に足し、足した数を返す。</summary>
    int Provide(InputBuffer input, int offset, CreatedWords created, List<Node> result);
}

/// <summary>文字種ごとの規則（char.def, unk.def）で未知語を作る（本家 MeCabOovPlugin）。</summary>
internal sealed class MeCabOovProvider : IOovProvider
{
    private sealed record CategoryInfo(bool Invoke, bool Group, int Length);
    private sealed record Oov(ushort LeftId, ushort RightId, short Cost, int PosId);

    private readonly Dictionary<CategoryType, CategoryInfo> _categories = new();
    private readonly Dictionary<CategoryType, List<Oov>> _oovs = new();

    public MeCabOovProvider(System.IO.TextReader charDef, System.IO.TextReader unkDef, Grammar grammar)
    {
        for (string? line; (line = charDef.ReadLine()) != null;)
        {
            line = line.Trim();
            if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal) || line.StartsWith("0x", StringComparison.Ordinal)) continue;
            var cols = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (cols.Length < 4) throw new InvalidDictionaryException($"char.def の形式が不正です: {line}");
            var type = CharacterCategory.ParseType(cols[0]);
            if (_categories.ContainsKey(type)) throw new InvalidDictionaryException($"char.def で {cols[0]} が重複しています");
            _categories[type] = new CategoryInfo(cols[1] == "1", cols[2] == "1", int.Parse(cols[3]));
        }
        for (string? line; (line = unkDef.ReadLine()) != null;)
        {
            line = line.Trim();
            if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal)) continue;
            var cols = line.Split(',');
            if (cols.Length < 10) throw new InvalidDictionaryException($"unk.def の形式が不正です: {line}");
            var type = CharacterCategory.ParseType(cols[0]);
            if (!_categories.ContainsKey(type)) throw new InvalidDictionaryException($"unk.def の {cols[0]} が char.def にありません");
            var oov = new Oov(ushort.Parse(cols[1]), ushort.Parse(cols[2]), short.Parse(cols[3]), grammar.PosId(cols, 4));
            if (!_oovs.TryGetValue(type, out var list)) _oovs[type] = list = new List<Oov>();
            list.Add(oov);
        }
    }

    public int Provide(InputBuffer input, int offset, CreatedWords created, List<Node> result)
    {
        int charLen = input.CatContinuousLength(offset);
        if (charLen == 0) return 0;
        int count = 0;
        var cats = input.CatAt(offset);
        for (int bit = 0; bit < 31; bit++) // 文字種をビット順に見る（本家と同じ順序）
        {
            var type = (CategoryType)(1u << bit);
            if ((cats & type) == 0 || !_categories.TryGetValue(type, out var info)) continue;
            if (!info.Invoke && !created.IsEmpty) continue;
            if (!_oovs.TryGetValue(type, out var oovs)) continue;
            int maxLen = charLen;
            if (info.Group)
            {
                foreach (var o in oovs) { result.Add(Make(o, offset, offset + charLen)); count++; }
                maxLen--;
            }
            for (int i = 1; i <= info.Length; i++)
            {
                int len = input.CharDistance(offset, i);
                if (len > maxLen) break;
                foreach (var o in oovs) { result.Add(Make(o, offset, offset + len)); count++; }
            }
        }
        return count;
    }

    private static Node Make(Oov o, int begin, int end) => new(begin, end, o.LeftId, o.RightId, o.Cost, Node.Oov(o.PosId));
}

/// <summary>他に候補が無いとき、次に語を始められる位置までを1つの未知語にする（本家 SimpleOovPlugin）。</summary>
internal sealed class SimpleOovProvider : IOovProvider
{
    private readonly ushort _leftId, _rightId;
    private readonly short _cost;
    private readonly int _posId;

    public SimpleOovProvider(int posId, ushort leftId, ushort rightId, short cost)
    {
        _posId = posId; _leftId = leftId; _rightId = rightId; _cost = cost;
    }

    public int Provide(InputBuffer input, int offset, CreatedWords created, List<Node> result)
    {
        if (!created.IsEmpty) return 0;
        result.Add(new Node(offset, offset + input.WordCandidateLength(offset), _leftId, _rightId, _cost, Node.Oov(_posId)));
        return 1;
    }
}
