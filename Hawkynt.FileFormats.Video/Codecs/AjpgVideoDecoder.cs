using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.CameraRaw;
using FileFormat.Core;
using FileFormat.Jpeg;

namespace FileFormat.Codecs;

/// <summary>Decodes AJPG camera video, including its four-plane Bayer JPEG layout.</summary>
/// <remarks>
/// Packet normalization and plane weaving adapted from Jack Dunford's FFmpeg AJPG decoder
/// proposal #22917, copyright (c) 2026 Jack Dunford, LGPL-2.1-or-later.
/// JPEG entropy decoding and Bayer interpolation are provided by the image package.
/// Vendor BGR24 equivalence has not been established.
/// </remarks>
public sealed class AjpgVideoDecoder : IVideoCodecDecoder<AjpgVideoDecoder> {
  internal static readonly CodecTag Tag = CodecTag.FromCharacters("AJPG");
  internal const int MaximumPixels = 64 * 1024 * 1024;

  public static string CodecName => "AJPG camera Motion JPEG";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video && stream.Codec.EqualsIgnoringCase(Tag);
  }

  public static AjpgVideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return new();
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    frame = null!;
    var data = packet.Data.Span;
    if (data.IsEmpty)
      return false;

    ReadOnlySpan<byte> soi = [0xFF, 0xD8];
    var start = data.IndexOf(soi);
    _Require(start >= 0, "missing SOI");
    data = data[start..];

    var sof = -1;
    var scan = -1;
    var hasDht = false;
    var hasPattern = false;
    var pattern = BayerPattern.RGGB;
    var pos = 2;
    while (pos < data.Length) {
      _Require(data[pos++] == 0xFF, "invalid header marker");
      while (pos < data.Length && data[pos] == 0xFF)
        ++pos;
      _Require(pos < data.Length, "truncated marker");
      var marker = data[pos++];
      _Require(data.Length - pos >= 2, "truncated segment length");
      var length = BinaryPrimitives.ReadUInt16BigEndian(data[pos..]);
      _Require(length >= 2 && length <= data.Length - pos, "invalid segment length");
      var payload = data.Slice(pos + 2, length - 2);

      if (marker is 0xC0 or 0xC1 or 0xC2) {
        _Require(sof < 0 && payload.Length >= 6 && payload.Length == 6 + 3 * payload[5], "invalid SOF");
        sof = pos - 1;
      } else if (marker == 0xC4) {
        hasDht = true;
      } else if (marker == 0xE1 && payload.StartsWith("EPJPGBYR"u8)) {
        _Require(payload.Length >= 12, "truncated Bayer APP1");
        pattern = payload[9] switch {
          0 => BayerPattern.RGGB,
          1 => BayerPattern.GBRG,
          2 => BayerPattern.BGGR,
          3 => BayerPattern.GRBG,
          _ => throw new NotSupportedException($"AJPG Bayer pattern {payload[9]} is unknown."),
        };
        hasPattern = true;
      } else if (marker == 0xDA) {
        _Require(payload.Length >= 4 && payload.Length == 4 + 2 * payload[0], "invalid SOS");
        scan = pos - 2;
        break;
      }
      pos += length;
    }

    _Require(sof >= 0 && scan >= 0, "missing frame or scan");
    var components = data[sof + 8];
    var width = BinaryPrimitives.ReadUInt16BigEndian(data[(sof + 6)..]);
    var height = BinaryPrimitives.ReadUInt16BigEndian(data[(sof + 4)..]);
    _Require(width > 0 && height > 0 && (long)width * height <= MaximumPixels, "invalid or excessive dimensions");
    ReadOnlySpan<byte> eoi = [0xFF, 0xD9];
    _Require(data[(pos + BinaryPrimitives.ReadUInt16BigEndian(data[pos..]))..].IndexOf(eoi) >= 0, "missing EOI");

    var legacy = components == 4 && data[sof + 10] == 0x22;
    var bayer = hasPattern || legacy || !hasDht && components == 4;
    if (!bayer) {
      if (!hasDht)
        throw new NotSupportedException("AJPG ordinary JPEG without Huffman tables is not supported.");
      frame = JpegFile.ToRawImage(JpegReader.FromSpan(data));
      return true;
    }

    if (data[sof] != 0xC0 || data[sof + 3] != 8 || components != 4)
      throw new NotSupportedException("AJPG Bayer frames require four eight-bit baseline JPEG components.");
    for (var c = 0; c < 4; ++c)
      if (data[sof + 10 + c * 3] != (legacy ? 0x22 : 0x11))
        throw new NotSupportedException("AJPG Bayer frames require equal 2x2 legacy or 1x1 normalized sampling.");

    if (legacy)
      _Require((width & 1) == 0 && (height & 1) == 0, "odd legacy Bayer dimensions");
    else
      _Require((long)width * height * 4 <= MaximumPixels, "excessive normalized Bayer dimensions");

    var jpeg = data.ToArray();
    if (legacy) {
      BinaryPrimitives.WriteUInt16BigEndian(jpeg.AsSpan(sof + 4), (ushort)(height / 2));
      BinaryPrimitives.WriteUInt16BigEndian(jpeg.AsSpan(sof + 6), (ushort)(width / 2));
      for (var c = 0; c < 4; ++c)
        jpeg[sof + 10 + c * 3] = 0x11;
    }

    if (!hasDht) {
      using var restored = new MemoryStream();
      restored.Write(jpeg.AsSpan(0, scan));
      JpegMarkerWriter.WriteDht(restored, 0, 0, Table(JpegStandardTables.DcLuminanceBits, JpegStandardTables.DcLuminanceValues));
      JpegMarkerWriter.WriteDht(restored, 1, 0, Table(JpegStandardTables.AcLuminanceBits, JpegStandardTables.AcLuminanceValues));
      JpegMarkerWriter.WriteDht(restored, 0, 1, Table(JpegStandardTables.DcChrominanceBits, JpegStandardTables.DcChrominanceValues));
      JpegMarkerWriter.WriteDht(restored, 1, 1, Table(JpegStandardTables.AcChrominanceBits, JpegStandardTables.AcChrominanceValues));
      restored.Write(jpeg.AsSpan(scan));
      jpeg = restored.ToArray();
    }

    var planes = JpegManagedDecoder.DecodeToPlanes(jpeg);
    var w = checked(planes.Width * 2);
    var h = checked(planes.Height * 2);
    _Require(planes.Planes.Length == 4, "missing Bayer planes");
    var mosaic = new byte[checked(w * h)];
    for (var y = 0; y < planes.Height; ++y)
      for (var x = 0; x < planes.Width; ++x) {
        var source = y * planes.Width + x;
        var target = 2 * y * w + 2 * x;
        mosaic[target] = planes.Planes[0][source];
        mosaic[target + 1] = planes.Planes[1][source];
        mosaic[target + w] = planes.Planes[2][source];
        mosaic[target + w + 1] = planes.Planes[3][source];
      }

    frame = new() {
      Width = w, Height = h, Format = PixelFormat.Rgb24,
      PixelData = BayerDemosaic.Bilinear(mosaic, w, h, pattern),
    };
    return true;
  }

  internal static JpegHuffmanTable Table(byte[] bits, byte[] values) {
    var table = new JpegHuffmanTable { Bits = bits, Values = values };
    table.BuildTables();
    return table;
  }

  private static void _Require(bool condition, string reason) {
    if (!condition)
      throw new InvalidDataException($"AJPG: {reason}.");
  }
}
