using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Codecs.Mpeg;
using FileFormat.Core;
using Band = FileFormat.Codecs.MotionWavelets.MotionWaveletsLayout.Band;
using Size = FileFormat.Codecs.MotionWavelets.MotionWaveletsLayout.Size;

namespace FileFormat.Codecs.MotionWavelets;

/// <summary>Writes the recovered MWV1 coefficient syntax using an explicitly supplied AA frame header.</summary>
/// <remarks>
/// Not a registered encoder: the opaque frame-header fields must be supplied by the caller and their
/// applicability to the new picture is not established. Only version 3/4 intra syntax is written.
/// The transform is the algebraic inverse of the documented synthesis; no vendor encoder is copied.
/// </remarks>
internal sealed class MotionWaveletsIntraWriter {

  private readonly MotionWaveletsLayout _layout;
  private readonly byte[] _header;

  private MotionWaveletsIntraWriter(MotionWaveletsLayout layout, byte[] header) {
    this._layout = layout;
    this._header = header;
  }

  internal static MotionWaveletsIntraWriter Create(MediaStreamInfo stream, ReadOnlySpan<byte> header) {
    var layout = MotionWaveletsLayout.Create(stream);
    if (layout.Version == 5)
      throw new NotSupportedException("MWV1 version 5 writing requires the unverified packed-size field.");
    if (header.Length < 16 || !header[..5].SequenceEqual(new byte[] { 255, 255, 255, 255, 0xAA })
      || BinaryPrimitives.ReadUInt32BigEndian(header[5..]) != (uint)(header.Length - 5))
      throw new InvalidDataException("MWV1 writing needs one complete AA frame-header tag.");

    return new(layout, header.ToArray());
  }

  internal byte[] Encode(RawImage frame) {
    ArgumentNullException.ThrowIfNull(frame);
    var size = this._layout.Planes[0].Sizes[0];
    if (frame.Width != size.Width || frame.Height != size.Height)
      throw new InvalidDataException("MWV1 frame geometry disagrees with the supplied stream configuration.");

    var pixels = this._layout.Packing.PlanesOf(frame);
    var planes = new float[this._layout.Planes.Length][];
    var offset = 0;
    for (var plane = 0; plane < planes.Length; ++plane) {
      var sizes = this._layout.Planes[plane].Sizes;
      var count = sizes[0].Width * sizes[0].Height;
      var values = new float[count];
      for (var i = 0; i < count; ++i)
        values[i] = pixels[offset++] - 128;
      _Analyze(values, sizes);
      planes[plane] = values;
    }

    var packet = new List<byte>(this._header);
    foreach (var band in this._layout.Bands)
      _WriteBand(packet, planes[band.Plane], this._layout.Planes[band.Plane].Sizes[0].Width, band);
    return packet.ToArray();
  }

  private static void _Analyze(float[] values, Size[] sizes) {
    var stride = sizes[0].Width;
    var work = new float[Math.Max(stride, sizes[0].Height)];
    for (var level = 0; level < sizes.Length - 1; ++level) {
      var size = sizes[level];
      for (var x = 0; x < size.Width; ++x) {
        _AnalyzeLine(values.AsSpan(x), stride, size.Height, 1f / 128f, work);
        for (var y = 0; y < size.Height; ++y)
          values[y * stride + x] = work[y];
      }
      for (var y = 0; y < size.Height; ++y) {
        var row = values.AsSpan(y * stride, size.Width);
        _AnalyzeLine(row, 1, size.Width, 1f, work);
        work.AsSpan(0, size.Width).CopyTo(row);
      }
    }
  }

  private static void _AnalyzeLine(ReadOnlySpan<float> samples, int stride, int length, float normalization, Span<float> output) {
    var pairs = length / 2;
    var lowCount = (length + 1) / 2;
    for (var i = 0; i < pairs; ++i)
      output[i] = 8f * normalization * (samples[2 * i * stride] + samples[(2 * i + 1) * stride]);
    if ((length & 1) != 0)
      output[lowCount - 1] = 16f * normalization * samples[(length - 1) * stride];

    for (var i = 0; i < pairs; ++i) {
      var previous = output[Math.Max(0, i - 1)];
      var next = output[Math.Min(lowCount - 1, i + 1)];
      output[lowCount + i] = 8f * normalization * (samples[2 * i * stride] - samples[(2 * i + 1) * stride])
        - (previous - next) / 8f;
    }
  }

  private static void _WriteBand(List<byte> packet, float[] plane, int stride, Band band) {
    packet.AddRange([255, 255, 255, 255, 0xD1]);
    var maximum = 0f;
    for (var y = 0; y < band.Height; ++y)
      for (var x = 0; x < band.Width; ++x)
        maximum = Math.Max(maximum, Math.Abs(plane[(band.Y + y) * stride + band.X + x]));

    var quantizer = 512u >> band.Scale;
    var step = 1f / 64f;
    while (maximum / step > 16000) {
      quantizer *= 2;
      step *= 2;
    }
    if (maximum < step / 2) {
      packet.Add(0);
      return;
    }

    var differential = band.X == 0 && band.Y == 0;
    packet.Add(differential ? (byte)5 : (byte)1);
    Span<byte> field = stackalloc byte[4];
    BinaryPrimitives.WriteUInt32BigEndian(field, quantizer);
    packet.AddRange(field.ToArray());

    var bits = new MpegBitWriter();
    var previous = 0;
    var run = 0;
    for (var row = 0; row < band.Height; ++row)
      for (var column = 0; column < band.Width; ++column) {
        var x = (row & 1) == 0 ? column : band.Width - 1 - column;
        var coefficient = (int)MathF.Round(plane[(band.Y + row) * stride + band.X + x] / step);
        var value = differential ? coefficient - previous : coefficient;
        previous = coefficient;
        if (value == 0) {
          if (++run == 4372) {
            _WriteRun(bits, run);
            run = 0;
          }
          continue;
        }

        _WriteRun(bits, run);
        run = 0;
        _WriteValue(bits, value);
      }
    _WriteRun(bits, run);
    packet.AddRange(bits.ToArray());
  }

  private static void _WriteRun(MpegBitWriter bits, int count) {
    if (count == 0)
      return;
    if (count <= 4) {
      MotionWaveletsCodebooks.WriteOrdinary(bits, count + 251);
      return;
    }

    var (symbol, width, minimum) = count switch {
      <= 20 => (2, 4, 5),
      <= 276 => (3, 8, 21),
      _ => (4, 12, 277),
    };
    MotionWaveletsCodebooks.WriteOrdinary(bits, symbol);
    bits.WriteBits(count - minimum, width);
  }

  private static void _WriteValue(MpegBitWriter bits, int value) {
    var magnitude = Math.Abs(value);
    if (magnitude <= 123) {
      MotionWaveletsCodebooks.WriteOrdinary(bits, value + 128);
      return;
    }

    var (symbol, width, minimum) = magnitude switch {
      <= 251 => (0, 8, 124),
      <= 2299 => (1, 12, 252),
      _ => (128, 16, 2300),
    };
    var payload = value < 0 ? value + minimum - 1 : value - minimum;
    MotionWaveletsCodebooks.WriteOrdinary(bits, symbol);
    bits.WriteBits(payload + (1 << (width - 1)), width);
  }
}
