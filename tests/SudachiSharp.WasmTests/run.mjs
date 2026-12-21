// WebAssembly 上で本家との一致を確かめる。
// 使い方: node run.mjs <ビルド出力の _framework/dotnet.js> <system.dic> <tokenize.jsonl>
import { readFileSync } from 'node:fs';
import { pathToFileURL } from 'node:url';

const [dotnetJs, dictPath, fixturePath] = process.argv.slice(2);
const { dotnet } = await import(pathToFileURL(dotnetJs).href);
const runtime = await dotnet.create();
const config = runtime.getConfig();
await runtime.runMain(config.mainAssemblyName, []);
const exports = await runtime.getAssemblyExports(config.mainAssemblyName);

const result = exports.WasmTests.Compare(readFileSync(dictPath), readFileSync(fixturePath, 'utf8'));
if (result) {
  console.error(result);
  process.exit(1);
}
console.log('本家と一致しました');
process.exit(0);
