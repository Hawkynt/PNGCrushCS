using System;
using System.Buffers.Binary;
using System.IO;

namespace FileFormat.FalloutFrm;

/// <summary>Writes Fallout FRM sprites: frame records packed tightly, no in-memory padding.</summary>
public static class FalloutFrmWriter {

  public static byte[] ToBytes(FalloutFrmFile file) {
    var perDirection = file.FramesPerDirection;
    if (perDirection is < 1 or > ushort.MaxValue)
      throw new InvalidDataException("An FRM needs between 1 and 65535 frames a rotation.");

    var frames = file.Frames ?? throw new InvalidDataException("An FRM needs frames.");
    if (frames.Count == 0 || frames.Count % perDirection != 0 || frames.Count / perDirection > FalloutFrmFile.RotationCount)
      throw new InvalidDataException("An FRM stores whole rotations of frames, at most six.");

    var stored = frames.Count / perDirection;
    var map = file.DirectionMap ?? new int[FalloutFrmFile.RotationCount];
    if (map.Length != FalloutFrmFile.RotationCount)
      throw new InvalidDataException("An FRM maps exactly six rotations.");

    // Rotations share frames only with the rotation before them, so the map counts up by at most one.
    for (var r = 0; r < map.Length; ++r)
      if (map[r] - (r == 0 ? 0 : map[r - 1]) is < 0 or > 1)
        throw new InvalidDataException("FRM rotations must name stored directions in order.");

    if (map[^1] != stored - 1)
      throw new InvalidDataException("Every stored FRM direction must belong to a rotation.");

    var starts = new uint[stored + 1];
    long area = 0;
    for (var i = 0; i < frames.Count; ++i) {
      if (i % perDirection == 0)
        starts[i / perDirection] = checked((uint)area);

      var frame = frames[i];
      if (frame.Width is < 0 or > ushort.MaxValue || frame.Height is < 0 or > ushort.MaxValue || frame.Pixels.Length != frame.Width * frame.Height)
        throw new InvalidDataException($"FRM frame {i} does not hold its {frame.Width}x{frame.Height} pixels.");

      area += FalloutFrmFile.FrameHeaderSize + frame.Pixels.Length;
    }

    var result = new byte[checked(FalloutFrmFile.HeaderSize + (int)area)];
    var span = result.AsSpan();
    BinaryPrimitives.WriteUInt32BigEndian(span, file.Version == 0 ? FalloutFrmFile.SupportedVersion : file.Version);
    BinaryPrimitives.WriteUInt16BigEndian(span[4..], (ushort)file.FramesPerSecond);
    BinaryPrimitives.WriteUInt16BigEndian(span[6..], (ushort)file.ActionFrame);
    BinaryPrimitives.WriteUInt16BigEndian(span[8..], (ushort)perDirection);
    for (var r = 0; r < FalloutFrmFile.RotationCount; ++r) {
      BinaryPrimitives.WriteInt16BigEndian(span[(0x0A + 2 * r)..], file.ShiftX is { Length: FalloutFrmFile.RotationCount } sx ? sx[r] : (short)0);
      BinaryPrimitives.WriteInt16BigEndian(span[(0x16 + 2 * r)..], file.ShiftY is { Length: FalloutFrmFile.RotationCount } sy ? sy[r] : (short)0);
      BinaryPrimitives.WriteUInt32BigEndian(span[(0x22 + 4 * r)..], starts[map[r]]);
    }

    BinaryPrimitives.WriteUInt32BigEndian(span[0x3A..], (uint)area);
    var at = FalloutFrmFile.HeaderSize;
    foreach (var frame in frames) {
      BinaryPrimitives.WriteUInt16BigEndian(span[at..], (ushort)frame.Width);
      BinaryPrimitives.WriteUInt16BigEndian(span[(at + 2)..], (ushort)frame.Height);
      BinaryPrimitives.WriteUInt32BigEndian(span[(at + 4)..], (uint)frame.Pixels.Length);
      BinaryPrimitives.WriteInt16BigEndian(span[(at + 8)..], frame.OffsetX);
      BinaryPrimitives.WriteInt16BigEndian(span[(at + 10)..], frame.OffsetY);
      frame.Pixels.CopyTo(span[(at + FalloutFrmFile.FrameHeaderSize)..]);
      at += FalloutFrmFile.FrameHeaderSize + frame.Pixels.Length;
    }

    return result;
  }
}
