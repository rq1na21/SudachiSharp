"""本家 sudachipy の出力から、語の情報の正解データ（TSV）を作る。
使い方: python make_fixture.py <system.dic> < 入力テキスト > word_infos.tsv
"""
import sys
from sudachipy import Dictionary, SplitMode

d = Dictionary(dict=sys.argv[1])
tok = d.tokenizer(mode=SplitMode.C)
seen = set()
for line in sys.stdin:
    for m in tok.tokenize(line.strip()):
        if m.is_oov() or m.word_id() in seen:
            continue
        seen.add(m.word_id())
        a = [x.word_id() for x in m.split(SplitMode.A)]
        print("\t".join([
            str(m.word_id()), m.surface(), str(m.part_of_speech_id()), ",".join(m.part_of_speech()),
            m.reading_form(), m.normalized_form(), m.dictionary_form(),
            ",".join(map(str, a)), ",".join(map(str, m.synonym_group_ids())),
        ]))
