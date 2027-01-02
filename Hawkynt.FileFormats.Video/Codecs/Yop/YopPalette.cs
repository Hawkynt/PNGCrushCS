using System;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs.Yop;

/// <summary>The palette of a YOP stream: every picture replaces one range of it, even and odd pictures each their own.</summary>
internal sealed class YopPalette {

  /// <summary>Bytes of the stream configuration: colour count, first even and first odd index, three unused ones, size of a sound block.</summary>
  public const int ConfigurationSize = 8;

  /// <summary>The bytes before the colours in a packet; the first says whether the picture is an odd one.</summary>
  public const int PacketHeaderSize = 4;

  private readonly int _firstOfEven;
  private readonly int _firstOfOdd;

  public YopPalette(ReadOnlySpan<byte> configuration) {
    if (configuration.Length < 3)
      throw new InvalidDataException("A YOP stream carries no colour count and first indices.");

    (this.Count, this._firstOfEven, this._firstOfOdd) = (configuration[0], configuration[1], configuration[2]);
    if (this.Count + Math.Max(this._firstOfEven, this._firstOfOdd) > 256)
      throw new InvalidDataException($"YOP states {this.Count} colours from index {this._firstOfEven} or {this._firstOfOdd}, more than a palette holds.");
  }

  /// <summary>The colours each picture brings.</summary>
  public int Count { get; }

  /// <summary>Where the coded picture starts in a packet.</summary>
  public int PictureOffset => PacketHeaderSize + 3 * this.Count;

  /// <summary>All 256 entries as RGB triplets; black where no picture has set one.</summary>
  public byte[] Colors { get; private set; } = new byte[768];

  public int First(bool isOdd) => isOdd ? this._firstOfOdd : this._firstOfEven;

  /// <summary>Takes over the six-bit colours a picture brings.</summary>
  public void Load(ReadOnlySpan<byte> sixBits, bool isOdd) {
    // Pictures given out earlier keep the palette they were shown with.
    var colors = this.Colors.AsSpan().ToArray();
    for (var i = 0; i < 3 * this.Count; ++i)
      colors[3 * this.First(isOdd) + i] = ChannelScaling.Expand6(sixBits[i] & 63);

    this.Colors = colors;
  }
}
