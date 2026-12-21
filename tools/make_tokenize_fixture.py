"""本家 sudachipy で文を A/B/C の3モードで解析し、正解データ（JSON Lines）を作る。
使い方: python make_tokenize_fixture.py <system.dic> [user.dic ...] < 入力テキスト（1行1文） > tokenize.jsonl
各行: {"text": 文, "mode": "A"|"B"|"C", "tokens": [[表記, 開始(コードポイント), 品詞ID, 正規化形, 辞書形, 読み, 未知語か, 語ID(上位4ビットが辞書ID。未知語は-1)], ...]}
"""
import json
import sys

from sudachipy import Config, Dictionary, SplitMode

d = Dictionary(dict=sys.argv[1], config=Config(user=sys.argv[2:]) if len(sys.argv) > 2 else None)
modes = {"A": SplitMode.A, "B": SplitMode.B, "C": SplitMode.C}
toks = {k: d.tokenizer(mode=m) for k, m in modes.items()}
for line in sys.stdin:
    text = line.rstrip("\n")
    if not text:
        continue
    for k, tok in toks.items():
        ms = tok.tokenize(text)
        tokens = [[m.surface(), m.begin(), m.part_of_speech_id(), m.normalized_form(), m.dictionary_form(),
                   m.reading_form(), m.is_oov(), -1 if m.is_oov() else m.word_id()] for m in ms]
        print(json.dumps({"text": text, "mode": k, "tokens": tokens}, ensure_ascii=False))
