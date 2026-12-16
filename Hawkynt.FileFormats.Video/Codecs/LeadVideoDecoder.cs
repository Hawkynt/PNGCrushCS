using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Codecs.Dv;
using FileFormat.Codecs.Lead;
using FileFormat.Codecs.Mpeg;
using FileFormat.Codecs.Mpeg4;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Decodes LEAD MCMP intra pictures (LEAD/lead), in planar eight-bit YUV.</summary>
/// <remarks>Adapted from FFmpeg leaddec.c, copyright (c) 2023 Peter Ross, LGPL-2.1-or-later.
/// See Codecs/Lead/FORMAT.md and THIRD-PARTY-NOTICE.FFmpeg.txt.</remarks>
public sealed class LeadVideoDecoder : IVideoCodecDecoder<LeadVideoDecoder> {
  private static readonly CodecTag _Tag = CodecTag.FromCharacters("LEAD");
  private readonly int _width;
  private readonly int _height;

  private LeadVideoDecoder(int width, int height) {
    this._width = width;
    this._height = height;
  }

  public static string CodecName => "LEAD MCMP";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video && stream.Codec.EqualsIgnoringCase(_Tag);
  }

  public static LeadVideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (!Accepts(stream))
      throw new NotSupportedException("Not a LEAD MCMP video stream.");
    if (stream.Width <= 0 || stream.Height <= 0 || (long)stream.Width * stream.Height > int.MaxValue / 3)
      throw new InvalidDataException("Invalid LEAD MCMP picture dimensions.");

    return new(stream.Width, stream.Height);
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    frame = null!;
    var data = packet.Data.Span;
    if (data.IsEmpty)
      return false;
    if (data.Length < 8 || data.Length > int.MaxValue / 8)
      throw new InvalidDataException("Invalid LEAD MCMP packet length.");

    var mode = BinaryPrimitives.ReadUInt16LittleEndian(data[4..]);
    var quality = BinaryPrimitives.ReadUInt16LittleEndian(data[6..]);
    var fullChroma = mode is 0x2000 or 0x2006;
    var fields = mode is 0x1006 or 0x2006 ? 2 : 1;
    var halfLuma = mode is 6 or 0x8000;
    var overlapping = mode == 0;
    if (mode is not (0 or 6 or 0x8000 or 0x1000 or 0x1006 or 0x2000 or 0x2006))
      throw new NotSupportedException($"Unsupported LEAD MCMP frame mode 0x{mode:X4}.");

    var groupWidth = fullChroma ? 8 : 16;
    var groupHeight = fullChroma || overlapping ? 8 : 16;
    var columns = (this._width + groupWidth - 1) / groupWidth;
    var rows = (this._height + groupHeight - 1) / groupHeight / fields;
    if ((overlapping && (this._width % 16 != 0 || this._height % 8 != 0))
        || (long)rows * groupHeight * fields < this._height)
      throw new NotSupportedException($"LEAD MCMP mode 0x{mode:X4} does not describe a complete picture at these dimensions.");

    var lumaBlocks = fullChroma ? 1 : halfLuma || overlapping ? 2 : 4;
    var blocks = (long)columns * rows * fields * (lumaBlocks + 2);
    if ((data.Length - 8L) * 8 < blocks * 4)
      throw new InvalidDataException("LEAD MCMP packet is too short for the picture grid.");

    var unescaped = new byte[data.Length - 8];
    var count = 0;
    for (var i = 8; i < data.Length; ++i) {
      var value = (byte)(data[i] ^ 0x80);
      unescaped[count++] = value;
      if (value == 255 && i + 1 < data.Length && data[i + 1] == 0x80)
        ++i;
    }

    if ((long)count * 8 < blocks * 4)
      throw new InvalidDataException("Truncated LEAD MCMP entropy data.");

    var bits = new MpegBitReader(unescaped.AsSpan(0, count));
    var chromaWidth = fullChroma ? this._width : (this._width + 1) / 2;
    var chromaHeight = fullChroma ? this._height : (this._height + 1) / 2;
    var lumaLength = this._width * this._height;
    var chromaLength = chromaWidth * chromaHeight;
    var pixels = new byte[lumaLength + 2 * chromaLength];
    Span<short> predictors = stackalloc short[3];
    predictors.Clear();
    Span<int> block = stackalloc int[64];

    for (var field = 0; field < fields; ++field)
    for (var row = 0; row < rows; ++row)
    for (var column = 0; column < columns; ++column)
    for (var b = 0; b < lumaBlocks + 2; ++b) {
      var plane = b < lumaBlocks ? 0 : b - lumaBlocks + 1;
      var chroma = plane != 0;
      var chromaQuant = chroma && (fullChroma || lumaBlocks == 4);
      _DecodeBlock(ref bits, block, ref predictors[plane], chroma, chromaQuant, quality);

      var width = chroma ? chromaWidth : this._width;
      var height = chroma ? chromaHeight : this._height;
      var offset = chroma ? lumaLength + (plane - 1) * chromaLength : 0;
      var x = chroma ? column * 8 : column * groupWidth + (b & 1) * (fullChroma ? 0 : 8);
      var y = chroma ? row * (overlapping ? 4 : 8) : row * groupHeight + (b >> 1) * 8;
      var repeat = halfLuma && !chroma ? 2 : 1;

      for (var by = 0; by < 8; ++by)
      for (var duplicate = 0; duplicate < repeat; ++duplicate) {
        var targetY = field + (y + by * repeat + duplicate) * fields;
        if (targetY >= height)
          continue;
        for (var bx = 0; bx < 8 && x + bx < width; ++bx)
          pixels[offset + targetY * width + x + bx] = (byte)Math.Clamp(block[by * 8 + bx], 0, 255);
      }
    }

    frame = new() {
      Width = this._width, Height = this._height,
      Format = fullChroma ? PixelFormat.Yuv444P8 : PixelFormat.Yuv420P8,
      PixelData = pixels,
      ColorInfo = RawImageColorInfo.Bt601Limited,
    };
    return true;
  }

  private static void _DecodeBlock(ref MpegBitReader bits, scoped Span<int> block, scoped ref short predictor,
    bool chroma, bool chromaQuant, int quality) {
    block.Clear();
    var dc = chroma ? LeadTables.ChromaDc : LeadTables.LumaDc;
    var ac = chroma ? LeadTables.ChromaAc : LeadTables.LumaAc;
    var category = dc.Read(ref bits);
    predictor = unchecked((short)(predictor + _Magnitude(ref bits, category)));
    block[0] = unchecked((short)(1024 + predictor * LeadTables.QuantizeStep(chromaQuant, 0, quality)));

    for (var i = 1; i < 64; ++i) {
      var symbol = ac.Read(ref bits);
      if (symbol == 0)
        break;
      i += symbol >> 4;
      if (i >= 64)
        throw new InvalidDataException("LEAD MCMP AC run crosses the block boundary.");
      var size = symbol & 15;
      if (size == 0)
        continue;
      var position = Mpeg4Quantisation.ZigZag[i];
      block[position] = unchecked((short)(_Magnitude(ref bits, size) * LeadTables.QuantizeStep(chromaQuant, position, quality)));
    }

    DvInverseDct.Transform(block);
  }

  private static int _Magnitude(ref MpegBitReader bits, int size) {
    if (size == 0)
      return 0;
    var value = bits.ReadBits(size);
    return value < (1 << (size - 1)) ? value - ((1 << size) - 1) : value;
  }
}
