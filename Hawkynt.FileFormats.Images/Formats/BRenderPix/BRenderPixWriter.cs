using System;
using System.Buffers.Binary;
using System.IO;
using System.Text;

namespace FileFormat.BRenderPix;

/// <summary>Writes BRender binary pixelmap files the way BRender 1.3's <c>BrPixelmapSaveMany</c> lays them out.</summary>
public static class BRenderPixWriter {

  /// <summary>The name a written colour map carries, as in the files BRender's tools produce.</summary>
  internal const string PaletteIdentifier = "palette";

  public static byte[] ToBytes(BRenderPixFile file) {
    if (file.Pixelmaps is not { Count: > 0 } maps)
      throw new ArgumentException("A BRender file needs at least one pixelmap.", nameof(file));

    using var output = new MemoryStream();
    _WriteChunk(output, BRenderPixReader.ChunkFileInfo, [0, 0, 0, (byte)BRenderPixReader.FileTypePixelmap, 0, 0, 0, (byte)BRenderPixReader.FileVersion]);
    foreach (var map in maps) {
      var bytesPerPixel = BRenderPixReader.BytesPerPixel(map.Type);
      _WriteHeader(output, map.Type, map.Width, map.Height, map.OriginX, map.OriginY, map.Identifier);
      if (map.Palette is { Length: >= 3 } palette) {
        var entries = Math.Min(palette.Length / 3, 256);
        var xrgb = new byte[entries * 4];
        for (var i = 0; i < entries; ++i)
          palette.AsSpan(i * 3, 3).CopyTo(xrgb.AsSpan(i * 4 + 1));

        _WriteHeader(output, BRenderPixelType.Rgbx888, 1, entries, 0, 0, PaletteIdentifier);
        _WritePixels(output, xrgb, entries, 4);
        _WriteChunk(output, BRenderPixReader.ChunkAddMap, []);
      }

      var size = map.Width * map.Height * bytesPerPixel;
      if (map.Pixels.Length < size)
        throw new ArgumentException($"Pixelmap \"{map.Identifier}\" holds {map.Pixels.Length} bytes; {size} are needed.", nameof(file));

      _WritePixels(output, map.Pixels.AsSpan(0, size), map.Width * map.Height, bytesPerPixel);
      _WriteChunk(output, BRenderPixReader.ChunkEnd, []);
    }

    return output.ToArray();
  }

  private static void _WriteHeader(Stream output, BRenderPixelType type, int width, int height, int originX, int originY, string identifier) {
    var name = Encoding.Latin1.GetBytes(identifier ?? string.Empty);
    var body = new byte[13 + name.Length + 1];
    body[0] = (byte)type;
    BinaryPrimitives.WriteUInt16BigEndian(body.AsSpan(1), (ushort)(width * BRenderPixReader.BytesPerPixel(type)));
    BinaryPrimitives.WriteUInt16BigEndian(body.AsSpan(3), (ushort)width);
    BinaryPrimitives.WriteUInt16BigEndian(body.AsSpan(5), (ushort)height);
    BinaryPrimitives.WriteUInt16BigEndian(body.AsSpan(7), (ushort)originX);
    BinaryPrimitives.WriteUInt16BigEndian(body.AsSpan(9), (ushort)originY);
    // Mip offset 11..12 stays zero: no mipmap levels follow.
    name.CopyTo(body, 13);
    _WriteChunk(output, BRenderPixReader.ChunkPixelmap, body);
  }

  private static void _WritePixels(Stream output, ReadOnlySpan<byte> pixels, int count, int size) {
    Span<byte> head = stackalloc byte[16];
    BinaryPrimitives.WriteUInt32BigEndian(head, BRenderPixReader.ChunkPixels);
    BinaryPrimitives.WriteUInt32BigEndian(head[4..], (uint)(8 + pixels.Length));
    BinaryPrimitives.WriteUInt32BigEndian(head[8..], (uint)count);
    BinaryPrimitives.WriteUInt32BigEndian(head[12..], (uint)size);
    output.Write(head);
    output.Write(pixels);
  }

  private static void _WriteChunk(Stream output, uint id, ReadOnlySpan<byte> body) {
    Span<byte> head = stackalloc byte[8];
    BinaryPrimitives.WriteUInt32BigEndian(head, id);
    BinaryPrimitives.WriteUInt32BigEndian(head[4..], (uint)body.Length);
    output.Write(head);
    output.Write(body);
  }
}
