using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using FileFormat.Dst;

namespace FileFormat.Hus;

/// <summary>Writes Husqvarna Viking HUS embroidery files.</summary>
/// <remarks>
/// The header layout is the one libembroidery's <c>writeHus</c> (zlib licence) writes and every
/// sample has: magic, record count, colour count, the four extents, the three stream offsets, eight
/// reserved bytes and a 16-bit field, then the colour indices. Moves longer than a signed byte are cut
/// into several records; each thread is stored as its nearest entry of the Husqvarna chart. The
/// streams are stored blocks of the format's compression (see <see cref="HusCompression"/>).
/// </remarks>
public static class HusWriter {

  public static byte[] ToBytes(HusFile file) {
    ArgumentNullException.ThrowIfNull(file);
    var (attributes, xs, ys) = HusStitchStreams.Encode(file.Stitches, "HUS");
    var readBack = HusStitchStreams.Replay(attributes, xs, ys);
    if (!DstRenderer.Sews(readBack))
      throw new ArgumentException("HUS needs at least one stitch.", nameof(file));

    var indices = new int[file.Threads.Count];
    for (var i = 0; i < indices.Length; ++i)
      indices[i] = StitchPicture.Nearest(file.Threads[i].Color, HusThreadChart.Colors);

    return Assemble(HusFile.Magic, attributes, xs, ys, readBack, file.Reserved, file.Unknown,
      colorCount: indices.Length, colorBlock: _Indices(indices));
  }

  private static byte[] _Indices(int[] indices) {
    var block = new byte[indices.Length * 2];
    for (var i = 0; i < indices.Length; ++i)
      BinaryPrimitives.WriteUInt16LittleEndian(block.AsSpan(i * 2), (ushort)indices[i]);
    return block;
  }

  /// <summary>Lays out the 42-byte header, the colour block and the three compressed streams; shared with VIP.</summary>
  internal static byte[] Assemble(uint magic, byte[] attributes, byte[] xs, byte[] ys, IReadOnlyList<DstStitch> readBack,
    byte[]? reserved, ushort unknown, int colorCount, byte[] colorBlock) {
    var a = HusCompression.Compress(attributes);
    var x = HusCompression.Compress(xs);
    var y = HusCompression.Compress(ys);
    var (positiveX, positiveY, negativeX, negativeY) = HusStitchStreams.Extents(readBack);

    var attributeOffset = HusFile.HeaderSize + colorBlock.Length;
    var output = new byte[attributeOffset + a.Length + x.Length + y.Length];
    var span = output.AsSpan();
    BinaryPrimitives.WriteUInt32LittleEndian(span, magic);
    BinaryPrimitives.WriteInt32LittleEndian(span[4..], attributes.Length);
    BinaryPrimitives.WriteInt32LittleEndian(span[8..], colorCount);
    BinaryPrimitives.WriteInt16LittleEndian(span[12..], positiveX);
    BinaryPrimitives.WriteInt16LittleEndian(span[14..], positiveY);
    BinaryPrimitives.WriteInt16LittleEndian(span[16..], negativeX);
    BinaryPrimitives.WriteInt16LittleEndian(span[18..], negativeY);
    BinaryPrimitives.WriteInt32LittleEndian(span[20..], attributeOffset);
    BinaryPrimitives.WriteInt32LittleEndian(span[24..], attributeOffset + a.Length);
    BinaryPrimitives.WriteInt32LittleEndian(span[28..], attributeOffset + a.Length + x.Length);
    if (reserved is { Length: 8 })
      reserved.CopyTo(span[32..]);
    BinaryPrimitives.WriteUInt16LittleEndian(span[40..], unknown);
    colorBlock.CopyTo(span[HusFile.HeaderSize..]);
    a.CopyTo(span[attributeOffset..]);
    x.CopyTo(span[(attributeOffset + a.Length)..]);
    y.CopyTo(span[(attributeOffset + a.Length + x.Length)..]);
    return output;
  }
}
