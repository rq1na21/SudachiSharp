using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using SudachiSharp.Dictionary;

namespace SudachiSharp.Analysis;

/// <summary>最小コスト経路上の1語。位置は現在のテキストの文字単位とバイト単位の両方で持つ。</summary>
internal sealed class PathNode
{
    public int Begin, End, BeginBytes, EndBytes, TotalCost;
    public WordId WordId;
    public int PosId;
    public int IndexFormLength;
    public string Headword = "", ReadingForm = "", NormalizedForm = "", DictionaryForm = "";
    public IReadOnlyList<WordId> AUnitSplit = Array.Empty<WordId>();
    public IReadOnlyList<WordId> BUnitSplit = Array.Empty<WordId>();
    public IReadOnlyList<int> SynonymGroupIds = Array.Empty<int>();
    public string UserData = "";

    public bool IsOov => WordId.IsOov;
    public int Length => End - Begin;

    /// <summary>未知語。見出し・読み・正規化形・辞書形はすべて現在のテキストの文字列。</summary>
    public static PathNode Oov(int posId, string surface) => new()
    {
        WordId = Node.Oov(posId),
        PosId = posId,
        IndexFormLength = Encoding.UTF8.GetByteCount(surface),
        Headword = surface, ReadingForm = surface, NormalizedForm = surface, DictionaryForm = surface,
    };

    public PathNode WithRange(int begin, int end, int beginBytes, int endBytes, int totalCost)
    {
        Begin = begin; End = end; BeginBytes = beginBytes; EndBytes = endBytes; TotalCost = totalCost;
        return this;
    }

    /// <summary>path[begin..end) を1語にまとめる（本家 concat_nodes）。</summary>
    public static void Concat(List<PathNode> path, int begin, int end, string? normalizedForm)
    {
        var nodes = path.GetRange(begin, end - begin);
        var first = nodes[0];
        var last = nodes[nodes.Count - 1];
        var merged = new PathNode
        {
            WordId = Node.Oov(first.PosId),
            PosId = first.PosId,
            IndexFormLength = nodes.Sum(n => n.IndexFormLength),
            Headword = string.Concat(nodes.Select(n => n.Headword)),
            ReadingForm = string.Concat(nodes.Select(n => n.ReadingForm)),
            DictionaryForm = string.Concat(nodes.Select(n => n.DictionaryForm)),
            NormalizedForm = normalizedForm ?? string.Concat(nodes.Select(n => n.NormalizedForm)),
        }.WithRange(first.Begin, last.End, first.BeginBytes, last.EndBytes, last.TotalCost);
        path[begin] = merged;
        path.RemoveRange(begin + 1, end - begin - 1);
    }
}

internal interface IPathRewritePlugin
{
    // resolve: ラティスの節点から語を作る関数
    void Rewrite(InputBuffer input, List<PathNode> path, Lattice lattice, Func<Node, PathNode> resolve);
}

/// <summary>
/// カタカナの未知語（または短いカタカナ語）が並んでいたら1語にまとめる（本家 JoinKatakanaOovPlugin）。
/// </summary>
internal sealed class JoinKatakanaOovPlugin : IPathRewritePlugin
{
    private readonly int _oovPosId;
    private readonly int _minLength;

    public JoinKatakanaOovPlugin(int oovPosId, int minLength)
    {
        _oovPosId = oovPosId; _minLength = minLength;
    }

    public void Rewrite(InputBuffer input, List<PathNode> path, Lattice lattice, Func<Node, PathNode> resolve)
    {
        bool IsKatakana(PathNode n) => (input.CatOfRange(n.Begin, n.End) & CategoryType.KATAKANA) != 0;

        for (int i = 0; i < path.Count; i++)
        {
            var node = path[i];
            if (!(node.IsOov || node.Length < _minLength) || !IsKatakana(node)) continue;

            int begin = i - 1;
            while (begin >= 0 && IsKatakana(path[begin])) begin--;
            begin++;
            int end = i + 1;
            while (end < path.Count && IsKatakana(path[end])) end++;
            while (begin != end && (input.CatAt(path[begin].Begin) & CategoryType.NOOOVBOW) != 0) begin++;

            if (end - begin > 1)
            {
                ConcatOov(path, begin, end, lattice, resolve);
                i = begin + 1;
            }
        }
    }

