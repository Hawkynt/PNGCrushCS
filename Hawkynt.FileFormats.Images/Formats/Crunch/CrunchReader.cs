using System;
using System.IO;

namespace FileFormat.Crunch;

/// <summary>Reads crunch files and transcodes them to blocks.</summary>
public static class CrunchReader {

  public static CrunchFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromSpan(File.ReadAllBytes(file.FullName));
  }

  public static CrunchFile FromStream(Stream stream) {
    ArgumentNullException.ThrowIfNull(stream);
    using var buffer = new MemoryStream();
    stream.CopyTo(buffer);
    return FromSpan(buffer.ToArray());
  }

  public static CrunchFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static CrunchFile FromSpan(ReadOnlySpan<byte> data) {
    var header = CrunchHeader.Parse(data);
    if (CrunchHeader.Crc16(data[6..header.HeaderSize]) != header.HeaderCrc)
      throw new InvalidDataException("Crunch header checksum does not match.");
    if (CrunchHeader.Crc16(data[header.HeaderSize..header.DataSize]) != header.DataCrc)
      throw new InvalidDataException("Crunch data checksum does not match.");
    if (header.Format == CrunchFormat.Dxt3)
      throw new NotSupportedException("Crunch DXT3 files are refused: neither crunch decoder transcodes them.");
    if (header.Format > CrunchFormat.Etc2AS)
      throw new InvalidDataException($"Crunch format {(int)header.Format} is unknown.");

    var bytes = data[..header.DataSize].ToArray();
    var (variant, levels) = _Transcode(bytes, header);
    return new CrunchFile {
      Width = header.Width,
      Height = header.Height,
      Format = header.Format,
      Variant = variant,
      FaceCount = header.Faces,
      Flags = header.Flags,
      UserData0 = header.UserData0,
      UserData1 = header.UserData1,
      Levels = levels,
      Stream = bytes,
    };
  }

  /// <summary>Decodes the whole file with each codec that can hold the format and keeps the one that fits.</summary>
  /// <remarks>
  /// A stream read with the wrong codec usually breaks outright — a code missing from a table, a
  /// palette index past its end, a stream that runs out. When both get through, the one that leaves
  /// fewer bytes of its streams unread wins; the right codec ends each stream within a byte.
  /// </remarks>
  private static (CrunchVariant, CrunchLevel[]) _Transcode(byte[] data, CrunchHeader header) {
    (CrunchVariant Variant, CrunchLevel[] Levels, long Unread)? best = null;
    Exception? failure = null;
    foreach (var variant in (ReadOnlySpan<CrunchVariant>)[CrunchVariant.Binomial, CrunchVariant.Unity]) {
      if (!CrunchTranscoder.Supports(variant, header.Format))
        continue;
      try {
        var transcoder = new CrunchTranscoder(data, header, variant);
        var levels = new CrunchLevel[header.Levels];
        for (var i = 0; i < levels.Length; ++i)
          levels[i] = new CrunchLevel {
            Width = Math.Max(1, header.Width >> i),
            Height = Math.Max(1, header.Height >> i),
            Faces = transcoder.UnpackLevel(i),
          };
        if (best is null || transcoder.UnreadBytes < best.Value.Unread)
          best = (variant, levels, transcoder.UnreadBytes);
        if (transcoder.UnreadBytes == 0)
          break;
      } catch (InvalidDataException exception) {
        failure ??= exception;
      }
    }

    return best is { } found
      ? (found.Variant, found.Levels)
      : throw new InvalidDataException($"Crunch stream decodes with neither the Binomial nor the Unity codec: {failure?.Message}", failure);
  }
}
