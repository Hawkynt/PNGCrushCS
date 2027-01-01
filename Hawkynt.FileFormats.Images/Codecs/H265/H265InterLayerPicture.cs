using System;
using System.IO;
using System.Threading.Tasks;

namespace FileFormat.Codecs.H265;

/// <summary>
/// Makes a picture of a lower layer into a reference picture of a higher one — ITU-T H.265, clause H.8.1.4.
/// </summary>
/// <remarks>
/// A picture of the same shape serves as it is. Any other is carried over to the colours, depth and size of the higher
/// layer, and its motion is read at the centre of every 16x16 block and scaled along.
/// </remarks>
internal sealed class H265InterLayerPicture {

  /// <summary>The luma interpolation filters by sixteenth — Table H.1.</summary>
  private static readonly int[] _LUMA_FILTERS = [
    0, 0, 0, 64, 0, 0, 0, 0,
    0, 1, -3, 63, 4, -2, 1, 0,
    -1, 2, -5, 62, 8, -3, 1, 0,
    -1, 3, -8, 60, 13, -4, 1, 0,
    -1, 4, -10, 58, 17, -5, 1, 0,
    -1, 4, -11, 52, 26, -8, 3, -1,
    -1, 3, -9, 47, 31, -10, 4, -1,
    -1, 4, -11, 45, 34, -10, 4, -1,
    -1, 4, -11, 40, 40, -11, 4, -1,
    -1, 4, -10, 34, 45, -11, 4, -1,
    -1, 4, -10, 31, 47, -9, 3, -1,
    -1, 3, -8, 26, 52, -11, 4, -1,
    0, 1, -5, 17, 58, -10, 4, -1,
    0, 1, -4, 13, 60, -8, 3, -1,
    0, 1, -3, 8, 62, -5, 2, -1,
    0, 1, -2, 4, 63, -3, 1, 0,
  ];

  /// <summary>The chroma interpolation filters by sixteenth — Table H.2.</summary>
  private static readonly int[] _CHROMA_FILTERS = [
    0, 64, 0, 0,
    -2, 62, 4, 0,
    -2, 58, 10, -2,
    -4, 56, 14, -2,
    -4, 54, 16, -2,
    -6, 52, 20, -2,
    -6, 46, 28, -4,
    -4, 42, 30, -4,
    -4, 36, 36, -4,
    -4, 30, 42, -4,
    -4, 28, 46, -6,
    -2, 20, 52, -6,
    -2, 16, 54, -4,
    -2, 14, 56, -4,
    -2, 10, 58, -2,
    0, 4, 62, -2,
  ];

  private readonly H265Picture _source;
  private readonly H265SequenceParameterSet _from;
  private readonly H265SequenceParameterSet _to;

  /// <summary>The area the reference region covers in the higher layer's picture, and the region, in luma samples.</summary>
  private readonly (int Left, int Top, int Width, int Height) _scaled;
  private readonly (int Left, int Top, int Width, int Height) _region;

  private readonly (int LumaX, int LumaY, int ChromaX, int ChromaY) _phase;

  private H265InterLayerPicture(
    H265Picture source, H265SequenceParameterSet from, H265SequenceParameterSet to, H265ReferenceLocation location) {
    this._source = source;
    this._from = from;
    this._to = to;
    this._scaled = _Inside(to, location.Scaled);
    this._region = _Inside(from, location.Region);
    if (this._scaled.Width <= 0 || this._scaled.Height <= 0 || this._region.Width <= 0 || this._region.Height <= 0
        || this._scaled.Width >> to.ChromaShiftX == 0 || this._scaled.Height >> to.ChromaShiftY == 0)
      throw new InvalidDataException("An H.265 picture parameter set leaves nothing of the layer a picture predicts from.");

    this._phase = location.Phase ?? (
      0, 0, 0,
      to.ChromaFormatIdc == 3 ? 0 : (int)((4L * this._scaled.Height + this._region.Height / 2) / this._region.Height) - 4);
  }

  private static (int Left, int Top, int Width, int Height) _Inside(
    H265SequenceParameterSet sps, (int Left, int Top, int Right, int Bottom) offsets) {
    var left = offsets.Left << sps.ChromaShiftX;
    var top = offsets.Top << sps.ChromaShiftY;
    return (
      left, top,
      sps.Width - left - (offsets.Right << sps.ChromaShiftX),
      sps.Height - top - (offsets.Bottom << sps.ChromaShiftY));
  }

