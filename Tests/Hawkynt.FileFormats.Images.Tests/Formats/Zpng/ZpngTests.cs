using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.Zpng.Tests;

/// <summary>Zpng, held to files the reference library wrote.</summary>
/// <remarks>
/// Every fixture below was produced by <c>ZPNG_Compress</c> from catid/Zpng (commit ead281b, with
/// the zstd 1.3 it vendors, compression level 1) over the pixels <see cref="_Pattern"/> and
/// <see cref="_Gradient"/> describe, and <c>ZPNG_Decompress</c> gave those pixels back. The library
/// is driven through a small harness, <c>zpngtool enc|dec</c> (see SPEC.md); set <c>ZPNG_TOOL</c> to
/// it and <see cref="WrittenFiles_ReadBackByTheReferenceLibrary"/> asks it about this writer too.
/// </remarks>
[TestFixture]
public sealed class ZpngTests {

  private static byte[] _Pattern(int length, int seed) {
    var data = new byte[length];
    for (var i = 0; i < length; ++i)
      data[i] = (byte)((i * 37 + seed) ^ (i >> 3));
    return data;
  }

  private static byte[] _Gradient(int width, int height, int channels) {
    var data = new byte[width * height * channels];
    var at = 0;
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x)
        for (var k = 0; k < channels; ++k)
          data[at++] = (byte)(x * 4 + y * 3 + k * 50);
    return data;
  }

  private static readonly (int Channels, int Bytes, string File)[] _Reference = [
    (1, 1, "+PsHAAUAAQEotS/9ICMZAQALJSUlJSUlDiQnIycjJxAnIiklISUWJSEkKyMjFCsjIyolHQ=="),
    (1, 2, "+PsHAAUAAQIotS/9IEbdAQASxAwTgFEXsdRMJmK89OKy8cWsM7RhAW/jBRDV6RpUpwD0p2kY+tOeJXoYVYuupSoVwr+SJoIBAAIYAg=="),
    (2, 1, "+PsHAAUAAgEotS/9IEYxAgAVOkpKSkpKSklLSkpKShpBTUdGTk5GRk5NR0ZOIkVGTklLSkJSSkpSQUsiSVJKSlJFR0ZGVkZGVipVRkZWRkZWUTs6Wko6"),
    (2, 2, "+PsHAAUAAgIotS/9IIw1BADCiCAnkDkAoG4PCwmvCrIL2hBOjLdfn3+Pz50SLRkXjGXGqiwGI7IXmUT1Eihi0lIwaSnrQaL1FlE6JCUlSTUeR34c6RtOT+D03XQezHQE3TTMwXRmU+gD3n+2Q+X67PrLNduuz1x7vx/Q+v2+ZQJFdtrHTntxxLg44moVW221MAEZMmREAA=="),
    (3, 1, "+PsHAAUAAwEotS/9IGlJAwBpb25xbXJrcHJxaG9vcH5xcG9icXGMb29ucVxvh3BpcXRvdtsAAf0E+gTf/vgJBQD21fwCBA0BAMsAAAL8FQHbCggA9gj5JQAA/gT7/yUG+AAK+Pcf/A4E/AIAGgsA8vwE/hkL/wASCAA="),
    (3, 2, "+PsHAAUAAwIotS/9INI1BQAyyiUugEcBgItS0iVZ2q98v71Xf6r2194xK6r8ESAsIGgSlOX8S2oAWwYHUYM7k7ubARmHKSzcnL0nlbgijGUyOxI2bPcH5AYOm9NEHN/v14pugL3nVEsE9QyQUMC6L+F7QQYDD+XBIIB31NSZ1bHAYdJBttb0lfZrTbfbWwtdJA2FelISVtZ971vB73u3wjtGtVodY7WpQBaIBADAIADHgCOHAWek"),
    (4, 1, "+PsHAAUABAEotS/9IIwtBADCSCAnkDkAoJ7/RQoZtCT1mZcpt9JKnZovEnTJ5QMJhmFZox2QmwSN6IEPkDp8+uPTnZYYTkuNeOPQoUMFbNiwE5ZrarmAWq7JWWhycsYCnvDkbLCa6SphJQBd59B1l1wqTC58MYQxnkyJrFZ0tWKo9+fTny+6gaJuOvofHx8Nr1+/ZgIA"),
    (4, 2, "+PsHAAUABAIotS/9YBgAhQYAwostMHBrDORbExIi9efPBXB/QAj9WnAw8XVhIB8Hcqf/GbOAYaLp5HsnY0J6LsbFv5+dA52J49D5uqkf9X3iTCFPsBQkEURC0wCw2biYkOjyskQZ72J01/JSiZcdR80GvGUwCBORCojqPuoncQhNf9RD873qN73V4xN69Rj8ZQlQIlw4aB0aFg8ME74sZtnGOC4md0W5MnKUjivNLN4SfIQDIyKDcV/pR3Ho/977vbc/DPDIoNBEBQEJAABggaHQBiQCEjGT0FDbgoFiDt7gkA=="),
  ];

  private const string _GRADIENT_RGBA = "+PtAADAABAEotS/9YAAvrQcAMs8oMEDVHex7RqhcCSGEEKQSQgghhBBCCCGEEMjeryG6hugaousqiqIIjg/oGqJriPpv7r923Zr1atWpUZ82XZp00UQPLXTQP/e8c8431zxzzC+3vHLKJpMsMsgec6wxxhZTLDHEDjOsMMIGEywAG6EE6pOnTpw2acqE6ZKlypMlR4b82HFjxosVJ0Z82HBhwoMFBwYE+Ovby7urm4t7a1tLOysbC2OoAAD88HV0ABL4///Xr+eqKiIqKqqqUlVVVVVVtapUVVVVVVVVlQIV/K0gdHn+heN7N3x2d3d3d3d3393d3d3d3Z27u7u7u3N35+5OY0I=";
  private const string _GRADIENT_RGB = "+PtAADAAAwEotS/9YAAjtQYAMkYVIpBtDdgBfoAf5A/pB/gBfoAf4Afw55xzzjln+P/h+v+l5hTUlFlKOioaCvrp2cm5qYl5aVlJOSkZCfno2Mi4qJiIeGhYSDgoGAj49Xa5W20We7VWATMA/ANfejcEHwxIeEDCAxIekPCAhAckPCDhAQkPSHhAwgMSHpDwgIQHJDwg4QEJD0h4QMIDEh6Q8ICEByQ8IOEBCQ9IeEDCAxIekPCAhAckPCDhAQkPSHhAwgMSHpDwgIQHJDwg4QEJD0h4QMIDEh6Q8ICEByQ8IOEBCU8CWA==";

  private static System.Collections.Generic.IEnumerable<TestCaseData> _ReferenceCases()
    => _Reference.Select(c => new TestCaseData(c.Channels, c.Bytes, c.File).SetName($"{{m}}({c.Channels} channels, {c.Bytes * 8} bits)"));

  [TestCaseSource(nameof(_ReferenceCases))]
  [Category("Conformance")]
  public void ReferenceFile_DecodesToTheEncodedPixels(int channels, int bytes, string file) {
    var data = Convert.FromBase64String(file);
    var zpng = ZpngReader.FromSpan(data);
    Assert.Multiple(() => {
      Assert.That((zpng.Width, zpng.Height, zpng.Channels, zpng.BytesPerChannel), Is.EqualTo((7, 5, channels, bytes)));
      Assert.That(zpng.PixelData, Is.EqualTo(_Pattern(7 * 5 * channels * bytes, channels * 10 + bytes)));
      var info = ZpngReader.ReadImageInfo(data)!.Value;
      Assert.That((info.Width, info.Height, info.BitsPerPixel), Is.EqualTo((7, 5, channels * bytes * 8)));
    });
  }

  [TestCase(4, _GRADIENT_RGBA)]
  [TestCase(3, _GRADIENT_RGB)]
  [Category("Conformance")]
  public void CompressedReferenceFile_DecodesToTheEncodedPixels(int channels, string file)
    => Assert.That(ZpngReader.FromSpan(Convert.FromBase64String(file)).PixelData, Is.EqualTo(_Gradient(64, 48, channels)));

  [TestCaseSource(nameof(_ReferenceCases))]
  [Category("Unit")]
  public void ReferenceFile_RoundTrips(int channels, int bytes, string file) {
    var zpng = ZpngReader.FromSpan(Convert.FromBase64String(file));
    var back = ZpngReader.FromSpan(ZpngWriter.ToBytes(zpng));
    Assert.That(back, Is.EqualTo(zpng).Using<ZpngFile>((a, b) => a.PixelData.AsSpan().SequenceEqual(b.PixelData) && a.Channels == b.Channels && a.BytesPerChannel == b.BytesPerChannel));
    var raw = ZpngFile.ToRawImage(zpng);
    Assert.That(ZpngFile.FromRawImage(raw).PixelData, Is.EqualTo(zpng.PixelData));
  }

  [Test]
  [Category("Unit")]
  public void SixteenBitSamples_AreLittleEndianInTheFileAndBigEndianInTheRawImage() {
    var zpng = new ZpngFile { Width = 1, Height = 1, Channels = 1, BytesPerChannel = 2, PixelData = [0x34, 0x12] };
    var raw = ZpngFile.ToRawImage(zpng);
    Assert.That((raw.Format, raw.PixelData[0], raw.PixelData[1]), Is.EqualTo((PixelFormat.Gray16, (byte)0x12, (byte)0x34)));
  }

  [Test]
  [Category("Unit")]
  public void OtherPixelFormats_AreWrittenAsRgba() {
    var image = new RawImage { Width = 2, Height = 1, Format = PixelFormat.Bgr24, PixelData = [1, 2, 3, 4, 5, 6] };
    var zpng = ZpngReader.FromSpan(ZpngWriter.ToBytes(ZpngFile.FromRawImage(image)));
    Assert.That((zpng.Channels, zpng.PixelData), Is.EqualTo((4, new byte[] { 3, 2, 1, 255, 6, 5, 4, 255 })));
  }

  [Test]
  [Category("Unit")]
  public void Registry_DetectsAndWrites() {
    var data = Convert.FromBase64String(_GRADIENT_RGBA);
    Assert.That(FormatRegistry.DetectFromBytes(data), Is.EqualTo(ImageFormat.Zpng));
    Assert.That(FormatRegistry.DetectFromExtension(".zpng"), Is.EqualTo(ImageFormat.Zpng));
    Assert.That(FormatRegistry.SupportedWriteFormats.Select(e => e.Format), Does.Contain(ImageFormat.Zpng));
  }

  [TestCase(ImageFormat.Png)]
  [TestCase(ImageFormat.Jpeg)]
  [TestCase(ImageFormat.Bmp)]
  [Category("Unit")]
  public void ForeignPicture_IsRefused(ImageFormat format) {
    var picture = new RawImage { Width = 8, Height = 8, Format = PixelFormat.Rgb24, PixelData = new byte[8 * 8 * 3] };
    var data = FormatRegistry.Write(picture, format)!;
    Assert.That(ZpngReader.MatchesHeader(data), Is.False);
    Assert.Throws<InvalidDataException>(() => ZpngReader.FromSpan(data));
  }

  [Test]
  [Category("Unit")]
  public void TruncatedOrCorrupt_IsRefused() {
    var full = Convert.FromBase64String(_GRADIENT_RGBA);
    for (var length = 0; length < full.Length; ++length)
      Assert.Throws<InvalidDataException>(() => ZpngReader.FromSpan(full.AsSpan(0, length)), $"length {length}");

    var channels = full.ToArray();
    channels[6] = 5;
    var depth = full.ToArray();
    depth[7] = 3;
    var size = full.ToArray();
    size[2] = 0x41;
    Assert.Multiple(() => {
      Assert.Throws<InvalidDataException>(() => ZpngReader.FromSpan(channels));
      Assert.Throws<InvalidDataException>(() => ZpngReader.FromSpan(depth));
      Assert.Throws<InvalidDataException>(() => ZpngReader.FromSpan(size));
    });
  }

  [Test]
  [Category("Unit")]
  public void AbsurdSize_IsRefusedBeforeAllocating() {
    var data = Convert.FromBase64String(_Reference[0].File);
    data[2] = data[3] = data[4] = data[5] = 0xFF;
    data[6] = 4;
    data[7] = 2;
    var before = GC.GetAllocatedBytesForCurrentThread();
    Assert.Throws<InvalidDataException>(() => ZpngReader.FromSpan(data));
    Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.LessThan(1 << 20));
  }

  [Test]
  [Category("Conformance")]
  public void WrittenFiles_ReadBackByTheReferenceLibrary() {
    var tool = Environment.GetEnvironmentVariable("ZPNG_TOOL");
    if (string.IsNullOrWhiteSpace(tool) || !File.Exists(tool))
      Assert.Inconclusive("Set ZPNG_TOOL to the zpngtool harness described in SPEC.md.");

    var directory = Directory.CreateTempSubdirectory("zpngoracle");
    try {
      foreach (var (channels, bytes, _) in _Reference) {
        var pixels = _Gradient(33 * bytes, 17, channels);
        var written = ZpngWriter.ToBytes(new() { Width = 33, Height = 17, Channels = channels, BytesPerChannel = bytes, PixelData = pixels });
        var input = Path.Combine(directory.FullName, "in.zpng");
        var output = Path.Combine(directory.FullName, "out.raw");
        File.WriteAllBytes(input, written);
        using var process = Process.Start(new ProcessStartInfo(tool, ["dec", input, output]) { RedirectStandardOutput = true })!;
        var header = process.StandardOutput.ReadToEnd().Trim();
        process.WaitForExit();
        Assert.That(process.ExitCode, Is.Zero, $"the reference library refused {channels}x{bytes * 8}-bit");
        Assert.That(header, Is.EqualTo($"33 17 {channels} {bytes}"));
        Assert.That(File.ReadAllBytes(output), Is.EqualTo(pixels), $"{channels} channels of {bytes * 8} bits");
      }
    } finally {
      directory.Delete(true);
    }
  }
}
