using System;
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace Hawkynt.FileFormats.Video.Tests;

/// <summary>YOP films built field by field, without the writer under test.</summary>
internal static class YopFilms {

  /// <summary>Three pictures of 4x2 pixels with two colours each, in the layout of the real films: 1024 bytes of sound, of which 920 are used, and 0xFF behind the picture.</summary>
  public static byte[] Small() {
    var file = new byte[2048 * 4];
    "YO"u8.CopyTo(file);
    new byte[] { 1, 0, 3, 0, 12, 1, 4, 0, 2, 0, 2, 16, 136, 0, 0, 0, 0, 4 }.CopyTo(file, 2);
    BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(20), 920);
    for (var i = 0; i < 3; ++i) {
      var frame = file.AsSpan(2048 * (i + 1), 2048);
      var first = (byte)(i == 1 ? 136 : 16);
      byte[] picture = i == 2 ? [0xDF, first, 0xF0] : [0xBD, first, (byte)(first + 1), (byte)(first + i)];
      BinaryPrimitives.WriteUInt32LittleEndian(frame, (uint)picture.Length);
      new byte[] { 63, 0, 0, 0, (byte)(20 * i), 63 }.CopyTo(frame[4..]);
      for (var k = 0; k < 1024; ++k)
        frame[10 + k] = (byte)(k * 7 + i);
      picture.CopyTo(frame[1034..]);
      frame[(1034 + picture.Length)..].Fill(0xFF);
    }

    return file;
  }

  /// <summary>The sound of a film as FFmpeg decodes it.</summary>
  public static short[] PlayWithFFmpeg(string path) {
    var info = new ProcessStartInfo(FFmpegOracle.ExecutablePath!) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
    foreach (var argument in new[] { "-v", "error", "-f", "yop", "-i", path, "-map", "0:a:0", "-f", "s16le", "-" })
      info.ArgumentList.Add(argument);
    using var process = Process.Start(info)!;
    var errors = process.StandardError.ReadToEndAsync();
    using var output = new MemoryStream();
    process.StandardOutput.BaseStream.CopyTo(output);
    process.WaitForExit();
    Assert.That(process.ExitCode, Is.Zero, errors.GetAwaiter().GetResult());
    return MemoryMarshal.Cast<byte, short>(output.ToArray()).ToArray();
  }
}
