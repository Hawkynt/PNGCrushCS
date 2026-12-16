using System;
using System.Buffers.Binary;
using System.IO;

namespace FileFormat.Cup;

internal static class CupPlaybackCommands {

  internal static void ValidateOfflineToil(ReadOnlySpan<byte> data, bool allowSoundWait) {
    var count = _U16(ref data);
    for (var i = 0; i < count; ++i) {
      var size = _Byte(ref data);
      if (size == 0 && _U16(ref data) == 0)
        throw new InvalidDataException("CUP TOIL has an empty command.");
      var code = (int)_Byte(ref data);
      if (code == 0)
        code = _U16(ref data);
      if (code == 7 && allowSoundWait) {
        if (data.Length < 4)
          throw new InvalidDataException("Truncated CUP TOIL sound wait.");
        var channel = BinaryPrimitives.ReadUInt32LittleEndian(data);
        data = data[4..];
        if (channel >= 8)
          throw new InvalidDataException("CUP TOIL references an invalid sound channel.");
      } else if (code != 1)
        throw new NotSupportedException($"Unsupported CUP TOIL opcode {code}.");
    }
    if (!data.IsEmpty)
      throw new InvalidDataException("Unexpected bytes after CUP TOIL commands.");
  }

  private static int _U16(ref ReadOnlySpan<byte> data) {
    if (data.Length < 2)
      throw new InvalidDataException("Truncated CUP TOIL command.");
    var result = BinaryPrimitives.ReadUInt16LittleEndian(data);
    data = data[2..];
    return result;
  }

  private static byte _Byte(ref ReadOnlySpan<byte> data) {
    if (data.IsEmpty)
      throw new InvalidDataException("Truncated CUP TOIL command.");
    var result = data[0];
    data = data[1..];
    return result;
  }
}
