using System;
using System.IO;
namespace FileFormat.Codecs.Zstd;

/// <summary>
/// Represents a match found in the sliding window.
/// </summary>
/// <param name="Distance">The distance back from the current position (1-based).</param>
/// <param name="Length">The length of the match in bytes.</param>
internal readonly record struct Match(int Distance, int Length);
