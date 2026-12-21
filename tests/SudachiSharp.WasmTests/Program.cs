using System.Runtime.InteropServices.JavaScript;
using System.Text.Json;
using SudachiSharp;

Console.WriteLine($"WebAssembly 上で起動（{System.Runtime.InteropServices.RuntimeInformation.OSArchitecture}）");

[System.Runtime.Versioning.SupportedOSPlatform("browser")]
public partial class WasmTests
{
    /// <summary>正解データ（tests/SudachiSharp.Tests/data/tokenize.jsonl の形式）と比べ、不一致の内容を返す。一致すれば空。</summary>
    [JSExport]
    internal static string Compare(byte[] dict, string fixture)
    {
        var dic = SudachiDictionary.Load(dict);
        var mismatches = new List<string>();
        int count = 0;
        foreach (var line in fixture.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            count++;
            using var json = JsonDocument.Parse(line);
            var text = json.RootElement.GetProperty("text").GetString()!;
            var mode = Enum.Parse<SplitMode>(json.RootElement.GetProperty("mode").GetString()!);
            var expected = json.RootElement.GetProperty("tokens").EnumerateArray()
                .Select(t => $"{t[0].GetString()}/{t[2].GetInt32()}/{t[3].GetString()}/{t[4].GetString()}/{t[5].GetString()}").ToList();
            var actual = dic.Tokenize(text, mode)
                .Select(m => $"{m.Surface}/{m.PartOfSpeechId}/{m.NormalizedForm}/{m.DictionaryForm}/{m.ReadingForm}").ToList();
            if (!expected.SequenceEqual(actual))
                mismatches.Add($"[{mode}] {text}\n  期待: {string.Join(" | ", expected)}\n  実際: {string.Join(" | ", actual)}");
        }
        if (count == 0) return "正解データが空です";
        return mismatches.Count == 0 ? "" : $"{count} 件中 {mismatches.Count} 件が不一致\n" + string.Join("\n", mismatches.Take(10));
    }
}
