using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SudachiSharp.Analysis;
using SudachiSharp.Dictionary;

namespace SudachiSharp;

/// <summary>分割の単位。A が最も短く、C が最も長い（固有表現に近い）。</summary>
public enum SplitMode { A, B, C }

/// <summary>形態素1つ。</summary>
public sealed class Morpheme
{
    internal Morpheme(PathNode node, InputBuffer input, Grammar grammar)
    {
        Surface = input.OriginalSlice(node.BeginBytes, node.EndBytes);
        Begin = input.ToOriginalUtf16Index(node.BeginBytes);
        End = input.ToOriginalUtf16Index(node.EndBytes);
        PartOfSpeechId = node.PosId;
        PartOfSpeech = grammar.PosList[node.PosId];
        DictionaryForm = node.DictionaryForm;
        NormalizedForm = node.NormalizedForm;
        ReadingForm = node.ReadingForm;
        WordId = node.WordId;
        SynonymGroupIds = node.SynonymGroupIds;
        UserData = node.UserData;
    }

    /// <summary>元のテキストでの表記。</summary>
    public string Surface { get; }
    /// <summary>元の文字列での開始位置（UTF-16 の位置。<c>text.Substring(Begin, End - Begin)</c> が <see cref="Surface"/>）。</summary>
    public int Begin { get; }
    /// <summary>元の文字列での終了位置（UTF-16 の位置）。</summary>
    public int End { get; }
    public int PartOfSpeechId { get; }
    /// <summary>品詞（6階層）。</summary>
    public IReadOnlyList<string> PartOfSpeech { get; }
    public string DictionaryForm { get; }
    public string NormalizedForm { get; }
    public string ReadingForm { get; }
    public WordId WordId { get; }
    /// <summary>辞書に無い語（未知語）か。数字をまとめた語なども含む（本家と同じ）。</summary>
    public bool IsOov => WordId.IsOov;
    public IReadOnlyList<int> SynonymGroupIds { get; }
    /// <summary>ユーザー辞書で語に付けた任意の文字列（USER_DATA 列）。無ければ空。</summary>
    public string UserData { get; }

    public override string ToString() => Surface;
}

/// <summary>
/// 辞書と解析器。設定は本家の既定（sudachi.json）と同じ。
/// 1つのインスタンスを複数スレッドから同時に使ってよい。
/// </summary>
public sealed class SudachiDictionary
{
    private readonly BinaryDictionary _dic;
    private readonly CharacterCategory _categories;
    private readonly IInputTextPlugin[] _inputPlugins;
    private readonly IOovProvider[] _oovProviders;
    private readonly IPathRewritePlugin[] _pathPlugins;

    // 辞書ID の順（0=システム辞書, 1〜=ユーザー辞書）。語を引くときは後に足した辞書から引く（本家と同じ）
    private readonly List<Lexicon> _lexicons = new();
    private readonly List<int> _posOffsets = new(); // ユーザー辞書独自の品詞が、全体の品詞表のどこから始まるか
    private readonly int _numSystemPos;

    /// <summary>ユーザー辞書の上限（辞書IDは4ビットで、15は未知語に使う）。</summary>
    public const int MaxUserDictionaries = 14;
    private const int UserDictCostPerMorpheme = -20;

    // 解析の作業領域はスレッドごとに1つ持って使い回す（1回の解析の中でしか使わない）
    [ThreadStatic] private static Lattice? t_lattice;
    [ThreadStatic] private static List<LexiconEntry>? t_entries;
    [ThreadStatic] private static List<Node>? t_oovNodes;

    internal BinaryDictionary Binary => _dic;
    /// <summary>品詞表と連接コスト表。品詞表にはユーザー辞書独自の品詞も含む。</summary>
    internal Grammar Grammar => _dic.Grammar;
    /// <summary>システム辞書の語彙。</summary>
    internal Lexicon Lexicon => _dic.Lexicon;

