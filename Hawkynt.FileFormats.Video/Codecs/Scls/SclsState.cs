using System;

namespace FileFormat.Codecs;

/// <summary>
/// The models, increments and picture buffers an SCLS decoder and encoder keep between frames;
/// the names follow <c>SPEC.md</c>.
/// </summary>
internal sealed class SclsState {

  public const int BlockSize = 16;
  public const uint ColourIncrement = 400;
  public const uint BlockRunIncrement = 20;
  public const uint BoundIncrement = 1;

  public readonly SclsModel[] C0 = _Many(4096, 256);
  public readonly SclsModel[] C1 = _Many(4096, 256);
  public readonly SclsModel[] C2 = _Many(4096, 256);
  public readonly SclsModel[] Run = _Many(2048, 256);
  public readonly SclsModel Fill = new(4);
  public readonly SclsModel BlockType = new(5);
  public readonly SclsModel BlockRun = new(256);
  public readonly SclsModel Bound = new(256);
  public readonly SclsModel Sx1 = new(16);
  public readonly SclsModel Sy1 = new(16);
  public readonly SclsModel Sx2 = new(16);
  public readonly SclsModel Sy2 = new(16);
  public readonly SclsModel Mvx = new(16);
  public readonly SclsModel Mvy = new(16);

  /// <summary>The increments <c>P0..P3</c>.</summary>
  public uint P0 = 10, P1 = 100, P2 = 100, P3 = 1000;

  /// <summary>The colour context.</summary>
  public int Cx, Cx1;

  public readonly int Width;
  public readonly int Height;
  public readonly int BlocksWide;
  public readonly int BlocksHigh;

  /// <summary>The previous frame, packed three bytes a pixel in buffer order.</summary>
  public byte[]? Previous;

  public SclsState(int width, int height) {
    this.Width = width;
    this.Height = height;
    this.BlocksWide = (width + BlockSize - 1) / BlockSize;
    this.BlocksHigh = (height + BlockSize - 1) / BlockSize;
  }

  public int Bytes => this.Width * this.Height * 3;

  /// <summary>Every model back to its start; the increments are kept.</summary>
  public void ResetModels() {
    foreach (var set in (SclsModel[][])[this.C0, this.C1, this.C2, this.Run])
      foreach (var model in set)
        model.Reset();
    foreach (var model in (SclsModel[])[this.Fill, this.BlockType, this.BlockRun, this.Bound, this.Sx1, this.Sy1, this.Sx2, this.Sy2, this.Mvx, this.Mvy])
      model.Reset();
  }

  /// <summary>The increments a key frame starting with byte 0 selects.</summary>
  public void SelectSmallIncrements() => (this.P0, this.P1, this.P2, this.P3) = (1, 10, 10, 1);

  /// <summary>The model a pixel's run is coded with, from the context its colour left.</summary>
  public SclsModel RunModel => this.Run[this.Cx + ((this.Cx1 >> 1) & 0x7C0)];

  /// <summary>Sets the context a copied colour leaves.</summary>
  public void AfterCopiedColour(byte c1, byte c2) {
    this.Cx1 = (c1 >> 2) << 6;
    this.Cx = c2 >> 2;
  }

  /// <summary>Advances the context over one coded colour component.</summary>
  public void AfterComponent(int value) {
    this.Cx1 = (this.Cx & 63) << 6;
    this.Cx = value >> 2;
  }

  private static SclsModel[] _Many(int count, int symbols) {
    var models = new SclsModel[count];
    for (var i = 0; i < count; ++i)
      models[i] = new(symbols);
    return models;
  }
}
