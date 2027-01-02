using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;
using FileFormat.Jpeg;

namespace FileFormat.Codecs.Thp;

/// <summary>One picture of a THP film: the markers of a baseline JPEG, and a scan that stores 0xFF without a zero behind it.</summary>
internal static class ThpPicture {

  internal const int MaximumPixels = 64 * 1024 * 1024;
  private const string _CODEC = "THP video";
  private const int _QUALITY = 90;

  /// <summary>An MCU has six blocks, and the shortest block takes two bits.</summary>
  private const int _FEWEST_BITS_PER_MCU = 12;

  internal static readonly RawImageColorInfo Color = new() {
    Range = RawColorRange.Full, Matrix = RawMatrixCoefficients.Bt601, ChromaLocation = RawChromaLocation.Center,
  };

  internal static RawImage Decode(byte[] data) {
    BaselineYuvScan.Require(_CODEC, data is [0xFF, 0xD8, ..], "no SOI at the start");
    var quant = new JpegQuantTable?[4];
    var dc = new JpegHuffmanTable?[4];
    var ac = new JpegHuffmanTable?[4];
    JpegFrameHeader? header = null;
    var restart = 0;
    var at = 2;
    while (true) {
      BaselineYuvScan.Require(_CODEC, at < data.Length && data[at++] == 0xFF, "no marker where one has to be");
      while (at < data.Length && data[at] == 0xFF)
        ++at;
      BaselineYuvScan.Require(_CODEC, at + 3 <= data.Length, "truncated marker");
      var marker = data[at++];
      var length = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(at));
      BaselineYuvScan.Require(_CODEC, length >= 2 && length <= data.Length - at, "truncated segment");
      var start = at + 2;
      at += length;
      var payload = data.AsSpan(start, length - 2);

      switch (marker) {
        case 0xC0:
          BaselineYuvScan.Require(_CODEC, header == null && payload.Length >= 6 && payload.Length == 6 + 3 * payload[5], "invalid frame header");
          header = JpegMarkerParser.ParseSof(data, start, payload.Length, marker);
          _RequireSupported(header);
          break;
        case 0xC4:
          BaselineYuvScan.ReadHuffmanTables(_CODEC, payload, dc, ac);
          break;
        case 0xDB:
          BaselineYuvScan.ReadQuantTables(_CODEC, data, start, payload.Length, quant);
          break;
        case 0xDD:
          BaselineYuvScan.Require(_CODEC, payload.Length == 2, "invalid restart interval");
          restart = BinaryPrimitives.ReadUInt16BigEndian(payload);
          break;
        case 0xDA:
          BaselineYuvScan.Require(_CODEC, header != null, "a scan before the frame header");
          BaselineYuvScan.Require(_CODEC, payload.Length == 10 && payload[0] == 3, "expected one scan of all components");
          return _DecodeScan(data, start, at, header!, quant, dc, ac, restart);
        case >= 0xC1 and <= 0xCF:
          throw new NotSupportedException($"THP pictures are baseline JPEG; this one has the marker FF{marker:X2}.");
      }
    }
  }

  private static void _RequireSupported(JpegFrameHeader header) {
    if (header.Precision != 8 || header.Components is not [
        { HSamplingFactor: 2, VSamplingFactor: 2 }, { HSamplingFactor: 1, VSamplingFactor: 1 }, { HSamplingFactor: 1, VSamplingFactor: 1 }])
      throw new NotSupportedException("THP pictures are eight-bit YCbCr 4:2:0.");
    BaselineYuvScan.Require(_CODEC, header.Width > 0 && header.Height > 0 && (long)header.Width * header.Height <= MaximumPixels, "invalid or excessive picture size");
    var c = header.Components;
    BaselineYuvScan.Require(_CODEC, c[0].Id != c[1].Id && c[0].Id != c[2].Id && c[1].Id != c[2].Id, "two components of one name");
  }

  private static RawImage _DecodeScan(
    byte[] data, int scanHeader, int entropy, JpegFrameHeader header,
    JpegQuantTable?[] quant, JpegHuffmanTable?[] dc, JpegHuffmanTable?[] ac, int restart) {
    var scan = JpegMarkerParser.ParseSos(data, scanHeader);
    BaselineYuvScan.Require(_CODEC, scan is { SpectralStart: 0, SpectralEnd: 63, SuccessiveApproxHigh: 0, SuccessiveApproxLow: 0 }, "no baseline scan");
    var columns = (header.Width + 15) / 16;
    var rows = (header.Height + 15) / 16;
    BaselineYuvScan.Require(_CODEC, (data.Length - entropy) * 8L >= (long)columns * rows * _FEWEST_BITS_PER_MCU, "the scan is too short for the picture size");

    var planes = new[] { new byte[columns * rows * 256], new byte[columns * rows * 64], new byte[columns * rows * 64] };
    BaselineYuvScan.Decode(_CODEC, data, entropy, header, scan, quant, dc, ac, restart, null, planes, columns, rows, requireEoi: false, stuffed: false);
    return RawImageFactory.FromYuv420P8(
      header.Width, header.Height, planes[0], columns * 16, planes[1], planes[2], columns * 8, colorInfo: Color);
  }

  /// <summary>Encodes full-range BT.601 planes, 4:2:0, one behind the other.</summary>
  internal static byte[] Encode(ReadOnlySpan<byte> yuv, int width, int height) {
    var columns = (width + 15) / 16;
    var rows = (height + 15) / 16;
    var lumaSize = width * height;
    var (chromaWidth, chromaHeight) = ((width + 1) / 2, (height + 1) / 2);
    var chromaSize = chromaWidth * chromaHeight;
    var lumaQuant = JpegQuantizer.BuildQuantTable(isLuminance: true, _QUALITY);
    var chromaQuant = JpegQuantizer.BuildQuantTable(isLuminance: false, _QUALITY);
    var jpeg = JpegCoefficientWriter.Write(new() {
      Frame = new() {
        Precision = 8, Width = width, Height = height,
        Components = [
          new() { Id = 1, HSamplingFactor = 2, VSamplingFactor = 2, QuantTableId = 0 },
          new() { Id = 2, HSamplingFactor = 1, VSamplingFactor = 1, QuantTableId = 1 },
          new() { Id = 3, HSamplingFactor = 1, VSamplingFactor = 1, QuantTableId = 1 },
        ],
      },
      QuantTables = [_Table(0, lumaQuant), _Table(1, chromaQuant)],
      ComponentData = [
        _Transform(yuv[..lumaSize], width, height, columns * 2, rows * 2, lumaQuant),
        _Transform(yuv.Slice(lumaSize, chromaSize), chromaWidth, chromaHeight, columns, rows, chromaQuant),
        _Transform(yuv.Slice(lumaSize + chromaSize, chromaSize), chromaWidth, chromaHeight, columns, rows, chromaQuant),
      ],
    }, JpegMode.Baseline, optimizeHuffman: true, stripMetadata: true);
    return _FromJpeg(jpeg);
  }

  private static JpegQuantTable _Table(int id, int[] natural) {
    var zigzag = new int[64];
    for (var i = 0; i < zigzag.Length; ++i)
      zigzag[i] = natural[JpegZigZag.Order[i]];
    return new() { TableId = (byte)id, Values = zigzag };
  }

  /// <summary>The quantised blocks of one plane, whose last column and row are repeated to fill whole MCUs.</summary>
  private static JpegComponentData _Transform(ReadOnlySpan<byte> plane, int width, int height, int blocksWide, int blocksHigh, int[] quant) {
    var divisors = new JpegForwardTransform.Divisors(quant);
    var result = JpegComponentData.Allocate(blocksWide, blocksHigh);
    var stride = blocksWide * 8;
    var band = new byte[stride * 8];
    Span<int> scratch = stackalloc int[64];
    for (var row = 0; row < blocksHigh; ++row) {
      for (var y = 0; y < 8; ++y) {
        var line = band.AsSpan(y * stride, stride);
        plane.Slice(Math.Min(row * 8 + y, height - 1) * width, width).CopyTo(line);
        line[width..].Fill(line[width - 1]);
      }
      for (var column = 0; column < blocksWide; ++column)
        JpegForwardTransform.ForwardDctQuantize(
          band.AsSpan(column * 8), stride, divisors, result.Coefficients.AsSpan((row * blocksWide + column) * 64, 64), scratch);
    }
    return result;
  }

  /// <summary>Leaves out the JFIF header, which no film has, and the zeros behind 0xFF in the scan; fills up to four bytes.</summary>
  private static byte[] _FromJpeg(ReadOnlySpan<byte> jpeg) {
    var output = new MemoryStream(jpeg.Length);
    output.Write(jpeg[..2]);
    var at = 2;
    byte marker;
    do {
      marker = jpeg[at + 1];
      var length = 2 + BinaryPrimitives.ReadUInt16BigEndian(jpeg[(at + 2)..]);
      if (marker is < 0xE0 or > 0xEF)
        output.Write(jpeg.Slice(at, length));
      at += length;
    } while (marker != 0xDA);

    for (; at < jpeg.Length - 2; ++at) {
      output.WriteByte(jpeg[at]);
      if (jpeg[at] == 0xFF)
        ++at;
    }
    output.Write(jpeg[^2..]);
    while ((output.Length & 3) != 0)
      output.WriteByte(0);
    return output.ToArray();
  }
}
