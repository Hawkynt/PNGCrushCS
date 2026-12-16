using System;
using System.Buffers.Binary;

namespace FileFormat.Asf;

/// <summary>Validates ASF Simple Index hints for fixed-size data packets.</summary>
/// <remarks>ASF Simple Index layout and time-to-packet mapping: FFmpeg asfdec_f.c,
/// asf_tags.c (LGPL-2.1-or-later); only factual fields and identifiers are reused.</remarks>
internal static class AsfSimpleIndex {

  private static ReadOnlySpan<byte> _Id =>
    [0x90, 0x08, 0x00, 0x33, 0xB1, 0xE5, 0xCF, 0x11, 0x89, 0xF4, 0x00, 0xA0, 0xC9, 0x03, 0x49, 0xCB];

  internal static long? FindPacket(AsfContainer container, long milliseconds) {
    if (container.PacketSize <= 0 || container.MinimumPacketSize != (uint)container.PacketSize
        || container.FileId.Length != 16)
      return null;

    var packetCount = (long)(container.DataEnd - container.DataStart) / container.PacketSize;
    if (container.PacketCount > 0)
      packetCount = Math.Min(packetCount, container.PacketCount);
    if (packetCount <= 0)
      return null;

    foreach (var element in AsfObjectScanner.Walk(container.File, container.DataEnd, container.File.Length)) {
      if (!element.Is(_Id))
        continue;

      var data = element.Body.Span;
      if (data.Length < 32 || !data[..16].SequenceEqual(container.FileId.Span))
        return null;
      var interval = BinaryPrimitives.ReadUInt64LittleEndian(data[16..]);
      var maximum = BinaryPrimitives.ReadUInt32LittleEndian(data[24..]);
      var count = BinaryPrimitives.ReadUInt32LittleEndian(data[28..]);
      if (interval == 0 || maximum == 0 || count == 0 || count > (uint)((data.Length - 32) / 6))
        return null;

      var time = ((Int128)milliseconds + container.Preroll) * 10_000;
      var slot = (int)Int128.Clamp(time / interval, 0, count - 1);
      var at = 32 + slot * 6;
      var packet = BinaryPrimitives.ReadUInt32LittleEndian(data[at..]);
      var length = BinaryPrimitives.ReadUInt16LittleEndian(data[(at + 4)..]);
      if (length == 0 || length > maximum || packet >= packetCount || (long)packet + length > packetCount)
        return null;

      return packet;
    }

    return null;
  }
}
