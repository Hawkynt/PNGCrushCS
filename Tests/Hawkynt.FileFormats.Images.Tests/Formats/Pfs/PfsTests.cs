using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.Core;

namespace FileFormat.Pfs.Tests;

[TestFixture]
public sealed class PfsTests {

  /// <summary>
  /// pfstools 2.2.0's pfsinpfm reading a 3 x 2 PFM of known floats: X, Y and Z planes, frame tags
  /// LUMINANCE=RELATIVE and FILE_NAME=in.pfm. Captured from the tool, built from source.
  /// </summary>
  private const string _PfsInPfm = "UEZTMQozIDIKMwoyCkxVTUlOQU5DRT1SRUxBVElWRQpGSUxFX05BTUU9aW4ucGZtClgKMApZCjAKWgowCkVOREjtKoo+h7+dPyHIWT9WgYg/J+cqPqI0hEDcf4A+NPNlP6CJwD52/Yg/dmo+PmKmCEAo8Xo/byxoPsZpN0D+lx8/8S6fPjKlWj4=";

  /// <summary>What pfsoutpfm writes for that stream, as float bits, rows top to bottom, R G B.</summary>
  private static readonly uint[] _PfsOutPfm = [
    0xB4A00000, 0x3E800009, 0x3F7FFFF7, 0x40200000, 0x3F000004, 0x3DFFFFDE, 0x3F3FFFF0, 0x357E0000, 0x403FFFF8,
    0x3FC00001, 0x3F800002, 0x3EFFFFF6, 0x3DCCCCC6, 0x3E4CCCD2, 0x3E999995, 0x41200001, 0x3C23D975, 0x3CA3D508,
  ];

  /// <summary>The RGB floats that PFM held.</summary>
  private static readonly float[] _Rgb = [0, 0.25f, 1, 2.5f, 0.5f, 0.125f, 0.75f, 0, 3, 1.5f, 1, 0.5f, 0.1f, 0.2f, 0.3f, 10, 0.01f, 0.02f];

  [Test]
  [Category("Unit")]
  public void ReadsPfsinpfmsHeader() {
    var file = PfsReader.FromBytes(Convert.FromBase64String(_PfsInPfm));

    Assert.That(file.Frames, Has.Count.EqualTo(1));
    var frame = file.Frames[0];
    Assert.That((frame.Width, frame.Height), Is.EqualTo((3, 2)));
    Assert.That(frame.Tag("LUMINANCE"), Is.EqualTo("RELATIVE"));
    Assert.That(frame.Tag("FILE_NAME"), Is.EqualTo("in.pfm"));
    Assert.That(frame.Channels.Select(c => c.Name), Is.EqualTo(new[] { "X", "Y", "Z" }));
  }

  [Test]
  [Category("Unit")]
  public void ConvertsToRgbAsPfsoutpfmDoes() {
    var raw = PfsFile.ToRawImage(PfsReader.FromBytes(Convert.FromBase64String(_PfsInPfm)));

    Assert.That(raw.Format, Is.EqualTo(PixelFormat.RgbF32));
    Assert.That(raw.ColorInfo?.Transfer, Is.EqualTo(RawTransferCharacteristic.Linear));
    for (var i = 0; i < _PfsOutPfm.Length; ++i) {
      var expected = BitConverter.UInt32BitsToSingle(_PfsOutPfm[i]);
      var actual = BinaryPrimitives.ReadSingleLittleEndian(raw.PixelData.AsSpan(i * 4));
      Assert.That(actual, Is.EqualTo(expected).Within(2e-6 + Math.Abs(expected) * 2e-6), $"sample {i}");
    }
  }

  [Test]
  [Category("Unit")]
  public void WritesTheXyzPfsinpfmWrites() {
    var data = new byte[_Rgb.Length * 4];
    for (var i = 0; i < _Rgb.Length; ++i)
      BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(i * 4), _Rgb[i]);
    var written = PfsWriter.ToBytes(PfsFile.FromRawImage(new RawImage { Width = 3, Height = 2, Format = PixelFormat.RgbF32, PixelData = data }));

