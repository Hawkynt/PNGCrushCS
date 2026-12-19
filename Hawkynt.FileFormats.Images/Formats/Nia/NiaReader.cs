using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;
using FileFormat.Nie;

namespace FileFormat.Nia;

/// <summary>Reads NIA animations.</summary>
public static class NiaReader {

  /// <summary>Magic, version-and-configuration, width, height.</summary>
  public const int HeaderSize = 16;

  /// <summary>Loop count and the marker word whose top bit tells it from a frame's duration.</summary>
  public const int FooterSize = 8;

  public static ReadOnlySpan<byte> Magic => [0x6E, 0xC3, 0xAF, 0x41];

  public static NiaFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("NIA file not found.", file.FullName);

    return FromSpan(File.ReadAllBytes(file.FullName));
  }

  public static NiaFile FromStream(Stream stream) => FromSpan(StreamBytes.ReadAll(stream));

  public static NiaFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  /// <summary>The bytes a frame occupies: duration, NIE header, payload and the padding to a multiple of 8.</summary>
  public static long FrameSize(NiePixelConfig config, int width, int height) {
    var payload = (long)width * height * NieConfiguration.BytesPerPixel(config);
    return 8 + NieFile.HeaderSize + (payload + 7) / 8 * 8;
  }

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    if (header.Length < HeaderSize || !header[..4].SequenceEqual(Magic) || NieConfiguration.Parse(header[4..16]) is not { } parsed)
      return null;

    // The frame count follows from the length when the whole file is at hand, and only then.
    var frames = 1;
    var frameSize = FrameSize(parsed.Config, parsed.Width, parsed.Height);
    var body = header.Length - HeaderSize - FooterSize;
    if (body >= 0 && body % frameSize == 0 && header.Length >= HeaderSize + FooterSize && (header[^1] & 0x80) != 0)
      frames = (int)Math.Min(int.MaxValue, body / frameSize);

    return new(parsed.Width, parsed.Height, NieConfiguration.BytesPerPixel(parsed.Config) * 8,
      NieConfiguration.IsPremultiplied(parsed.Config) ? "BGRA (premultiplied)" : "BGRA", "none", frames);
  }

  public static NiaFile FromSpan(ReadOnlySpan<byte> data) {
    if (data.Length < HeaderSize + FooterSize)
      throw new InvalidDataException($"Data too small for a NIA file ({data.Length} bytes).");
    if (!data[..4].SequenceEqual(Magic))
      throw new InvalidDataException("Invalid NIA magic bytes.");
    if (NieConfiguration.Parse(data[4..16]) is not { } header)
      throw new InvalidDataException($"Not a version-1 NIA configuration: {Convert.ToHexString(data[4..8])}.");

    var frameSize = FrameSize(header.Config, header.Width, header.Height);
    var payloadSize = (long)header.Width * header.Height * NieConfiguration.BytesPerPixel(header.Config);
    var padding = (int)(frameSize - 8 - NieFile.HeaderSize - payloadSize);
    var frames = new List<NiaFrame>();
    var at = HeaderSize;
    long previous = 0;
    while (true) {
      if (data.Length - at < 8)
        throw new InvalidDataException("A NIA file ends without its footer.");

      var word = BinaryPrimitives.ReadUInt64LittleEndian(data[at..]);
      if ((word & 0x8000_0000_0000_0000) != 0) {
        if ((word >> 32) != 0x8000_0000 || data.Length - at != FooterSize)
          throw new InvalidDataException("The NIA footer is malformed or not at the end of the file.");

        return new() {
          Width = header.Width, Height = header.Height, PixelConfig = header.Config,
          LoopCount = (uint)word, Frames = frames,
        };
      }

      var duration = (long)word;
      if (duration < previous)
        throw new InvalidDataException($"NIA frame {frames.Count} ends at {duration} flicks, before the frame ahead of it ({previous}).");
      if (frameSize > data.Length - at - FooterSize)
        throw new InvalidDataException($"NIA frame {frames.Count} of {frameSize} bytes runs past the end of the file.");

      var nie = data.Slice(at + 8, (int)frameSize - 8);
      if (!nie[..4].SequenceEqual(NieFile.MagicBytes) || !nie[4..16].SequenceEqual(data[4..16]))
        throw new InvalidDataException($"NIA frame {frames.Count} is not a NIE image of the animation's configuration and size.");
      foreach (var b in nie.Slice(NieFile.HeaderSize + (int)payloadSize, padding))
        if (b != 0)
          throw new InvalidDataException($"NIA frame {frames.Count} has non-zero padding.");

      frames.Add(new(duration, NieConfiguration.ReadPixels(nie.Slice(NieFile.HeaderSize, (int)payloadSize), header.Config, header.RgbaOrder)));
      previous = duration;
      at += (int)frameSize;
    }
  }
}
