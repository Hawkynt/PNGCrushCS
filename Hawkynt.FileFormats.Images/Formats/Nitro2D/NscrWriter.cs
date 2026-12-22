using System;
using System.Buffers.Binary;

namespace FileFormat.Nitro2D;

/// <summary>Writes NSCR screens: one SCRN section, text maps in 32×32-tile panels.</summary>
public static class NscrWriter {

  public static byte[] ToBytes(NscrFile file) {
    ArgumentNullException.ThrowIfNull(file);
    if (file.Width is < 8 or > 0xFFFF || file.Height is < 8 or > 0xFFFF)
      throw new ArgumentException($"A {file.Width}×{file.Height} screen holds no whole tile or does not fit the header.", nameof(file));

    if (file.ScreenFormat is < 0 or > NscrFile.FormatAffineExtended || file.ColorMode is < 0 or > NscrFile.ColorMode256x16)
      throw new ArgumentException("Unknown screen format or colour mode.", nameof(file));

    var count = file.TilesX * file.TilesY;
    var entries = file.Entries ?? [];
    if (entries.Length != count)
      throw new ArgumentException($"A {file.TilesX}×{file.TilesY}-tile screen needs {count} entries, not {entries.Length}.", nameof(file));

    var affine = file.ScreenFormat == NscrFile.FormatAffine;
    var size = count * (affine ? 1 : 2);
    var body = new byte[0x0C + size];
    BinaryPrimitives.WriteUInt16LittleEndian(body, (ushort)file.Width);
    BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(2), (ushort)file.Height);
    BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4), (ushort)file.ColorMode);
    BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(6), (ushort)file.ScreenFormat);
    BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(8), (uint)size);
    for (var i = 0; i < count; ++i)
      if (affine) {
        if (entries[i] > 0xFF)
          throw new ArgumentException("Affine screen entries are single bytes.", nameof(file));

        body[0x0C + i] = (byte)entries[i];
      } else {
        var source = file.ScreenFormat == NscrFile.FormatText ? Panels.Position(i, file.TilesX, file.TilesY) : i;
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(0x0C + i * 2), entries[source]);
      }

    return NitroG2d.Build(NscrFile.Magic, file.Version, [("SCRN", body)]);
  }
}
