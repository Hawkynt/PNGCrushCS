using System;
using System.Collections.Generic;
using FileFormat.Core;

namespace FileFormat.Sai2;

/// <summary>Assembles PaintTool SAI 2 documents (<c>.sai2</c>).</summary>
public static class Sai2Writer {

  private const uint _LayerId = 2;
  private const string _LayerName = "Layer1";
  private const double _DefaultDpi = 72;

  public static byte[] ToBytes(Sai2File file) {
    ArgumentNullException.ThrowIfNull(file);
    return file.Data.AsSpan().ToArray();
  }

  /// <summary>Writes a picture as a document of one layer, on a clear canvas if any of it is clear.</summary>
  internal static byte[] Assemble(RawImage image) {
    var (width, height) = (image.Width, image.Height);
    var pixels = PixelConverter.Convert(image, PixelFormat.Rgba32).PixelData.AsSpan(0, width * height * 4).ToArray();
    var hasOpacity = false;
    for (var i = 0; i < pixels.Length; i += 4) {
      hasOpacity |= pixels[i + 3] != 255;
      if (pixels[i + 3] == 0)
        pixels.AsSpan(i, 4).Clear();
    }

    var chunks = new List<(string, uint, byte[])>();
    if (Sai2Thumbnail.Write(pixels, width, height) is { } thumbnail)
      chunks.Add((Sai2Thumbnail.Tag, 0, thumbnail));
    chunks.Add((Sai2File.PictureTag, 0, Sai2Integrated.Pack(pixels, width, height, hasOpacity ? 4 : 3)));
    chunks.Add((Sai2LayerCodec.RecordTag, _LayerId, Sai2LayerCodec.WriteRecord(_LayerId, _LayerName, Sai2LayerCodec.BlocksFor(width), Sai2LayerCodec.BlocksFor(height))));
    chunks.Add((Sai2LayerCodec.PixelTag, _LayerId, Sai2LayerCodec.Pack(pixels, width, height)));
    var dpi = image.Metadata?.DpiX is > 0 and < 65536 and var known ? known : _DefaultDpi;
    return Sai2Container.Write(width, height, dpi, hasOpacity, _LayerId, chunks);
  }
}