  /// <summary>The reference picture, which is <paramref name="source"/> itself where nothing has to be changed.</summary>
  /// <param name="source">The decoded picture of the lower layer.</param>
  /// <param name="from">The sequence parameter set of the lower layer.</param>
  /// <param name="to">The sequence parameter set of the higher layer.</param>
  /// <param name="multilayer">What the picture parameter set of the higher layer says of the lower one.</param>
  /// <param name="lendsSamples">Whether the higher layer predicts samples from the lower one.</param>
  /// <param name="lendsMotion">Whether the higher layer predicts motion from the lower one.</param>
  internal static H265Picture Derive(
    H265Picture source, H265SequenceParameterSet from, H265SequenceParameterSet to, H265MultilayerPictureExtension multilayer,
    bool lendsSamples, bool lendsMotion) {
    var job = new H265InterLayerPicture(source, from, to, multilayer.LocationOf(source.LayerId));
    var mapping = multilayer.ColourMapping?.AppliesTo(source.LayerId) == true ? multilayer.ColourMapping : null;
    var hasSameShape = from.Width == to.Width && from.Height == to.Height && job._scaled == job._region && job._phase == default;
    var hasSameSamples = from.BitDepthLuma == to.BitDepthLuma && from.ChromaArrayType == to.ChromaArrayType
      && (source.IsMonochrome || from.BitDepthChroma == to.BitDepthChroma);
    if (hasSameShape && hasSameSamples && mapping == null)
      return source;

    var result = lendsMotion
      ? new H265Picture(to.Width, to.Height, source.MinBlockLog2Size, to.ChromaArrayType) { LayerId = source.LayerId }
      : H265Picture.SamplesOnly(to.Width, to.Height, to.ChromaArrayType, source.LayerId);
    result.PictureOrderCount = source.PictureOrderCount;
    if (lendsSamples)
      job._CarrySamples(result, mapping);
    if (lendsMotion)
      job._CarryMotion(result, hasSameShape);

    return result;
  }

  private void _CarrySamples(H265Picture target, H265ColourMapping? mapping) {
    var source = this._source;
    var lumaDepth = this._from.BitDepthLuma;
    var chromaDepth = this._from.BitDepthChroma;
    if (mapping != null) {
      if (mapping.InputDepthLuma != lumaDepth || mapping.InputDepthChroma != chromaDepth)
        throw new InvalidDataException("An H.265 colour mapping is made for other sample depths than the layer it is applied to.");

      source = mapping.Apply(source);
      lumaDepth = mapping.OutputDepthLuma;
      chromaDepth = mapping.OutputDepthChroma;
    }

    if (lumaDepth > this._to.BitDepthLuma || (!target.IsMonochrome && chromaDepth > this._to.BitDepthChroma))
      throw new InvalidDataException("An H.265 layer predicts from one with deeper samples, which clause H.8.1.4.1 rules out.");

    _Resample(
      source.Luma, source.Width, source.Height, lumaDepth, target.Luma, target.Width, target.Height, this._to.BitDepthLuma,
      _LUMA_FILTERS, 8,
      _Axis(this._region.Width, this._scaled.Width, this._scaled.Left, this._region.Left, this._phase.LumaX),
      _Axis(this._region.Height, this._scaled.Height, this._scaled.Top, this._region.Top, this._phase.LumaY));
    if (target.IsMonochrome)
      return;

    if (source.IsMonochrome) {
      Array.Fill(target.Cb, (ushort)(1 << (this._to.BitDepthChroma - 1)));
      Array.Fill(target.Cr, (ushort)(1 << (this._to.BitDepthChroma - 1)));
      return;
    }

    var across = _Axis(
      this._region.Width >> source.ChromaShiftX, this._scaled.Width >> target.ChromaShiftX,
      this._scaled.Left >> target.ChromaShiftX, this._region.Left >> source.ChromaShiftX, this._phase.ChromaX);
    var down = _Axis(
      this._region.Height >> source.ChromaShiftY, this._scaled.Height >> target.ChromaShiftY,
      this._scaled.Top >> target.ChromaShiftY, this._region.Top >> source.ChromaShiftY, this._phase.ChromaY);
    for (var component = 0; component < 2; ++component)
      _Resample(
        source.Chroma(component), source.ChromaWidth, source.ChromaHeight, chromaDepth,
        target.Chroma(component), target.ChromaWidth, target.ChromaHeight, this._to.BitDepthChroma,
        _CHROMA_FILTERS, 4, across, down);
  }

  /// <summary>Where a sample of the higher layer falls in the lower one, in sixteenths — clause H.8.1.4.2.4.</summary>
  private readonly record struct Axis(long Scale, long Add, int Offset, int Origin) {

    internal int At(int position) => (int)(((position - this.Offset) * this.Scale + this.Add + (1 << 11)) >> 12) + this.Origin;
  }

  private static Axis _Axis(int region, int scaled, int offset, int origin, int phase) {
    var scale = (((long)region << 16) + (scaled >> 1)) / scaled;
    return new(scale, -((scale * phase + 8) >> 4), offset, origin << 4);
  }

