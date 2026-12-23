using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using FileFormat.Core;
using FileFormat.Png;
using Hawkynt.FileFormats.Images;

namespace FileFormat.Cgbi.Tests;

/// <summary>Apple CgBI PNGs, held to stb_image's iPhone PNG decoder.</summary>
/// <remarks>
/// The three fixtures were assembled by hand from the layout (CgBI chunk first, premultiplied BGRA
/// with <c>c·a/255</c>, raw deflate split over two IDAT chunks, every PNG filter type, one of them
/// Adam7-interlaced) and their expected RGBA is stb_image's (commit 2186693, with
/// <c>stbi_convert_iphone_png_to_rgb(1)</c> and <c>stbi_set_unpremultiply_on_load(1)</c>, asked for
/// four channels). Set <c>STB_CGBI</c> to that harness (see SPEC.md) and the writer is checked by
/// it; set <c>CGBI_CORPUS</c> to the 12 dexvert samples plus cgbi-to-png's <c>cgbi-image.png</c>.
/// </remarks>
[TestFixture]
public sealed class CgbiTests {

  private const string _RGBA = "iVBORw0KGgoAAAAEQ2dCSVAAIAIr1bN/AAAADUlIRFIAAAANAAAACQgGAAAA6XqmagAAAAFzUkdCAK7OHOkAAACtSURBVGNgYGD4zwAGwg1AgpGBwfoEA4O4AwNDEVC8FSoXCpVbDJSzdGBkkAFqesLAyM4n3PDz09tGUVHr458/3alQEo3ez84gzHD+STWjPF9ow8NPqxttRBcfv/lpWgUTUBMYsPNBaDExBgZOdgYGLaC4IVROASpnA5QTBcoxM1gwNDBcY2jkk+Fy+Pb6+0EdHbmUj+/e7XHX00tQ5uNi2H5tX6O9jLbDxdfXDlbqBKVcpxep2QAAAK5JREFUeHd6Dws2mx5BbYJKwW0qBsq9YQexeiABoewGCYjcXOsT2sriDpd6iv5/7YEEhKwbJCBScxef0FQGBcQKoKYIBkatEOGGa2veNjY3Wx/fuPxOxYm66P1awIC4FVHNaBsS2nB4zerGhc2Lj89dTmRAyEPlSoByV8EBUQcMiAkMjQr2XA5PTnw/mJwslzLhxLs9Vkl6CabAgNgzYV+jn722w6ET1w66JwelfDtxeg8AYiBoTwAAABF0RVh0Q29tbWVudABoYW5kLW1hZGVmGg4KAAAAAElFTkSuQmCC";
  private const string _RGBA_ADAM7 = "iVBORw0KGgoAAAAEQ2dCSTAAIAIQ80R8AAAADUlIRFIAAAANAAAACQgGAAABnn2W/AAAAAFzUkdCAK7OHOkAAADDSURBVDWQQSgEYRTH/7PUShoxpr18sYVoVuS0M43M7M1J0W5WCtnNDZvTbooZ5UCSkyNlL2KLi5tsezJxIMuWUIqDiJNyM97M7Lz6el/v//2+/3sPAGw64PBClzBlQLUAReeOj1Urt/6XBTKwx8acKtDCFJ2SYACLDshxTBaMTXlqJbm9FQgwGTjIoBoybJ4JRiSiWnHZfe5aSTz9jgPYUkEwx/u6h3Kd0Whtcsvx5gYlRfN5KoTIbY3IBBnmLc4XmviQNiLNF+TUjz0AAADDSURBVJ/fbkylcXgo4CPNPDBDTWgMOOkBanyinTWEDyei059v76WF3q6OWp+4JWKViB/LIwDmrSTIO1OCE0XVqguGdIkt2v1szdXa+ISrDYh5Sww648QJKtBjSTA+K19mLKZePNw9ZdPaRFGEgLnCEjcpJYz9ypF5GstfbNztZAO0IDd45uUesm+iduKyN4QTxarmtPbBOwMtw8AuzLBWr79f/5ZSqdb0Y/n7bG+2d/qS1eN+99wc1iL67XWl9JoaTf+Ur87+AYlq8a0AAAARdEVYdENvbW1lbnQAaGFuZC1tYWRlZhoOCgAAAABJRU5ErkJggg==";
  private const string _RGB = "iVBORw0KGgoAAAAEQ2dCSVAAIAYsuHdmAAAADUlIRFIAAAANAAAACQgCAAAAZhgxPQAAAAFzUkdCAK7OHOkAAABcSURBVI2PMWoCARREXxIhMMUUWRYS+EVgQWELwUJYScBC2Mp0qWOd1gMELOz+ATyARcAiN/AO5gy5QvqotWKGV0wxMDNwUAFdGMEUZjCHJaxgA1vYwc8VwS3FRa4PucBBMQZnZAAAAF1JREFUGURQBXUwCJpgHLTBS/Aa3NBg684qrQcrrEersnpWbfWtgTW0OsdeDCV7exZIqiza7L7nKHP6lbPvnP/m8j5XT7l5y+0id+vc//ikprjI/398cHJ4Yz1bY2titdYfRgnhFAAAABF0RVh0Q29tbWVudABoYW5kLW1hZGVmGg4KAAAAAElFTkSuQmCC";

