using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using FileFormat.Codecs.Lza;
using FileFormat.Core;
using FileFormat.Lza;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Lza;

[TestFixture]
public sealed class LzaVideoEncoderTests {

  private const int _WIDTH = 40;
  private const int _HEIGHT = 12;

  private static MediaStreamInfo _Request(byte? version = null) => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("LZA "), CodecId = "LZANIM",
    Width = _WIDTH, Height = _HEIGHT, FrameRate = new Rational(25, 1), TimeBase = new Rational(1, 25),
    CodecPrivateData = version is { } v ? new[] { v } : ReadOnlyMemory<byte>.Empty,
  };

  private static byte[] _Palette(int shift) {
    var palette = new byte[768];
    for (var i = 0; i < 768; ++i)
      palette[i] = ChannelScaling.Expand6((i + shift) % 64);
    return palette;
  }

  private static RawImage _Picture(byte[] indices, byte[] palette) => new() {
    Width = _WIDTH, Height = _HEIGHT, Format = PixelFormat.Indexed8, PixelData = indices, Palette = palette, PaletteCount = 256,
  };

  // A picture with repeated texture (LZO), a few scattered pixels (skip packets), an unchanged
  // picture, a palette change, and a changed band in the middle.
  private static List<RawImage> _Sequence() {
    var first = new byte[_WIDTH * _HEIGHT];
    for (var i = 0; i < first.Length; ++i)
      first[i] = (byte)(i % 13 + (i / _WIDTH % 3) * 20);
    Array.Clear(first, 0, _WIDTH * 2);
    var scattered = (byte[])first.Clone();
    scattered[_WIDTH * 5 + 3] = 200;
    scattered[_WIDTH * 5 + 30] = 201;
    scattered[_WIDTH * 9 + 17] = 202;
    var band = (byte[])scattered.Clone();
    new Random(1904).NextBytes(band.AsSpan(_WIDTH * 6, _WIDTH * 2));
    return [
      _Picture(first, _Palette(0)), _Picture(scattered, _Palette(0)), _Picture(scattered, _Palette(0)),
      _Picture(scattered, _Palette(7)), _Picture(band, _Palette(7)),
    ];
  }

  private static (MediaStreamInfo Stream, List<CodedPacket> Packets) _Encode(IEnumerable<RawImage> pictures, MediaStreamInfo? request = null) {
    var encoder = LzaVideoEncoder.Create(request ?? _Request());
    var packets = new List<CodedPacket>();
    var n = 0;
    foreach (var picture in pictures)
      packets.AddRange(encoder.EncodePackets(picture, n++));
    return (encoder.DescribeStream(), packets);
  }

  private static List<(int Skip, byte Method)> _Blocks(CodedPacket packet, byte version) {
    var data = packet.Data.Span;
    var blocks = new List<(int, byte)>();
    var at = 3;
    for (var i = 0; i < BinaryPrimitives.ReadUInt16LittleEndian(data[1..]); ++i) {
      var skip = BinaryPrimitives.ReadUInt16LittleEndian(data[at..]);
      var method = version == 1 ? (byte)1 : data[at + 2];
      var header = version == 1 ? 6 : 7;
      var size = BinaryPrimitives.ReadInt32LittleEndian(data[(at + header - 4)..]);
      blocks.Add((skip, method));
      at += header + size;
    }
    Assert.That(at, Is.EqualTo(data.Length));
    return blocks;
  }

  private static RawImage[] _Decode(MediaStreamInfo stream, IEnumerable<CodedPacket> packets)
    => VideoIO.Decode(packets, stream, VideoFormatRegistry.CreateDecoder).Select(f => f.Image).ToArray();

  [Test]
  [Category("Unit")]
  public void VersionTwoSkipsUnchangedLinesAndPicksTheSmallerBlockCoding() {
    var pictures = _Sequence();
    var (stream, packets) = _Encode(pictures);
    var pixels = packets.Where(p => p.Data.Span[0] == 1).ToArray();
    Assert.Multiple(() => {
      Assert.That(packets.Select(p => p.Data.Span[0]), Is.EqualTo(new byte[] { 2, 1, 1, 1, 2, 1, 1 }));
      Assert.That(stream.CodecPrivateData.ToArray(), Is.EqualTo(new byte[] { 2 }));
      Assert.That(stream.FrameRate, Is.EqualTo(new Rational(1000, 40)));
      Assert.That(pixels.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 40, 80, 120, 160 }));
      Assert.That(_Blocks(pixels[0], 2), Is.EqualTo(new[] { (2, (byte)1) }), "zero lines of the cleared screen are skipped");
      Assert.That(_Blocks(pixels[1], 2).Select(b => b.Method), Is.All.EqualTo((byte)2), "scattered pixels are cheaper as skip packets");
      Assert.That(_Blocks(pixels[2], 2), Is.Empty, "an unchanged picture has no blocks");
      Assert.That(_Blocks(pixels[4], 2).Single().Skip, Is.EqualTo(6));
    });

    var decoded = _Decode(stream, packets);
    Assert.That(decoded, Has.Length.EqualTo(pictures.Count));
    for (var i = 0; i < pictures.Count; ++i) {
      Assert.That(decoded[i].PixelData, Is.EqualTo(pictures[i].PixelData), $"frame {i}");
      Assert.That(decoded[i].Palette, Is.EqualTo(pictures[i].Palette), $"frame {i}");
    }
  }

  [Test]
  [Category("Unit")]
  public void VersionOneUsesOnlyLzoBlocks() {
    var pictures = _Sequence();
    var (stream, packets) = _Encode(pictures, _Request(1));
    Assert.That(stream.CodecPrivateData.ToArray(), Is.EqualTo(new byte[] { 1 }));
    Assert.That(packets.Where(p => p.Data.Span[0] == 1).SelectMany(p => _Blocks(p, 1)).Select(b => b.Method), Is.All.EqualTo((byte)1));
    Assert.That(_Decode(stream, packets).Select(f => f.PixelData), Is.EqualTo(pictures.Select(p => p.PixelData)));
  }

  [Test]
  [Category("Unit")]
  public void MuxedAnimationHasThePlayerHeaderAndReadsBack() {
    var pictures = _Sequence();
    var (stream, packets) = _Encode(pictures);
    var file = VideoIO.Mux<LzaWriter>([stream], packets);
    Assert.Multiple(() => {
      Assert.That(file.AsSpan(0, 7).ToArray(), Is.EqualTo("LZANIM\x02"u8.ToArray()));
      Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(7)), Is.EqualTo(pictures.Count));
      Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(9)), Is.EqualTo(_WIDTH));
      Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(11)), Is.EqualTo(_HEIGHT));
      Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(13)), Is.EqualTo(40));
      Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.Lza));
    });
    var container = LzaContainer.FromBytes(file);
    var streams = LzaContainer.Streams(container);
    var read = LzaContainer.ReadPackets(container).ToArray();
    Assert.That(_Decode(streams.Single(), read).Select(f => f.PixelData), Is.EqualTo(pictures.Select(p => p.PixelData)));
    Assert.That(VideoIO.Mux<LzaWriter>(streams, read), Is.EqualTo(file), "packet copy is exact");
  }

  [Test]
  [Category("Unit")]
  public void CompressorRoundTripsAwkwardInputs() {
    var random = new Random(9);
    var noise = new byte[70000];
    random.NextBytes(noise);
    var cases = new[] {
      Array.Empty<byte>(), new byte[] { 7 }, new byte[1000], noise,
      Enumerable.Range(0, 20000).Select(i => (byte)(i % 3 == 0 ? random.Next(256) : i % 17)).ToArray(),
      Enumerable.Range(0, 40000).Select(i => (byte)(i / 300)).ToArray(),
      noise[..300].Concat(noise[..300]).Concat(noise[..600]).ToArray(),
    };
    foreach (var input in cases) {
      var compressed = Lzo1cCompressor.Compress(input);
      Assert.DoesNotThrow(() => Lzo1cCompressor.Verify(input, compressed), $"{input.Length} bytes");
    }
    Assert.That(Lzo1cCompressor.Compress(new byte[1000]), Has.Length.LessThan(20));
  }

  [Test]
  [Category("Unit")]
  public void RefusesWhatTheFormatCannotHold() {
    var encoder = LzaVideoEncoder.Create(_Request());
    var palette = _Palette(0);
    palette[0] = 2;
    Assert.Throws<NotSupportedException>(() => encoder.EncodePackets(_Picture(new byte[_WIDTH * _HEIGHT], palette), 0).ToArray());
    var (stream, packets) = _Encode(_Sequence());
    Assert.Throws<NotSupportedException>(() => VideoIO.Mux<LzaWriter>([PaletteGameStreams.With(stream, codecPrivateData: new byte[] { 3 })], packets));
    Assert.Throws<NotSupportedException>(() => VideoIO.Mux<LzaWriter>([PaletteGameStreams.With(stream, frameRate: new Rational(3, 1))], packets));
    Assert.Throws<InvalidDataException>(() => VideoIO.Mux<LzaWriter>([stream], packets.Select(p => p with { PresentationTimestamp = p.PresentationTimestamp + 1 })));
    Assert.Throws<InvalidDataException>(() => VideoIO.Mux<LzaWriter>([stream], [packets[1] with { Data = packets[1].Data[..^1] }]));
  }

  // ------------------------------------------------------------------------------------------
  // Independent LZO1C: the LZO 2.10 library itself, where it is installed.
  // ------------------------------------------------------------------------------------------

  // Bound through the handle _RequireLzo loaded: a machine with only the runtime package has
  // liblzo2.so.2 but not the unversioned name a [DllImport("lzo2")] would probe for.
  private static IntPtr _lzo;

  private static unsafe int _LzoDecompress(byte[] source, nuint sourceLength, byte[] destination, ref nuint destinationLength, IntPtr work) {
    var function = (delegate* unmanaged<byte*, nuint, byte*, nuint*, IntPtr, int>)NativeLibrary.GetExport(_lzo, "lzo1c_decompress_safe");
    fixed (byte* s = source) fixed (byte* d = destination) fixed (nuint* l = &destinationLength)
      return function(s, sourceLength, d, l, work);
  }

  private static unsafe int _LzoCompress(byte[] source, nuint sourceLength, byte[] destination, ref nuint destinationLength, byte[] work, int level) {
    var function = (delegate* unmanaged<byte*, nuint, byte*, nuint*, byte*, int, int>)NativeLibrary.GetExport(_lzo, "lzo1c_compress");
    fixed (byte* s = source) fixed (byte* d = destination) fixed (nuint* l = &destinationLength) fixed (byte* w = work)
      return function(s, sourceLength, d, l, w, level);
  }

  private static void _RequireLzo() {
    if (_lzo != IntPtr.Zero)
      return;

    if (!NativeLibrary.TryLoad("liblzo2.so.2", out _lzo) && !NativeLibrary.TryLoad("lzo2", out _lzo))
      Assert.Inconclusive("The LZO 2 library (liblzo2) is not installed.");
  }

  [Test]
  [Category("ExternalTool")]
  public void LzoLibraryDecompressesEveryEncodedBlock() {
    _RequireLzo();
    var pictures = _Sequence();
    var noise = new byte[_WIDTH * _HEIGHT];
    new Random(5).NextBytes(noise);
    pictures.Add(_Picture(noise, _Palette(7)));
    var (stream, packets) = _Encode(pictures, _Request(1));
    var canvas = new byte[_WIDTH * _HEIGHT];
    var blocks = 0;
    foreach (var packet in packets.Where(p => p.Data.Span[0] == 1)) {
      var data = packet.Data.ToArray();
      var at = 3;
      var cursor = 0;
      for (var i = 0; i < BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(1)); ++i) {
        cursor += BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(at)) * _WIDTH;
        var size = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(at + 2));
        var payload = data.AsSpan(at + 6, size).ToArray();
        var output = new byte[canvas.Length - cursor];
        nuint length = (nuint)output.Length;
        Assert.That(_LzoDecompress(payload, (nuint)payload.Length, output, ref length, IntPtr.Zero), Is.Zero, "lzo1c_decompress_safe");
        output.AsSpan(0, (int)length).CopyTo(canvas.AsSpan(cursor));
        cursor += (int)length;
        at += 6 + size;
        ++blocks;
      }
    }
    Assert.That(blocks, Is.GreaterThan(3));
    Assert.That(canvas, Is.EqualTo(noise), "the library rebuilt the last picture from the encoder's blocks");
  }

  [Test]
  [Category("ExternalTool")]
  public void DecoderReadsWhatTheLzoLibraryCompressesAtLevelNine() {
    _RequireLzo();
    var random = new Random(77);
    var input = Enumerable.Range(0, _WIDTH * _HEIGHT * 4).Select(i => (byte)(i % 5 == 0 ? random.Next(256) : i % 11)).ToArray();
    var compressed = new byte[input.Length * 2 + 64];
    nuint length = (nuint)compressed.Length;
    Assert.That(_LzoCompress(input, (nuint)input.Length, compressed, ref length, new byte[1 << 20], 9), Is.Zero);
    var output = new byte[input.Length];
    Assert.That(Lzo1cDecode(compressed.AsSpan(0, (int)length), output), Is.EqualTo(input.Length));
    Assert.That(output, Is.EqualTo(input));
  }

  private static int Lzo1cDecode(ReadOnlySpan<byte> source, byte[] destination) {
    // Through the public path: one LZO block of whole lines in a version-1 record.
    var record = new byte[3 + 6 + source.Length];
    record[0] = 1;
    record[1] = 1;
    BinaryPrimitives.WriteInt32LittleEndian(record.AsSpan(5), source.Length);
    source.CopyTo(record.AsSpan(9));
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("LZA "), CodecId = "LZANIM",
      Width = _WIDTH, Height = destination.Length / _WIDTH, CodecPrivateData = new byte[] { 1 },
    };
    var picture = _Decode(stream, [new CodedPacket(0, record)]).Single();
    picture.PixelData.CopyTo(destination, 0);
    return picture.PixelData.Length;
  }

  // ------------------------------------------------------------------------------------------
  // The original CAR01.LZA (LZA_CAR01_SAMPLE), used locally only.
  // ------------------------------------------------------------------------------------------

  [Test]
  [Category("Conformance")]
  public void OriginalCarAnimationRemuxesExactlyAndReencodesToTheSamePictures() {
    var path = Environment.GetEnvironmentVariable("LZA_CAR01_SAMPLE");
    if (string.IsNullOrEmpty(path) || !File.Exists(path))
      Assert.Inconclusive("Set LZA_CAR01_SAMPLE to CAR01.LZA from the original LZANIM2.ZIP.");
    var original = File.ReadAllBytes(path!);
    var container = LzaContainer.FromBytes(original);
    var streams = LzaContainer.Streams(container);
    var read = LzaContainer.ReadPackets(container).ToArray();
    Assert.That(VideoIO.Mux<LzaWriter>(streams, read), Is.EqualTo(original));

    var pictures = _Decode(streams.Single(), read);
    Assert.That(pictures, Has.Length.EqualTo(72));
    var (stream, packets) = _Encode(pictures, streams.Single());
    var file = VideoIO.Mux<LzaWriter>([stream], packets);
    var again = LzaContainer.FromBytes(file);
    var decoded = _Decode(LzaContainer.Streams(again).Single(), LzaContainer.ReadPackets(again));
    Assert.That(decoded.Select(f => f.ToRgb24()), Is.EqualTo(pictures.Select(f => f.ToRgb24())));
    Assert.That(file.AsSpan(0, 17).ToArray(), Is.EqualTo(original.AsSpan(0, 17).ToArray()), "same header fields");
    TestContext.Out.WriteLine($"CAR01: original {original.Length} bytes, re-encoded {file.Length} bytes");
  }
}