    // 本家 concat_oov_nodes: 同じ範囲の節点がラティスにあればそれを使い、無ければ未知語として作る
    private void ConcatOov(List<PathNode> path, int begin, int end, Lattice lattice, Func<Node, PathNode> resolve)
    {
        var first = path[begin];
        var last = path[end - 1];
        PathNode merged;
        if (lattice.MinimumNode(first.Begin, last.End) is { } m)
        {
            merged = resolve(m.Node).WithRange(first.Begin, last.End, first.BeginBytes, last.EndBytes, m.TotalCost);
        }
        else
        {
            var nodes = path.GetRange(begin, end - begin);
            merged = PathNode.Oov(_oovPosId, string.Concat(nodes.Select(n => n.Headword)));
            merged.IndexFormLength = nodes.Sum(n => n.IndexFormLength);
            merged.WithRange(first.Begin, last.End, first.BeginBytes, last.EndBytes, last.TotalCost);
        }
        path[begin] = merged;
        path.RemoveRange(begin + 1, end - begin - 1);
    }
}

/// <summary>数字の並び（漢数字、桁区切り、小数点を含む）を1語にまとめ、正規化形を算用数字にする（本家 JoinNumericPlugin）。</summary>
internal sealed class JoinNumericPlugin : IPathRewritePlugin
{
    private readonly int _numericPosId;

    public JoinNumericPlugin(int numericPosId) => _numericPosId = numericPosId;

    public void Rewrite(InputBuffer input, List<PathNode> path, Lattice lattice, Func<Node, PathNode> resolve)
    {
        int beginIdx = -1;
        bool commaAsDigit = true, periodAsDigit = true;
        var parser = new NumericParser();

        for (int i = 0; i < path.Count; i++)
        {
            var node = path[i];
            var ctypes = input.CatOfRange(node.Begin, node.End);
            var s = node.NormalizedForm;
            if ((ctypes & (CategoryType.NUMERIC | CategoryType.KANJINUMERIC)) != 0
                || (commaAsDigit && s == ",") || (periodAsDigit && s == "."))
            {
                if (beginIdx < 0) { parser.Clear(); beginIdx = i; }
                foreach (var c in s)
                {
                    if (parser.Append(c)) continue;
                    if (parser.Error == NumericParser.State.Comma) { commaAsDigit = false; i = beginIdx - 1; }
                    else if (parser.Error == NumericParser.State.Point) { periodAsDigit = false; i = beginIdx - 1; }
                    beginIdx = -1;
                    break;
                }
                continue;
            }

            char c1 = Encoding.UTF8.GetByteCount(s) == 1 ? s[0] : '\uffff';
            if (beginIdx >= 0)
            {
                if (parser.Done())
                {
                    Concat(path, beginIdx, i, parser);
                    i = beginIdx + 1;
                }
                else
                {
                    var ss = path[i - 1].NormalizedForm;
                    if ((parser.Error == NumericParser.State.Comma && ss == ",") || (parser.Error == NumericParser.State.Point && ss == "."))
                    {
                        Concat(path, beginIdx, i - 1, parser);
                        i = beginIdx + 2;
                    }
                }
            }
            beginIdx = -1;
            if (!commaAsDigit && c1 != ',') commaAsDigit = true;
            if (!periodAsDigit && c1 != '.') periodAsDigit = true;
        }

        if (beginIdx >= 0)
        {
            int len = path.Count;
            if (parser.Done()) Concat(path, beginIdx, len, parser);
            else
            {
                var ss = path[len - 1].NormalizedForm;
                if ((parser.Error == NumericParser.State.Comma && ss == ",") || (parser.Error == NumericParser.State.Point && ss == "."))
                    Concat(path, beginIdx, len - 1, parser);
            }
        }
    }

    private void Concat(List<PathNode> path, int begin, int end, NumericParser parser)
    {
        var first = path[begin];
        if (first.PosId != _numericPosId) return;
        // ponytail: 本家の enableNormalize=false（正規化せずにまとめるだけ）は未対応。既定は true
        var normalized = parser.GetNormalized();
        if (end - begin > 1 || normalized != first.NormalizedForm) PathNode.Concat(path, begin, end, normalized);
    }
}

/// <summary>算用数字・漢数字の並びを読み、算用数字の文字列にする（本家 NumericParser をそのまま移植）。</summary>
internal sealed class NumericParser
{
    public enum State { None, Point, Comma }

    private static readonly Dictionary<char, int> CharToNum = new()
    {
        ['〇'] = 0, ['一'] = 1, ['二'] = 2, ['三'] = 3, ['四'] = 4, ['五'] = 5, ['六'] = 6, ['七'] = 7, ['八'] = 8, ['九'] = 9,
        ['十'] = -1, ['百'] = -2, ['千'] = -3, ['万'] = -4, ['億'] = -8, ['兆'] = -12,
        ['0'] = 0, ['1'] = 1, ['2'] = 2, ['3'] = 3, ['4'] = 4, ['5'] = 5, ['6'] = 6, ['7'] = 7, ['8'] = 8, ['9'] = 9,
    };

