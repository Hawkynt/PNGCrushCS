using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.Mp4;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Codecs.Tests;

[TestFixture]
public sealed class ProResRawVideoDecoderTests {

  [TestCase("aprn")]
  [TestCase("aprh")]
  [Category("Unit")]
  public void FlatFrameDecodesToNativeCfa(string tag) {
    var stream = _Stream(tag);
    Assert.That(VideoFormatRegistry.CanDecode(stream), Is.True);
    var decoder = ProResRawVideoDecoder.Create(stream);
    Assert.That(decoder.TryDecode(new(0, _Frame()), out var frame), Is.True);
    Assert.That(frame.Format, Is.EqualTo(PixelFormat.Cfa16));
    Assert.That(frame.CfaInfo, Is.EqualTo(new RawCfaInfo(RawCfaPattern.Rggb, 16)));
    Assert.That(frame.PixelData, Is.EqualTo(new byte[] { 0, 16, 0, 16, 0, 16, 0, 16 }));
    Assert.That(frame.Metadata!.TextEntries, Does.Contain(new TextMetadataEntry("ProRes RAW Black Level", "256")));
    Assert.That(decoder.TryDecode(new(0, ReadOnlyMemory<byte>.Empty), out _), Is.False);
    Assert.That(decoder.TryDecode(new(0, _Frame()), out var second), Is.True);
    Assert.That(second.PixelData, Is.EqualTo(frame.PixelData));
  }

  [Test]
  [Category("Unit")]
  public void TheFourComponentsLandOnTheirOwnBayerSites() {
    var packet = _Frame();
    // Rice order 12: first DC codes 0, 2, 4 and 6 (signed 0, 1, 2, 3).
    packet[93] = 0x10;
    packet[95] = 0x20;
    packet[97] = 0x30;
    // The default curve has slope 1/2 there, rounded to the nearest integer.
    var decoder = ProResRawVideoDecoder.Create(_Stream("aprn"));
    Assert.That(decoder.TryDecode(new(0, packet), out var frame), Is.True);
    Assert.That(frame.PixelData, Is.EqualTo(new byte[] { 2, 16, 1, 16, 0, 16, 1, 16 }));
  }

  [Test]
  [Category("Unit")]
  public void TruncatedBitFlippedAndOversizedFramesEitherDecodeOrRefuseCleanly() {
    var random = new Random(1558);
    var original = _Frame();
    for (var trial = 0; trial < 2000; ++trial) {
      var packet = (byte[])original.Clone();
      switch (trial % 4) {
        case 0:
          packet = packet[..random.Next(packet.Length)];
          break;
        case 1:
          // Header sizes and counts: maximal values must not allocate or loop unboundedly.
          packet[random.Next(Math.Min(packet.Length, 96))] = 0xFF;
          packet[random.Next(Math.Min(packet.Length, 96))] = 0xFF;
          break;
        default:
          for (var flips = random.Next(1, 7); flips > 0; --flips)
            packet[random.Next(packet.Length)] ^= (byte)(1 << random.Next(8));
          break;
      }
      var decoder = ProResRawVideoDecoder.Create(_Stream(trial % 2 == 0 ? "aprn" : "aprh"));
      try {
        _ = decoder.TryDecode(new(0, packet), out _);
      } catch (InvalidDataException) {
      } catch (NotSupportedException) {
      }
    }
  }