    private SudachiDictionary(BinaryDictionary dic, IReadOnlyList<ReadOnlyMemory<byte>> userDicts)
    {
        _dic = dic;
        var g = dic.Grammar;
        _lexicons.Add(dic.Lexicon);
        _posOffsets.Add(0);
        _numSystemPos = g.PosList.Count;
        _categories = CharacterCategory.Parse(Resource("char.def"));
        _inputPlugins = new IInputTextPlugin[]
        {
            new DefaultInputTextPlugin(Resource("rewrite.def")),
            new ProlongedSoundMarkPlugin(),
            new IgnoreYomiganaPlugin(_categories),
        };
        _oovProviders = new IOovProvider[]
        {
            new MeCabOovProvider(Resource("char.def"), Resource("unk.def"), g),
            new SimpleOovProvider(g.PosId(new[] { "補助記号", "一般", "*", "*", "*", "*" }), 5968, 5968, 3857),
        };
        _pathPlugins = new IPathRewritePlugin[]
        {
            new JoinNumericPlugin(g.PosId(new[] { "名詞", "数詞", "*", "*", "*", "*" })),
            new JoinKatakanaOovPlugin(g.PosId(new[] { "名詞", "普通名詞", "一般", "*", "*", "*" }), 3),
        };

        if (userDicts.Count > MaxUserDictionaries)
            throw new ArgumentException($"ユーザー辞書は {MaxUserDictionaries} 個までです");
        foreach (var bytes in userDicts) AddUserDictionary(bytes);
    }

    /// <summary>システム辞書とユーザー辞書（どちらもV1形式）をファイルから読み込む。</summary>
    /// <param name="systemDictPath">システム辞書のパス。</param>
    /// <param name="userDictPaths">ユーザー辞書のパス。後に指定した辞書ほど優先する。</param>
    public static SudachiDictionary Load(string systemDictPath, params string[] userDictPaths) =>
        new(BinaryDictionary.LoadSystem(systemDictPath), userDictPaths.Select(p => (ReadOnlyMemory<byte>)File.ReadAllBytes(p)).ToList());

    /// <summary>システム辞書とユーザー辞書（どちらもV1形式）をバイト列から読み込む。</summary>
    public static SudachiDictionary Load(ReadOnlyMemory<byte> systemDict, params ReadOnlyMemory<byte>[] userDicts) =>
        new(BinaryDictionary.LoadSystem(systemDict), userDicts);

    /// <summary>
    /// ユーザー辞書を足す（本家 merge_user_dictionary）。コストが未設定の語は、
    /// それまでに読み込んだ辞書で見出しを解析したコストから決める。
    /// </summary>
    private void AddUserDictionary(ReadOnlyMemory<byte> bytes)
    {
        var user = BinaryDictionary.LoadUser(bytes, (byte)_lexicons.Count);
        if (user.Description.Reference != _dic.Description.Signature)
            throw new InvalidDictionaryException(
                $"ユーザー辞書 {_lexicons.Count} は別のシステム辞書向けに作られています（作成時: {user.Description.Reference}、現在: {_dic.Description.Signature}）。" +
                "今のシステム辞書でユーザー辞書を作り直してください");

        var lex = user.Lexicon;
        foreach (var id in lex.EntryIds())
        {
            if (lex.GetWordParam(id).Cost != short.MinValue) continue;
            var (path, _) = Analyze(lex.GetHeadword(id), SplitMode.C);
            int internalCost = path.Count == 0 ? 0 : path[path.Count - 1].TotalCost - path[0].TotalCost;
            int cost = internalCost + UserDictCostPerMorpheme * path.Count;
            lex.SetCost(id, (short)Math.Max(short.MinValue, Math.Min(short.MaxValue, cost)));
        }

        _lexicons.Add(lex);
        _posOffsets.Add(Grammar.PosList.Count);
        Grammar.AppendPos(user.Grammar.PosList);
    }

    private static TextReader Resource(string name) =>
        new StreamReader(typeof(SudachiDictionary).Assembly.GetManifestResourceStream("SudachiSharp." + name)
                         ?? throw new InvalidOperationException($"リソース {name} がありません"));

    /// <summary>テキストを形態素に分ける。</summary>
    public IReadOnlyList<Morpheme> Tokenize(string text, SplitMode mode = SplitMode.C)
    {
        if (text is null) throw new ArgumentNullException(nameof(text));
        var (path, input) = Analyze(text, mode);
        var result = new Morpheme[path.Count];
        for (int i = 0; i < path.Count; i++) result[i] = new Morpheme(path[i], input, Grammar);
        return result;
    }

    private (List<PathNode> Path, InputBuffer Input) Analyze(string text, SplitMode mode)
    {
        var input = new InputBuffer(text);
        foreach (var p in _inputPlugins) p.Rewrite(input);
        input.Build(_categories);
        if (input.CharCount == 0) return (new List<PathNode>(), input);

        var lattice = t_lattice ??= new Lattice();
        BuildLattice(input, lattice);

        var path = new List<PathNode>();
        foreach (var (node, totalCost) in lattice.BestPath())
            path.Add(Resolve(node, input).WithRange(node.Begin, node.End, input.C2B[node.Begin], input.C2B[node.End], totalCost));

        foreach (var p in _pathPlugins) p.Rewrite(input, path, lattice, n => Resolve(n, input));

        if (mode != SplitMode.C) path = Split(path, mode, input);
        return (path, input);
    }

