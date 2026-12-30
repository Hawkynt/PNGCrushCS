using System;
using System.Buffers.Binary;
using FileFormat.Bmp;
using FileFormat.Png;

namespace FileFormat.Emf;

/// <summary>Assembles EMF file bytes from pixel data.</summary>
/// <remarks>
/// An opaque picture is one bitmap record. For one with transparent places EMF+ records come
/// first, which carry the opacity; a program that knows them passes over the bitmap record then.
/// </remarks>
public static class EmfWriter {

  private const uint _EMR_HEADER = 1;
  private const uint _EMF_SIGNATURE = 0x464D4520;
  private const uint _EMF_VERSION = 0x00010000;
  private const int _HEADER_RECORD_SIZE = EmfHeaderRecord.StructSize;
  private const uint _EMR_STRETCHDIBITS = 81;
  private const uint _EMR_EOF = 14;
  private const int _EOF_RECORD_SIZE = 20;
  private const int _BITMAPINFOHEADER_SIZE = BitmapInfoHeader.StructSize;
  private const int _STRETCHDIBITS_FIXED_SIZE = EmfStretchDiBitsRecord.StructSize;

  public static byte[] ToBytes(EmfFile file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.HasAlpha)
      return Assemble(file.PixelData, file.Width, file.Height);

    var flat = new byte[file.Width * file.Height * 3];
    for (int from = 0, to = 0; to < flat.Length; from += 4, to += 3) {
      var alpha = file.PixelData[from + 3];
      for (var i = 0; i < 3; ++i)
        flat[to + i] = (byte)((file.PixelData[from + i] * alpha + 255 * (255 - alpha) + 127) / 255);
    }