  [Test]
  [Category("Unit")]
  public void TruncatedTileAndUnknownPhaseRefuse() {
    var decoder = ProResRawVideoDecoder.Create(_Stream("aprh"));
    var packet = _Frame();
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, packet[..^1]), out _));
    packet[81] = 17;
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, packet), out _));
    packet[81] = 16;
    packet[25] = 1;
    Assert.Throws<NotSupportedException>(() => decoder.TryDecode(new(0, packet), out _));
  }

  [Test]
  [Category("Unit")]
  public void TileWidthsHalveAtTheRightEdgeAndTheLastRowIsCropped() {
    // 34x18: three 16-pixel columns, two rows, alignment 1.
    // Tile order: 2+1 columns on each row.
    var tiles = new[] { _FlatTile(2, 0), _FlatTile(1, 4), _FlatTile(2, 8), _FlatTile(1, 12) };
    var packet = _TiledFrame(34, 18, 2, tiles);
    var decoder = ProResRawVideoDecoder.Create(_Stream("aprn"));
    Assert.That(decoder.TryDecode(new(0, packet), out var frame), Is.True);
    Assert.That(frame.Width, Is.EqualTo(34));
    Assert.That(frame.Height, Is.EqualTo(18));
    Assert.That(frame.PixelData.Length, Is.EqualTo(34 * 18 * 2));
    for (var y = 0; y < 18; ++y)
      for (var x = 0; x < 34; ++x)
        Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(frame.PixelData.AsSpan((y * 34 + x) * 2)),
          Is.EqualTo(4096 + (y >= 16 ? 2 : 0) + (x >= 32 ? 1 : 0)), $"({x},{y})");
  }

  [Test]
  [Category("Unit")]
  public void NonzeroAcChangesVerticalFrequencyOnTheRedSitesOnly() {
    var tile = new byte[] {
      64, 1, 0, 2, 0, 2, 0, 2,
      0x80, 0, 0x80, 0, 0x80, 0,
      // DC=0, AC length=1, magnitude=8, positive sign, then zero suffix.
      0x80, 0x05, 0x68,
    };
    var packet = _TiledFrame(16, 16, 0, [tile]);
    var decoder = ProResRawVideoDecoder.Create(_Stream("aprh"));
    Assert.That(decoder.TryDecode(new(0, packet), out var frame), Is.True);
    Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(frame.PixelData), Is.EqualTo(4102));
    Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(frame.PixelData.AsSpan(14 * 16 * 2)), Is.EqualTo(4093));
    Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(frame.PixelData.AsSpan(2)), Is.EqualTo(4096));
  }

  [TestCase("aprn")]
  [TestCase("aprh")]
  [Category("Unit")]
  public void QuickTimePreservesTheSampleEntryAndDispatchesThePacket(string tag) {
    var entry = new byte[86];
    BinaryPrimitives.WriteUInt32BigEndian(entry, (uint)entry.Length);
    Encoding.ASCII.GetBytes(tag).CopyTo(entry, 4);
    entry[15] = 1;
    entry[33] = entry[35] = 2;
    entry[37] = entry[41] = 72;
    entry[49] = 1;
    entry[83] = 16;
    entry[84] = entry[85] = 255;
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters(tag),
      Width = 2, Height = 2, BitsPerPixel = 16, CodecPrivateData = entry,
      TimeBase = new Rational(1, 25), FrameRate = new Rational(25, 1),
    };
    var payload = _Frame();
    var movie = VideoFormatRegistry.Mux(VideoFormat.Mp4, [stream], [new(0, payload, 0, 0, 1, true)]);
    var container = Mp4Reader.FromBytes(movie);
    var described = Mp4Container.Streams(container).Single();
    Assert.That(described.Codec.ToString(), Is.EqualTo(tag));
    Assert.That(described.CodecPrivateData.ToArray(), Is.EqualTo(entry));
    var packet = Mp4Container.ReadPackets(container, described.Index).Single();
    Assert.That(packet.Data.ToArray(), Is.EqualTo(payload));
    Assert.That(VideoFormatRegistry.CreateDecoder(described).TryDecode(packet, out var decoded), Is.True);
    Assert.That(decoded.PixelData, Is.EqualTo(new byte[] { 0, 16, 0, 16, 0, 16, 0, 16 }));
  }

  private static byte[] _FlatTile(int blocks, int dc) {
    var length = blocks == 1 ? 2 : 3;
    var tile = new byte[8 + 4 * length];
    tile[0] = 64;
    tile[1] = 1;
    tile[3] = tile[5] = tile[7] = (byte)length;
    for (var i = 0; i < 4; ++i) {
      tile[8 + i * length] = 0x80;
      // The first DC is signed; for a second block, differential DC=0 starts at bit 13.
      tile[9 + i * length] = (byte)((dc * 8) | (blocks == 1 ? 0 : 4));
    }
    return tile;
  }

  private static byte[] _TiledFrame(int width, int height, ushort flags, byte[][] tiles) {
    var length = 80 + 2 * tiles.Length;
    foreach (var tile in tiles)
      length += tile.Length;
    var packet = new byte[length];
    BinaryPrimitives.WriteUInt32BigEndian(packet, (uint)length);
    "prrf"u8.CopyTo(packet.AsSpan(4));
    BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(8), 72);
    BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(16), (ushort)width);
    BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(18), (ushort)height);
    BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(78), flags);
    var at = 80 + 2 * tiles.Length;
    for (var i = 0; i < tiles.Length; ++i) {
      BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(80 + 2 * i), (ushort)tiles[i].Length);
      tiles[i].CopyTo(packet, at);
      at += tiles[i].Length;
    }
    return packet;
  }

  [Test]
  [Category("Unit")]
  public void CodecIdentifierIsAcceptedOnlyWithoutAConflictingTag() {
    Assert.That(ProResRawVideoDecoder.Accepts(new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, CodecId = "prores_raw",
    }), Is.True);
    Assert.That(ProResRawVideoDecoder.Accepts(new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, CodecId = "prores_raw", Codec = CodecTag.FromCharacters("apch"),
    }), Is.False);
  }

  [Test]
  [Category("Unit")]
  public void OptionalQuantizerAndCurveAndCameraMetadataAreReadFromTheHeader() {
    var plain = _Frame();
    var packet = new byte[plain.Length + 80];
    plain.AsSpan(0, 80).CopyTo(packet);
    plain.AsSpan(80).CopyTo(packet.AsSpan(160));
    BinaryPrimitives.WriteUInt32BigEndian(packet, (uint)packet.Length);
    BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(8), 152);
    BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(78), 17);
    packet.AsSpan(80, 64).Fill(2);
    for (var i = 0; i < 8; ++i)
      BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(144 + 2 * i), (ushort)(i * 8192));
    BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(26), 4095);
    BinaryPrimitives.WriteInt32BigEndian(packet.AsSpan(28), BitConverter.SingleToInt32Bits(1.5f));
    BinaryPrimitives.WriteInt32BigEndian(packet.AsSpan(32), BitConverter.SingleToInt32Bits(2.5f));
    BinaryPrimitives.WriteInt32BigEndian(packet.AsSpan(36), BitConverter.SingleToInt32Bits(1f));
    packet[177] = 0x10; // red DC=1, doubled by the quantizer
    var decoder = ProResRawVideoDecoder.Create(_Stream("aprn"));
    Assert.That(decoder.TryDecode(new(0, packet), out var frame), Is.True);
    Assert.That(frame.PixelData, Is.EqualTo(new byte[] { 2, 128, 0, 128, 0, 128, 0, 128 }));
    Assert.That(frame.Metadata!.TextEntries, Does.Contain(new TextMetadataEntry("ProRes RAW White Level", "4351")));
    Assert.That(frame.Metadata.TextEntries, Does.Contain(new TextMetadataEntry("ProRes RAW White Balance Red", "1.5")));
    Assert.That(frame.Metadata.TextEntries, Does.Contain(new TextMetadataEntry("ProRes RAW White Balance Blue", "2.5")));
    Assert.That(frame.Metadata.TextEntries, Does.Contain(new TextMetadataEntry("ProRes RAW Camera to XYZ Matrix", "1,0,0,0,0,0,0,0,0")));
  }

  private static MediaStreamInfo _Stream(string tag) => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters(tag), Width = 2, Height = 2,
  };

  private static byte[] _Frame() {
    var packet = new byte[98];
    BinaryPrimitives.WriteUInt32BigEndian(packet, (uint)packet.Length);
    "prrf"u8.CopyTo(packet.AsSpan(4));
    BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(8), 72);
    packet[17] = packet[19] = 2;
    packet[81] = 16;
    packet[82] = 64; // eight-byte tile header
    packet[83] = 1;
    packet[85] = packet[87] = packet[89] = 2;
    packet[90] = packet[92] = packet[94] = packet[96] = 0x80; // DC zero, then zero padding
    return packet;
  }
}
