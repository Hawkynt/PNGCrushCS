using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Linq;
using FileFormat.Core;
using FileFormat.Swf;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Swf;

[TestFixture]
public sealed class SwfContainerTests {

  // RECT (one zero bit per coordinate), 25 fps, two frames; two video character definitions.
  private static byte[] _Movie() {
    byte[] body = [
      0x08, 0, 0, 25, 2, 0,
      0x0A, 0x0F, 7, 0, 2, 0, 16, 0, 8, 0, 0, 2,
      0x0A, 0x0F, 9, 0, 1, 0, 32, 0, 16, 0, 0, 3,
      0x46, 0x0F, 7, 0, 0, 0, 0x12, 0x34,
      0x40, 0,
      0x45, 0x0F, 9, 0, 1, 0, 0x56,
      0x40, 0, 0, 0,
    ];
    var file = new byte[8 + body.Length];
    "FWS"u8.CopyTo(file);
    file[3] = 9;
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(4), (uint)file.Length);
    body.CopyTo(file, 8);
    return file;
  }

  [Test]
  [Category("Unit")]
  public void SignedStageRectAndHeaderAreExposed() {
    // Nbits=6, Xmin=-20, Xmax=20, Ymin=-10, Ymax=10.
    var file = _Wrap([0x35, 0x8A, 0x6C, 0x50, 0x80, 0x18, 3, 0, 0, 0]);
    var movie = SwfContainer.FromBytes(file);
    Assert.Multiple(() => {
      Assert.That(movie.Version, Is.EqualTo(9));
      Assert.That(movie.Compression, Is.EqualTo(SwfCompression.Uncompressed));
      Assert.That(movie.StageRect, Is.EqualTo((-20, 20, -10, 10)));
      Assert.That(movie.FrameRate, Is.EqualTo(new Rational(6272, 256)));
      Assert.That(movie.DeclaredFrameCount, Is.EqualTo(3));
    });
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(4), (uint)file.Length + 1);
    var truncated = SwfContainer.FromBytes(file);
    Assert.Throws<InvalidDataException>(() => SwfContainer.ReadPackets(truncated).ToArray());
  }

  [TestCase(false)]
  [TestCase(true)]
  [Category("Unit")]
  public void MultipleCharactersAndCompressedBody(bool compressed) {
    var file = _Movie();
    if (compressed) {
      using var output = new MemoryStream();
      file[0] = (byte)'C';
      output.Write(file.AsSpan(0, 8));
      using (var zlib = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true))
        zlib.Write(file.AsSpan(8));
      file = output.ToArray();
    }
    var movie = SwfContainer.FromBytes(file);
    var streams = SwfContainer.Streams(movie);
    var packets = SwfContainer.ReadPackets(movie).ToArray();
    Assert.Multiple(() => {
      Assert.That(SwfContainer.MatchesSignature(file), Is.True);
      Assert.That(streams.Count, Is.EqualTo(2));
      Assert.That(streams[0].Codec, Is.EqualTo(CodecTag.FromCharacters("FLV1")));
      Assert.That(streams[1].Width, Is.EqualTo(32));
      Assert.That(streams[0].TimeBase, Is.EqualTo(new Rational(256, 6400)));
      Assert.That(packets.Select(p => p.StreamIndex), Is.EqualTo(new[] { 0, 1 }));
      Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 1 }));
      Assert.That(packets[0].Data.ToArray(), Is.EqualTo(new byte[] { 0x12, 0x34 }));
    });
    file[0] = 0;
    Assert.That(SwfContainer.MatchesSignature(file), Is.Not.True);
  }

  [Test]
  [Category("Unit")]
  public void LzmaBodyMatchesUncompressedMovie() {
    // Python liblzma FORMAT_RAW, LZMA1 dictionary 4096, lc=3, lp=0, pb=2.
    var file = Convert.FromHexString("5A57530D3B000000380000005D0010000000040030CD4A663683D984CF5CD2963249BAC7E7642642CB85D0B19AE7332A8FAE2850267A52A2DF1C01F43CA0DEFFDD6A7000");
    var expected = SwfContainer.ReadPackets(SwfContainer.FromBytes(_Movie())).ToArray();
    var actual = SwfContainer.ReadPackets(SwfContainer.FromBytes(file)).ToArray();
    Assert.That(actual.Select(p => p.Data.ToArray()), Is.EqualTo(expected.Select(p => p.Data.ToArray())));
    Assert.That(actual.Select(p => p.PresentationTimestamp), Is.EqualTo(expected.Select(p => p.PresentationTimestamp)));
    Assert.Throws<InvalidDataException>(() => SwfContainer.FromBytes(file[..^8]));
  }

  [Test]
  [Category("Unit")]
  public void TruncatedTagKeepsEarlierPackets() {
    var file = _Movie()[..^5];
    var movie = SwfContainer.FromBytes(file);
    using var packets = SwfContainer.ReadPackets(movie).GetEnumerator();
    Assert.That(packets.MoveNext(), Is.True);
    Assert.Throws<InvalidDataException>(() => packets.MoveNext());
  }

  [Test]
  [Category("Unit")]
  public void PacketCopyPreservesVideoBytesAndTiming() {
    var movie = SwfContainer.FromBytes(_Movie());
    var bytes = VideoIO.Mux<SwfWriter>(SwfContainer.Streams(movie), SwfContainer.ReadPackets(movie));
    var roundTrip = SwfContainer.FromBytes(bytes);
    var packets = SwfContainer.ReadPackets(roundTrip).ToArray();
    Assert.That(packets.Select(p => p.Data.ToArray()), Is.EqualTo(new byte[][] { [0x12, 0x34], [0x56] }));
    Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 1 }));
  }

  [TestCase(false)]
  [TestCase(true)]
  [Category("Unit")]
  public void JpegPacketCopyRetainsDimensionsAndAlpha(bool alpha) {
    // SOI, SOF0 (2x1, one component), EOI. Only marker framing is under test.
    byte[] jpeg = [0xFF, 0xD8, 0xFF, 0xC0, 0, 11, 8, 0, 1, 0, 2, 1, 1, 0x11, 0, 0xFF, 0xD9];
    byte[] extra = alpha ? [0x78, 0x9C, 0x63, 0x60, 0, 0, 0, 2, 0, 1] : [];
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("MJPG"),
      Width = 2, Height = 1, FrameRate = new(25, 1), TimeBase = new(1, 25),
    };
    var bytes = VideoIO.Mux<SwfWriter>([stream], [new CodedPacket(0, jpeg, 0, 0, 1, true, ContainerPrivateData: extra)]);
    var movie = SwfContainer.FromBytes(bytes);
    var actual = SwfContainer.ReadPackets(movie).Single();
    Assert.Multiple(() => {
      Assert.That(SwfContainer.Streams(movie).Single().Width, Is.EqualTo(2));
      Assert.That(SwfContainer.Streams(movie).Single().Height, Is.EqualTo(1));
      Assert.That(actual.Data.ToArray(), Is.EqualTo(jpeg));
      Assert.That(actual.ContainerPrivateData.ToArray(), Is.EqualTo(extra));
    });
  }

  [TestCase(2, ".mp3")]
  [TestCase(3, "sowt")]
  [TestCase(1, null)]
  [Category("Unit")]
  public void StreamingSoundPacketCopy(int compression, string? codecName) {
    byte flags = (byte)(compression << 4 | 0x0F);
    byte[] header = compression == 2 ? [0x0F, flags, 2, 0, 0, 0] : [0x0F, flags, 2, 0];
    byte[] prefix = compression == 2 ? [2, 0, 0xFF, 0xFF] : [];
    byte[] payload = [1, 2, 3, 4, 5, 6, 7, 8];
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Audio, Codec = codecName is null ? new CodecTag((uint)compression) : CodecTag.FromCharacters(codecName),
      SampleRate = 44100, Channels = 2, BitsPerSample = 16, TimeBase = new(1, 44100),
      ContainerPrivateData = header,
    };
    var input = new CodedPacket(0, payload, 0, 0, 2, true, ContainerPrivateData: prefix);
    var movie = SwfContainer.FromBytes(VideoIO.Mux<SwfWriter>([stream], [input]));
    var info = SwfContainer.Streams(movie).Single();
    var packet = SwfContainer.ReadPackets(movie).Single();
    Assert.Multiple(() => {
      Assert.That(info.Codec, Is.EqualTo(stream.Codec));
      Assert.That(info.SampleRate, Is.EqualTo(44100));
      Assert.That(info.Channels, Is.EqualTo(2));
      Assert.That(packet.Duration, Is.EqualTo(2));
      Assert.That(packet.Data.ToArray(), Is.EqualTo(payload));
      Assert.That(packet.ContainerPrivateData.ToArray(), Is.EqualTo(prefix));
    });
  }

  [Test]
  [Category("Unit")]
  public void Mp3StreamHeadWithoutLatencySeekIsReadAndCopied() {
    // usa11.swf in FFmpeg's corpus: SoundStreamHead 0B 2B 2D 07, MP3 22050 Hz stereo, no LatencySeek.
    byte[] header = [0x0B, 0x2B, 0x2D, 0x07];
    byte[] prefix = [0x2D, 0x07, 0, 0];
    byte[] payload = [0xFF, 0xF3, 0x48, 0xC4];
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Audio, Codec = CodecTag.FromCharacters(".mp3"),
      SampleRate = 22050, Channels = 2, BitsPerSample = 16, TimeBase = new(1, 22050),
      ContainerPrivateData = header,
    };
    var movie = SwfContainer.FromBytes(VideoIO.Mux<SwfWriter>([stream], [new CodedPacket(0, payload, 0, 0, 0x072D, true, ContainerPrivateData: prefix)]));
    var info = SwfContainer.Streams(movie).Single();
    var packet = SwfContainer.ReadPackets(movie).Single();
    Assert.Multiple(() => {
      Assert.That(info.ContainerPrivateData.ToArray(), Is.EqualTo(header));
      Assert.That(info.SampleRate, Is.EqualTo(22050));
      Assert.That(packet.Duration, Is.EqualTo(0x072D));
      Assert.That(packet.Data.ToArray(), Is.EqualTo(payload));
    });
  }

  [Test]
  [Category("Unit")]
  public void NestedStreamingSoundDoesNotReplaceRootSound() {
    byte[] body = [
      0x08, 0, 0, 25, 1, 0,
      0x44, 0x0B, 0x0E, 0x3E, 1, 0,
      0xD2, 0x09, 9, 0, 1, 0,
      0x44, 0x0B, 0x0E, 0x3E, 1, 0,
      0xC2, 0x04, 3, 4,
      0x40, 0, 0, 0,
      0xC2, 0x04, 1, 2,
      0x40, 0, 0, 0,
    ];
    var movie = SwfContainer.FromBytes(_Wrap(body));
    Assert.That(SwfContainer.Streams(movie).Count, Is.EqualTo(2));
    var packets = SwfContainer.ReadPackets(movie).ToArray();
    Assert.That(packets.Select(p => p.StreamIndex), Is.EqualTo(new[] { 1, 0 }));
    Assert.That(packets.Select(p => p.Data.ToArray()), Is.EqualTo(new byte[][] { [3, 4], [1, 2] }));
  }

  [Test]
  [Category("Unit")]
  public void EventSoundPreservesSampleCountAndPayload() {
    byte[] body = [
      0x08, 0, 0, 25, 1, 0,
      0x89, 0x03, 7, 0, 0x3E, 1, 0, 0, 0, 0x12, 0x34,
      0x40, 0, 0, 0,
    ];
    var movie = SwfContainer.FromBytes(_Wrap(body));
    var packet = SwfContainer.ReadPackets(movie).Single();
    Assert.That(packet.Duration, Is.EqualTo(1));
    Assert.That(packet.Data.ToArray(), Is.EqualTo(new byte[] { 0x12, 0x34 }));
    var copy = SwfContainer.FromBytes(VideoIO.Mux<SwfWriter>(SwfContainer.Streams(movie), [packet]));
    Assert.That(SwfContainer.ReadPackets(copy).Single().Data.ToArray(), Is.EqualTo(packet.Data.ToArray()));
  }

  [Test]
  [Category("Unit")]
  public void XmpMetadataSurvivesPacketCopy() {
    var movie = SwfContainer.FromBytes(_Movie());
    var metadata = new VideoMetadata { TextEntries = [new("SWF:XMP", "<x:xmpmeta xmlns:x='adobe:ns:meta/'/>")] };
    var copy = SwfContainer.FromBytes(VideoIO.Mux<SwfWriter>(SwfContainer.Streams(movie), SwfContainer.ReadPackets(movie), metadata));
    Assert.That(SwfContainer.Metadata(copy).TextEntries, Is.EqualTo(metadata.TextEntries));
  }

  [Test]
  [Category("Unit")]
  public void Jpeg3DecodesStraightAlphaAndRejectsWrongPlaneSize() {
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("MJPG"),
      Width = 8, Height = 8, FrameRate = new(25, 1), TimeBase = new(1, 25),
    };
    var encoder = VideoFormatRegistry.CreateEncoder(stream);
    var rgb = Enumerable.Repeat((byte)64, 8 * 8 * 3).ToArray();
    Assert.That(encoder.TryEncode(new RawImage {
      Width = 8, Height = 8, Format = PixelFormat.Rgb24, PixelData = rgb,
    }, 0, out var packet), Is.True);
    var baselineDecoder = VideoFormatRegistry.CreateDecoder(stream);
    Assert.That(baselineDecoder.TryDecode(packet, out var baseline), Is.True);
    var baselineRgb = baseline.ToRgb24();
    var alpha = Enumerable.Range(0, 64).Select(i => (byte)(i % 3 == 0 ? 0 : i % 3 == 1 ? 128 : 255)).ToArray();
    var movie = SwfContainer.FromBytes(VideoIO.Mux<SwfWriter>([stream],
      [packet with { ContainerPrivateData = _Deflate(alpha) }]));
    var info = SwfContainer.Streams(movie).Single();
    var decoder = VideoFormatRegistry.CreateDecoder(info);
    var coded = SwfContainer.ReadPackets(movie).Single();
    Assert.That(decoder.TryDecode(coded, out var frame), Is.True);
    Assert.That(frame.Format, Is.EqualTo(PixelFormat.Rgba32));
    var expected = new byte[64 * 4];
    for (var i = 0; i < alpha.Length; ++i) {
      var a = alpha[i];
      for (var channel = 0; channel < 3; ++channel)
        expected[i * 4 + channel] = a == 0 ? (byte)0
          : (byte)((Math.Min(baselineRgb[i * 3 + channel], a) * 255 + a / 2) / a);
      expected[i * 4 + 3] = a;
    }
    Assert.That(frame.PixelData, Is.EqualTo(expected));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(coded with { ContainerPrivateData = _Deflate(alpha[..^1]) }, out _));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(coded with { ContainerPrivateData = _Deflate(new byte[65]) }, out _));
    Assert.That(baselineDecoder.TryDecode(coded, out var ordinary), Is.True);
    Assert.That(ordinary.ToRgb24(), Is.EqualTo(baselineRgb));
  }

  [TestCase(SwfCompression.Uncompressed, "FWS")]
  [TestCase(SwfCompression.Zlib, "CWS")]
  [TestCase(SwfCompression.Lzma, "ZWS")]
  [Category("Unit")]
  public void WriterCompressionPreservesLongPackets(SwfCompression compression, string signature) {
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("FLV1"),
      Width = 16, Height = 16, FrameRate = new(25, 1), TimeBase = new(1, 25),
    };
    var payload = new byte[100000];
    new Random(1420).NextBytes(payload.AsSpan(0, 2048));
    for (var i = 2048; i < payload.Length; ++i)
      payload[i] = payload[i % 2048];
    var writer = VideoIO.CreateWriter<SwfWriter>([stream]);
    writer.Compression = compression;
    writer.WritePacket(new CodedPacket(0, payload, 0, 0, 1, true));
    var file = writer.Finish();
    Assert.That(System.Text.Encoding.ASCII.GetString(file, 0, 3), Is.EqualTo(signature));
    if (compression == SwfCompression.Lzma) {
      Assert.That(file[3], Is.GreaterThanOrEqualTo(13));
      Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(8)), Is.EqualTo(file.Length - 17));
      Assert.That(file.Length, Is.LessThan(payload.Length / 2));
    }
    var movie = SwfContainer.FromBytes(file);
    Assert.That(SwfContainer.ReadPackets(movie).Single().Data.ToArray(), Is.EqualTo(payload));
    Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(4)), Is.GreaterThan(payload.Length));
  }

  private static byte[] _Deflate(byte[] data) {
    using var output = new MemoryStream();
    using (var zlib = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true))
      zlib.Write(data);
    return output.ToArray();
  }

  private static byte[] _Wrap(byte[] body) {
    var file = new byte[8 + body.Length];
    "FWS"u8.CopyTo(file);
    file[3] = 9;
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(4), (uint)file.Length);
    body.CopyTo(file, 8);
    return file;
  }
}
