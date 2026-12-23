using System;

namespace FileFormat.Crunch;

/// <summary>Writes crunch files: the bytes as read when there are any, otherwise a fresh Binomial stream of the levels.</summary>
public static class CrunchWriter {

  public static byte[] ToBytes(CrunchFile file)
    => file.Stream.Length != 0 ? file.Stream[..] : CrunchEncoder.Pack(file);
}
