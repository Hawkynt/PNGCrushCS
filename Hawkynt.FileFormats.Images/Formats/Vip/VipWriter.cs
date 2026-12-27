using System;
using System.Buffers.Binary;
using FileFormat.Dst;
using FileFormat.Hus;

namespace FileFormat.Vip;

/// <summary>Writes Husqvarna Viking / Pfaff VIP embroidery files.</summary>
/// <remarks>
/// The layout of the samples, which libembroidery's <c>writeVip</c> (zlib licence) also aims at:
/// the HUS header with the VIP magic, the 32-bit offset of the thread block, the scrambled colours,
/// the thread block, then the three streams as stored blocks of the HUS compression. A file read
/// here keeps its thread block; a new one gets a word of 1 per thread and no name, as the samples
/// written by Embroidermodder have.
/// </remarks>
public static class VipWriter {

  public static byte[] ToBytes(VipFile file) {
    ArgumentNullException.ThrowIfNull(file);
    var table = VipFile.ScrambleTable;
    if (file.Threads.Count * 4 > table.Length)
      throw new ArgumentException($"VIP holds at most {table.Length / 4} threads.", nameof(file));

    var (attributes, xs, ys) = HusStitchStreams.Encode(file.Stitches, "VIP");
    var readBack = HusStitchStreams.Replay(attributes, xs, ys);
    if (!DstRenderer.Sews(readBack))
      throw new ArgumentException("VIP needs at least one stitch.", nameof(file));

    var count = file.Threads.Count;
    var threadBlock = file.ThreadBlock ?? _PlainThreadBlock(count);
    var colorBlock = new byte[4 + count * 4 + threadBlock.Length];
    // Every sample points this at the name length after the per-thread words.
    BinaryPrimitives.WriteInt32LittleEndian(colorBlock, VipFile.ColorsOffset + count * 8);

    byte previous = 0;
    for (var i = 0; i < count * 4; ++i) {
      var color = file.Threads[i / 4].Color;
      var plain = (i % 4) switch {
        0 => (byte)(color >> 16),
        1 => (byte)(color >> 8),
        2 => (byte)color,
        _ => i / 4 < file.ThreadFlags.Count ? file.ThreadFlags[i / 4] : (byte)0,
      };
      previous = (byte)(plain ^ table[i] ^ previous);
      colorBlock[4 + i] = previous;
    }

    threadBlock.CopyTo(colorBlock, 4 + count * 4);
    return HusWriter.Assemble(VipFile.Magic, attributes, xs, ys, readBack, file.Reserved, file.Unknown, count, colorBlock);
  }

  private static byte[] _PlainThreadBlock(int count) {
    var block = new byte[count * 4 + 4 + 2];
    for (var i = 0; i < count; ++i)
      BinaryPrimitives.WriteInt32LittleEndian(block.AsSpan(i * 4), 1);
    return block;
  }
}
