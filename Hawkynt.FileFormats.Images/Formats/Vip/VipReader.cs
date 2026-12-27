using System;
using System.Buffers.Binary;
using System.IO;
using System.Text;
using FileFormat.Dst;
using FileFormat.Hus;

namespace FileFormat.Vip;

/// <summary>Reads Husqvarna Viking / Pfaff VIP embroidery files.</summary>
/// <remarks>
/// The header, the colour descrambling and the stream layout follow libembroidery's
/// <c>format-vip.c</c> (zlib licence); the streams are read with the HUS stream reader, which is
/// pyembroidery's reading, because a VIP and a HUS that one program exported from one design hold
/// the same records (see the tests). The block after the colours is read from the samples: one
/// 32-bit word per thread, then a 32-bit length in UTF-16 units and the name.
/// </remarks>
public static class VipReader {

  public static VipFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("VIP file not found.", file.FullName);

    return FromSpan(File.ReadAllBytes(file.FullName));
  }

  public static VipFile FromStream(Stream stream) => FromSpan(StreamBytes.ReadAll(stream));

  public static VipFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static VipFile FromSpan(ReadOnlySpan<byte> data) {
    if (data.Length < VipFile.ColorsOffset)
      throw new InvalidDataException("Data too small for a VIP header.");
    if (BinaryPrimitives.ReadUInt32LittleEndian(data) != VipFile.Magic)
      throw new InvalidDataException("Not a VIP: the file does not begin with 5D FC 90 01.");

    var recordCount = BinaryPrimitives.ReadInt32LittleEndian(data[4..]);
    var colorCount = BinaryPrimitives.ReadInt32LittleEndian(data[8..]);
    var attributeOffset = BinaryPrimitives.ReadInt32LittleEndian(data[20..]);
    var xOffset = BinaryPrimitives.ReadInt32LittleEndian(data[24..]);
    var yOffset = BinaryPrimitives.ReadInt32LittleEndian(data[28..]);

    var table = VipFile.ScrambleTable;
    if (colorCount < 0 || colorCount * 4 > table.Length)
      throw new InvalidDataException($"VIP states {colorCount} colours; the scrambling key covers {table.Length / 4}.");

    var colorsEnd = VipFile.ColorsOffset + colorCount * 4;
    if (colorsEnd > data.Length || attributeOffset < colorsEnd)
      throw new InvalidDataException("VIP colours run past the attribute stream or the end of the file.");

    var threads = new DstThread[colorCount];
    var flags = new byte[colorCount];
    var plain = new byte[colorCount * 4];
    byte previous = 0;
    for (var i = 0; i < plain.Length; ++i) {
      var stored = data[VipFile.ColorsOffset + i];
      plain[i] = (byte)(stored ^ table[i] ^ previous);
      previous = stored;
    }

    for (var i = 0; i < colorCount; ++i) {
      threads[i] = new DstThread((plain[i * 4] << 16) | (plain[i * 4 + 1] << 8) | plain[i * 4 + 2]);
      flags[i] = plain[i * 4 + 3];
    }

    var threadBlock = data[colorsEnd..attributeOffset].ToArray();
    var stitches = HusReader.ReadStreams(data, recordCount, attributeOffset, xOffset, yOffset, colorsEnd, "VIP");

    return new VipFile {
      Stitches = stitches,
      Threads = threads,
      ThreadFlags = flags,
      ThreadBlock = threadBlock,
      Name = _Name(threadBlock, colorCount),
      StatedRecordCount = recordCount,
      StatedExtents = (
        BinaryPrimitives.ReadInt16LittleEndian(data[12..]), BinaryPrimitives.ReadInt16LittleEndian(data[14..]),
        BinaryPrimitives.ReadInt16LittleEndian(data[16..]), BinaryPrimitives.ReadInt16LittleEndian(data[18..])),
      Reserved = data.Slice(32, 8).ToArray(),
      Unknown = BinaryPrimitives.ReadUInt16LittleEndian(data[40..]),
    };
  }

  /// <summary>The name after the per-thread words, or empty where the block does not hold one whole.</summary>
  private static string _Name(byte[] block, int colorCount) {
    var at = colorCount * 4;
    if (block.Length < at + 4)
      return string.Empty;

    var units = BinaryPrimitives.ReadInt32LittleEndian(block.AsSpan(at));
    if (units <= 0 || units > (block.Length - at - 4) / 2)
      return string.Empty;

    return Encoding.Unicode.GetString(block, at + 4, units * 2).TrimEnd('\0');
  }
}
