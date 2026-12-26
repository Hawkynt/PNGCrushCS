using System.IO;

namespace FileFormat.Codecs.RealVideo6;

/// <summary>The header in front of every RealVideo 6 picture.</summary>
/// <remarks>
/// Field order and widths follow FFmpeg's <c>read_frame_header</c> (<c>libavcodec/rv60dec.c</c>,
/// LGPL-2.1-or-later). Bits FFmpeg skips unread are carried in <see cref="Reserved"/> so a header can
/// be written back as it was read.
/// </remarks>
internal sealed class Rv60FrameHeader {

  /// <summary>The largest width the eleven-bit field can state.</summary>
  internal const int MAX_WIDTH = 2048 * 4;

  internal required Rv60PictureType Type { get; init; }

  /// <summary>The picture's base quantiser, 0 to 63; blocks may only use 0 to 31.</summary>
  internal required int Quantiser { get; init; }

  /// <summary>Which of three rules raises the quantiser that selects code tables (<c>osvquant</c>).</summary>
  internal int TableQuantiserRule { get; init; }

  /// <summary>The 24-bit presentation time, which orders B pictures between their references.</summary>
  internal int Timestamp { get; init; }

  /// <summary>Picture width in samples, a multiple of four.</summary>
  internal required int Width { get; init; }

  /// <summary>Picture height in samples, a multiple of four.</summary>
  internal required int Height { get; init; }

  /// <summary>Whether predicted blocks may also refer to the picture before the previous one.</summary>
  internal bool TwoForwardReferences { get; init; }

  /// <summary>How each 64x64 unit states a quantiser change: none, a two-way code, or a three-bit one.</summary>
  internal int QuantiserOffsetType { get; init; }

  internal bool Deblock { get; init; }

  internal bool DeblockChroma { get; init; }

  /// <summary>The bits read past unused: two, four, one, two, one, two, one, in that order.</summary>
  internal int Reserved { get; init; }

  internal static Rv60FrameHeader Read(ref Rv60BitReader reader) {
    if (reader.ReadBits(2) != 3)
      throw new InvalidDataException("A RealVideo 6 picture header does not begin with the two set bits it must.");

    var reserved = reader.ReadBits(6);
    var type = reader.ReadBits(2);
    if (type == 3)
      throw new InvalidDataException("A RealVideo 6 picture header states picture type 3, which is not a type.");

    var quantiser = reader.ReadBits(6);
    reserved = (reserved << 3) | reader.ReadBits(3);
    var rule = reader.ReadBits(2);
    reserved = (reserved << 3) | reader.ReadBits(3);
    var timestamp = reader.ReadBits(24);
    var width = (reader.ReadBits(11) + 1) * 4;
    var height = reader.ReadBits(11) * 4;
    reserved = (reserved << 1) | reader.ReadBit();

    var twoReferences = false;
    if (type != (int)Rv60PictureType.Intra) {
      if (reader.ReadBit() != 0)
        reader.Skip(3);

      twoReferences = reader.ReadBit() != 0;
    }

    reader.ReadCode012();
    reader.ReadCode012();
    var offsetType = reader.ReadCode012();
    var deblock = reader.ReadBit() != 0;
    var deblockChroma = deblock && reader.ReadBit() == 0;

    if (reader.ReadBit() != 0) {
      var count = reader.ReadBits(2);
      if (count != 0) {
        reader.Skip(2);
        for (var i = 0; i < count; ++i)
          reader.Skip(8 * (2 << i));
      }
    }

    if (height == 0)
      throw new InvalidDataException("A RealVideo 6 picture header states a height of zero.");

    return new() {
      Type = (Rv60PictureType)type,
      Quantiser = quantiser,
      TableQuantiserRule = rule,
      Timestamp = timestamp,
      Width = width,
      Height = height,
      TwoForwardReferences = twoReferences,
      QuantiserOffsetType = offsetType,
      Deblock = deblock,
      DeblockChroma = deblockChroma,
      Reserved = reserved,
    };
  }

  /// <summary>Writes the header in the form this package's encoder uses: no extension, no optional fields.</summary>
  internal void Write(Rv60BitWriter writer) {
    writer.WriteBits(3, 2);
    writer.WriteBits(0, 6);
    writer.WriteBits((int)this.Type, 2);
    writer.WriteBits(this.Quantiser, 6);
    writer.WriteBits(0, 3);
    writer.WriteBits(this.TableQuantiserRule, 2);
    writer.WriteBits(0, 3);
    writer.WriteBits(this.Timestamp & 0xFFFFFF, 24);
    writer.WriteBits(this.Width / 4 - 1, 11);
    writer.WriteBits(this.Height / 4, 11);
    writer.WriteBit(0);
    if (this.Type != Rv60PictureType.Intra) {
      writer.WriteBit(0);
      writer.WriteBit(this.TwoForwardReferences ? 1 : 0);
    }

    writer.WriteCode012(0);
    writer.WriteCode012(0);
    writer.WriteCode012(this.QuantiserOffsetType);
    writer.WriteBit(this.Deblock ? 1 : 0);
    if (this.Deblock)
      writer.WriteBit(this.DeblockChroma ? 0 : 1);

    writer.WriteBit(0);
  }
}
