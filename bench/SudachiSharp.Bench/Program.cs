// 速度の計測: dotnet run -c Release --project bench/SudachiSharp.Bench -- <system.dic> <1行1文のテキスト> [モード A|B|C] [回数]
using System.Diagnostics;
using SudachiSharp;

if (args.Length < 2)
{
    Console.Error.WriteLine("使い方: SudachiSharp.Bench <system.dic> <text> [A|B|C] [回数]");
    return 1;
}
var mode = args.Length > 2 ? Enum.Parse<SplitMode>(args[2]) : SplitMode.C;
int rounds = args.Length > 3 ? int.Parse(args[3]) : 5;
var lines = File.ReadAllLines(args[1]).Where(l => l.Length > 0).ToArray();
long chars = lines.Sum(l => (long)l.Length);

var sw = Stopwatch.StartNew();
var dic = SudachiDictionary.Load(args[0]);
Console.WriteLine($"辞書の読み込み: {sw.ElapsedMilliseconds} ms");

// 1回目は JIT の影響を除くための空回し
long morphemes = lines.Sum(l => (long)dic.Tokenize(l, mode).Count);

var times = new List<double>();
for (int r = 0; r < rounds; r++)
{
    GC.Collect();
    long alloc0 = GC.GetAllocatedBytesForCurrentThread();
    sw.Restart();
    foreach (var l in lines) dic.Tokenize(l, mode);
    sw.Stop();
    long alloc = GC.GetAllocatedBytesForCurrentThread() - alloc0;
    times.Add(sw.Elapsed.TotalMilliseconds);
    Console.WriteLine($"{r + 1}回目: {sw.Elapsed.TotalMilliseconds,8:F0} ms  {chars / sw.Elapsed.TotalSeconds / 1000,6:F0} 千字/秒  確保 {alloc / 1024 / 1024,5} MB");
}
times.Sort();
Console.WriteLine($"モード {mode}: {lines.Length} 行 {chars} 字 {morphemes} 語、中央値 {times[times.Count / 2]:F0} ms");
return 0;
