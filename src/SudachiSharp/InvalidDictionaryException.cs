using System;

namespace SudachiSharp;

/// <summary>辞書ファイルが壊れている、または未対応の形式のときに投げる例外。</summary>
public sealed class InvalidDictionaryException : Exception
{
    public InvalidDictionaryException(string message) : base(message) { }
}