    private int _digitLength;
    private bool _isFirstDigit = true, _hasComma, _hasHangingPoint;
    public State Error { get; private set; }
    private readonly StringNumber _total = new(), _subtotal = new(), _tmp = new();

    public void Clear()
    {
        _digitLength = 0; _isFirstDigit = true; _hasComma = false; _hasHangingPoint = false; Error = State.None;
        _total.Clear(); _subtotal.Clear(); _tmp.Clear();
    }

    public bool Append(char c)
    {
        if (c == '.')
        {
            _hasHangingPoint = true;
            if (_isFirstDigit) { Error = State.Point; return false; }
            if (_hasComma && !CheckComma()) { Error = State.Comma; return false; }
            if (!_tmp.SetPoint()) { Error = State.Point; return false; }
            _hasComma = false;
            return true;
        }
        if (c == ',')
        {
            if (!CheckComma()) { Error = State.Comma; return false; }
            _hasComma = true;
            _digitLength = 0;
            return true;
        }
        if (!CharToNum.TryGetValue(c, out int n)) return false;
        if (n is >= -3 and < 0) // 十・百・千
        {
            _tmp.ShiftScale(-n);
            if (!_subtotal.Add(_tmp)) return false;
            _tmp.Clear();
            _isFirstDigit = true; _digitLength = 0; _hasComma = false;
        }
        else if (n < -3) // 万・億・兆
        {
            if (!_subtotal.Add(_tmp) || _subtotal.IsZero) return false;
            _subtotal.ShiftScale(-n);
            if (!_total.Add(_subtotal)) return false;
            _subtotal.Clear(); _tmp.Clear();
            _isFirstDigit = true; _digitLength = 0; _hasComma = false;
        }
        else
        {
            _tmp.Append(n);
            _isFirstDigit = false; _digitLength++; _hasHangingPoint = false;
        }
        return true;
    }

    public bool Done()
    {
        bool ret = _subtotal.Add(_tmp) && _total.Add(_subtotal);
        if (_hasHangingPoint) { Error = State.Point; return false; }
        if (_hasComma && _digitLength != 3) { Error = State.Comma; return false; }
        return ret;
    }

    public string GetNormalized() => _total.GetNormalized();

    private bool CheckComma()
    {
        if (_isFirstDigit) return false;
        if (!_hasComma) return _digitLength <= 3 && !_tmp.IsZero && !_tmp.IsAllZero;
        return _digitLength == 3;
    }

    private sealed class StringNumber
    {
        private readonly StringBuilder _significand = new();
        private int _scale;
        private int _point = -1;
        public bool IsAllZero { get; private set; } = true;
        public bool IsZero => _significand.Length == 0;

        public void Clear() { _significand.Clear(); _scale = 0; _point = -1; IsAllZero = true; }

        public void Append(int i)
        {
            if (i != 0) IsAllZero = false;
            _significand.Append(i);
        }

        public void ShiftScale(int i)
        {
            if (IsZero) _significand.Append('1');
            _scale += i;
        }

        public bool Add(StringNumber number)
        {
            if (number.IsZero) return true;
            if (IsZero)
            {
                _significand.Append(number._significand);
                _scale = number._scale;
                _point = number._point;
                return true;
            }
            NormalizeScale();
            int length = number.IntLength();
            if (_scale < length) return false;
            _significand.Append('0', _scale - length);
            if (number._point >= 0) _point = _significand.Length + number._point;
            _significand.Append(number._significand);
            _scale = number._scale;
            return true;
        }

        public bool SetPoint()
        {
            if (_scale != 0 || _point >= 0) return false;
            _point = _significand.Length;
            return true;
        }

        private int IntLength()
        {
            NormalizeScale();
            return _point >= 0 ? _point : _significand.Length + _scale;
        }

        public string GetNormalized()
        {
            if (IsZero) return "0";
            NormalizeScale();
            if (_scale > 0) _significand.Append('0', _scale);
            else if (_point >= 0)
            {
                _significand.Insert(_point, '.');
                if (_point == 0) _significand.Insert(0, '0');
                int n = _significand.Length;
                while (n > 0 && _significand[n - 1] == '0') n--;
                _significand.Length = n;
                if (n > 0 && _significand[n - 1] == '.') _significand.Length = n - 1;
            }
            return _significand.ToString();
        }

        private void NormalizeScale()
        {
            if (_point < 0) return;
            int nScale = _significand.Length - _point;
            if (nScale > _scale) { _point += _scale; _scale = 0; }
            else { _scale -= nScale; _point = -1; }
        }
    }
}
