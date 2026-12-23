namespace FileFormat.Codecs.Cavs;

/// <summary>The picture coding types, numbered as the decoder this one is converted from numbers them.</summary>
internal enum CavsPictureType {
  Intra = 1,
  Predicted = 2,
  Bidirectional = 3,
}

/// <summary>One decoded picture: three planes covering the whole macroblock grid, and its distance index.</summary>
/// <remarks>
/// The planes are the coded size, a whole number of macroblocks across and down, because motion
/// compensation reads the coded area and not just the displayed part (clause 9.9.2). Field pictures
/// address one parity of these planes at twice the stride.
/// </remarks>
internal sealed class CavsFrame {

  public CavsFrame(int codedWidth, int codedHeight) {
    this.LumaStride = codedWidth;
    this.ChromaStride = codedWidth / 2;
    this.Luma = new byte[codedWidth * codedHeight];
    this.Cb = new byte[this.ChromaStride * (codedHeight / 2)];
    this.Cr = new byte[this.ChromaStride * (codedHeight / 2)];
  }

  public byte[] Luma { get; }
  public byte[] Cb { get; }
  public byte[] Cr { get; }
  public int LumaStride { get; }
  public int ChromaStride { get; }

  /// <summary>DistanceIndex, twice picture_distance (clause 9.4.6.1).</summary>
  public int Poc { get; set; }

  public CavsPictureType Type { get; set; }

  /// <summary>Whether progressive_frame was zero.</summary>
  public bool Interlaced { get; set; }

  public bool TopFieldFirst { get; set; }
}

/// <summary>A motion vector with its reference, as the macroblock caches keep it (cavs_vector).</summary>
internal struct CavsVector {
  public short X;
  public short Y;
  public short Dist;
  public short Ref;

  /// <summary>mb_reference_index of the block, 0 when it codes none (clause 9.4.5).</summary>
  public short RefIdx;

  public CavsVector(int x, int y, int dist, int reference, int refIdx) {
    this.X = (short)x;
    this.Y = (short)y;
    this.Dist = (short)dist;
    this.Ref = (short)reference;
    this.RefIdx = (short)refIdx;
  }
}
