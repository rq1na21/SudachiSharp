using System;
using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;

namespace SudachiSharp.Dictionary;

/// <summary>辞書バイナリを読むための小さな関数群（すべてリトルエンディアン）。</summary>
internal static class Bytes
{
    public static short I16(ReadOnlySpan<byte> b, int pos) => BinaryPrimitives.ReadInt16LittleEndian(b.Slice(pos));
    public static uint U32(ReadOnlySpan<byte> b, int pos) => BinaryPrimitives.ReadUInt32LittleEndian(b.Slice(pos));
    public static ulong U64(ReadOnlySpan<byte> b, int pos) => BinaryPrimitives.ReadUInt64LittleEndian(b.Slice(pos));

    /// <summary>LEB128形式の可変長整数（最大10バイト）。</summary>
    public static ulong VarInt64(ReadOnlySpan<byte> b, ref int pos)
    {
        ulong result = 0;
        for (int shift = 0; shift < 64; shift += 7)
        {
            byte x = b[pos++];
            if (shift == 63 && x > 1) throw new InvalidDictionaryException("varint が64ビットを超えています");
            result |= (ulong)(x & 0x7f) << shift;
            if (x < 0x80) return result;
        }
        throw new InvalidDictionaryException("varint が終端していません");
    }

    public static uint VarInt32(ReadOnlySpan<byte> b, ref int pos)
    {
        ulong v = VarInt64(b, ref pos);
        if (v > uint.MaxValue) throw new InvalidDictionaryException("varint32 が32ビットを超えています");
        return (uint)v;
    }

    /// <summary>varint32の長さ（バイト数）＋UTF-8本体。</summary>
    public static string Utf8String(ReadOnlySpan<byte> b, ref int pos)
    {
        int len = checked((int)VarInt32(b, ref pos));
        string s = Encoding.UTF8.GetString(b.Slice(pos, len));
        pos += len;
        return s;
    }

    /// <summary>UTF-16LE の文字列を、長さ（UTF-16の単位数）を指定して読む。</summary>
    public static string Utf16String(ReadOnlySpan<byte> b, int pos, int charLength)
    {
        if (charLength == 0) return string.Empty;
        var bytes = b.Slice(pos, charLength * 2);
        if (BitConverter.IsLittleEndian) return new string(MemoryMarshal.Cast<byte, char>(bytes));
        return Encoding.Unicode.GetString(bytes);
    }

    /// <summary>i16の長さ（UTF-16の単位数）＋UTF-16LE本体。</summary>
    public static string Utf16StringWithLength(ReadOnlySpan<byte> b, ref int pos)
    {
        int len = I16(b, pos);
        if (len < 0) throw new InvalidDictionaryException("文字列の長さが負です");
        string s = Utf16String(b, pos + 2, len);
        pos += 2 + len * 2;
        return s;
    }
}

/// <summary>辞書ファイルが壊れている、または未対応の形式のときに投げる例外。</summary>
public sealed class InvalidDictionaryException : Exception
{
    public InvalidDictionaryException(string message) : base(message) { }
}