  private static void _Resample(
    ushort[] source, int sourceWidth, int sourceHeight, int sourceDepth,
    ushort[] target, int width, int height, int depth, int[] filters, int taps, Axis across, Axis down) {
    var columns = new int[width * taps];
    var phases = new int[width];
    for (var x = 0; x < width; ++x) {
      var at = across.At(x);
      phases[x] = (at & 15) * taps;
      for (var tap = 0; tap < taps; ++tap)
        columns[x * taps + tap] = Math.Clamp((at >> 4) + tap - taps / 2 + 1, 0, sourceWidth - 1);
    }

    // Each row of the lower layer is filtered across once; the rows above and below the picture repeat its edge.
    var narrowing = sourceDepth - 8;
    var rows = new int[sourceHeight * width];
    Parallel.For(0, sourceHeight, y => {
      var line = source.AsSpan(y * sourceWidth, sourceWidth);
      var result = rows.AsSpan(y * width, width);
      for (var x = 0; x < result.Length; ++x) {
        var coefficients = filters.AsSpan(phases[x], taps);
        var positions = columns.AsSpan(x * taps, taps);
        var sum = 0;
        for (var tap = 0; tap < positions.Length; ++tap)
          sum += coefficients[tap] * line[positions[tap]];
        result[x] = sum >> narrowing;
      }
    });

    var shift = 20 - depth;
    var rounding = 1 << (shift - 1);
    var maximum = (1 << depth) - 1;
    Parallel.For(0, height, y => {
      var at = down.At(y);
      var coefficients = filters.AsSpan((at & 15) * taps, taps);
      var result = target.AsSpan(y * width, width);
      Span<int> sums = new int[width];
      sums.Fill(rounding);
      for (var tap = 0; tap < taps; ++tap) {
        var coefficient = coefficients[tap];
        if (coefficient == 0)
          continue;

        var line = rows.AsSpan(Math.Clamp((at >> 4) + tap - taps / 2 + 1, 0, sourceHeight - 1) * width, width);
        for (var x = 0; x < line.Length; ++x)
          sums[x] += coefficient * line[x];
      }

      for (var x = 0; x < result.Length; ++x)
        result[x] = (ushort)Math.Clamp(sums[x] >> shift, 0, maximum);
    });
  }

  /// <summary>
  /// Fills the motion at the corner of every 16x16 block, the only place a picture that is referred to is read at —
  /// clause H.8.1.4.3.
  /// </summary>
  private void _CarryMotion(H265Picture target, bool hasSameShape) {
    var source = this._source;
    target.ReferencePictureOrderCounts = source.ReferencePictureOrderCounts;
    target.ReferenceIsLongTerm = source.ReferenceIsLongTerm;
    Array.Fill(target.IsIntraBlock, true);

    var stepX = (((long)this._region.Width << 16) + (this._scaled.Width >> 1)) / this._scaled.Width;
    var stepY = (((long)this._region.Height << 16) + (this._scaled.Height >> 1)) / this._scaled.Height;
    for (var y = 0; y < target.Height; y += 16)
      for (var x = 0; x < target.Width; x += 16) {
        var fromX = x;
        var fromY = y;
        if (!hasSameShape) {
          fromX = (int)(((x + 8 - this._scaled.Left) * stepX + (1 << 15)) >> 16) + this._region.Left;
          fromY = (int)(((y + 8 - this._scaled.Top) * stepY + (1 << 15)) >> 16) + this._region.Top;
          fromX = ((fromX + 4) >> 4) << 4;
          fromY = ((fromY + 4) >> 4) << 4;
          if (fromX < 0 || fromX >= source.Width || fromY < 0 || fromY >= source.Height)
            continue;
        }

        var from = (fromY >> source.MinBlockLog2Size) * source.BlocksAcross + (fromX >> source.MinBlockLog2Size);
        if (source.IsIntraBlock[from])
          continue;

        var to = (y >> target.MinBlockLog2Size) * target.BlocksAcross + (x >> target.MinBlockLog2Size);
        target.IsIntraBlock[to] = false;
        for (var list = 0; list < 2; ++list)
          target.Motion.Set(
            list, to, source.Motion.PredictionFlag(list, from), source.Motion.RefIdx(list, from),
            _ScaleVector(source.Motion.MvX(list, from), this._scaled.Width, this._region.Width),
            _ScaleVector(source.Motion.MvY(list, from), this._scaled.Height, this._region.Height));
      }
  }

  private static int _ScaleVector(int value, int scaled, int region) {
    if (scaled == region)
      return value;

    var product = Math.Clamp((((long)scaled << 8) + (region >> 1)) / region, -4096, 4095) * value;
    return (int)Math.Clamp(Math.Sign(product) * ((Math.Abs(product) + 127) >> 8), short.MinValue, short.MaxValue);
  }
}
