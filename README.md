# SudachiSharp

English documentation is at the [end of this page](#english).

日本語形態素解析器 [Sudachi](https://github.com/WorksApplications/sudachi.rs) の、**非公式**な C# 移植です。
ネイティブライブラリに依存しないため、Unity・Blazor WebAssembly・Native AOT でも動かせることを目指しています。
現時点でテストしているのは .NET 8 で、グローバリゼーション無効の設定も含みます。WebAssembly でも動くことを Node.js 上で確かめていて、CI でも実行しています。Unity での動作は未確認です。

## 状況

開発初期（0.x）です。0.x の間は API が変わることがあります。

- [x] V1形式の辞書の読み込み
- [x] 形態素解析（分割モード A / B / C）
- [x] 本家の既定設定と同じ処理（入力の正規化、長音記号・読み仮名の処理、未知語、数字・カタカナの連結）
- [x] ユーザー辞書
- [ ] 設定ファイル（sudachi.json）による変更

境界的な例文 33 文と青空文庫『吾輩は猫である』全 2,316 行を A / B / C の全モードで解析し、本家 sudachipy 0.7 の解析結果と一致することを確認しています。

## 辞書

辞書は同梱していません。[SudachiDict](https://github.com/WorksApplications/SudachiDict) の **V1形式** を使ってください。
旧形式（V0）の辞書は読めません。
small・core・full のどれでも、本家と解析結果が一致することを確かめています。

辞書はファイル全体をメモリに読み込むので、メモリ使用量はおおよそ辞書のファイルサイズ＋数十 MB です。
辞書のバージョン 20261015 では、small が約 110 MB、core が約 190 MB、full が約 320 MB でした。

```sh
curl -fLO https://d2ej7fkh96fzlu.cloudfront.net/sudachidict/v1/sudachi-dictionary-latest-core.zip
```

## 使い方

```sh
dotnet add package SudachiSharp
```

```csharp
using SudachiSharp;

var dic = SudachiDictionary.Load("system_core.dic"); // 読み込みは重いので1回だけ。複数スレッドで共有できる
foreach (var m in dic.Tokenize("選挙管理委員会に行った", SplitMode.C))
{
    Console.WriteLine($"{m.Surface}\t{string.Join(",", m.PartOfSpeech)}\t{m.NormalizedForm}\t{m.ReadingForm}");
}
// 選挙管理委員会	名詞,固有名詞,一般,*,*,*	選挙管理委員会	センキョカンリイインカイ
// に	助詞,格助詞,*,*,*,*	に	ニ
// 行っ	動詞,非自立可能,*,*,五段-カ行,連用形-促音便	行く	イッ
// た	助動詞,*,*,*,助動詞-タ,終止形-一般	た	タ
```

`SplitMode.A` にすると「選挙 / 管理 / 委員 / 会」のように短く分けます。
`Begin` / `End` は元の文字列での位置（UTF-16）です。

### ユーザー辞書

ユーザー辞書は、使うシステム辞書を指定して、本家の `sudachipy ubuild` か Java 版・Rust 版の辞書作成コマンドで作ります。
別のシステム辞書向けに作ったユーザー辞書は読み込めません。システム辞書を更新したら、ユーザー辞書も作り直してください。

```csharp
var dic = SudachiDictionary.Load("system_core.dic", "user1.dic", "user2.dic");
```

同じ語が複数の辞書にあるときは、後に指定した辞書の語を優先します。
辞書の元にする CSV の例は `tests/SudachiSharp.Tests/data/user1.csv` にあります。

## 開発

```sh
SUDACHI_DICT=/path/to/system_core.dic dotnet test
```

`SUDACHI_DICT` が無いとき、辞書を使うテストは手元では省略し、CI では失敗にします。
正解データ（`tests/SudachiSharp.Tests/data/`）とテスト用のユーザー辞書は、辞書のバージョン 20261015 を使い、`tools/` のスクリプトで本家 sudachipy から作っています。CI でもこのバージョンの辞書を使います。
手元の大きなテキストでも本家と比べたいときは、次のようにします。

```sh
python tools/make_tokenize_fixture.py system_core.dic < corpus.txt > corpus.jsonl
SUDACHI_DICT=system_core.dic SUDACHI_EXTRA_FIXTURE=corpus.jsonl dotnet test
```

WebAssembly 上での確認は Node.js で行うので、ブラウザは要りません。`dotnet publish` に `-p:Invariant=true` を付けると、ICU データを含まない、グローバリゼーション無効の構成になります。

```sh
dotnet publish tests/SudachiSharp.WasmTests -c Release -o wasm
node tests/SudachiSharp.WasmTests/run.mjs wasm/wwwroot/_framework/dotnet.js system_core.dic tests/SudachiSharp.Tests/data/tokenize.jsonl
```

## 速度

青空文庫『吾輩は猫である』全 2,316 行（約 37 万字）をモード C で解析すると、約 0.6 秒でした（.NET 8、1 スレッド）。
同じ環境で本家 sudachipy 0.7 は約 0.87 秒でした。

## リリース

`v` で始まるタグ（例: `v0.1.0-alpha.1`）を push すると、CI がテストを通したうえで NuGet に公開します。
公開には nuget.org の [Trusted Publishing](https://learn.microsoft.com/nuget/nuget-org/trusted-publishing) を使い、長期の API キーは置きません。

- nuget.org のポリシー: リポジトリ所有者 `rq1na21`、リポジトリ `SudachiSharp`、ワークフロー `ci.yml`、環境は空
- リポジトリの Secrets: `NUGET_USER`（nuget.org のユーザー名）

## ライセンス

Apache License 2.0 です。詳しくは [LICENSE](LICENSE) と [NOTICE](NOTICE) を見てください。
`src/SudachiSharp/Resources/` の定義ファイル（char.def / unk.def / rewrite.def）は sudachi.rs のものです。

## English

An unofficial, pure C# port of the [Sudachi](https://github.com/WorksApplications/sudachi.rs) Japanese morphological analyzer.
Not affiliated with or endorsed by Works Applications.

- No native dependencies: targets `netstandard2.1` and `net8.0`. Tested on .NET 8 (including `InvariantGlobalization`) and on WebAssembly (Node.js, in CI). Unity is not tested yet.
- Output matches sudachipy 0.7 in all split modes (A / B / C), checked against its results in tests.
- Supports user dictionaries. Configuration files (`sudachi.json`) are not supported; the default settings of Sudachi are built in.

```sh
dotnet add package SudachiSharp
```

The dictionary is not bundled. Download a **V1 format** dictionary (small, core or full) from [SudachiDict](https://github.com/WorksApplications/SudachiDict); V0 dictionaries cannot be read.

```csharp
using SudachiSharp;

var dic = SudachiDictionary.Load("system_core.dic");          // thread-safe; load once and share
foreach (var m in dic.Tokenize("選挙管理委員会に行った", SplitMode.C))
    Console.WriteLine($"{m.Surface}\t{string.Join(",", m.PartOfSpeech)}\t{m.NormalizedForm}");

var withUser = SudachiDictionary.Load("system_core.dic", "user.dic"); // later dictionaries take precedence
```

Licensed under the Apache License 2.0. See [NOTICE](NOTICE) for attribution.
