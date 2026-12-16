using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Codecs;
using FileFormat.Core;
using FileFormat.Sks;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Sks;

[TestFixture]
public sealed class SksContainerTests {

  [Test]
  [Category("Unit")]
  public void IndexedPicturesExposeNativeCodecGeometryTimingAndOriginalPackets() {
    var first = _Jpeg(64);
    var second = _Jpeg(160);
    var file = _Fixture(first, second);

    var container = SksContainer.FromBytes(file);
    var stream = SksContainer.Streams(container).Single();
    var packets = SksContainer.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.Sks));
      Assert.That(stream.CodecId, Is.EqualTo("sks"));
      Assert.That(stream.Codec, Is.EqualTo(CodecTag.FromCharacters("sks ")));
      Assert.That(stream.Width, Is.EqualTo(16));
      Assert.That(stream.Height, Is.EqualTo(8));
      Assert.That(stream.FrameRate, Is.EqualTo(new Rational(25, 1)));
      Assert.That(stream.TimeBase, Is.EqualTo(new Rational(1, 25)));
      Assert.That(stream.DeclaredFrameCount, Is.EqualTo(2));
      Assert.That(SksContainer.Metadata(container).Duration, Is.EqualTo(TimeSpan.FromMilliseconds(80)));
      Assert.That(packets.Select(p => p.Data.ToArray()), Is.EqualTo(new[] { first, second }));
      Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 1 }));
      Assert.That(packets.Select(p => p.DecodeTimestamp), Is.EqualTo(new long?[] { 0, 1 }));
      Assert.That(packets.Select(p => p.Duration), Is.EqualTo(new long?[] { 1, 1 }));
      Assert.That(packets.All(p => p.IsKeyFrame && p.StreamIndex == 0), Is.True);
      Assert.That(SksContainer.ReadFrame(container, 1).Data.ToArray(), Is.EqualTo(second));
      Assert.That(SksContainer.ReadPackets(container, 1), Is.Empty);
      Assert.That(MotionJpegDecoder.Accepts(stream), Is.False);
    });

    file[0] ^= 1;
    Assert.That(SksContainer.MatchesSignature(file), Is.Not.True);
    Assert.That(VideoFormatRegistry.Detect(file), Is.Not.EqualTo(VideoFormat.Sks));
  }

  [Test]
  [Category("Unit")]
  public void TruncatedLastPictureDoesNotHideEarlierCompletePictures() {
    var first = _Jpeg(64);
    var file = _Fixture(first, _Jpeg(160));
    var container = SksContainer.FromBytes(file[..^1]);
    using var packets = SksContainer.ReadPackets(container).GetEnumerator();
    Assert.That(packets.MoveNext(), Is.True);
    Assert.That(packets.Current.Data.ToArray(), Is.EqualTo(first));
    Assert.Throws<InvalidDataException>(() => packets.MoveNext());
    Assert.Throws<InvalidDataException>(() => SksContainer.ReadFrame(container, 1));
  }

  [Test]
  [Category("Unit")]
  public void TruncatedIndexAndOversizedCountAreRejectedBeforeWalkingPackets() {
    var file = _Fixture(_Jpeg(64));
    Assert.Throws<InvalidDataException>(() => SksContainer.FromBytes(file[..39]));
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(16), uint.MaxValue);
    Assert.Throws<InvalidDataException>(() => SksContainer.FromBytes(file));
  }

  [TestCase(0u, 4u)]
  [TestCase(47u, 4u)]
  [TestCase(48u, 0u)]
  [TestCase(48u, uint.MaxValue)]
  [TestCase(uint.MaxValue, 4u)]
  [Category("Unit")]
  public void DamagedIndexEntryIsRejectedWithoutAllocating(uint offset, uint size) {
    var file = _Fixture(_Jpeg(64));
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(32), offset);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(36), size);
    var container = SksContainer.FromBytes(file);
    Assert.Throws<InvalidDataException>(() => SksContainer.ReadFrame(container, 0));
    Assert.Throws<ArgumentOutOfRangeException>(() => SksContainer.ReadFrame(container, -1));
    Assert.Throws<ArgumentOutOfRangeException>(() => SksContainer.ReadFrame(container, 1));
  }

  [TestCase(4)]
  [TestCase(8)]
  [TestCase(12)]
  [Category("Unit")]
  public void ZeroGeometryOrFrameRateIsRejected(int field) {
    var file = _Fixture(_Jpeg(64));
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(field), 0);
    Assert.Throws<InvalidDataException>(() => SksContainer.FromBytes(file));
  }

  [Test]
  [Category("Unit")]
  public void NativePacketCopyPreservesIndexPayloadAndReservedBytes() {
    var first = _Jpeg(64);
    var second = _Jpeg(160);
    var file = _Fixture(first, second);
    file[20] = 0xA5;
    file[55] = 0xC3; // Last byte of the index padding for two frames.
    var container = SksContainer.FromBytes(file);
    var result = VideoIO.Mux<SksWriter>(SksContainer.Streams(container),
      SksContainer.ReadPackets(container), SksContainer.Metadata(container));
    Assert.That(result, Is.EqualTo(file));

    var remuxed = SksContainer.FromBytes(result);
    Assert.Multiple(() => {
      Assert.That(SksContainer.ReadPackets(remuxed).Select(p => p.Data.ToArray()), Is.EqualTo(new[] { first, second }));
      Assert.That(SksContainer.Streams(remuxed).Single().ContainerPrivateData.ToArray(),
        Is.EqualTo(SksContainer.Streams(container).Single().ContainerPrivateData.ToArray()));
    });
  }

  [Test]
  [Category("Unit")]
  public void WriterRefusesUnsupportedStreamsTimingAndUnverifiedSizeConvention() {
    var stream = SksContainer.Streams(SksContainer.FromBytes(_Fixture(_Jpeg(64)))).Single();
    var audio = new MediaStreamInfo { Index = 1, Kind = MediaStreamKind.Audio };
    Assert.Throws<NotSupportedException>(() => SksWriter.Create([stream, audio], VideoMetadata.Empty));
    Assert.Throws<NotSupportedException>(() => SksWriter.Create([new() {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("MJPG"),
      Width = 16, Height = 8, FrameRate = new(25, 1),
    }], VideoMetadata.Empty));

    var writer = SksWriter.Create([stream], VideoMetadata.Empty);
    Assert.Throws<InvalidDataException>(() => writer.WritePacket(new(0, _Jpeg(64), 7, 7, 1, true)));

    var file = _Fixture(_Jpeg(64));
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(40), 1);
    var container = SksContainer.FromBytes(file);
    Assert.Throws<NotSupportedException>(() => VideoIO.Mux<SksWriter>(
      SksContainer.Streams(container), SksContainer.ReadPackets(container)));
  }

  [Test]
  [Category("Unit")]
  public void ChromaIsExchangedBeforeRgbConversion() {
    var pixels = new byte[16 * 8 * 3];
    for (var i = 0; i < pixels.Length; i += 3) {
      pixels[i] = 180;
      pixels[i + 1] = 100;
      pixels[i + 2] = 60;
    }
    var encoder = MotionJpegVideoEncoder.Create(new() {
      Index = 0, Kind = MediaStreamKind.Video, Width = 16, Height = 8,
    });
    Assert.That(encoder.TryEncode(new RawImage {
      Width = 16, Height = 8, Format = PixelFormat.Rgb24, PixelData = pixels,
    }, 0, out var packet), Is.True);

    var file = _Fixture(packet.Data.ToArray());
    var decoded = VideoFormatRegistry.DecodeFrames(file).Single().Image;
    // JFIF transform: Y=119.36, Cb=94.50, Cr=171.25. Exchanging the chromas
    // produces about (72,128,196). Allow small JPEG quantisation/rounding errors.
    Assert.Multiple(() => {
      Assert.That(decoded.Width, Is.EqualTo(16));
      Assert.That(decoded.Height, Is.EqualTo(8));
      Assert.That(decoded.Format, Is.EqualTo(PixelFormat.Rgb24));
      Assert.That(decoded.PixelData[0], Is.EqualTo(72).Within(6));
      Assert.That(decoded.PixelData[1], Is.EqualTo(128).Within(6));
      Assert.That(decoded.PixelData[2], Is.EqualTo(196).Within(6));
    });
  }

  private static byte[] _Jpeg(byte gray) {
    var encoder = MotionJpegVideoEncoder.Create(new() {
      Index = 0, Kind = MediaStreamKind.Video, Width = 16, Height = 8,
    });
    Assert.That(encoder.TryEncode(new RawImage {
      Width = 16, Height = 8, Format = PixelFormat.Gray8,
      PixelData = Enumerable.Repeat(gray, 16 * 8).ToArray(),
    }, 0, out var packet), Is.True);
    return packet.Data.ToArray();
  }

  // Constructed from the documented field positions, not from the production reader.
  // The byte order and total-size convention remain unverified against the game.
  private static byte[] _Fixture(params byte[][] pictures) {
    var headerSize = 40 + 8 * pictures.Length;
    var file = new byte[headerSize + pictures.Sum(p => p.Length)];
    "SK10"u8.CopyTo(file);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(4), 16);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(8), 8);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(12), 25);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(16), (uint)pictures.Length);
    var offset = headerSize;
    for (var i = 0; i < pictures.Length; ++i) {
      BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(32 + 8 * i), (uint)offset);
      BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(36 + 8 * i), (uint)pictures[i].Length);
      pictures[i].CopyTo(file, offset);
      offset += pictures[i].Length;
    }
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(headerSize - 8), (uint)file.Length);
    return file;
  }
}
