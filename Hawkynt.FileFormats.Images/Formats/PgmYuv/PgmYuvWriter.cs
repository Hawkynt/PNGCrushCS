using System;
using System.Text;

namespace FileFormat.PgmYuv;

/// <summary>Writes PGMYUV pictures the way FFmpeg's encoder does.</summary>
public static class PgmYuvWriter {

  /// <summary>Writes <c>P5</c>, the width and three halves of the height, the maximum, and the samples.</summary>
  /// <remarks>FFmpeg writes the header as <c>P5\n{width} {height}\n{max}\n</c>, and so does this.</remarks>
  public static byte[] ToBytes(PgmYuvFile file) {
    if (file.Width <= 0 || file.Height <= 0 || (file.Width & 1) != 0 || (file.Height & 1) != 0)
      throw new ArgumentException($"PGMYUV needs an even width and height, not {file.Width} x {file.Height}.", nameof(file));
    if (file.MaxValue is < 1 or > 65535)
      throw new ArgumentException($"A PGMYUV maximum sample value of {file.MaxValue} is outside 1 to 65535.", nameof(file));

    var lumaCount = file.Width * file.Height;
    var chromaCount = lumaCount / 4;
    if (file.Y is null || file.U is null || file.V is null || file.Y.Length < lumaCount || file.U.Length < chromaCount || file.V.Length < chromaCount)
      throw new ArgumentException("The picture carries fewer samples than its size needs.", nameof(file));

    var header = Encoding.ASCII.GetBytes($"P5\n{file.Width} {file.Height * 3 / 2}\n{file.MaxValue}\n");
    var bytesPerSample = file.MaxValue > 255 ? 2 : 1;
    var result = new byte[header.Length + (lumaCount + chromaCount * 2) * bytesPerSample];
    header.CopyTo(result, 0);
    var at = header.Length;

    void Put(ushort sample) {
      if (bytesPerSample == 2)
        result[at++] = (byte)(sample >> 8);
      result[at++] = (byte)sample;
    }

    for (var i = 0; i < lumaCount; ++i)
      Put(file.Y[i]);

    var chromaWidth = file.Width / 2;
    for (var row = 0; row < file.Height / 2; ++row) {
      for (var x = 0; x < chromaWidth; ++x)
        Put(file.U[row * chromaWidth + x]);
      for (var x = 0; x < chromaWidth; ++x)
        Put(file.V[row * chromaWidth + x]);
    }

    return result;
  }
}
