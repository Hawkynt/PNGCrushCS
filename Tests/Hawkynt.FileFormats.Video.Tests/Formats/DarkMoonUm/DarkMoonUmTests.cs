using System;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.DarkMoonUm;

namespace Hawkynt.FileFormats.Video.Tests.Formats.DarkMoonUm;

[TestFixture]
public sealed class DarkMoonUmTests {

  private const int _PIXELS = 256 * 128;
  private const int _RECORD = _PIXELS + 768;

  private static byte[] _Clip() {
    var bytes = new byte[2 * _RECORD];
    for (var i = 0; i < 2; ++i) {
      var start = i * _RECORD;
      bytes[start] = 1;
      bytes[start + 8192] = 2;
      bytes[start + 16384] = 3;
      bytes[start + 24576] = 4;
      bytes[start + 8191] = 5;
      bytes[start + 32767] = 6;
      bytes[start + _PIXELS + 3] = (byte)(i == 0 ? 63 : 16);
      bytes[start + _PIXELS + 7] = 63;
      bytes[start + _PIXELS + 11] = 63;
      bytes[start + _PIXELS + 12] = 63;
      bytes[start + _PIXELS + 13] = 63;
      bytes[start + _PIXELS + 15] = 32;
      bytes[start + _PIXELS + 20] = 63;
    }
    return bytes;
  }

  [Test]
  public void GivenTwoFrames_WhenDemuxedDecodedAndRemuxed_ThenBanksAndPalettesArePreserved() {
    var clip = _Clip();
    var container = DarkMoonUmContainer.FromBytes(clip);
    var streams = DarkMoonUmContainer.Streams(container);
    var stream = streams.Single();
    var packets = DarkMoonUmContainer.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(stream.Width, Is.EqualTo(256));
      Assert.That(stream.Height, Is.EqualTo(128));
      Assert.That(stream.BitsPerPixel, Is.EqualTo(8));
      Assert.That(stream.FrameRate.IsKnown, Is.False);
      Assert.That(stream.DeclaredFrameCount, Is.EqualTo(2));
      Assert.That(packets, Has.Length.EqualTo(2));
      Assert.That(packets.All(p => p.IsKeyFrame && p.StreamIndex == 0 && p.PresentationTimestamp == null), Is.True);
      Assert.That(packets[0].Data.ToArray(), Is.EqualTo(clip[.._RECORD]));
      Assert.That(packets[1].Data.ToArray(), Is.EqualTo(clip[_RECORD..]));
      Assert.That(VideoIO.Mux<DarkMoonUmWriter>(streams, packets), Is.EqualTo(clip));
    });

    var decoder = VideoFormatRegistry.CreateDecoder(stream);
    for (var i = 0; i < 2; ++i) {
      Assert.That(decoder.TryDecode(packets[i], out var frame), Is.True);
      var expected = new byte[_PIXELS * 3];
      byte[] first = [(byte)(i == 0 ? 255 : 65), 0, 0, 0, 255, 0, 0, 0, 255, 255, 255, 0];
      first.CopyTo(expected, 0);
      expected[(_PIXELS - 4) * 3] = 130;
      expected[^1] = 255;
      Assert.That(frame.ToRgb24(), Is.EqualTo(expected), $"frame {i}");
    }
  }

  [Test]
  public void GivenTruncatedFinalRecord_WhenWalking_ThenCompleteFramesPrecedeError() {
    var container = DarkMoonUmContainer.FromBytes(_Clip()[..^1]);
    using var packets = DarkMoonUmContainer.ReadPackets(container).GetEnumerator();
    Assert.That(packets.MoveNext(), Is.True);
    Assert.That(packets.Current.Data.Length, Is.EqualTo(_RECORD));
    Assert.That(() => packets.MoveNext(), Throws.TypeOf<InvalidDataException>());
  }

  [Test]
  public void GivenHeaderlessFile_WhenProbed_ThenOnlyExtensionCanIdentifyIt() {
    var clip = _Clip();
    // Real pictures fill their pixel area; a mostly-zero clip would also read as an unmarked
    // Data East Sega CD record, whose detection goes by zero padding.
    for (var i = 0; i < 2; ++i)
      for (var p = 0; p < _PIXELS; ++p)
        if (clip[i * _RECORD + p] == 0)
          clip[i * _RECORD + p] = 0x11;
    Assert.That(DarkMoonUmContainer.MatchesSignature(clip), Is.Null);
    clip[0] ^= 1;
    Assert.That(DarkMoonUmContainer.MatchesSignature(clip), Is.Null);
    Assert.That(VideoFormatRegistry.ByExtension(".um"), Does.Contain(VideoFormat.DarkMoonUm));
    var dir = Directory.CreateTempSubdirectory("dark-moon-um");
    try {
      var file = new FileInfo(Path.Combine(dir.FullName, "clip.um"));
      File.WriteAllBytes(file.FullName, clip);
      Assert.That(VideoFormatRegistry.DecodeFrames(file).Count(), Is.EqualTo(2));
    } finally {
      dir.Delete(recursive: true);
    }
  }

  [Test]
  public void GivenInvalidPacket_WhenMuxed_ThenWriterRefusesIt() {
    var container = DarkMoonUmContainer.FromBytes(_Clip());
    var writer = DarkMoonUmWriter.Create(DarkMoonUmContainer.Streams(container), VideoMetadata.Empty);
    Assert.That(() => writer.WritePacket(new CodedPacket(0, new byte[1])), Throws.TypeOf<InvalidDataException>());
    Assert.That(() => writer.WritePacket(new CodedPacket(1, new byte[_RECORD])), Throws.TypeOf<NotSupportedException>());
  }
}
