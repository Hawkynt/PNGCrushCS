using System;

namespace FileFormat.Avif.Codec;

/// <summary>The sample planes of one frame, with the room behind the right and bottom edge that
/// transform blocks reaching past the frame are written into.</summary>
internal sealed class Av1DecodedFrame {

  public Av1DecodedFrame(Av1SequenceHeader seq, int frameWidth, int frameHeight) {
    this.BitDepth = seq.BitDepth;
    this.NumPlanes = seq.NumPlanes;
    this.Width = frameWidth;
    this.Height = frameHeight;

    // AV1 compute_image_size(): the mode-info grid covers whole 8x8 luma regions, so an odd frame
    // size still gets an even number of 4x4 columns and rows.
    this.MiCols = 2 * ((frameWidth + 7) >> 3);
    this.MiRows = 2 * ((frameHeight + 7) >> 3);

    this.SubX = new int[this.NumPlanes];
    this.SubY = new int[this.NumPlanes];
    this.Planes = new short[this.NumPlanes][];
    this.Strides = new int[this.NumPlanes];
    this.Widths = new int[this.NumPlanes];
    this.Heights = new int[this.NumPlanes];

    for (var plane = 0; plane < this.NumPlanes; ++plane) {
      var subX = plane > 0 ? seq.SubsamplingX : 0;
      var subY = plane > 0 ? seq.SubsamplingY : 0;
      this.SubX[plane] = subX;
      this.SubY[plane] = subY;
      this.Widths[plane] = (frameWidth + subX) >> subX;
      this.Heights[plane] = (frameHeight + subY) >> subY;

      // Every block is written in full, and a superblock starting inside the frame may reach 128
      // samples past it.
      this.Strides[plane] = ((this.MiCols * 4) >> subX) + (_MARGIN >> subX);
      this.Planes[plane] = new short[this.Strides[plane] * (((this.MiRows * 4) >> subY) + (_MARGIN >> subY))];
    }
  }

  private Av1DecodedFrame(Av1DecodedFrame other) {
    this.BitDepth = other.BitDepth;
    this.NumPlanes = other.NumPlanes;
    this.Width = other.Width;
    this.Height = other.Height;
    this.MiCols = other.MiCols;
    this.MiRows = other.MiRows;
    this.SubX = other.SubX;
    this.SubY = other.SubY;
    this.Strides = other.Strides;
    this.Widths = other.Widths;
    this.Heights = other.Heights;
    this.Planes = Array.ConvertAll(other.Planes, plane => (short[])plane.Clone());
  }

  /// <summary>Copies the frame with its samples.</summary>
  public Av1DecodedFrame Clone() => new(this);

  private const int _MARGIN = 160;

  public int BitDepth { get; }
  public int NumPlanes { get; }

  /// <summary>Visible frame width in luma samples; the plane buffers are wider.</summary>
  public int Width { get; }

  /// <summary>Visible frame height in luma samples; the plane buffers are taller.</summary>
  public int Height { get; }

  public int MiCols { get; }
  public int MiRows { get; }

  public int[] SubX { get; }
  public int[] SubY { get; }
  public short[][] Planes { get; }
  public int[] Strides { get; }

  /// <summary>Visible width of each plane.</summary>
  public int[] Widths { get; }

  /// <summary>Visible height of each plane.</summary>
  public int[] Heights { get; }
}
