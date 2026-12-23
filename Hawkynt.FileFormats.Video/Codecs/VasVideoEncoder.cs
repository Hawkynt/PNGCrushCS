using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;
using FileFormat.Vas;

namespace FileFormat.Codecs;

/// <summary>Writes Lords of the Realm VAS frames as run-length/XOR-delta plane records or raw planes.</summary>
/// <remarks>
/// The default is the mode the original movies with external palettes use: four VGA byte planes per
/// frame, the first frame run-length coded (method 0) with the plane's two most useful fill colours,
/// every later plane in whichever of method 0 and the XOR delta against the previous plane (method 1)
/// is smaller. A stream whose container header asks for mode 1 gets raw planes, as the movies with an
/// embedded palette store them. VAS keeps one palette for the whole file, so all pictures together may
/// use at most 256 colours, each exactly representable by a six-bit VGA DAC. The original engine draws
/// on the 320x200 screen; larger pictures are refused.
/// </remarks>
[VerifiedBy(ConformanceOracle.None)]
public sealed class VasVideoEncoder : IVideoCodecEncoder<VasVideoEncoder> {

  private const int _MAX_RECORD = ushort.MaxValue;
  private readonly MediaStreamInfo _source;
  private readonly IndexedPictureMapper _mapper;
  private readonly int _planeSize;
  private readonly bool _raw;
  private byte[]? _previous;

  private VasVideoEncoder(MediaStreamInfo stream, bool raw) {
    this._source = stream;
    this._raw = raw;
    this._planeSize = stream.Width / 4 * stream.Height;
    this._mapper = new(stream.Width, stream.Height, CodecName, sixBit: true, recycle: false);
  }

  public static string CodecName => VasVideoDecoder.CodecName;
  public static CodecTag Codec => VasContainer.Codec;
  public static bool Accepts(MediaStreamInfo stream) => VasVideoDecoder.Accepts(stream);

