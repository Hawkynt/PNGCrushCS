using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.HighlanderFmv.Tests;

[TestFixture]
public sealed class HighlanderFmvVideoTests {
  private static MediaStreamInfo _Stream => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("HLFM"),
    CodecId = "hl-fmv-video", Width = 320, Height = 240, TimeBase = new(2, 25), FrameRate = new(25, 2),
  };

  [TestCase(0, 1, "0000000000000000")]
  [TestCase(1, 2, "0101101001011010")]
  [TestCase(2, 2, "0101111101011111")]
  [TestCase(3, 2, "0101000001010000")]
  [TestCase(4, 2, "0000010100000101")]
  [TestCase(5, 2, "1111010111110101")]
  [TestCase(6, 5, "0102131401022424")]
  [TestCase(7, 8, "0123103245675476")]
  [TestCase(8, 16, "0123456789ABCDEF")]
  [Category("Unit")]
  public void AllPaintCommandsProduceTheirSpecifiedPattern(int mode, int colors, string expected) {
    var commands = new List<byte> { (byte)mode };
    for (var i = 0; i < colors; ++i)
      commands.Add((byte)(i + 1));
    for (var i = 1; i < 4800; ++i) {
      commands.Add(0);
      commands.Add(4);
    }

    var decoder = VideoFormatRegistry.CreateDecoder(_Stream);
    Assert.That(decoder.TryDecode(new(0, _Packet(_Literals(_Literals(commands.ToArray())))), out var frame), Is.True);
    Assert.That(frame.Width, Is.EqualTo(320));
    Assert.That(frame.Height, Is.EqualTo(240));
    Assert.That(frame.Format, Is.EqualTo(PixelFormat.Indexed8));
    Assert.That(frame.PaletteCount, Is.EqualTo(256));
    var pixels = frame.PixelData;
    for (var y = 0; y < 4; ++y)
      for (var x = 0; x < 4; ++x)
        Assert.That(pixels[y * 320 + x], Is.EqualTo(Convert.ToInt32(expected[y * 4 + x].ToString(), 16) + 1));
    Assert.That(pixels[4], Is.EqualTo(4));
    Assert.That(pixels[^1], Is.EqualTo(4));
    var rgb = frame.ToRgb24();
    Assert.That(rgb.AsSpan(4 * 3, 3).ToArray(), Is.EqualTo(new byte[] { 130, 0, 0 }));
  }

  [Test]
  [Category("Unit")]
  public void HistoryHitsWorkInBothLayersAndResetForEachPicture() {
    var decoder = VideoFormatRegistry.CreateDecoder(_Stream);
    Assert.That(decoder.TryDecode(new(0, SolidFrame(7)), out var first), Is.True);
    Assert.That(first.PixelData.All(p => p == 7), Is.True);
    // Outer group: three literal FF bytes and five history hits, followed by 149 groups of hits.
    // The resulting 1200 FF bytes expand to 9600 zero bytes, i.e. 4800 black solid commands.
    var packed = new byte[153];
    packed.AsSpan().Fill(255);
    packed[0] = 0xf8;
    Assert.That(decoder.TryDecode(new(0, _Packet(packed)), out var frame), Is.True);
    Assert.That(frame.PixelData.All(p => p == 0), Is.True);
    Assert.That(frame.ToRgb24().All(p => p == 0), Is.True);
    Assert.That(first.PixelData.All(p => p == 7), Is.True);
  }

  [Test]
  [Category("Unit")]
  public void MalformedFramesAreBoundedAndRejected() {
    var decoder = VideoFormatRegistry.CreateDecoder(_Stream);
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, new byte[] { 255, 255, 255, 255, 0 }), out _));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, _Packet([0])), out _));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, _Packet(_Literals(_Literals([9, 0])))), out _));
    var excessive = new byte[9601];
    excessive.AsSpan().Fill(255);
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, _Packet(excessive)), out _));
  }

  [Test]
  [Category("Unit")]
  public void MuxedLegalPicturesAndPcmDecodeAndRemux() {
    var audio = new MediaStreamInfo {
      Index = 1, Kind = MediaStreamKind.Audio, Codec = CodecTag.FromCharacters("AUD1"),
      CodecId = "pcm_u8", SampleRate = 22050, Channels = 1, BitsPerSample = 8, TimeBase = new(1, 22050),
    };
    var data = VideoFormatRegistry.Mux(VideoFormat.HighlanderFmv, [_Stream, audio], [
      new(0, SolidFrame(1), 0, 0, 1, true),
      new(1, new byte[] { 0, 128, 255 }, 0, 0, 3, true),
      new(0, SolidFrame(2), 1, 1, 1, true),
    ]);
    var frames = VideoFormatRegistry.DecodeFrames(data).ToArray();
    Assert.That(frames, Has.Length.EqualTo(2));
    Assert.That(frames[0].Image.ToRgb24().Take(3), Is.EqualTo(new byte[] { 0, 0, 130 }));
    Assert.That(frames[1].Image.ToRgb24().Take(3), Is.EqualTo(new byte[] { 0, 130, 0 }));
    Assert.That(VideoFormatRegistry.ReadPackets(data, 1).Single().Data.ToArray(), Is.EqualTo(new byte[] { 0, 128, 255 }));
    Assert.That(VideoFormatRegistry.Mux(VideoFormat.HighlanderFmv, VideoFormatRegistry.ReadStreams(data),
      VideoFormatRegistry.ReadPackets(data), VideoFormatRegistry.ReadMetadata(data)), Is.EqualTo(data));
  }

  internal static byte[] SolidFrame(byte color) {
    var commands = new byte[9600];
    for (var i = 1; i < commands.Length; i += 2)
      commands[i] = color;
    return _Packet(_Literals(_Literals(commands)));
  }

  private static byte[] _Literals(ReadOnlySpan<byte> values) {
    var encoded = new List<byte>();
    for (var at = 0; at < values.Length; at += 8) {
      encoded.Add(0);
      foreach (var value in values.Slice(at, Math.Min(8, values.Length - at)))
        encoded.Add(value);
    }
    return encoded.ToArray();
  }

  private static byte[] _Packet(byte[] packed) {
    var result = new byte[packed.Length + 4];
    BinaryPrimitives.WriteUInt32LittleEndian(result, (uint)packed.Length);
    packed.CopyTo(result, 4);
    return result;
  }
}
