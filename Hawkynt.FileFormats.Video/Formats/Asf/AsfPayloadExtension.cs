using System;
using System.Buffers.Binary;

namespace FileFormat.Asf;

/// <summary>A stream's declared replicated-data extension, in wire order.</summary>
/// <remarks>Native SBE identifiers and masks from VLC libasf_guid.h/libasf.h (factual
/// constants); timing layout from FFmpeg asfdec_f.c (LGPL-2.1-or-later).</remarks>
internal readonly record struct AsfPayloadExtension(Guid Id, ushort Size) {

  internal static readonly Guid TimingId = new("FD3CC02A-06DB-4CFA-801C-7212D38745E4");
  internal static readonly Guid VideoFrameId = new("DD6432CC-E229-40DB-80F6-D26328D2761F");

  internal static void Read(ReadOnlySpan<byte> data, ReadOnlySpan<AsfPayloadExtension> systems,
    long preroll, ref long? presentationTime, ref bool keyFrame) {
    foreach (var system in systems) {
      var size = (int)system.Size;
      if (size == ushort.MaxValue) {
        if (data.Length < 2)
          return;

        size = BinaryPrimitives.ReadUInt16LittleEndian(data);
        data = data[2..];
      }

      if (size > data.Length)
        return;

      var value = data[..size];
      data = data[size..];

      if (system.Id == TimingId && size >= 24) {
        var ticks = BinaryPrimitives.ReadInt64LittleEndian(value[8..]);
        presentationTime = ticks == -1 ? null : ticks / 10_000 - preroll;
      } else if (system.Id == VideoFrameId && size == 4) {
        var flags = BinaryPrimitives.ReadUInt32LittleEndian(value);
        keyFrame = (flags & 0x0F) == 0x09;
      }
    }
  }
}
