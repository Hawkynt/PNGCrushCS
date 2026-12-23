using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;
using FileFormat.Lza;

namespace FileFormat.Codecs.Lza;

/// <summary>Writes LZANIM palette records and pixel records of LZO1C and (version 2) skip blocks.</summary>
/// <remarks>
/// Lines equal to the previous picture are skipped, as the original FLI2LZA converter does; each run
/// of changed lines (short unchanged stretches between them included) becomes one block, coded as
/// LZO1C or — in version 2 — as skip/copy packets, whichever is smaller. The player starts from a
/// cleared screen, so the first picture is coded against index zero. A full six-bit VGA palette record
/// precedes the first pixel record and every pixel record whose colours changed. Lossless over the
/// palette; colours a VGA DAC cannot hold are refused.
/// </remarks>
[VerifiedBy(ConformanceOracle.None)]
public sealed class LzaVideoEncoder : IVideoCodecEncoder<LzaVideoEncoder> {

  private const int _MERGE_LINES = 2;
  private readonly MediaStreamInfo _stream;
  private readonly IndexedPictureMapper _mapper;
  private readonly byte _version;
  private readonly uint _delay;
  private readonly Queue<CodedPacket> _pending = new();
  private readonly byte[] _canvas;
  private byte[]? _palette;
  private long _frame;

  private LzaVideoEncoder(MediaStreamInfo stream, byte version, uint delay) {
    this._version = version;
    this._delay = delay;
    this._canvas = new byte[stream.Width * stream.Height];
    this._mapper = new(stream.Width, stream.Height, CodecName, sixBit: true, recycle: true);
    this._stream = new() {
      Index = stream.Index, Kind = MediaStreamKind.Video, Codec = Codec, CodecId = LzaVideoDecoder.CodecName,
      Width = stream.Width, Height = stream.Height, BitsPerPixel = 8,
      TimeBase = new Rational(1, 1000), FrameRate = new Rational(1000, (int)delay),
      DeclaredFrameCount = stream.DeclaredFrameCount, CodecPrivateData = new[] { version },
      Language = stream.Language, Name = stream.Name,
    };
  }

  public static string CodecName => LzaVideoDecoder.CodecName;
  public static CodecTag Codec => LzaContainer.Codec;
  public static bool Accepts(MediaStreamInfo stream) => LzaVideoDecoder.Accepts(stream);