  private const string _RGBA_STB = "FF8A2B1430D05F2CB127376465F62F31A15E0713929CB9EB1D4DA615AC351E77";
  private const string _RGB_STB = "CAAE1F83BDD492CFD3F81A24C826A2CD81F8E3A6C7B9A595882E06AC094BBEA1";

  private static string _Sha256(byte[] data) => Convert.ToHexString(SHA256.HashData(data));

  [TestCase(_RGBA, _RGBA_STB)]
  [TestCase(_RGBA_ADAM7, _RGBA_STB)]
  [TestCase(_RGB, _RGB_STB)]
  [Category("Conformance")]
  public void HandMadeFile_DecodesAsStbImageDoes(string file, string stbRgba) {
    var data = Convert.FromBase64String(file);
    var cgbi = CgbiReader.FromSpan(data);
    Assert.That(_Sha256(CgbiFile.ToRawImage(cgbi).ToRgba32()), Is.EqualTo(stbRgba));
    Assert.That(cgbi.Chunks.Select(c => c.Chunk.Type), Is.EqualTo(new[] { "sRGB", "tEXt" }));
    var info = CgbiReader.ReadImageInfo(data)!.Value;
    Assert.That((info.Width, info.Height), Is.EqualTo((13, 9)));
  }

  [Test]
  [Category("Unit")]
  public void Registry_TellsCgbiFromPng() {
    var cgbi = Convert.FromBase64String(_RGBA);
    var png = FormatRegistry.Write(new RawImage { Width = 2, Height = 2, Format = PixelFormat.Rgba32, PixelData = new byte[16] }, ImageFormat.Png)!;
    Assert.Multiple(() => {
      Assert.That(FormatRegistry.DetectFromBytes(cgbi), Is.EqualTo(ImageFormat.Cgbi));
      Assert.That(FormatRegistry.DetectFromBytes(png), Is.EqualTo(ImageFormat.Png));
      Assert.That(FormatRegistry.DetectFromExtension(".png"), Is.EqualTo(ImageFormat.Png));
      Assert.That(CgbiReader.IsCgbi(png), Is.False);
      Assert.Throws<InvalidDataException>(() => CgbiReader.FromSpan(png));
      Assert.Throws<InvalidDataException>(() => PngReader.FromSpan(cgbi));
    });
  }

  [Test]
  [Category("Unit")]
  public void Registry_ReadsACgbiFileNamedPng() {
    var path = Path.Combine(Path.GetTempPath(), $"cgbi-{Guid.NewGuid():N}.png");
    File.WriteAllBytes(path, Convert.FromBase64String(_RGB));
    try {
      var file = new FileInfo(path);
      Assert.That(FormatRegistry.DetectFromFile(file), Is.EqualTo(ImageFormat.Cgbi));
      Assert.That(_Sha256(FormatRegistry.Read(file)!.ToRgba32()), Is.EqualTo(_RGB_STB));
    } finally {
      File.Delete(path);
    }
  }

  [Test]
  [Category("Unit")]
  public void Rewrite_KeepsPixelsFlagsAndChunks() {
    foreach (var source in new[] { _RGBA, _RGBA_ADAM7, _RGB }) {
      var cgbi = CgbiReader.FromSpan(Convert.FromBase64String(source));
      var back = CgbiReader.FromSpan(CgbiWriter.ToBytes(cgbi));
      Assert.That(back.PixelData, Is.EqualTo(cgbi.PixelData));
      Assert.That(back.Flags, Is.EqualTo(cgbi.Flags));
      Assert.That(back.Chunks.Select(c => c.Chunk.Type), Is.EqualTo(cgbi.Chunks.Select(c => c.Chunk.Type)));
    }
  }