    var ours = PfsReader.FromBytes(written).Frames[0];
    var theirs = PfsReader.FromBytes(Convert.FromBase64String(_PfsInPfm)).Frames[0];
    Assert.That(ours.Tag("LUMINANCE"), Is.EqualTo("RELATIVE"));
    foreach (var name in new[] { "X", "Y", "Z" })
      for (var i = 0; i < 6; ++i) {
        var expected = theirs.Channel(name)!.Data[i];
        Assert.That(ours.Channel(name)!.Data[i], Is.EqualTo(expected).Within(1e-6 + Math.Abs(expected) * 1e-6), $"{name}[{i}]");
      }
  }

  [Test]
  [Category("Unit")]
  public void WritesTheHeaderLayoutTheSpecificationGives() {
    var frame = new PfsFrame(2, 1, [new("LUMINANCE", "RELATIVE")], [
      new PfsChannel("Z", [], [5f, 6f]),
      new PfsChannel("DEPTH", [new("UNIT", "m")], [1f, 2f]),
    ]);
    var bytes = PfsWriter.ToBytes(new PfsFile { Frames = [frame] });

    // Channels in name order, as pfstools' std::map writes them.
    const string header = "PFS1\n2 1\n2\n1\nLUMINANCE=RELATIVE\nDEPTH\n1\nUNIT=m\nZ\n0\nENDH";
    Assert.That(Encoding.ASCII.GetString(bytes, 0, header.Length), Is.EqualTo(header));
    Assert.That(bytes, Has.Length.EqualTo(header.Length + 16));
    Assert.That(BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(header.Length)), Is.EqualTo(1f));
    Assert.That(BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(header.Length + 8)), Is.EqualTo(5f));
  }

  [Test]
  [Category("Unit")]
  public void ReadsFramesBackToBack() {
    var one = new PfsFrame(1, 1, [], [new PfsChannel("Y", [], [0.5f])]);
    var two = new PfsFrame(2, 2, [], [new PfsChannel("Y", [], [1f, 2f, 3f, 4f]), new PfsChannel("ALPHA", [], [1f, 1f, 0f, 1f])]);
    var file = PfsReader.FromBytes(PfsWriter.ToBytes(new PfsFile { Frames = [one, two] }));

    Assert.That(PfsFile.ImageCount(file), Is.EqualTo(2));
    var second = PfsFile.ToRawImage(file, 1);
    Assert.That(second.Format, Is.EqualTo(PixelFormat.GrayAlphaF32));
    Assert.That(BinaryPrimitives.ReadSingleLittleEndian(second.PixelData.AsSpan(16)), Is.EqualTo(3f));
    Assert.That(BinaryPrimitives.ReadSingleLittleEndian(second.PixelData.AsSpan(20)), Is.EqualTo(0f));
  }

  [Test]
  [Category("Unit")]
  public void DisplayPicturesRoundTrip() {
    var rgb = new byte[] { 255, 0, 0, 0, 255, 0, 0, 0, 255, 128, 128, 128 };
    var file = PfsReader.FromBytes(PfsWriter.ToBytes(PfsFile.FromRawImage(new RawImage { Width = 2, Height = 2, Format = PixelFormat.Rgb24, PixelData = rgb })));

    Assert.That(file.Frames[0].Tag("LUMINANCE"), Is.EqualTo("DISPLAY"));
    Assert.That(file.Frames[0].Tag("BITDEPTH"), Is.EqualTo("8"));
    var back = RawImageConverter.Convert(PfsFile.ToRawImage(file), PixelFormat.Rgb24);
    for (var i = 0; i < rgb.Length; ++i)
      Assert.That(back.PixelData[i], Is.EqualTo(rgb[i]).Within(1), $"byte {i}");
  }

  [TestCase("PFS2\n1 1\n1\n0\nY\n0\nENDH\0\0\0\0", TestName = "WrongMagic")]
  [TestCase("PFS1\n0 1\n1\n0\nY\n0\nENDH", TestName = "ZeroWidth")]
  [TestCase("PFS1\n65536 1\n1\n0\nY\n0\nENDH", TestName = "WidthAboveTheLimit")]
  [TestCase("PFS1\n1 1\n1025\n0\nENDH", TestName = "TooManyChannels")]
  [TestCase("PFS1\n1 1\n1\n1\nNOEQUALS\nY\n0\nENDH\0\0\0\0", TestName = "TagWithoutEquals")]
  [TestCase("PFS1\n1 1\n1\n0\n\n0\nENDH\0\0\0\0", TestName = "EmptyChannelName")]
  [TestCase("PFS1\n1 1\n1\n0\nY\n0\nENDX\0\0\0\0", TestName = "NoEndh")]
  [TestCase("PFS1\n1 1\n1\n0\nY\n0\nENDH\0\0", TestName = "TruncatedSamples")]
  [Category("Unit")]
  public void MalformedStreamsAreRefused(string text)
    => Assert.That(() => PfsReader.FromBytes(Encoding.Latin1.GetBytes(text)), Throws.InstanceOf<InvalidDataException>());

  [Test]
  [Category("Unit")]
  public void AnAbsurdSizeIsRefusedBeforeAllocating() {
    // 65535 x 65535 x 1024 channels states 17 TB of samples in a few dozen bytes.
    var text = "PFS1\n65535 65535\n1024\n0\n" + string.Concat(Enumerable.Range(0, 1024).Select(i => $"C{i}\n0\n")) + "ENDH";
    Assert.That(() => PfsReader.FromBytes(Encoding.ASCII.GetBytes(text)), Throws.InstanceOf<InvalidDataException>());
  }

  [Test]
  [Category("Unit")]
  public void InvalidChannelNamesAreNotWritten() {
    var frame = new PfsFrame(1, 1, [], [new PfsChannel("WAY_TOO_LONG_A_CHANNEL_NAME_FOR_PFS", [], [0f])]);
    Assert.That(() => PfsWriter.ToBytes(new PfsFile { Frames = [frame] }), Throws.ArgumentException);
  }

  [Test]
  [Category("Unit")]
  public void IsDetectedBySignature() {
    var detected = Hawkynt.FileFormats.Images.FormatRegistry.DetectFromBytes(Convert.FromBase64String(_PfsInPfm));
    Assert.That(detected, Is.EqualTo(Hawkynt.FileFormats.Images.ImageFormat.Pfs));
  }
}
