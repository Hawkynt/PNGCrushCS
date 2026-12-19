using System;
using System.Buffers.Binary;
using System.IO;

namespace FileFormat.GodotTexture;

/// <summary>Serialises a <see cref="GodotTextureFile"/> as GST2 (Godot 4) or GDST (Godot 3).</summary>
public static class GodotTextureWriter {

  public static byte[] ToBytes(GodotTextureFile file) {
    if (file.Payloads is not { Count: > 0 })
      throw new ArgumentException("A Godot texture needs at least one payload.", nameof(file));

    using var stream = new MemoryStream();
    var word = new byte[4];
    void U32(uint value) {
      BinaryPrimitives.WriteUInt32LittleEndian(word, value);
      stream.Write(word);
    }

    void U16(int value) {
      BinaryPrimitives.WriteUInt16LittleEndian(word, checked((ushort)value));
      stream.Write(word, 0, 2);
    }

    var sized = file.DataFormat is GodotDataFormat.Png or GodotDataFormat.WebP;
    if (file.EngineVersion == 3) {
      if (file.DataFormat == GodotDataFormat.BasisUniversal)
        throw new ArgumentException("Godot 3 has no Basis Universal textures.", nameof(file));

      var formatWord = file.FormatFlags & ~(GodotTextureFile.Godot3FormatMask | GodotTextureFile.Godot3FlagPng | GodotTextureFile.Godot3FlagWebP);
      formatWord |= (uint)GodotImageFormats.ToGodot3(file.ImageFormat);
      formatWord |= file.DataFormat switch {
        GodotDataFormat.Png => GodotTextureFile.Godot3FlagPng,
        GodotDataFormat.WebP => GodotTextureFile.Godot3FlagWebP,
        _ => 0,
      };

      stream.Write("GDST"u8);
      U16(file.Width);
      U16(file.CustomWidth);
      U16(file.Height);
      U16(file.CustomHeight);
      U32(file.TextureFlags);
      U32(formatWord);
      if (sized)
        U32((uint)file.Payloads.Count);
    } else {
      if (!GodotImageFormats.IsGodot4((int)file.ImageFormat))
        throw new ArgumentException($"Godot 4 has no image format {file.ImageFormat}.", nameof(file));

      stream.Write("GST2"u8);
      U32(GodotTextureReader.Godot4Version);
      U32((uint)file.Width);
      U32((uint)file.Height);
      U32(file.FormatFlags);
      U32((uint)file.MipmapLimit);
      U32(0);
      U32(0);
      U32(0);

      var mipmaps = sized ? file.Payloads.Count - 1 : file.Mipmaps;
      U32((uint)file.DataFormat);
      U16(file.StoredWidth);
      U16(file.StoredHeight);
      U32((uint)mipmaps);
      U32((uint)file.ImageFormat);
    }

    if (file.DataFormat == GodotDataFormat.Image) {
      stream.Write(file.Payloads[0]);
      return stream.ToArray();
    }

    foreach (var payload in file.Payloads) {
      U32((uint)payload.Length);
      stream.Write(payload);
      if (file.DataFormat == GodotDataFormat.BasisUniversal)
        break;
    }

    return stream.ToArray();
  }
}