    return Assemble(flat, file.Width, file.Height, _Plus(file));
  }

  /// <summary>The comment record that shows the picture by EMF+ records.</summary>
  private static byte[] _Plus(EmfFile file) {
    const uint version = 0xDBC01002; // graphics version 1.1
    var picture = PngWriter.ToBytes(PngFile.FromRawImage(EmfFile.ToRawImage(file)));
    var room = picture.Length + 3 & ~3;
    var records = 28 + 12 + 28 + room + 16 + 12 + 12 + 52 + 12;
    var result = new byte[16 + records];
    var at = 0;
    Put(EmfRecord.Comment, (uint)result.Length, (uint)records + 4, 0x2B464D45);

    Record(EmfPlusRecord.Header, 1, 16);
    Put(version, 1, 96, 96);

    // A bitmap as a file of its own, whose size and format it states itself.
    Record(EmfPlusRecord.Object, 5 << 8, 28 + room);
    Put(version, 1, 0, 0, 0, 0, 1);
    picture.CopyTo(result, at);
    at += room;

    // Measured in pixels, without mixing neighbours, and pixels begin at whole numbers.
    Record(EmfPlusRecord.SetPageTransform, 2, 4);
    Put(BitConverter.SingleToUInt32Bits(1));
    Record(EmfPlusRecord.SetInterpolationMode, 5, 0);
    Record(EmfPlusRecord.SetPixelOffsetMode, 4, 0);

    Record(EmfPlusRecord.DrawImage, 0, 40);
    var (width, height) = (BitConverter.SingleToUInt32Bits(file.Width), BitConverter.SingleToUInt32Bits(file.Height));
    Put(0xFFFFFFFF, 2, 0, 0, width, height, 0, 0, width, height);
    Record(EmfPlusRecord.EndOfFile, 0, 0);
    return result;

    void Record(ushort type, int flags, int size) => Put(type | (uint)flags << 16, (uint)size + 12, (uint)size);

    void Put(params ReadOnlySpan<uint> values) {
      foreach (var value in values) {
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(at), value);
        at += 4;
      }
    }
  }

  internal static byte[] Assemble(byte[] pixelData, int width, int height, ReadOnlySpan<byte> plus = default) {
    var srcStride = width * 3;
    var dstStride = (width * 3 + 3) & ~3;
    var dibPixelSize = dstStride * height;
    var stretchRecordSize = _STRETCHDIBITS_FIXED_SIZE + _BITMAPINFOHEADER_SIZE + dibPixelSize;
    var totalSize = _HEADER_RECORD_SIZE + plus.Length + stretchRecordSize + _EOF_RECORD_SIZE;

    var result = new byte[totalSize];
    var span = result.AsSpan();

    // --- EMR_HEADER record ---
    var headerRecord = new EmfHeaderRecord(
      RecordType: _EMR_HEADER,
      RecordSize: (uint)_HEADER_RECORD_SIZE,
      BoundsLeft: 0,
      BoundsTop: 0,
      BoundsRight: width - 1,
      BoundsBottom: height - 1,
      FrameLeft: 0,
      FrameTop: 0,
      FrameRight: (int)Math.Round(width * 2540 / 96.0),
      FrameBottom: (int)Math.Round(height * 2540 / 96.0),
      Signature: _EMF_SIGNATURE,
      Version: _EMF_VERSION,
      FileSize: (uint)totalSize,
      RecordCount: plus.IsEmpty ? 3u : 4u,
      NumHandles: 1,
      Reserved: 0
    );
    headerRecord.WriteTo(span);

    // The device, by whose pixels and millimetres the frame is measured: exactly 96 pixels to the inch.
    foreach (var (at, value) in (ReadOnlySpan<(int, int)>)[(72, 9600), (76, 9600), (80, 2540), (84, 2540)])
      BinaryPrimitives.WriteInt32LittleEndian(span[at..], value);

    plus.CopyTo(span[_HEADER_RECORD_SIZE..]);

    // --- EMR_STRETCHDIBITS record ---
    var stretchOffset = _HEADER_RECORD_SIZE + plus.Length;
    var stretchRecord = new EmfStretchDiBitsRecord(
      RecordType: _EMR_STRETCHDIBITS,
      RecordSize: (uint)stretchRecordSize,
      BoundsLeft: 0,
      BoundsTop: 0,
      BoundsRight: width - 1,
      BoundsBottom: height - 1,
      XDest: 0,
      YDest: 0,
      XSrc: 0,
      YSrc: 0,
      CxSrc: width,
      CySrc: height,
      OffBmiSrc: (uint)_STRETCHDIBITS_FIXED_SIZE,
      CbBmiSrc: (uint)_BITMAPINFOHEADER_SIZE,
      OffBitsSrc: (uint)(_STRETCHDIBITS_FIXED_SIZE + _BITMAPINFOHEADER_SIZE),
      CbBitsSrc: (uint)dibPixelSize,
      UsageSrc: 0,
      DwRop: 0x00CC0020,
      CxDest: width,
      CyDest: height
    );
    stretchRecord.WriteTo(span[stretchOffset..]);

    // BITMAPINFOHEADER
    var bmiOffset = stretchOffset + _STRETCHDIBITS_FIXED_SIZE;
    var bih = new BitmapInfoHeader(_BITMAPINFOHEADER_SIZE, width, height, 1, 24, 0, dibPixelSize, 0, 0, 0, 0);
    bih.WriteTo(span[bmiOffset..]);

    // Pixel data: convert top-down RGB24 to bottom-up BGR with padding
    var pixelOffset = bmiOffset + _BITMAPINFOHEADER_SIZE;
    for (var y = 0; y < height; ++y) {
      var srcRow = height - 1 - y; // bottom-up: first BMP row = last image row
      var srcOff = srcRow * srcStride;
      var dstOff = pixelOffset + y * dstStride;

      for (var x = 0; x < width; ++x) {
        var si = srcOff + x * 3;
        var di = dstOff + x * 3;
        // RGB to BGR
        result[di] = pixelData[si + 2];
        result[di + 1] = pixelData[si + 1];
        result[di + 2] = pixelData[si];
      }
    }

    // --- EMR_EOF record ---
    var eofOffset = stretchOffset + stretchRecordSize;
    var eofRecord = new EmfEofRecord(
      RecordType: _EMR_EOF,
      RecordSize: (uint)_EOF_RECORD_SIZE,
      NumPalEntries: 0,
      OffPalEntries: 0,
      SizeLast: (uint)_EOF_RECORD_SIZE
    );
    eofRecord.WriteTo(span[eofOffset..]);

    return result;
  }
}
