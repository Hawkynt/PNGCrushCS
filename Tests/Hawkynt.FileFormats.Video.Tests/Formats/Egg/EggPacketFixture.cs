using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Egg;

/// <summary>Test-only container assembly; does not encode or validate pictures.</summary>
internal static class EggPacketFixture {

  internal static byte[] Assemble(IEnumerable<CodedPacket> packets) {
    ArgumentNullException.ThrowIfNull(packets);
    using var output = new MemoryStream();
    output.SetLength(2048);
    output.Position = 2048;
    uint count = 0;
    foreach (var packet in packets) {
      if (packet.StreamIndex != 0 || packet.Data.Length != 20480)
        throw new InvalidDataException("EGG fixtures require complete 20480-byte packets from video stream zero.");

      output.Write(packet.Data.Span);
      ++count;
    }

    var header = output.GetBuffer().AsSpan(0, 12);
    "EGG\0"u8.CopyTo(header);
    BinaryPrimitives.WriteUInt32BigEndian(header[4..], 0x350);
    BinaryPrimitives.WriteUInt32BigEndian(header[8..], count);
    return output.ToArray();
  }
}
