using System;
using System.Buffers.Binary;
using FileFormat.Nie;

namespace FileFormat.Nia;

/// <summary>Assembles NIA bytes: header, frames (duration, NIE image, padding), footer. Always BGRA order.</summary>
public static class NiaWriter {

  public static byte[] ToBytes(NiaFile file) {
    if (file.Width < 0 || file.Height < 0)
      throw new ArgumentException($"A NIA animation of {file.Width}x{file.Height} cannot be stored.", nameof(file));

    var frames = file.Frames ?? [];
    var frameSize = NiaReader.FrameSize(file.PixelConfig, file.Width, file.Height);
    var payload = (int)((long)file.Width * file.Height * NieConfiguration.BytesPerPixel(file.PixelConfig));
    var result = new byte[checked(NiaReader.HeaderSize + frames.Count * frameSize + NiaReader.FooterSize)];
    var span = result.AsSpan();
    Span<byte> twelve = stackalloc byte[12];
    NieConfiguration.Write(twelve, file.PixelConfig, file.Width, file.Height);
    NiaReader.Magic.CopyTo(span);
    twelve.CopyTo(span[4..]);

    var at = NiaReader.HeaderSize;
    long previous = 0;
    foreach (var frame in frames) {
      if (frame.CumulativeDisplayDuration < previous)
        throw new ArgumentException("NIA cumulative display durations must not decrease.", nameof(file));
      if (frame.PixelData is not { } pixels || pixels.Length != payload)
        throw new ArgumentException($"Every frame of a {file.Width}x{file.Height} {file.PixelConfig} NIA takes {payload} bytes.", nameof(file));

      previous = frame.CumulativeDisplayDuration;
      BinaryPrimitives.WriteInt64LittleEndian(span[at..], frame.CumulativeDisplayDuration);
      NieFile.MagicBytes.CopyTo(span[(at + 8)..]);
      twelve.CopyTo(span[(at + 12)..]);
      pixels.CopyTo(span[(at + 8 + NieFile.HeaderSize)..]);
      at += (int)frameSize;
    }

    BinaryPrimitives.WriteUInt32LittleEndian(span[at..], file.LoopCount);
    BinaryPrimitives.WriteUInt32LittleEndian(span[(at + 4)..], 0x8000_0000);
    return result;
  }
}
