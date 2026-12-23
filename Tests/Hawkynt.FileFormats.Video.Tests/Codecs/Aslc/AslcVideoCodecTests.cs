using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using FileFormat.Avi;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Codecs.Aslc.Tests;

[TestFixture]
public class AslcVideoCodecTests {

  private static readonly CodecTag _Aslc = CodecTag.FromCharacters("ASLC");

  // Synthetic picture sample shared with the generator of AslcVendorVectors.
  private static byte _Value(int x, int y, int channel) => (byte)(((x * 37 + y * 11 + channel * 53) ^ (x * y + channel)) & 255);

  private static byte[] _Format(string source, byte options, byte entropy, byte coder, byte parameter, uint version = 3, uint signature = 0xDEADDEAD) {
    var data = new byte[1084];
    BinaryPrimitives.WriteUInt32LittleEndian(data, 1084);
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(16), _Aslc.Value);
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(1064), signature);
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(1068), version);
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(1072), CodecTag.FromCharacters(source).Value);
    data[1076] = options;
    data[1078] = entropy;
    data[1079] = coder;
    data[1080] = parameter;
    return data;
  }

  private static MediaStreamInfo _Stream(int width, int height, byte[] format, int bits = 24) => new() {
    Index = 0,
    Kind = MediaStreamKind.Video,
    Codec = _Aslc,
    Width = width,
    Height = height,
    BitsPerPixel = bits,
    TimeBase = new Rational(1, 25),
    CodecPrivateData = format,
  };

  // The vendor's default configuration: prediction + decorrelation, Huffman, parameter 1.
  private static byte[] _VendorFormat(string source) => _Format(source, 5, 1, 3, 1);

  private static RawImage _Decode(MediaStreamInfo stream, byte[] packet) {
    var decoder = AslcVideoDecoder.Create(stream);
    Assert.That(decoder.TryDecode(new CodedPacket(0, packet, IsKeyFrame: true), out var frame), Is.True);
    return frame;
  }

  [Test]
  [Category("Unit")]
  public void VendorRgb24PacketDecodesToItsSourcePicture() {
    const int width = 24, height = 10;
    var frame = _Decode(_Stream(width, height, _VendorFormat("RGBY")), Convert.FromBase64String(AslcVendorVectors.Rgb24At24x10));
    Assert.That(frame.Format, Is.EqualTo(PixelFormat.Bgr24));
    // The vendor source was a bottom-up DIB: DIB row r is picture row height-1-r. The planes' last
    // coded row (picture row 0) holds the samples the vendor encoder's truncated last word destroys.
    for (var y = 1; y < height; ++y)
      for (var x = 0; x < width; ++x)
        for (var c = 0; c < 3; ++c)
          Assert.That(frame.PixelData[(y * width + x) * 3 + c], Is.EqualTo(_Value(x, height - 1 - y, c)), $"({x},{y}) channel {c}");
  }

  [Test]
  [Category("Unit")]
  public void VendorRgb32PacketDecodesItsColourPlanes() {
    const int width = 32, height = 16;
    var frame = _Decode(_Stream(width, height, _VendorFormat("RGBa"), 32), Convert.FromBase64String(AslcVendorVectors.Rgb32At32x16));
    for (var y = 1; y < height; ++y)
      for (var x = 0; x < width; ++x)
        for (var c = 0; c < 3; ++c)
          Assert.That(frame.PixelData[(y * width + x) * 3 + c], Is.EqualTo(_Value(x, height - 1 - y, c)), $"({x},{y}) channel {c}");
  }

  [Test]
  [Category("Unit")]
  public void VendorYuy2PacketDecodesToPlanarYuv422() {
    const int width = 16, height = 8;
    var frame = _Decode(_Stream(width, height, _VendorFormat("YUY2"), 16), Convert.FromBase64String(AslcVendorVectors.Yuy2At16x8));
    Assert.That(frame.Format, Is.EqualTo(PixelFormat.Yuv422P8));
    var chroma = width / 2;
    // Source bytes: value(i % 32, i / 32, 0) in Y0 U Y1 V order. Skip each plane's last row.
    for (var y = 0; y < height - 1; ++y)
      for (var x = 0; x < width; ++x) {
        var i = y * width * 2 + x * 2;
        Assert.That(frame.PixelData[y * width + x], Is.EqualTo(_Value(i % (2 * width), i / (2 * width), 0)), $"Y({x},{y})");
        if (x < chroma) {
          var u = y * width * 2 + x * 4 + 1;
          var v = u + 2;
          Assert.That(frame.PixelData[width * height + y * chroma + x], Is.EqualTo(_Value(u % (2 * width), u / (2 * width), 0)), $"U({x},{y})");
          Assert.That(frame.PixelData[width * height + chroma * height + y * chroma + x], Is.EqualTo(_Value(v % (2 * width), v / (2 * width), 0)), $"V({x},{y})");
        }
      }
  }

  [Test]
  [Category("Unit")]
  public void VendorYv12PacketDecodesToPlanarYuv420() {
    const int width = 16, height = 8;
    var frame = _Decode(_Stream(width, height, _VendorFormat("YV12"), 12), Convert.FromBase64String(AslcVendorVectors.Yv12At16x8));
    Assert.That(frame.Format, Is.EqualTo(PixelFormat.Yuv420P8));
    byte Source(int i) => _Value(i % width, i / width, 1);
    int chroma = width / 2, rows = height / 2, luma = width * height;
    for (var i = 0; i < luma - width; ++i)
      Assert.That(frame.PixelData[i], Is.EqualTo(Source(i)), $"Y {i}");
    // YV12 stores V before U; the decoded picture is Y, U, V.
    for (var i = 0; i < chroma * (rows - 1); ++i) {
      Assert.That(frame.PixelData[luma + i], Is.EqualTo(Source(luma + chroma * rows + i)), $"U {i}");
      Assert.That(frame.PixelData[luma + chroma * rows + i], Is.EqualTo(Source(luma + i)), $"V {i}");
    }
  }

  [Test]
  [Category("Unit")]
  public void EncoderRoundTripsExactlyIncludingEveryPlaneTail() {
    const int width = 64, height = 32;
    var random = new Random(1536);
    var pixels = new byte[width * height * 3];
    for (var i = 0; i < pixels.Length; ++i)
      pixels[i] = (byte)((i / 3 % width) * 3 + random.Next(0, 24));
    var picture = new RawImage { Width = width, Height = height, Format = PixelFormat.Bgr24, PixelData = pixels };

    var encoder = AslcVideoEncoder.Create(new MediaStreamInfo { Index = 0, Kind = MediaStreamKind.Video, Width = width, Height = height, TimeBase = new Rational(1, 25) });
    Assert.That(encoder.TryEncode(picture, 0, out var packet), Is.True);
    var described = encoder.DescribeStream();
    Assert.Multiple(() => {
      Assert.That(described.Codec, Is.EqualTo(_Aslc));
      Assert.That(described.CodecPrivateData.Length, Is.EqualTo(1084));
      Assert.That(described.CodecPrivateData.Span.Slice(1064, 20).ToArray(), Is.EqualTo(Convert.FromHexString("ADDEADDE03000000524742590500010301000000")));
      Assert.That(packet.IsKeyFrame, Is.True);
    });
    Assert.That(_Decode(described, packet.Data.ToArray()).PixelData, Is.EqualTo(pixels));
  }

  [Test]
  [Category("Unit")]
  public void EncoderMatchesTheVendorWeightsAndCodeWords() {
    const int width = 24, height = 10;
    var pixels = new byte[width * height * 3];
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x)
        for (var c = 0; c < 3; ++c)
          pixels[(y * width + x) * 3 + c] = _Value(x, height - 1 - y, c);
    var encoder = AslcVideoEncoder.Create(new MediaStreamInfo { Index = 0, Kind = MediaStreamKind.Video, Width = width, Height = height });
    Assert.That(encoder.TryEncode(new RawImage { Width = width, Height = height, Format = PixelFormat.Bgr24, PixelData = pixels }, null, out var packet), Is.True);

    var ours = packet.Data.ToArray();
    var vendor = Convert.FromBase64String(AslcVendorVectors.Rgb24At24x10);
    int at = 0, theirs = 0;
    for (var plane = 0; plane < 3; ++plane) {
      var bits = BinaryPrimitives.ReadUInt32LittleEndian(vendor.AsSpan(theirs + 4));
      var whole = (int)(bits / 32) * 4;
      Assert.That(ours.AsSpan(at, 4).ToArray(), Is.EqualTo(vendor.AsSpan(theirs, 4).ToArray()), $"plane {plane} symbol count");
      Assert.That(ours.AsSpan(at + 8, 256 + whole).ToArray(), Is.EqualTo(vendor.AsSpan(theirs + 8, 256 + whole).ToArray()), $"plane {plane} weights and whole code words");
      at += 264 + (int)BinaryPrimitives.ReadUInt32LittleEndian(ours.AsSpan(at + 4)) / 8;
      theirs += 264 + (int)((bits + 7) / 8);
    }
    Assert.That(theirs, Is.EqualTo(vendor.Length));
    Assert.That(at, Is.EqualTo(ours.Length));
  }

  // Packs LZW codes of the given widths, most significant bit first.
  private static byte[] _Codes(IEnumerable<(int Code, int Width)> codes) {
    var bits = new List<bool>();
    foreach (var (code, width) in codes)
      for (var i = width - 1; i >= 0; --i)
        bits.Add(((code >> i) & 1) != 0);
    var bytes = new byte[(bits.Count + 7) / 8];
    for (var i = 0; i < bits.Count; ++i)
      if (bits[i])
        bytes[i >> 3] |= (byte)(0x80 >> (i & 7));
    return bytes;
  }

  [Test]
  [Category("Unit")]
  public void LzwRecordsHandleRepeatsClearAndTheUndefinedCode() {
    // A B AB ABA(the code being defined), clear, C C CC CC CCC: sixteen samples per plane.
    var record = _Codes(new[] { 65, 66, 258, 260, 256, 67, 67, 258, 259, 260, 257 }.Select(c => (c, 9)));
    var packet = record.Concat(record).Concat(record).ToArray();
    // No prediction or decorrelation, so the samples are the planes: G, B, R are equal and the picture is grey.
    var frame = _Decode(_Stream(8, 2, _Format("RGBY", 0, 1, 0, 2)), packet);
    var expected = "ABABABACCCCCCCCC".Select(c => (byte)c).ToArray();
    for (var i = 0; i < 16; ++i) {
      var row = 1 - i / 8;
      var x = i % 8;
      Assert.That(frame.PixelData.AsSpan((row * 8 + x) * 3, 3).ToArray(), Is.EqualTo(new[] { expected[i], expected[i], expected[i] }), $"sample {i}");
    }
  }

  [Test]
  [Category("Unit")]
  public void LzwCodesWidenWhenTheNextCodeReaches511() {
    // A literal, then 253 codes that each add an entry: 258..510. The next free code is then 511,
    // so the codes widen to 10 bits there. A wrong widening point misreads the end code.
    var codes = new List<(int, int)> { (0, 9) };
    codes.AddRange(Enumerable.Repeat((0, 9), 253));
    codes.Add((0, 10));
    codes.Add((257, 10));
    var record = _Codes(codes);
    var frame = _Decode(_Stream(8, 32, _Format("RGBY", 0, 1, 0, 2)), record.Concat(record).Concat(record).ToArray());
    Assert.That(frame.PixelData, Is.All.EqualTo(0));

    codes[^2] = (0, 9);
    codes[^1] = (257, 9);
    var early = _Codes(codes);
    Assert.Throws<InvalidDataException>(() => _Decode(_Stream(8, 32, _Format("RGBY", 0, 1, 0, 2)), early));
  }

  [Test]
  [Category("Unit")]
  public void HeaderAndGeometryRefusals() {
    Assert.Multiple(() => {
      Assert.Throws<InvalidDataException>(() => AslcVideoDecoder.Create(_Stream(16, 8, _Format("RGBY", 5, 1, 3, 1, signature: 0x12345678))));
      Assert.Throws<NotSupportedException>(() => AslcVideoDecoder.Create(_Stream(16, 8, _Format("RGBY", 5, 1, 3, 1, version: 4))));
      Assert.Throws<NotSupportedException>(() => AslcVideoDecoder.Create(_Stream(16, 8, _Format("RGB8", 1, 1, 3, 1))));
      Assert.Throws<NotSupportedException>(() => AslcVideoDecoder.Create(_Stream(16, 8, _Format("UYVY", 1, 1, 3, 1))));
      Assert.Throws<NotSupportedException>(() => AslcVideoDecoder.Create(_Stream(16, 8, _Format("RGBa", 1, 1, 3, 1))));
      Assert.Throws<NotSupportedException>(() => AslcVideoDecoder.Create(_Stream(16, 8, _Format("YUY2", 3, 1, 3, 1))));
      Assert.Throws<NotSupportedException>(() => AslcVideoDecoder.Create(_Stream(16, 8, _Format("RGBY", 5, 1, 1, 1))));
      Assert.Throws<NotSupportedException>(() => AslcVideoDecoder.Create(_Stream(16, 8, _Format("RGBY", 5, 1, 0, 3))));
      Assert.Throws<NotSupportedException>(() => AslcVideoDecoder.Create(_Stream(36, 12, _VendorFormat("RGBY"))));
      Assert.Throws<NotSupportedException>(() => AslcVideoDecoder.Create(_Stream(16, 7, _VendorFormat("RGBY"))));
      Assert.Throws<InvalidDataException>(() => AslcVideoDecoder.Create(_Stream(1 << 20, 1 << 20, _VendorFormat("RGBY"))));
      Assert.Throws<InvalidDataException>(() => AslcVideoDecoder.Create(_Stream(16, 8, new byte[40])));
      Assert.Throws<NotSupportedException>(() => AslcVideoEncoder.Create(new MediaStreamInfo { Index = 0, Kind = MediaStreamKind.Video, Width = 36, Height = 12 }));
    });
  }

  [Test]
  [Category("Unit")]
  public void CorruptRecordsAreRefused() {
    var stream = _Stream(24, 10, _VendorFormat("RGBY"));
    var packet = Convert.FromBase64String(AslcVendorVectors.Rgb24At24x10);
    Assert.Multiple(() => {
      Assert.Throws<InvalidDataException>(() => _Decode(stream, packet[..100]));
      var tooMany = (byte[])packet.Clone();
      BinaryPrimitives.WriteUInt32LittleEndian(tooMany, 241);
      Assert.Throws<InvalidDataException>(() => _Decode(stream, tooMany));
      var tooLong = (byte[])packet.Clone();
      BinaryPrimitives.WriteUInt32LittleEndian(tooLong.AsSpan(4), uint.MaxValue);
      Assert.Throws<InvalidDataException>(() => _Decode(stream, tooLong));
      var noWeights = (byte[])packet.Clone();
      noWeights.AsSpan(8, 256).Clear();
      Assert.Throws<InvalidDataException>(() => _Decode(stream, noWeights));
      var lzw = _Stream(8, 2, _Format("RGBY", 0, 1, 0, 2));
      Assert.Throws<InvalidDataException>(() => _Decode(lzw, _Codes([(65, 9), (300, 9), (257, 9)])));
      Assert.Throws<InvalidDataException>(() => _Decode(lzw, _Codes([(300, 9)])));
      Assert.Throws<InvalidDataException>(() => _Decode(lzw, _Codes([(65, 9), (66, 9)])));
    });
  }

  [Test]
  [Category("Unit")]
  public void RegistryBuildsTheCodecPair() {
    var stream = _Stream(16, 8, _VendorFormat("RGBY"));
    Assert.That(VideoFormatRegistry.CreateDecoder(stream), Is.TypeOf<AslcVideoDecoder>());
    Assert.That(VideoFormatRegistry.CreateEncoder(stream), Is.TypeOf<AslcVideoEncoder>());
  }

  /// <summary>
  /// The FFmpeg sample corpus (https://samples.ffmpeg.org/V-codecs/ASLC/) is not redistributable here. Set
  /// ASLC_SAMPLES to a folder with max_compres.avi and real_time.avi to run this. The hashes are of top-down
  /// BGR24 frames, recorded from an independent prototype of the specification and matched by this decoder.
  /// The two files code one clip with LZW and with Huffman and must agree except where the vendor Huffman
  /// encoder lost the last samples of a plane.
  /// </summary>
  [Test]
  [Category("Regression")]
  public void SampleCorpusDecodesAndBothPresetsAgree() {
    var folder = Environment.GetEnvironmentVariable("ASLC_SAMPLES");
    if (folder == null || !File.Exists(Path.Combine(folder, "max_compres.avi")))
      Assert.Inconclusive("Set ASLC_SAMPLES to the folder holding the FFmpeg ASLC samples.");
    var expected = new Dictionary<(string, int), string> {
      [("max_compres", 0)] = "88e202cc469586f316e185a76a27a6eb",
      [("max_compres", 1)] = "3255b0fba4c6db4f5a872b8dd234df28",
      [("max_compres", 94)] = "5ba51fe68f1895f1ba05daa689d9420b",
      [("real_time", 0)] = "74c42b6135b742518d59a9e12aea93a2",
      [("real_time", 1)] = "b20e63d09cd0d469b6563ff953899d7a",
      [("real_time", 94)] = "9654cc27301ac619eb1a9f17fabaf533",
    };
    var frames = new Dictionary<string, List<byte[]>>();
    foreach (var name in new[] { "max_compres", "real_time" }) {
      var container = AviReader.FromFile(new FileInfo(Path.Combine(folder!, name + ".avi")));
      var stream = AviContainer.Streams(container).Single(s => s.Kind == MediaStreamKind.Video);
      var decoder = AslcVideoDecoder.Create(stream);
      var list = frames[name] = [];
      foreach (var packet in AviContainer.ReadPackets(container).Where(p => p.StreamIndex == stream.Index && p.Data.Length > 0)) {
        Assert.That(decoder.TryDecode(packet, out var frame), Is.True);
        list.Add(frame.PixelData);
      }
      Assert.That(list, Has.Count.EqualTo(95));
      foreach (var index in new[] { 0, 1, 94 })
        Assert.That(Convert.ToHexString(MD5.HashData(list[index])).ToLowerInvariant(), Is.EqualTo(expected[(name, index)]), $"{name} frame {index}");
    }
    // Plane tails sit in the top picture row; every other row must be identical across the presets.
    const int row = 560 * 3;
    for (var i = 0; i < 95; ++i)
      Assert.That(frames["real_time"][i].AsSpan(row).SequenceEqual(frames["max_compres"][i].AsSpan(row)), Is.True, $"frame {i}");
  }
}
