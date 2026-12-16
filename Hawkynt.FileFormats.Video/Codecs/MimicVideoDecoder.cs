using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Codecs.Dv;
using FileFormat.Codecs.Mimic;
using FileFormat.Codecs.Mpeg;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Decodes Mimic (ML20/LM20) webcam pictures to native planar YUV 4:2:0.</summary>
/// <remarks>Converted from FFmpeg mimic.c (LGPL-2.1-or-later); see the notice beside the code.</remarks>
public sealed class MimicVideoDecoder : IVideoCodecDecoder<MimicVideoDecoder> {

  private static readonly CodecTag _Tag = CodecTag.FromCharacters("ML20");
  private static readonly CodecTag _Alias = CodecTag.FromCharacters("LM20");
  private readonly int _streamIndex;
  private int _width;
  private int _height;
  private readonly byte[][]?[] _history = new byte[16][][];
  private int _next;

  private MimicVideoDecoder(MediaStreamInfo stream) => this._streamIndex = stream.Index;

  public static string CodecName => "Mimic";

  public static bool Accepts(MediaStreamInfo stream)
    => stream.Kind == MediaStreamKind.Video && (stream.Codec.EqualsIgnoringCase(_Tag)
      || stream.Codec.EqualsIgnoringCase(_Alias) || string.Equals(stream.CodecId, "mimic", StringComparison.OrdinalIgnoreCase));

  public static MimicVideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (!Accepts(stream))
      throw new NotSupportedException("The stream is not Mimic video.");
    return new(stream);
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    if (packet.StreamIndex != this._streamIndex)
      throw new InvalidDataException("Mimic packet belongs to another stream.");

    try {
      return this._Decode(packet.Data.Span, out frame);
    } catch (InvalidDataException) {
      // A broken picture must never become a reference, nor may subsequent deltas use stale history.
      Array.Clear(this._history, 0, this._history.Length);
      throw;
    }
  }

  private bool _Decode(ReadOnlySpan<byte> data, out RawImage frame) {
    if (data.IsEmpty) {
      var previous = this._history[(this._next + 15) & 15];
      if (previous == null)
        throw new InvalidDataException("Mimic repeat requires a previous picture.");
      frame = this._Display(previous);
      return true;
    }

    if (data.Length <= 20 || ((data.Length - 20) & 3) != 0 || data.Length > 4 * 1024 * 1024)
      throw new InvalidDataException("Invalid Mimic packet length or word alignment.");
    var quality = BinaryPrimitives.ReadUInt16LittleEndian(data[2..]);
    var width = BinaryPrimitives.ReadUInt16LittleEndian(data[4..]);
    var height = BinaryPrimitives.ReadUInt16LittleEndian(data[6..]);
    var inter = BinaryPrimitives.ReadUInt32LittleEndian(data[12..]) != 0;
    var count = data[16];
    if (!MimicTables.LegalSize(width, height))
      throw new NotSupportedException($"Mimic dimensions {width}x{height} are unsupported.");
    if (this._width != 0 && (width != this._width || height != this._height))
      throw new NotSupportedException("Mimic resolution changes are unsupported.");
    if (count is < 1 or > 64)
      throw new InvalidDataException("Invalid Mimic coefficient count.");
    if (inter && this._history[(this._next + 15) & 15] == null)
      throw new InvalidDataException("Mimic inter picture requires a key picture.");

    var payload = data[20..].ToArray();
    MimicTables.SwapWords(payload);
    var bits = new MpegBitReader(payload);
    var planes = new byte[3][];
    Span<short> block = stackalloc short[64];
    for (var plane = 0; plane < 3; ++plane) {
      var chroma = plane != 0;
      var stride = chroma ? width / 2 : width;
      var rows = ((chroma ? height / 2 : height) + 7) & ~7;
      var target = planes[plane] = new byte[stride * rows];
      var scale = MimicTables.Scale(quality, chroma);
      for (var y = 0; y < rows; y += 8)
        for (var x = 0; x < stride; x += 8) {
          var offset = y * stride + x;
          var distance = 0;
          if (inter) {
            if (bits.ReadBit() != (chroma ? 1 : 0))
              distance = 1;
            else if (!chroma && bits.ReadBit() != 0) {
              distance = bits.ReadBits(4);
              if (distance == 0)
                throw new InvalidDataException("Mimic block references its own picture.");
            }
          }
          if (distance != 0) {
            var reference = this._history[(this._next - distance) & 15]
              ?? throw new InvalidDataException("Mimic block references a missing picture.");
            for (var row = 0; row < 8; ++row)
              reference[plane].AsSpan(offset + row * stride, 8).CopyTo(target.AsSpan(offset + row * stride, 8));
            continue;
          }

          block.Clear();
          block[0] = (short)(bits.ReadBits(8) << 3);
          for (var pos = 1; pos < count; ++pos) {
            var symbol = MimicTables.ReadSymbol(ref bits);
            if (symbol == 0)
              break;
            pos += symbol & 15;
            if (pos >= 64)
              throw new InvalidDataException("Mimic coefficient run exceeds the block.");
            var length = symbol >> 4;
            var amplitude = bits.ReadBits(length);
            var magnitude = (1 << length) - 1 - (amplitude >> 1);
            var value = (amplitude & 1) != 0 ? magnitude : -magnitude;
            block[MimicTables.Scan[pos]] = (short)(pos < 3 ? value * 16 : value * scale / 1001);
          }
          DvInverseDct.Put(block, target, offset, stride);
        }
    }

    this._width = width;
    this._height = height;
    this._history[this._next] = planes;
    this._next = (this._next + 1) & 15;
    frame = this._Display(planes);
    return true;
  }

  private RawImage _Display(byte[][] planes) {
    var pixels = new byte[this._width * this._height * 3 / 2];
    var offset = 0;
    foreach (var plane in new[] { 0, 2, 1 }) {
      var width = plane == 0 ? this._width : this._width / 2;
      var height = plane == 0 ? this._height : this._height / 2;
      for (var y = height - 1; y >= 0; --y) {
        planes[plane].AsSpan(y * width, width).CopyTo(pixels.AsSpan(offset, width));
        offset += width;
      }
    }
    return new() { Width = this._width, Height = this._height, Format = PixelFormat.Yuv420P8, PixelData = pixels };
  }
}
