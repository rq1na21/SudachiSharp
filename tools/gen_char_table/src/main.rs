//! 入力の正規化で使う文字ごとの変換表を作る。
//! 本家 sudachi.rs の DefaultInputTextPlugin（replace_slow）が1文字に対して行う処理を、
//! 全コードポイントについて実行し、結果が元の文字と変わるものだけを出力する。
//!
//! 出力（1行1文字、16進）: <コードポイント> <通常の結果> <rewrite.def で正規化しない文字のときの結果>
//! 結果は「-」なら置換しない、それ以外はコードポイントを「,」でつないだもの。
//! 使い方: cargo run --release > ../../src/SudachiSharp/Resources/chartable.txt
use unicode_normalization::{is_nfkc_quick, IsNormalized, UnicodeNormalization};

/// 本家 handle_normalization_slow と同じ: 先頭の文字が元と同じなら置換しない
fn result<I: Iterator<Item = char>>(mut it: I, ch: char) -> Option<String> {
    let first = it.next()?;
    if first == ch {
        return None;
    }
    Some(std::iter::once(first).chain(it).map(|c| format!("{:X}", c as u32)).collect::<Vec<_>>().join(","))
}

fn convert(ch: char, ignore_normalize: bool) -> Option<String> {
    let lower = ch.is_uppercase();
    let nfkc = !ignore_normalize && is_nfkc_quick(std::iter::once(ch)) != IsNormalized::Yes;
    match (lower, nfkc) {
        (false, false) => None,
        (true, false) => result(ch.to_lowercase(), ch),
        (false, true) => result(std::iter::once(ch).nfkc(), ch),
        (true, true) => result(ch.to_lowercase().nfkc(), ch),
    }
}

fn main() {
    let dash = || "-".to_string();
    for cp in 0..=0x10FFFFu32 {
        let Some(ch) = char::from_u32(cp) else { continue };
        let (normal, ignored) = (convert(ch, false), convert(ch, true));
        if normal.is_none() && ignored.is_none() {
            continue;
        }
        println!("{:X} {} {}", cp, normal.unwrap_or_else(dash), ignored.unwrap_or_else(dash));
    }
}
