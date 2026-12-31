using System;
using System.IO;
using FileFormat.Jpeg2000.Codec;

namespace FileFormat.Jpeg2000;

/// <summary>One component of a JPEG 2000 picture on its own sample grid, as unsigned numbers of the stated precision.</summary>
/// <param name="Width">Samples a row.</param>
/// <param name="Height">Rows.</param>
/// <param name="Precision">Bits a sample, 1 to 24.</param>
/// <param name="Dx">Horizontal sub-sampling against the picture's grid (XRsiz).</param>
/// <param name="Dy">Vertical sub-sampling against the picture's grid (YRsiz).</param>
/// <param name="Samples">The samples in raster order, 0 to <c>2^Precision - 1</c>.</param>
internal sealed record Jpeg2000Plane(int Width, int Height, int Precision, int Dx, int Dy, int[] Samples);

/// <summary>A codestream's picture with every component at its own size and depth, which <see cref="Jpeg2000File"/> narrows to eight-bit grey or RGB.</summary>
internal sealed record Jpeg2000Planes(int Width, int Height, Jpeg2000Plane[] Planes) {

  private const int _MAXIMUM_PRECISION = 24;

  /// <summary>Decodes a bare codestream. A signed component is moved up into the unsigned range.</summary>
  internal static Jpeg2000Planes FromCodestream(ReadOnlySpan<byte> codestream) {
    var bytes = codestream.ToArray();
    var decoded = Jp2CodestreamDecoder.Decode(bytes, 0, bytes.Length);
    var planes = new Jpeg2000Plane[decoded.Components.Length];
    for (var c = 0; c < planes.Length; ++c) {
      var component = decoded.Components[c];
      if (component.Precision > _MAXIMUM_PRECISION)
        throw new NotSupportedException($"JPEG 2000 component {c} has {component.Precision} bits a sample; up to {_MAXIMUM_PRECISION} are read.");

      var samples = decoded.Planes[c];
      var shift = 1 << (component.Precision - 1);
      var maximum = (1 << component.Precision) - 1;
      for (var i = 0; i < samples.Length; ++i)
        samples[i] = Math.Clamp(samples[i] + shift, 0, maximum);

      planes[c] = new(decoded.PlaneWidths[c], decoded.PlaneHeights[c], component.Precision, component.Dx, component.Dy, samples);
    }

    return new(decoded.Width, decoded.Height, planes);
  }

  /// <summary>Codes the picture lossless; <paramref name="colourTransform"/> decorrelates the first three components (T.800 G.2).</summary>
  /// <param name="imfProfile">The Rsiz value of a reversible IMF profile to keep to (T.800 Table A.52), or null for the writer's own layout.</param>
  internal byte[] ToCodestream(int decompositionLevels, bool colourTransform, ushort? imfProfile = null) {
    if (this.Planes.Length == 0)
      throw new InvalidDataException("A JPEG 2000 picture needs a component.");

    foreach (var plane in this.Planes)
      if (plane.Precision != this.Planes[0].Precision || plane.Samples.Length != plane.Width * plane.Height
          || plane.Width != Jp2Math.CeilDiv(this.Width, plane.Dx) || plane.Height != Jp2Math.CeilDiv(this.Height, plane.Dy))
        throw new InvalidDataException("JPEG 2000 components need one precision and the size their sub-sampling gives.");

    return Jpeg2000Writer.ToCodestreamBytes(this, decompositionLevels, colourTransform, highThroughput: false, imfProfile);
  }
}
