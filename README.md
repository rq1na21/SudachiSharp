# SudachiSharp

日本語形態素解析器 [Sudachi](https://github.com/WorksApplications/sudachi.rs) の、**非公式**な C# 移植です。
ネイティブライブラリに依存しないため、Unity・Blazor WebAssembly・Native AOT でも動かせることを目指しています。

> An unofficial, pure C# port of the Sudachi Japanese morphological analyzer. Not affiliated with Works Applications.

## 状況

開発初期（0.1.0-alpha）です。

- [x] V1形式の辞書の読み込み（説明部、品詞表、連接コスト表、トライ、語の情報）
- [ ] 形態素解析（ラティス構築、最小コスト経路探索）
- [ ] 分割モード A / B / C
- [ ] 入力テキストの正規化、未知語処理、プラグイン
- [ ] ユーザー辞書

## 辞書

辞書は同梱していません。[SudachiDict](https://github.com/WorksApplications/SudachiDict) の **V1形式** を使ってください。
旧形式（V0）の辞書は読めません。

```sh
curl -fLO https://d2ej7fkh96fzlu.cloudfront.net/sudachidict/v1/sudachi-dictionary-latest-core.zip
```

## 使い方（現時点）

```csharp
using System.Text;
using SudachiSharp.Dictionary;

var dic = BinaryDictionary.LoadSystem("system_core.dic");
var hits = new List<LexiconEntry>();
dic.Lexicon.Lookup(Encoding.UTF8.GetBytes("東京都庁"), 0, hits);
foreach (var hit in hits)
{
    var info = dic.Lexicon.GetWordInfo(hit.WordId.EntryId);
    Console.WriteLine($"{info.Headword}\t{string.Join(",", dic.Grammar.PosList[info.PosId])}\t{info.ReadingForm}");
}
```

## 開発

```sh
SUDACHI_DICT=/path/to/system_core.dic dotnet test
```

`SUDACHI_DICT` が無いと、辞書を使うテストは省略されます。
正解データ（`tests/SudachiSharp.Tests/data/`）は `tools/make_fixture.py` で本家 sudachipy から作っています。

## ライセンス

Apache License 2.0。詳しくは [LICENSE](LICENSE) と [NOTICE](NOTICE) を見てください。
