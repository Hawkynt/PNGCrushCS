using System;
using System.IO;

namespace FileFormat.Isis3;

/// <summary>Where the samples of a cube lie in its data.</summary>
/// <param name="Samples">How many columns there are.</param>
/// <param name="Lines">How many rows there are.</param>
/// <param name="Bands">How many bands there are.</param>
/// <param name="SampleSize">How many bytes a sample takes.</param>
/// <param name="Start">Where the first sample is.</param>
/// <param name="TileSamples">How wide a tile is. A cube without tiles is one of tiles as wide as a row and a row high.</param>
/// <param name="TileLines">How high a tile is.</param>
internal readonly record struct Isis3Layout(int Samples, int Lines, int Bands, int SampleSize, long Start, int TileSamples, int TileLines) {

  /// <summary>How many bytes there have to be. Tiles at the right and lower edge are as large as any other.</summary>
  public Int128 Needed => this.Start + (Int128)_Tiles(this.Samples, this.TileSamples) * _Tiles(this.Lines, this.TileLines) * this.Bands * this.TileSamples * this.TileLines * this.SampleSize;

  /// <summary>Refuses a layout the data has no room for, before anything is allocated for it.</summary>
  public void Check(long size) {
    if ((long)this.Samples * this.Lines > Array.MaxLength)
      throw new InvalidDataException($"The ISIS cube label states {this.Samples}x{this.Lines} samples, more than a picture can have.");
    if (this.Needed > size)
      throw new InvalidDataException($"The ISIS cube is cut off: {this.Samples}x{this.Lines} samples in {this.Bands} band(s) of {this.SampleSize} byte(s) end at byte {this.Needed}, and the data has {size}.");
  }

  /// <summary>Where a sample lies.</summary>
  public long Position(int band, int line, int sample) {
    var (tileRow, row) = Math.DivRem(line, this.TileLines);
    var (tileColumn, column) = Math.DivRem(sample, this.TileSamples);
    var across = _Tiles(this.Samples, this.TileSamples);
    var tile = ((long)band * _Tiles(this.Lines, this.TileLines) + tileRow) * across + tileColumn;
    return this.Start + ((tile * this.TileLines + row) * this.TileSamples + column) * this.SampleSize;
  }

  private static long _Tiles(int count, int size) => ((long)count + size - 1) / size;
}
