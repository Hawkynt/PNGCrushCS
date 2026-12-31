namespace FileFormat.Codecs.Av2;

/// <summary>Whether a decoded frame has been handed out; shared by every slot that holds the frame.</summary>
internal sealed class Av2FrameState {
  internal bool IsOutput { get; set; }
}

/// <summary>The cross-component offsets of one plane.</summary>
internal sealed record Av2CcsoParameters(int Enabled, int ScaleIndex, int BandOnly, int QuantIndex, int Filter, int BandLog2, int EdgeClassifier, int[][][] Offsets, int[][] Blocks);

/// <summary>What a reference slot keeps of a frame beside its samples and motion.</summary>
internal sealed record Av2ReferenceSlot(
  Av2FrameState State,
  int CropLeft,
  int CropTop,
  int CropWidth,
  int CropHeight,
  int SubsamplingX,
  int SubsamplingY,
  int BitDepth,
  int Planes,
  bool HasFilmGrain,
  int Layer,
  Av2ColorDescription Color,
  Av2FilmGrain Grain,
  ushort[] Cdf,
  int[][] SegmentIds,
  int CcsoLumaSizeLog2,
  Av2CcsoParameters[] Ccso
);

/// <summary>A picture in output order, one array of rows per plane.</summary>
internal sealed record Av2Picture(
  int Width,
  int Height,
  int BitDepth,
  int SubsamplingX,
  int SubsamplingY,
  int Layer,
  Av2ColorDescription Color,
  ushort[][][] Planes
);