  [Test]
  [Category("Unit")]
  public void OpaquePicture_RoundTripsExactly() {
    var rgba = Enumerable.Range(0, 5 * 4 * 4).Select(i => i % 4 == 3 ? (byte)255 : (byte)(i * 13)).ToArray();
    var image = new RawImage { Width = 5, Height = 4, Format = PixelFormat.Rgba32, PixelData = rgba };
    var file = CgbiFile.FromRawImage(image);
    Assert.That(file.Flags, Is.EqualTo(new byte[] { 0x50, 0, 0x20, 0x06 }));
    Assert.That(CgbiFile.ToRawImage(CgbiReader.FromSpan(CgbiWriter.ToBytes(file))).ToRgba32(), Is.EqualTo(rgba));
  }

  [Test]
  [Category("Unit")]
  public void TranslucentPicture_RoundTripsWithinPremultiplicationLoss() {
    var rgba = Enumerable.Range(0, 9 * 3 * 4).Select(i => (byte)(i * 29 + 5)).ToArray();
    for (var i = 3; i < rgba.Length; i += 4)
      rgba[i] = (byte)(128 + i % 128);
    var file = CgbiFile.FromRawImage(new() { Width = 9, Height = 3, Format = PixelFormat.Rgba32, PixelData = rgba });
    Assert.That(file.Flags[3], Is.EqualTo(0x02));
    var back = CgbiFile.ToRawImage(CgbiReader.FromSpan(CgbiWriter.ToBytes(file))).ToRgba32();
    for (var i = 0; i < rgba.Length; ++i)
      Assert.That(back[i], Is.EqualTo(rgba[i]).Within(2), $"byte {i}");
  }

  [Test]
  [Category("Unit")]
  public void Malformed_IsRefused() {
    var full = Convert.FromBase64String(_RGBA);
    for (var length = 16; length < full.Length; length += 9)
      Assert.Throws<InvalidDataException>(() => CgbiReader.FromSpan(full.AsSpan(0, length)), $"length {length}");

    var crc = full.ToArray();
    crc[36] ^= 1; // inside the IHDR chunk's data
    var depth = CgbiWriter.ToBytes(CgbiReader.FromSpan(full));
    Assert.Multiple(() => {
      Assert.Throws<InvalidDataException>(() => CgbiReader.FromSpan(crc));
      Assert.That(CgbiReader.IsCgbi(depth), Is.True);
    });
  }