    private void BuildLattice(InputBuffer input, Lattice lattice)
    {
        int n = input.CharCount;
        var bytes = input.Bytes;
        lattice.Reset(n, Grammar);
        var entries = t_entries ??= new List<LexiconEntry>();
        var oovNodes = t_oovNodes ??= new List<Node>();
        for (int c = 0; c < n; c++)
        {
            if (!lattice.HasPreviousNode(c)) continue;
            var created = default(CreatedWords);

            entries.Clear();
            for (int d = _lexicons.Count - 1; d >= 0; d--) _lexicons[d].Lookup(bytes, input.C2B[c], entries);
            foreach (var e in entries)
            {
                if (e.End < bytes.Length && !input.CanBow(e.End)) continue;
                var p = _lexicons[e.WordId.DictId].GetWordParam(e.WordId.EntryId);
                int endC = input.ByteToChar(e.End);
                lattice.Insert(new Node(c, endC, (ushort)p.LeftId, (ushort)p.RightId, p.Cost, e.WordId));
                created = created.Add(endC - c);
            }

            // 未知語: 先頭になれる文字なら全部の作り方を試し、何も無ければ最後の作り方で必ず1つ作る
            if (input.CanOovBow(c))
                foreach (var provider in _oovProviders) created = AddOovs(provider, input, c, created, lattice, oovNodes);
            if (created.IsEmpty) created = AddOovs(_oovProviders[_oovProviders.Length - 1], input, c, created, lattice, oovNodes);
            if (created.IsEmpty) throw new InvalidOperationException("未知語を作れませんでした");
        }
        lattice.ConnectEos();
    }

    private static CreatedWords AddOovs(IOovProvider provider, InputBuffer input, int c, CreatedWords created, Lattice lattice, List<Node> buffer)
    {
        buffer.Clear();
        provider.Provide(input, c, created, buffer);
        foreach (var node in buffer)
        {
            created = created.Add(node.End - node.Begin);
            lattice.Insert(node);
        }
        return created;
    }

    /// <summary>ラティスの節点を、文字列などを解決した語にする。</summary>
    private PathNode Resolve(Node node, InputBuffer input) =>
        node.WordId.IsOov
            ? PathNode.Oov((int)node.WordId.EntryId, input.CurrentSlice(node.Begin, node.End))
            : FromDictionary(node.WordId);

    private PathNode FromDictionary(WordId id)
    {
        var info = _lexicons[id.DictId].GetWordInfo(id.EntryId);
        // ユーザー辞書独自の品詞は、辞書の中ではシステム辞書の品詞の続きの番号になっている
        int pos = info.PosId;
        if (id.DictId != 0 && pos >= _numSystemPos) pos = _posOffsets[id.DictId] + pos - _numSystemPos;
        return new PathNode
        {
            WordId = id,
            PosId = pos,
            IndexFormLength = info.IndexFormLength,
            Headword = info.Headword,
            ReadingForm = info.ReadingForm,
            NormalizedForm = Headword(info.NormalizedFormId),
            DictionaryForm = Headword(info.DictionaryFormId),
            AUnitSplit = info.AUnitSplit,
            BUnitSplit = info.BUnitSplit,
            SynonymGroupIds = info.SynonymGroupIds,
            UserData = info.UserData,
        };
    }

    private string Headword(WordId id) => _lexicons[id.DictId].GetHeadword(id.EntryId);

    /// <summary>A/B 単位に分ける。分割後の各語の長さは、辞書にある見出しのバイト数から求める。</summary>
    private List<PathNode> Split(List<PathNode> path, SplitMode mode, InputBuffer input)
    {
        var result = new List<PathNode>(path.Count * 3 / 2);
        foreach (var node in path)
        {
            var splits = mode == SplitMode.A ? node.AUnitSplit : node.BUnitSplit;
            if (splits.Count <= 1) { result.Add(node); continue; }
            int begin = node.Begin, beginBytes = node.BeginBytes;
            for (int i = 0; i < splits.Count; i++)
            {
                var part = FromDictionary(splits[i]);
                int endBytes = i + 1 == splits.Count ? node.EndBytes : beginBytes + part.IndexFormLength;
                int end = i + 1 == splits.Count ? node.End : input.ByteToChar(endBytes);
                result.Add(part.WithRange(begin, end, beginBytes, endBytes, int.MaxValue));
                begin = end;
                beginBytes = endBytes;
            }
        }
        return result;
    }
}
