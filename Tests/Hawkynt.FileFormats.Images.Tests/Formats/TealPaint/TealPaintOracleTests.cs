using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.Core;

namespace FileFormat.TealPaint.Tests;

/// <summary>TealPoint's own paintlib, where it is built, exports what this writer wrote, and composes hand-built
/// layered and single-record pictures as this reader does.</summary>
/// <remarks>
/// <c>TEALPAINT_ORACLE</c> names the driver Tools/parity/tealpaint/build.sh makes from the unmodified vendor sources;
/// without it these are ignored. paintlib's export of a one-tile picture is the whole 160 × 160 record, so it is held
/// to the written picture inside and to padding outside.
/// </remarks>
[TestFixture]
[Category("Oracle")]
public sealed class TealPaintOracleTests {

  private static string _Oracle() {
    var path = Environment.GetEnvironmentVariable("TEALPAINT_ORACLE");
    if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
      Assert.Ignore("set TEALPAINT_ORACLE to the driver Tools/parity/tealpaint/build.sh builds");
    return path!;
  }

  /// <summary>What paintlib's export shows of one picture of a database, as width, height and RGB.</summary>
  private static (int Width, int Height, byte[] Rgb) _Export(byte[] database, int index) {
    var directory = Directory.CreateTempSubdirectory("tealpaint-oracle-");
    try {
      var db = Path.Combine(directory.FullName, "t.pdb");
      var ppm = Path.Combine(directory.FullName, "t.ppm");
      File.WriteAllBytes(db, database);
      using var process = Process.Start(new ProcessStartInfo(_Oracle(), ["export", db, index.ToString(), ppm]) { RedirectStandardError = true })!;
      Assert.That(process.WaitForExit(60_000), Is.True, "the oracle did not finish");
      Assert.That(process.ExitCode, Is.EqualTo(0), process.StandardError.ReadToEnd());
      var data = File.ReadAllBytes(ppm);
      var text = Encoding.ASCII.GetString(data, 0, 32).Split((char[])['\n', ' '], StringSplitOptions.RemoveEmptyEntries);
      var (width, height) = (int.Parse(text[1]), int.Parse(text[2]));
      return (width, height, data[^(width * height * 3)..]);
    } finally {
      directory.Delete(true);
    }
  }

  private static void _AssertShows((int Width, int Height, byte[] Rgb) export, RawImage expected, string what) {
    if ((export.Width, export.Height) == (expected.Width, expected.Height)) {
      Assert.That(export.Rgb, Is.EqualTo(expected.PixelData), what);
      return;
    }

    Assert.That((export.Width, export.Height), Is.EqualTo((160, 160)), $"{what}: only a one-tile picture exports at the record's size");
    for (var y = 0; y < export.Height; ++y)
    for (var x = 0; x < export.Width; ++x) {
      var shown = export.Rgb.AsSpan((y * export.Width + x) * 3, 3);
      if (x < expected.Width && y < expected.Height) {
        if (!shown.SequenceEqual(expected.PixelData.AsSpan((y * expected.Width + x) * 3, 3)))
          Assert.Fail($"{what}: pixel ({x}, {y}) differs");
      } else if (shown[0] < 0xF8 || shown[1] < 0xF8 || shown[2] < 0xF8) {
        Assert.Fail($"{what}: padding ({x}, {y}) is not white");
      }
    }
  }

  [TestCase(1, 75, 41)]
  [TestCase(2, 160, 160)]
  [TestCase(4, 161, 3)]
  [TestCase(8, 330, 170)]
  [TestCase(16, 401, 333)]
  public void Paintlib_ExportsWhatTheWriterWrote(int depth, int width, int height) {
    var picture = TealPaintTests.Representable(depth, width, height);

    var data = TealPaintWriter.ToBytes(TealPaintFile.FromRawImage(picture));

    _AssertShows(_Export(data, 0), picture, $"{depth}-bit {width}×{height}");
  }

  /// <summary>A record with its name replaced; everything before the name is kept.</summary>
  private static TealPaintRecord _Renamed(TealPaintRecord record, string name)
    => record with { Data = [.. record.Data.AsSpan(0, (int)record.NameOffset), .. Encoding.Latin1.GetBytes(name), 0] };

  [Test]
  public void Paintlib_ComposesLayersAsTheReaderDoes() {
    var background = TealPaintTests.Representable(8, 200, 100);
    var marks = new RawImage { Width = 200, Height = 100, Format = PixelFormat.Rgb24, PixelData = new byte[200 * 100 * 3] };
    marks.PixelData.AsSpan().Fill(255);
    for (var y = 10; y < 90; y += 3)
    for (var x = 5; x < 195; x += 2)
      marks.PixelData.AsSpan((y * 200 + x) * 3, 3).Fill(0);

    var lower = TealPaintFile.FromRawImage(background).Records;
    var upper = TealPaintFile.FromRawImage(marks).Records;
    TealPaintRecord[] records = [
      _Renamed(lower[0], "#(0,0) - 200x100 {1/2} layered"), _Renamed(lower[1], "#(1,0) - 200x100 {1/2} layered"),
      _Renamed(upper[0], "#(0,0) - 200x100 {2/2} layered"), _Renamed(upper[1], "#(1,0) - 200x100 {2/2} layered"),
    ];
    var template = TealPaintFile.FromRawImage(background);
    var data = TealPaintWriter.ToBytes(template with { Records = records });

    var ours = TealPaintFile.ToRawImage(TealPaintReader.FromBytes(data));

    Assert.That(TealPaintReader.FromBytes(data).Images.Single().Layers, Is.EqualTo(2));
    _AssertShows(_Export(data, 0), ours, "two layers");
    Assert.That(ours.PixelData.AsSpan((20 * 200 + 1) * 3, 3).ToArray(), Is.EqualTo(background.PixelData.AsSpan((20 * 200 + 1) * 3, 3).ToArray()), "white in the upper layer shows the lower one");
  }

  [Test]
  public void Paintlib_ReadsASingleRecordPictureAtTheRecordsOwnSize() {
    // An early-style record: a plain name, the record's own 75 × 41, an uncompressed 8-bit body of 76-byte rows.
    var body = new byte[76 * 41];
    for (var i = 0; i < body.Length; ++i)
      body[i] = (byte)(i % 76 < 75 ? i * 7 % 230 : 0);
    var name = "plain\0"u8.ToArray();
    var data = new byte[28 + 88 + body.Length + name.Length];
    BinaryPrimitives.WriteUInt32BigEndian(data, 28);
    BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(4), 88);
    BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(8), 28 + 88);
    BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(12), (uint)body.Length);
    BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(16), (uint)(28 + 88 + body.Length));
    BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(22), 75);
    BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(24), 41);
    BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(26), 8);
    body.CopyTo(data, 28 + 88);
    name.CopyTo(data, 28 + 88 + body.Length);
    var template = TealPaintFile.FromRawImage(TealPaintTests.Representable(8, 4, 4));
    var database = TealPaintWriter.ToBytes(template with { Records = [new TealPaintRecord(0, 0, data)] });

    var ours = TealPaintFile.ToRawImage(TealPaintReader.FromBytes(database));

    Assert.That((ours.Width, ours.Height), Is.EqualTo((75, 41)));
    _AssertShows(_Export(database, 0), ours, "single record");
  }
}
