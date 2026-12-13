using System;

namespace FileFormat.CreativeCmv;

/// <summary>Geometry and three-byte words shared by the CMV header and stacked JPEG configuration.</summary>
internal static class CreativeCmvLayout {
  internal static int ReadUInt24(ReadOnlySpan<byte> data) => data[0] | data[1] << 8 | data[2] << 16;
  internal static long RoundUp(int size, int alignment) => ((long)size + alignment - 1) / alignment * alignment;
}
