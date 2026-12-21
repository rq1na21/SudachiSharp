using SudachiSharp.Dictionary;

namespace SudachiSharp.Tests;

/// <summary>
/// テスト用の辞書。環境変数 SUDACHI_DICT にV1形式の system_core.dic のパスを入れる。
/// 正解データは辞書 20261015 版で作ったもの。手元で辞書が無いときは辞書を使うテストを省略するが、
/// CI（環境変数 CI=true）では省略せず失敗させる。
/// </summary>
internal static class TestDictionary
{
    private static readonly string? DictPath = Environment.GetEnvironmentVariable("SUDACHI_DICT") is { Length: > 0 } p ? p : null;
    private static readonly Lazy<SudachiDictionary?> Instance = new(() => DictPath is null ? null : SudachiDictionary.Load(DictPath));

    public static SudachiDictionary? Get()
    {
        if (Instance.Value is null)
        {
            if (Environment.GetEnvironmentVariable("CI") == "true") throw new InvalidOperationException("CI では SUDACHI_DICT が必要です");
            Console.WriteLine("SUDACHI_DICT が未設定のため、辞書を使うテストを省略します");
        }
        return Instance.Value;
    }

    public static BinaryDictionary? GetBinary() => Get()?.Binary;
}