  [Test]
  [Category("Unit")]
  public void AbsurdSize_IsRefusedBeforeAllocating() {
    var cgbi = CgbiReader.FromSpan(Convert.FromBase64String(_RGB));
    var data = CgbiWriter.ToBytes(cgbi);
    // IHDR width and height to 0x7FFF_FFFF with a fresh CRC: the IDAT cannot hold that.
    var ihdr = 8 + 16;
    data.AsSpan(ihdr + 8, 8).Fill(0x7F);
    data[ihdr + 8 + 1] = data[ihdr + 8 + 5] = 0xFF;
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(ihdr + 8 + 13), System.IO.Hashing.Crc32.HashToUInt32(data.AsSpan(ihdr + 4, 17)));
    var before = GC.GetAllocatedBytesForCurrentThread();
    Assert.Throws<InvalidDataException>(() => CgbiReader.FromSpan(data));
    Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.LessThan(1 << 20));
  }

  [TestCase(ImageFormat.Jpeg)]
  [TestCase(ImageFormat.Bmp)]
  [Category("Unit")]
  public void ForeignPicture_IsRefused(ImageFormat format) {
    var data = FormatRegistry.Write(new RawImage { Width = 8, Height = 8, Format = PixelFormat.Rgb24, PixelData = new byte[192] }, format)!;
    Assert.That(CgbiReader.IsCgbi(data), Is.False);
    Assert.Throws<InvalidDataException>(() => CgbiReader.FromSpan(data));
  }

  [Test]
  [Category("Conformance")]
  public void WrittenFiles_ReadBackByStbImage() {
    var tool = Environment.GetEnvironmentVariable("STB_CGBI");
    if (string.IsNullOrWhiteSpace(tool) || !File.Exists(tool))
      Assert.Inconclusive("Set STB_CGBI to the stb_image harness described in SPEC.md.");

    var rgba = Enumerable.Range(0, 31 * 17 * 4).Select(i => (byte)(i * 7 + i / 64)).ToArray();
    var files = new[] {
      CgbiFile.FromRawImage(new() { Width = 31, Height = 17, Format = PixelFormat.Rgba32, PixelData = rgba }),
      CgbiReader.FromSpan(Convert.FromBase64String(_RGB)),
    };
    var directory = Directory.CreateTempSubdirectory("cgbioracle");
    try {
      foreach (var file in files) {
        var written = CgbiWriter.ToBytes(file);
        var input = Path.Combine(directory.FullName, "in.png");
        var output = Path.Combine(directory.FullName, "out.rgba");
        File.WriteAllBytes(input, written);
        using var process = Process.Start(new ProcessStartInfo(tool, [input, output]) { RedirectStandardOutput = true, RedirectStandardError = true })!;
        var error = process.StandardError.ReadToEnd();
        process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        Assert.That(process.ExitCode, Is.Zero, $"stb_image refused what this writer produced: {error}");
        Assert.That(File.ReadAllBytes(output), Is.EqualTo(CgbiFile.ToRawImage(CgbiReader.FromSpan(written)).ToRgba32()));
      }
    } finally {
      directory.Delete(true);
    }
  }

  private static readonly (string File, string Sha256)[] _Corpus = [
    ("background.png", "A606DBA80E47F41621BFA6E48B7970AC16D5D544112BB6EE61CE274D40574BFB"),
    ("ball.png", "6B187AA49D9DF3FBC85F3FC2FA0E9CEDFB57922AB90D97BC568F809DEB12681B"),
    ("cgbi-image.png", "17247B8254CED08587996C7250CFEA09C145550D09A514CCAAAE0E4253FA9BD7"),
    ("Default.png", "F4908481BD9A47594FBDD406297DA5AF398A09588498A938C3E7B001FD6A52C2"),
    ("fps_images.png", "084BAC87C081D38E9D030AEAC78DE10D9C2C3E6631EC45EBAFE3ADEA60AE71EB"),
    ("Icon.png", "C6B69027FED9E7C991116FF862472FF51E725542535615196564D86130DD4A34"),
    ("ipad.png", "BAD325B468E7DA75D4D58CA4F720374B5368C89076F866F9709917B4E80159DF"),
    ("joystick.png", "A62242B90D08F8073CC90C2153324722553F411C2840302F0670F058E7AE5C63"),
    ("left_bumper.png", "0C68F7D91B4EF9AC9CD29F3963B7759E2C1437381822516E0436DB6C9E589E7C"),
    ("pin.png", "B2EFF2327AA856BF18905D3BB4C1E04B86A31C3F9642BF94A4AEC6F5B197C3EE"),
    ("right_bumper.png", "FB8FA45534F8E5BBE4FBD695C384DAE383CB699D12B634CD0FF2AC421A98F595"),
    ("stats.png", "0F1CBE5319DE41E846B127B7347298E0764F27AB78FA3636F4706B29EA913BFF"),
    ("target.png", "2FBABD0F3FED4F1D031102F8D3F2EA194BEC558ABFEA36527275231C28BF965B"),
  ];

  /// <summary>The dexvert iOSOptimizedPNG samples and cgbi-to-png's test image, against stb_image's decode.</summary>
  [Test]
  [Category("Conformance")]
  public void RealFiles_MatchStbImage() {
    var folder = Environment.GetEnvironmentVariable("CGBI_CORPUS");
    if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
      Assert.Inconclusive("Set CGBI_CORPUS to a folder with the dexvert CgBI samples.");

    foreach (var (name, sha256) in _Corpus) {
      var path = Path.Combine(folder, name);
      var data = File.ReadAllBytes(path);
      Assert.That(FormatRegistry.DetectFromBytes(data), Is.EqualTo(ImageFormat.Cgbi), name);
      Assert.That(_Sha256(CgbiFile.ToRawImage(CgbiReader.FromSpan(data)).ToRgba32()), Is.EqualTo(sha256), name);
    }
  }
}