  public static VasVideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Width is <= 0 or > VasContainer.ScreenWidth || stream.Height is <= 0 or > VasContainer.ScreenHeight
        || stream.Width % 4 != 0 || stream.BitsPerPixel is not (0 or 8))
      throw new NotSupportedException("VAS pictures are palette indices of at most 320x200 with a width divisible by four.");

    var header = stream.ContainerPrivateData.Span;
    var raw = header.Length == VasContainer.HeaderSize && BinaryPrimitives.ReadUInt16LittleEndian(header) == 1;
    return new(stream, raw);
  }

  /// <summary>Describes the stream; the palette is the one the pictures encoded so far use.</summary>
  public MediaStreamInfo DescribeStream() {
    var header = new byte[VasContainer.HeaderSize];
    var source = this._source.ContainerPrivateData.Span;
    if (source.Length == header.Length)
      source.CopyTo(header);
    BinaryPrimitives.WriteUInt16LittleEndian(header, (ushort)(this._raw ? 1 : 0));
    if (source.Length != header.Length) {
      // The original full-screen movies with plane records leave the geometry zero.
      var screen = !this._raw && this._source.Width == VasContainer.ScreenWidth && this._source.Height == VasContainer.ScreenHeight;
      BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(8), (ushort)(screen ? 0 : this._source.Width));
      BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(10), (ushort)(screen ? 0 : this._source.Height));
    }

    return new() {
      Index = this._source.Index, Kind = MediaStreamKind.Video, Codec = Codec, CodecId = "vas",
      Width = this._source.Width, Height = this._source.Height, BitsPerPixel = 8,
      DeclaredFrameCount = this._source.DeclaredFrameCount,
      CodecPrivateData = this._mapper.SixBitPalette(), ContainerPrivateData = header,
      Language = this._source.Language, Name = this._source.Name,
    };
  }

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    var indices = this._mapper.Map(frame);
    var planes = new byte[indices.Length];
    for (var p = 0; p < 4; ++p)
      for (var i = 0; i < this._planeSize; ++i)
        planes[p * this._planeSize + i] = indices[i * 4 + p];

    if (this._raw) {
      packet = new(this._source.Index, planes, presentationTimestamp, presentationTimestamp, IsKeyFrame: true);
      this._previous = planes;
      return true;
    }

    using var output = new MemoryStream();
    var intra = true;
    Span<byte> header = stackalloc byte[8];
    for (var p = 0; p < 4; ++p) {
      var plane = planes.AsSpan(p * this._planeSize, this._planeSize);
      var (fill1, fill2) = _FillColours(plane);
      var best = _Runs(plane, fill1, fill2);
      byte method = 0;
      if (this._previous is { } previous) {
        var delta = _Delta(plane, previous.AsSpan(p * this._planeSize, this._planeSize));
        if (delta.Length < best.Length) {
          best = delta;
          method = 1;
          fill1 = fill2 = 0;
          intra = false;
        }
      }

      if (best.Length + 8 > _MAX_RECORD)
        throw new NotSupportedException("VAS plane record exceeds its 16-bit size field.");
      BinaryPrimitives.WriteUInt16LittleEndian(header, (ushort)(best.Length + 8));
      BinaryPrimitives.WriteUInt16LittleEndian(header[2..], (ushort)this._planeSize);
      header[4] = fill1;
      header[5] = fill2;
      BinaryPrimitives.WriteUInt16LittleEndian(header[6..], method);
      output.Write(header);
      output.Write(best);
    }

    this._previous = planes;
    packet = new(this._source.Index, output.ToArray(), presentationTimestamp, presentationTimestamp, IsKeyFrame: intra);
    return true;
  }

  // The two fill colours are the values whose runs of two or more save the most bytes when a
  // one-byte fill replaces a two-byte explicit run.
  private static (byte, byte) _FillColours(ReadOnlySpan<byte> plane) {
    Span<int> savings = stackalloc int[256];
    savings.Clear();
    var at = 0;
    while (at < plane.Length) {
      var run = _Run(plane, at);
      if (run >= 2)
        ++savings[plane[at]];
      at += run;
    }

    var first = 0;
    for (var v = 1; v < 256; ++v)
      if (savings[v] > savings[first])
        first = v;
    var second = first == 0 ? 1 : 0;
    for (var v = 0; v < 256; ++v)
      if (v != first && savings[v] > savings[second])
        second = v;
    return ((byte)first, (byte)second);
  }

  // Method 0: the top two bits select a run of the next byte (0), of fill colour 1 (1) or 2 (2), or
  // literals (3); the low six bits are the count minus one.
  private static byte[] _Runs(ReadOnlySpan<byte> plane, byte fill1, byte fill2) {
    using var output = new MemoryStream(plane.Length / 2 + 16);
    var at = 0;
    while (at < plane.Length) {
      var run = _Run(plane, at);
      var value = plane[at];
      if (value == fill1 || value == fill2) {
        output.WriteByte((byte)((value == fill1 ? 0x40 : 0x80) | (run - 1)));
        at += run;
        continue;
      }
      if (run >= 3) {
        output.WriteByte((byte)(run - 1));
        output.WriteByte(value);
        at += run;
        continue;
      }

      var start = at++;
      while (at < plane.Length && at - start < 64 && plane[at] != fill1 && plane[at] != fill2 && _Run(plane, at) < 3)
        ++at;
      output.WriteByte((byte)(0xC0 | (at - start - 1)));
      output.Write(plane[start..at]);
    }

    return output.ToArray();
  }

  // Method 1: little-endian 16-bit operations, the top bit set for that many XOR bytes against the
  // previous plane, clear for that many unchanged bytes; the low fifteen bits are the count minus one.
  // Unchanged gaps of up to two bytes are cheaper as zero XOR bytes than as a skip operation.
  private static byte[] _Delta(ReadOnlySpan<byte> plane, ReadOnlySpan<byte> previous) {
    using var output = new MemoryStream();
    var at = 0;
    while (at < plane.Length) {
      var changed = at;
      while (changed < plane.Length && plane[changed] == previous[changed] && changed - at < 0x8000)
        ++changed;
      if (changed > at) {
        _WriteOperation(output, changed - at, xor: false);
        at = changed;
        continue;
      }

      var end = at;
      while (end < plane.Length && end - at < 0x8000) {
        if (plane[end] != previous[end]) {
          ++end;
          continue;
        }
        var gap = end;
        while (gap < plane.Length && gap - end < 3 && plane[gap] == previous[gap])
          ++gap;
        if (gap - end >= 3 || gap == plane.Length || gap - at > 0x8000)
          break;
        end = gap;
      }
      _WriteOperation(output, end - at, xor: true);
      for (var i = at; i < end; ++i)
        output.WriteByte((byte)(plane[i] ^ previous[i]));
      at = end;
    }

    return output.ToArray();
  }

  private static void _WriteOperation(MemoryStream output, int count, bool xor) {
    var operation = (count - 1) | (xor ? 0x8000 : 0);
    output.WriteByte((byte)operation);
    output.WriteByte((byte)(operation >> 8));
  }

  private static int _Run(ReadOnlySpan<byte> plane, int at) {
    var count = 1;
    while (at + count < plane.Length && count < 64 && plane[at + count] == plane[at])
      ++count;
    return count;
  }
}
