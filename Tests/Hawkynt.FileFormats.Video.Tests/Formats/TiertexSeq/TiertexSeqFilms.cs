using System;
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace Hawkynt.FileFormats.Video.Tests;

/// <summary>Tiertex SEQ films built field by field, without the writer under test.</summary>
internal static class TiertexSeqFilms {

  public const int Chunk = 6144;

  /// <summary>Three chunks of sound after the lead-in. Picture 0 is shown in the first, picture 1, whose data begins in the same chunk, in the last.</summary>
  public static byte[] Small() {
    var file = new byte[Chunk * 104];
    _U16(file, 256, 192);
    _U16(file, 258, 3800);
    for (var i = 1; i < 104; ++i) {
      var chunk = file.AsSpan(i * Chunk, Chunk);
      chunk.Slice(4, 4).Fill(255);
      _U16(chunk, 14, i <= 100 ? 16 : 1780);
      if (i <= 100)
        continue;

      _U16(chunk, 0, 16);
      for (var k = 0; k < 1764; ++k)
        chunk[16 + k] = (byte)(k * 7 + i);
    }

    // Picture 0: 128 bytes of methods, of which the first block is raw.
    var first = file.AsSpan(101 * Chunk, Chunk);
    _U16(first, 2, 1780);
    first[1780 + 3] = 63;
    first[4] = first[5] = 0;
    _U16(first, 8, 2548);
    first[2548] = 2;
    first.Slice(2548 + 128, 64).Fill(1);
    _U16(first, 14, 2548 + 192);

    // Picture 1: 3800 bytes, 204 of them in the chunk before the one that shows it.
    var data = new byte[3800];
    data[0] = 0b11;
    data[128] = 0x89;
    data[129] = 1;
    var middle = file.AsSpan(102 * Chunk, Chunk);
    middle[5] = 1;
    _U16(middle, 8, 1780);
    data.AsSpan(0, 204).CopyTo(middle[1780..]);
    _U16(middle, 14, 1780 + 204);
    var last = file.AsSpan(103 * Chunk, Chunk);
    _U16(last, 2, 1780);
    last[1780 + 4] = 32;
    last[4] = last[5] = 1;
    _U16(last, 8, 2548);
    data.AsSpan(204).CopyTo(last[2548..]);
    _U16(last, 14, Chunk);
    return file;
  }

  /// <summary>The sound of a film as FFmpeg decodes it.</summary>
  public static short[] PlayWithFFmpeg(string path)
    => MemoryMarshal.Cast<byte, short>(Ask(path, "-map", "0:a:0", "-f", "s16le")).ToArray();

  public static byte[] Ask(string path, params string[] wanted) {
    var info = new ProcessStartInfo(FFmpegOracle.ExecutablePath!) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
    foreach (var argument in (string[])["-v", "error", "-f", "tiertexseq", "-i", path, .. wanted, "-"])
      info.ArgumentList.Add(argument);
    using var process = Process.Start(info)!;
    var errors = process.StandardError.ReadToEndAsync();
    using var output = new MemoryStream();
    process.StandardOutput.BaseStream.CopyTo(output);
    process.WaitForExit();
    Assert.That((process.ExitCode, errors.GetAwaiter().GetResult()), Is.EqualTo((0, "")));
    return output.ToArray();
  }

  private static void _U16(Span<byte> data, int at, int value) => BinaryPrimitives.WriteUInt16LittleEndian(data[at..], (ushort)value);
}
