using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace Hawkynt.FileFormats.Video.Tests;

/// <summary>Films of Wing Commander III built chunk by chunk, without the code under test.</summary>
internal static class Wc3MveFilms {

  public static byte[] Chunk(string name, params byte[] data) {
    var size = new byte[4];
    BinaryPrimitives.WriteInt32BigEndian(size, data.Length);
    return [.. name.Select(static c => (byte)c), .. size, .. data, .. new byte[data.Length & 1]];
  }

  public static byte[] U32(params int[] values) => [.. values.SelectMany(static v => BitConverter.GetBytes(v))];

  /// <summary>A stored palette of grey values that begin at <paramref name="first"/>.</summary>
  public static byte[] Palette(int first) => [.. Enumerable.Range(0, 768).Select(i => (byte)(first + i / 3))];

  public static byte[] Form(params byte[][] chunks) {
    var body = chunks.SelectMany(static c => c).ToArray();
    var size = new byte[4];
    BinaryPrimitives.WriteInt32BigEndian(size, body.Length + 4);
    return [.. "FORM"u8, .. size, .. "MOVE"u8, .. body];
  }

  /// <summary>A picture whose codes are in a table with one more bit for each: the first is 0, the second 10, and so on.</summary>
  public static byte[] Picture(byte[] codes, byte[] sizes, byte[] vectors, byte[] colors) {
    var used = codes.Distinct().ToArray();
    var table = new byte[2 * used.Length];
    for (var i = 0; i < used.Length; ++i) {
      table[used.Length - 1 - i] = used[i];
      table[2 * used.Length - 1 - i] = (byte)(21 + used.Length - i);
    }

    List<bool> bits = [];
    foreach (var place in codes.Select(c => Array.IndexOf(used, c)).Append(used.Length)) {
      bits.AddRange(Enumerable.Repeat(true, place));
      if (place < used.Length)
        bits.Add(false);
    }

    var packed = new byte[(bits.Count + 7) / 8];
    for (var i = 0; i < bits.Count; ++i)
      if (bits[i])
        packed[i >> 3] |= (byte)(1 << (i & 7));

    byte[] first = [(byte)used.Length, .. table, .. packed];
    var header = new byte[8];
    header[0] = 8;
    header[2] = (byte)(8 + first.Length);
    header[4] = (byte)(vectors.Length == 0 ? 0 : 8 + first.Length + sizes.Length);
    header[6] = (byte)(colors.Length == 0 ? 0 : 8 + first.Length + sizes.Length + vectors.Length);
    return [.. header, .. first, .. sizes, .. vectors, .. colors];
  }

  /// <summary>Pixels 1 to 12, all new, in 4 columns and 3 lines.</summary>
  public static byte[] FirstPicture() => Picture([0, 9], [12], [], [0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12]);

  /// <summary>
  /// The same picture, changed: two pixels stay, one is new, two come from one to the left and one below, three are new,
  /// and four come from two to the right and two above.
  /// </summary>
  public static byte[] SecondPicture() => Picture([2, 1, 12, 0, 3, 19], [4], [0xF1, 0x2E], [0, 99, 50, 51, 52]);

  public static readonly byte[] SecondPixels = [1, 2, 99, 7, 8, 50, 51, 52, 3, 4, 5, 6];

  /// <summary>Three pictures of 4x3 in two shots and two branches, with sound, a name and two subtitles, in the order of the real films.</summary>
  public static byte[] Small() {
    byte[][] head = [Chunk("_PC_", U32(1, 0, 2)), Chunk("SOND", U32(3)), Chunk("SIZE", U32(4, 3)), Chunk("PALT", Palette(0)), Chunk("PALT", Palette(64))];
    byte[][] first = [Chunk("BRCH"), Chunk("SHOT", U32(0)), Chunk("VGA ", FirstPicture()), Chunk("AUDI", Sound(0)),
      Chunk("VGA ", SecondPicture()), Chunk("TEXT", Text("One")), Chunk("AUDI", Sound(1)), Chunk("TEXT", Text("Two"))];
    byte[][] second = [Chunk("BRCH"), Chunk("SHOT", U32(1)), Chunk("VGA ", FirstPicture()), Chunk("AUDI", Sound(2)[..1782])];
    var name = Chunk("BNAM", [.. "film"u8, 0, 0]);
    var start = 12 + head.Sum(static c => c.Length) + 16 + name.Length;
    return Form([.. head, Chunk("INDX", U32(start, start + first.Sum(static c => c.Length))), name, .. first, .. second]);
  }

  public static byte[] Sound(int seed) => [.. Enumerable.Range(0, 2940).Select(i => (byte)(i * 7 + seed))];

  /// <summary>A subtitle in three languages, each with its length and a zero.</summary>
  public static byte[] Text(string text) => [.. Enumerable.Repeat((byte[])[(byte)(text.Length + 1), .. text.Select(static c => (byte)c), 0], 3).SelectMany(static t => t)];

  /// <summary>What FFmpeg says with these arguments behind the film. Its demuxer reports the end of every film as an error, real ones included.</summary>
  public static byte[] AskFFmpeg(string path, params string[] arguments) {
    var info = new ProcessStartInfo(FFmpegOracle.ExecutablePath!) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
    foreach (var argument in (string[])["-v", "error", "-f", "wc3movie", "-i", path, .. arguments, "-"])
      info.ArgumentList.Add(argument);
    using var process = Process.Start(info)!;
    var errors = process.StandardError.ReadToEndAsync();
    using var output = new MemoryStream();
    process.StandardOutput.BaseStream.CopyTo(output);
    process.WaitForExit();
    Assert.That(process.ExitCode, Is.Zero, errors.GetAwaiter().GetResult());
    return output.ToArray();
  }
}
