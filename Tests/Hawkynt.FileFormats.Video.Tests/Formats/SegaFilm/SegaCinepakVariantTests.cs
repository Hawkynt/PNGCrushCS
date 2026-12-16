using System;
using System.Buffers.Binary;
using System.Linq;
using FileFormat.Codecs.Cinepak.Tests;
using FileFormat.SegaFilm;

namespace Hawkynt.FileFormats.Video.Tests.Formats.SegaFilm;

[TestFixture]
public sealed class SegaCinepakVariantTests {

  [TestCase("sega")]
  [TestCase("SEGA")]
  [Category("Unit")]
  public void EarlySegaCdCodec_IsRefusedByNameRatherThanDropped(string tag) {
    var film = _Film(tag, 0, [0, 1, 2, 3]);

    Assert.That(() => SegaFilmContainer.FromBytes(film),
      Throws.TypeOf<NotSupportedException>().With.Message.Contains(tag));
  }

  [TestCase(0)]
  [TestCase(2)]
  [TestCase(6)]
  [Category("Unit")]
  public void DocumentedCvidFraming_DemuxesToTheSameStandardPacket(int extraBytes) {
    var standard = CinepakTestStream.Frame(0, 4, 4,
      CinepakTestStream.Strip(CinepakTestStream.StripIntra, 0, 0, 4, 4,
        CinepakTestStream.Codebook(0x2600, CinepakTestStream.GreyEntry(20, 40, 60, 80)),
        CinepakTestStream.V1Vectors(0)));
    byte[] prefix = extraBytes switch {
      0 => [],
      2 => [0, 0],
      6 => [0xFE, 0, 0, 6, 0, 0],
      _ => throw new ArgumentOutOfRangeException(nameof(extraBytes)),
    };
    byte[] payload = [.. standard.AsSpan(0, 10), .. prefix, .. standard.AsSpan(10)];
    if (extraBytes != 0) {
      var stated = payload.Length - 8;
      payload[1] = (byte)(stated >> 16);
      payload[2] = (byte)(stated >> 8);
      payload[3] = (byte)stated;
    }

    var film = _Film("cvid", extraBytes == 6 ? 0u : 0x312E3039u, payload);
    var container = SegaFilmContainer.FromBytes(film);
    Assert.That(SegaFilmContainer.ReadPackets(container).Single().Data.ToArray(), Is.EqualTo(standard));
  }

  private static byte[] _Film(string tag, uint version, byte[] payload) {
    var fdscSize = version == 0 ? 20 : 32;
    var stabOffset = 16 + fdscSize;
    var headerSize = stabOffset + 32;
    var bytes = new byte[headerSize + payload.Length];
    "FILM"u8.CopyTo(bytes);
    _Write32(bytes, 4, (uint)headerSize);
    _Write32(bytes, 8, version);
    "FDSC"u8.CopyTo(bytes.AsSpan(16));
    _Write32(bytes, 20, (uint)fdscSize);
    for (var i = 0; i < 4; ++i)
      bytes[24 + i] = (byte)tag[i];
    _Write32(bytes, 28, 4);
    _Write32(bytes, 32, 4);
    "STAB"u8.CopyTo(bytes.AsSpan(stabOffset));
    _Write32(bytes, stabOffset + 4, 32);
    _Write32(bytes, stabOffset + 8, 15);
    _Write32(bytes, stabOffset + 12, 1);
    _Write32(bytes, stabOffset + 20, (uint)payload.Length);
    _Write32(bytes, stabOffset + 28, 1);
    payload.CopyTo(bytes, headerSize);
    return bytes;
  }

  private static void _Write32(byte[] bytes, int offset, uint value)
    => BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(offset, 4), value);
}