  public static LzaVideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Width is <= 0 or > ushort.MaxValue || stream.Height is <= 0 or > ushort.MaxValue
        || (long)stream.Width * stream.Height > 64 * 1024 * 1024 || stream.BitsPerPixel is not (0 or 8))
      throw new NotSupportedException("LZANIM pictures are 16-bit sized palette indices within 64 Mi pixels.");

    // Version 2 unless the stream asks for the LZO-only version 1.
    var version = stream.CodecPrivateData.Length == 1 && stream.CodecPrivateData.Span[0] == 1 ? (byte)1 : (byte)2;
    var delay = 40.0;
    if (stream.FrameRate is { IsKnown: true } rate && rate.Numerator > 0)
      delay = Math.Round(1000.0 * rate.Denominator / rate.Numerator);
    if (delay is < 1 or > int.MaxValue)
      throw new NotSupportedException("LZANIM frame rate is not representable in whole milliseconds.");
    return new(stream, version, (uint)delay);
  }

  public MediaStreamInfo DescribeStream() => this._stream;

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    foreach (var produced in this._Encode(frame))
      this._pending.Enqueue(produced);
    return this._pending.TryDequeue(out packet!);
  }

  /// <summary>Yields a palette record when the colours changed, then exactly one pixel record.</summary>
  public IEnumerable<CodedPacket> EncodePackets(RawImage frame, long? presentationTimestamp) {
    foreach (var pending in this.Flush())
      yield return pending;
    foreach (var produced in this._Encode(frame))
      yield return produced;
  }

  public IEnumerable<CodedPacket> Flush() {
    while (this._pending.TryDequeue(out var packet))
      yield return packet;
  }

  private List<CodedPacket> _Encode(RawImage frame) {
    var result = new List<CodedPacket>(2);
    var indices = this._mapper.Map(frame);
    var palette = this._mapper.SixBitPalette();
    if (this._palette == null || !palette.AsSpan().SequenceEqual(this._palette)) {
      var record = new byte[3 + LzaRecord.PALETTE_SIZE];
      record[0] = 2;
      record[1] = 1;
      palette.CopyTo(record, 3);
      this._palette = palette;
      result.Add(new(this._stream.Index, record));
    }

    var timestamp = (long)this._frame++ * this._delay;
    result.Add(new(this._stream.Index, this._EncodePixels(indices), timestamp, timestamp, this._delay));
    indices.CopyTo(this._canvas, 0);
    return result;
  }

  private byte[] _EncodePixels(byte[] indices) {
    var width = this._stream.Width;
    var height = this._stream.Height;
    using var output = new MemoryStream();
    output.WriteByte(1);
    output.WriteByte(0);
    output.WriteByte(0);
    var blocks = 0;
    var cursor = 0;
    var y = 0;
    while (y < height) {
      if (_Same(indices, this._canvas, y, width)) {
        ++y;
        continue;
      }

      var end = y + 1;
      while (end < height) {
        if (!_Same(indices, this._canvas, end, width)) {
          ++end;
          continue;
        }
        var gap = end;
        while (gap < height && gap - end <= _MERGE_LINES && _Same(indices, this._canvas, gap, width))
          ++gap;
        if (gap == height || gap - end > _MERGE_LINES)
          break;
        end = gap;
      }

      if (blocks == ushort.MaxValue || y - cursor > ushort.MaxValue)
        throw new NotSupportedException("LZANIM pixel record needs more blocks or a longer skip than it can state.");
      this._WriteBlock(output, indices, y - cursor, y * width, end * width);
      ++blocks;
      cursor = end;
      y = end;
    }

    var record = output.ToArray();
    BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(1), (ushort)blocks);
    return record;
  }

  private void _WriteBlock(MemoryStream output, byte[] indices, int skipLines, int start, int end) {
    var pixels = indices.AsSpan(start, end - start);
    var lzo = Lzo1cCompressor.Compress(pixels);
    Lzo1cCompressor.Verify(pixels, lzo);
    var method = (byte)1;
    var payload = lzo;
    if (this._version == 2) {
      var sparse = _Sparse(pixels, this._canvas.AsSpan(start, end - start));
      if (sparse.Length < payload.Length) {
        method = 2;
        payload = sparse;
      }
    }

    Span<byte> header = stackalloc byte[7];
    BinaryPrimitives.WriteUInt16LittleEndian(header, (ushort)skipLines);
    if (this._version == 1)
      BinaryPrimitives.WriteUInt32LittleEndian(header[2..], (uint)payload.Length);
    else {
      header[2] = method;
      BinaryPrimitives.WriteUInt32LittleEndian(header[3..], (uint)payload.Length);
    }
    output.Write(header[..(this._version == 1 ? 6 : 7)]);
    output.Write(payload);
  }

  // Method 2: packets of a skip count and a copy count, each at most 255, then the copied pixels.
  // The block ends exactly at its last line, so the next block's line skip starts at a line boundary.
  // Single unchanged pixels between changes are cheaper copied than skipped.
  private static byte[] _Sparse(ReadOnlySpan<byte> pixels, ReadOnlySpan<byte> previous) {
    using var output = new MemoryStream();
    var at = 0;
    while (at < pixels.Length) {
      var changed = at;
      while (changed < pixels.Length && pixels[changed] == previous[changed])
        ++changed;
      var skip = changed - at;
      while (skip > byte.MaxValue || changed == pixels.Length && skip > 0) {
        var step = Math.Min(skip, byte.MaxValue);
        output.WriteByte((byte)step);
        output.WriteByte(0);
        skip -= step;
        at += step;
      }
      if (changed == pixels.Length)
        break;

      var end = changed;
      while (end < pixels.Length && end - changed < byte.MaxValue) {
        if (pixels[end] != previous[end])
          ++end;
        else if (end + 1 < pixels.Length && pixels[end + 1] != previous[end + 1] && end + 1 - changed < byte.MaxValue)
          end += 2;
        else
          break;
      }
      output.WriteByte((byte)skip);
      output.WriteByte((byte)(end - changed));
      output.Write(pixels[changed..end]);
      at = end;
    }

    return output.ToArray();
  }

  private static bool _Same(byte[] current, byte[] previous, int line, int width)
    => current.AsSpan(line * width, width).SequenceEqual(previous.AsSpan(line * width, width));
}
