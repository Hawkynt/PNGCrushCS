using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace Crush.Viewer.Tests;

/// <summary>Exercises the supported game-specific FLIC wrappers through the real viewer service.</summary>
[TestFixture]
public sealed class GameFlicVideoTests {

  [TestCase(VideoFormat.Stargunner, ".flc")]
  [TestCase(VideoFormat.AlienVirusAni, ".ani")]
  [TestCase(VideoFormat.OriginFlic, ".dat")]
  public void WrappedAnimationOpensStepsChangesPaletteAndConvertsToStandardFlic(VideoFormat format, string extension) {
    using var scratch = new ScratchFolder("game-flic");
    var flic = _Animation();
    var wrapped = format switch {
      VideoFormat.Stargunner => _Pack(flic),
      VideoFormat.AlienVirusAni => _AlienVirus(flic),
      VideoFormat.OriginFlic => _Origin(flic),
      _ => throw new ArgumentOutOfRangeException(nameof(format)),
    };
    var source = new FileInfo(Path.Combine(scratch.Directory.FullName, "source" + extension));
    File.WriteAllBytes(source.FullName, wrapped);

    Assert.That(VideoFormatRegistry.Detect(wrapped), Is.EqualTo(format));
    var opened = VideoService.Open(source);
    Assert.That(opened, Is.Not.Null);
    Assert.That(opened!.FrameCount, Is.EqualTo(2));
    var red = Enumerable.Range(0, 4).SelectMany(_ => new byte[] { 255, 0, 0 }).ToArray();
    var green = Enumerable.Range(0, 4).SelectMany(_ => new byte[] { 0, 255, 0 }).ToArray();

    Assert.That(opened.Frame(0)!.ToRgb24(), Is.EqualTo(red));
    Assert.That(opened.Frame(1)!.ToRgb24(), Is.EqualTo(green));
    Assert.That(opened.Frame(0)!.ToRgb24(), Is.EqualTo(red));
    Assert.That(opened.Frame(1)!.ToRgb24(), Is.EqualTo(green));

    var target = new FileInfo(Path.Combine(scratch.Directory.FullName, "converted.flc"));
    var converted = VideoService.Convert(source, VideoFormat.Fli, null, target, overwrite: false);
    Assert.That(converted.Succeeded, Is.True, converted.Message);
    Assert.That(VideoFormatRegistry.DecodeFrames(target).Select(f => f.Image.ToRgb24()).ToArray(),
      Is.EqualTo(new[] { red, green }));

    var native = new FileInfo(Path.Combine(scratch.Directory.FullName, "native" + extension));
    var saved = VideoService.Convert(target, format, null, native, overwrite: false);
    if (format is VideoFormat.Stargunner or VideoFormat.OriginFlic) {
      Assert.That(saved.Succeeded, Is.True, saved.Message);
      var reopened = VideoService.Open(native);
      Assert.That(reopened, Is.Not.Null);
      Assert.That(reopened!.Container.Format, Is.EqualTo(format));
      Assert.That(reopened.Frame(0)!.ToRgb24(), Is.EqualTo(red));
      Assert.That(reopened.Frame(1)!.ToRgb24(), Is.EqualTo(green));
      return;
    }

    Assert.That(saved.Succeeded, Is.False);
    Assert.That(saved.Message, Does.Contain("No muxer"));
    Assert.That(File.Exists(native.FullName), Is.False);
  }

  private static byte[] _Animation() {
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("FLIC"),
      Width = 2, Height = 2, BitsPerPixel = 8, TimeBase = new Rational(1, 1000), FrameRate = new Rational(25, 1),
    };

    // Frame zero paints four pixels with palette index one. Frame one changes only its colour.
    byte[] first = [16, 0, 0, 0, 4, 0, 1, 0, 0, 2, 0, 0, 0, 255, 0, 0,
                    10, 0, 0, 0, 16, 0, 1, 1, 1, 1];
    byte[] second = [16, 0, 0, 0, 4, 0, 1, 0, 0, 2, 0, 0, 0, 0, 255, 0];
    return VideoFormatRegistry.Mux(VideoFormat.Fli, [stream],
      [new CodedPacket(0, first, 0, 0, 40, true), new CodedPacket(0, second, 40, 40, 40)]);
  }

  private static byte[] _Pack(byte[] flic) {
    var data = new byte[15 + flic.Length];
    "PGBP"u8.CopyTo(data);
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), (uint)flic.Length);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(8), (ushort)(5 + flic.Length));
    data[10] = 255;
    data[11] = 128;
    data[12] = 254;
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(13), (ushort)flic.Length);
    flic.CopyTo(data, 15);
    return data;
  }

  private static byte[] _AlienVirus(byte[] flic) {
    var data = (byte[])flic.Clone();
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(4), 0x3333);
    return data;
  }

  private static byte[] _Origin(byte[] flic) {
    var size = 8 + flic.Length;
    var data = new byte[20 + size + (size & 1)];
    "FORM"u8.CopyTo(data);
    BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(4), (uint)(data.Length - 8));
    "INTRFLIC"u8.CopyTo(data.AsSpan(8));
    BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(16), (uint)size);
    "clip"u8.CopyTo(data.AsSpan(20));
    flic.CopyTo(data, 28);
    return data;
  }
}
