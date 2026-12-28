using System;

namespace FileFormat.TrueType;

/// <summary>One table of a font, by its tag.</summary>
/// <param name="Tag">Its four letters, such as <c>glyf</c> or <c>CFF </c>.</param>
/// <param name="Data">What it holds, without the padding after it.</param>
public readonly record struct SfntTable(string Tag, ReadOnlyMemory<byte> Data);
