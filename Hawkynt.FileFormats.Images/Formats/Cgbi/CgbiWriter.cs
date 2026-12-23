using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using FileFormat.Png;

namespace FileFormat.Cgbi;

/// <summary>Writes Apple CgBI PNG files the way pincrush does: CgBI first, sRGB intent 0, filter None, raw deflate.</summary>
public static class CgbiWriter {

  public static byte[] ToBytes(CgbiFile file) {
    if (file.Width <= 0 || file.Height <= 0)
      throw new ArgumentException($"A CgBI PNG of {file.Width}x{file.Height} cannot be stored.", nameof(file));
    if (file.ColorType is not (PngColorType.RGB or PngColorType.RGBA))
      throw new ArgumentException($"A CgBI PNG is BGR or BGRA, not {file.ColorType}.", nameof(file));

    var stride = file.Width * file.BytesPerPixel;
    if (file.PixelData is not { } pixels || pixels.Length != (long)stride * file.Height)
      throw new ArgumentException($"A {file.Width}x{file.Height} CgBI PNG takes {(long)stride * file.Height} bytes of pixels.", nameof(file));

    var filtered = new byte[(long)(stride + 1) * file.Height];
    for (var y = 0; y < file.Height; ++y)
      pixels.AsSpan(y * stride, stride).CopyTo(filtered.AsSpan(y * (stride + 1) + 1));

    var deflated = new MemoryStream();
    using (var deflater = new DeflateStream(deflated, CompressionLevel.SmallestSize, leaveOpen: true))
      deflater.Write(filtered);

    var chunks = file.Chunks ?? [];
    var before = chunks.Where(c => c.BeforeIdat).Select(c => c.Chunk).ToList();
    if (!before.Any(c => c.Type is "sRGB" or "iCCP"))
      before.Insert(0, new PngChunk("sRGB", [0]));

    var png = PngWriter.Assemble(file.Width, file.Height, 8, file.ColorType, PngInterlaceMethod.None, deflated.ToArray(),
      null, 0, null, before, null, chunks.Where(c => !c.BeforeIdat).Select(c => c.Chunk).ToList());

    using var output = new MemoryStream();
    output.Write(png.AsSpan(0, 8));
    PngWriter.WriteChunk(output, "CgBI", file.Flags is { Length: 4 } flags ? flags : [0x50, 0x00, 0x20, 0x06]);
    output.Write(png.AsSpan(8));
    return output.ToArray();
  }
}
