using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Codecs.Mdec;
using FileFormat.Core;
using FileFormat.Ea;
using FileFormat.Str;
using Hawkynt.FileFormats.Video;
using Hawkynt.FileFormats.Video.Tests;

namespace FileFormat.Codecs.Tests;

/// <summary>PlayStation MDEC: every bitstream variant from pictures built bit by bit, the encoder, and FFmpeg's reading of it.</summary>
[TestFixture]
public sealed class MdecVideoCodecTests {

  private const string _END = "10";

  // ============================================================================================
  // Decoding
  // ============================================================================================

  [TestCase("MDEC")]
  [TestCase("mTCD")]
  [Category("Unit")]
  public void TheRegistryFindsTheDecoder(string tag)
    => Assert.That(VideoFormatRegistry.CreateDecoder(_Stream(16, 16, tag)), Is.InstanceOf<MdecVideoDecoder>());

  [Test]
  [Category("Unit")]
  public void TheRegistryFindsTheEncoder()
    => Assert.That(VideoFormatRegistry.CreateEncoder(_Stream(16, 16)), Is.InstanceOf<MdecVideoEncoder>());

  /// <summary>Two by two macroblocks go down the first column before the second one starts, Cr before Cb.</summary>
  [TestCase(1)]
  [TestCase(2)]
  [Category("Unit")]
  public void MacroblocksGoDownTheColumnsWithCrFirst(int version) {
    var bits = string.Concat(Enumerable.Range(0, 4).Select(static n =>
      _Dc(40) + _END + _Dc(-40) + _END + string.Concat(Enumerable.Repeat(_Dc(n * 100 - 200) + _END, 4))));
    var picture = _Decode(_Picture(1, version, bits), 32, 32);

    Assert.Multiple(() => {
      Assert.That(_Luma(picture, 0, 0), Is.EqualTo(78));
      Assert.That(_Luma(picture, 0, 16), Is.EqualTo(103), "the second macroblock lies below the first");
      Assert.That(_Luma(picture, 16, 0), Is.EqualTo(128));
      Assert.That(_Luma(picture, 31, 31), Is.EqualTo(153));
      Assert.That(picture.GetPlaneData(1).ToArray(), Is.All.EqualTo(118), "Cb");
      Assert.That(picture.GetPlaneData(2).ToArray(), Is.All.EqualTo(138), "Cr");
      Assert.That(picture.ColorInfo!.Range, Is.EqualTo(RawColorRange.Full));
    });
  }

  [Test]
  [Category("Unit")]
  public void Version3StatesDcAsDifferencesOfEachComponent() {
    // Cr +2, Cb -1, luma +5, none, -8, none; the second macroblock adds nothing.
    var first = "10" + "10" + _END + "01" + "0" + _END + "101" + "101" + _END + "100" + _END + "110" + "0111" + _END + "100" + _END;
    var second = "00" + _END + "00" + _END + string.Concat(Enumerable.Repeat("100" + _END, 4));
    var picture = _Decode(_Picture(1, 3, first + second), 32, 16);

    Assert.Multiple(() => {
      Assert.That(_Luma(picture, 0, 0), Is.EqualTo(133));
      Assert.That(_Luma(picture, 8, 0), Is.EqualTo(133));
      Assert.That(_Luma(picture, 0, 8), Is.EqualTo(125));
      Assert.That(_Luma(picture, 16, 0), Is.EqualTo(125), "the last luma block of the macroblock before");
      Assert.That(picture.GetPlaneData(1).ToArray(), Is.All.EqualTo(127));
      Assert.That(picture.GetPlaneData(2).ToArray(), Is.All.EqualTo(130));
    });
  }

  /// <summary>Lain's codeword 0101 is no zero and a level of three, where MPEG-1 has two zeros and one.</summary>
  [Test]
  [Category("Unit")]
  public void LainHasItsOwnCodewordsAndAScaleForLumaAndChroma() {
    var body = _Dc(0) + "0101" + "0" + _END + string.Concat(Enumerable.Repeat(_Dc(0) + _END, 5));
    var packet = new byte[] { 2, 5, 0x00, 0x38, 0, 0, 0, 0 }.Concat(_Bytes(body, littleEndian: false)).ToArray();
    var stream = new MdecBitstream(packet, 16, 16);

    var chroma = stream.ReadStart();
    Assert.That(stream.TryReadCoefficient(out var run, out var level, out var escaped), Is.True);
    Assert.That((run, level, escaped), Is.EqualTo((0, 3, false)));
    Assert.That(stream.TryReadCoefficient(out _, out _, out _), Is.False);
    stream.ReadStart();
    Assert.That(stream.TryReadCoefficient(out _, out _, out _), Is.False);
    Assert.That((chroma.Scale, stream.ReadStart().Scale), Is.EqualTo((5, 2)));
    Assert.That(_Decode(packet, 16, 16).GetPlaneData(0).ToArray(), Is.All.EqualTo(128));
  }

  [TestCase("00000001", 1)]
  [TestCase("11111111", -1)]
  [TestCase("0000000011001000", 200)]
  [TestCase("1000000000000001", -255)]
  [Category("Unit")]
  public void LainEscapesLevelsAsMpeg1Does(string bits, int expected) {
    var body = _Dc(0) + "000001" + "000111" + bits + _END + string.Concat(Enumerable.Repeat(_Dc(0) + _END, 5));
    var stream = new MdecBitstream(new byte[] { 1, 1, 0x00, 0x38, 0, 0, 0, 0 }.Concat(_Bytes(body, littleEndian: false)).ToArray(), 16, 16);
    stream.ReadStart();
    Assert.That(stream.TryReadCoefficient(out var run, out var level, out var escaped), Is.True);
    Assert.That((run, level, escaped), Is.EqualTo((7, expected, true)));
    Assert.That(stream.TryReadCoefficient(out _, out _, out _), Is.False);
  }

  /// <summary>IKI packs scale and DC of all blocks in front: six high bytes, then six low ones, with copies of what came before.</summary>
  [Test]
  [Category("Unit")]
  public void IkiKeepsScaleAndDcOfEveryBlockInFront() {
    // High bytes 08 six times (scale 2), low bytes 28 28 64 64 64 64: the bits of the first byte say, lowest
    // first, what is a copy: 08, five more of it, 28, 28, 64, three more of it.
    byte[] packed = [0b10_0010, 0x08, 2, 0, 0x28, 0x28, 0x64, 0, 0];
    var header = new byte[10];
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(2), 0x3800);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(4), 16);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(6), 16);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(8), (ushort)packed.Length);
    var packet = header.Concat(packed).Concat(_Bytes(string.Concat(Enumerable.Repeat(_END, 6)))).ToArray();

    var stream = new MdecBitstream(packet, 16, 16);
    var starts = new List<(int, int)>();
    for (var i = 0; i < 6; ++i) {
      starts.Add(stream.ReadStart());
      Assert.That(stream.TryReadCoefficient(out _, out _, out _), Is.False);
    }

    Assert.That(starts, Is.EqualTo(new[] { (2, 40), (2, 40), (2, 100), (2, 100), (2, 100), (2, 100) }));
    Assert.That(_Decode(packet, 16, 16).GetPlaneData(0).ToArray(), Is.All.EqualTo(153));
  }

  [Test]
  [Category("Unit")]
  public void FortyBytesInFrontOfAPictureAreSkipped() {
    var packet = _Picture(1, 1, _Flat(100));
    Assert.That(_Decode(new byte[40].Concat(packet).ToArray(), 16, 16).PixelData, Is.EqualTo(_Decode(packet, 16, 16).PixelData));
  }

  [Test]
  [Category("Unit")]
  public void AnEscapeThatStatesZeroOnlyTakesAPlace() {
    var body = _Dc(0) + "000001" + "000110" + "0000000000" + _END + string.Concat(Enumerable.Repeat(_Dc(0) + _END, 5));
    Assert.That(_Decode(_Picture(63, 1, body), 16, 16).GetPlaneData(2).ToArray(), Is.All.EqualTo(128));
  }

  [Test]
  [Category("Unit")]
  public void DamagedPicturesAreRefused() => Assert.Multiple(() => {
    Assert.That(() => _Decode(new byte[7], 16, 16), Throws.TypeOf<InvalidDataException>(), "no header");
    Assert.That(() => _Decode(_Picture(1, 4, _Flat(0)), 16, 16), Throws.TypeOf<NotSupportedException>().With.Message.Contains("version 4"));
    Assert.That(() => _Decode(_Picture(64, 2, _Flat(0)), 16, 16), Throws.TypeOf<InvalidDataException>().With.Message.Contains("64"));
    Assert.That(() => _Decode(_Picture(1, 2, _Flat(0)), 32, 16), Throws.TypeOf<InvalidDataException>(), "half of the picture");
    Assert.That(() => _Decode(_Picture(1, 2, _Flat(0)), 65535, 65535), Throws.TypeOf<InvalidDataException>().With.Message.Contains("fit"));
    Assert.That(() => _Decode(_Picture(1, 2, _Dc(0) + "000001" + "111111" + "0000000001" + _END + _Flat(0)), 16, 16),
      Throws.TypeOf<InvalidDataException>().With.Message.Contains("sixty-four"));
    Assert.That(() => _Decode(_Picture(1, 2, _Dc(0) + new string('0', 90)), 16, 16), Throws.TypeOf<InvalidDataException>(), "no codeword");
    var unmarked = _Picture(1, 2, _Flat(0));
    unmarked[3] = 0;
    Assert.That(() => _Decode(unmarked, 16, 16), Throws.TypeOf<InvalidDataException>().With.Message.Contains("0x3800"));
  });

  [Test]
  [Category("Unit")]
  public void AnEmptyPacketGivesNoPicture()
    => Assert.That(MdecVideoDecoder.Create(_Stream(16, 16)).TryDecode(new(0, default), out _), Is.False);

  // ============================================================================================
  // Encoding
  // ============================================================================================

  [TestCase(1, 1)]
  [TestCase(17, 9)]
  [TestCase(320, 240)]
  [TestCase(1920, 1080)]
  [Category("Unit")]
  public void PicturesComeBackClose(int width, int height) {
    var picture = _Gradient(width, height, 3);
    var packet = _Encode(picture, out var stream);
    Assert.That(VideoFormatRegistry.CreateDecoder(stream).TryDecode(packet, out var back), Is.True);
    var original = FastRawImageConverter.Convert(picture, PixelFormat.Yuv420P8, back.ColorInfo);
    var error = original.PixelData.Zip(back.PixelData, static (a, b) => (double)(a - b) * (a - b)).Average();
    Assert.That((back.Width, back.Height), Is.EqualTo((width, height)));
    Assert.That(error, Is.LessThan(4), "mean square error");
  }

  [Test]
  [Category("Unit")]
  public void ThePictureKeepsToWhatTheDriveDelivers() {
    var random = new Random(5);
    var noise = new byte[320 * 240 * 3];
    random.NextBytes(noise);
    for (var i = 0; i < noise.Length; ++i)
      noise[i] = (byte)(96 + noise[i] / 4);
    var packet = _Encode(new() { Width = 320, Height = 240, Format = PixelFormat.Rgb24, PixelData = noise }, out _);
    Assert.That(packet.Data.Length, Is.LessThanOrEqualTo(8 * 2016).And.GreaterThan(4 * 2016));
    Assert.That(packet.Data.Length % 4, Is.Zero);
    Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(packet.Data.Span) % 32, Is.Zero);
    Assert.That(packet.Data.Span[4], Is.GreaterThan(1), "quantiser scale");
  }

  [Test]
  [Category("Unit")]
  public void APictureOfAnotherSizeIsRefused()
    => Assert.That(() => MdecVideoEncoder.Create(_Stream(16, 16)).TryEncode(_Gradient(32, 16, 0), 0, out _), Throws.TypeOf<InvalidDataException>());

  [TestCase(".str", 176, 144, 1)]
  [TestCase(".str", 90, 61, 7)]
  [TestCase(".str", 1920, 1088, 2)]
  [TestCase(".dct", 176, 144, 7)]
  [TestCase(".dct", 33, 17, 1)]
  [Category("Conformance")]
  public void FFmpegReadsWhatTheEncoderWritesAsThisDecoderDoes(string extension, int width, int height, int count) {
    FFmpegOracle.RequireAvailable();
    var encoder = VideoFormatRegistry.CreateEncoder(_Stream(width, height));
    var stream = encoder.DescribeStream();
    var decoder = VideoFormatRegistry.CreateDecoder(stream);
    var packets = new List<CodedPacket>();
    var ours = new List<byte[]>();
    for (var i = 0; i < count; ++i) {
      encoder.TryEncode(_Gradient(width, height, i), i, out var packet);
      packets.Add(packet);
      decoder.TryDecode(packet, out var picture);
      ours.Add(picture.PixelData);
    }

    var film = extension == ".str" ? VideoIO.Mux<StrWriter>([stream], packets) : VideoIO.Mux<EaWriter>([stream], packets);
    var video = VideoFormatRegistry.ReadStreams(film).Single(static s => s.Kind == MediaStreamKind.Video);
    Assert.That((video.Codec, video.Width, video.Height), Is.EqualTo((MdecVideoEncoder.Codec, width, height)));
    Assert.That(VideoFormatRegistry.ReadPackets(film, video.Index).Select(static p => p.Data.ToArray()), Is.EqualTo(packets.Select(static p => p.Data.ToArray())));

    var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + extension);
    try {
      File.WriteAllBytes(path, film);
      var (decoded, detail, samples) = FFmpegOracle.TryDecodeUnscaled(path, "yuvj420p");
      Assert.That(decoded, Is.True, detail);
      Assert.That(samples.Length, Is.EqualTo(ours.Sum(static p => p.Length)));
      for (var i = 0; i < count; ++i)
        Assert.That(samples.AsSpan(i * ours[i].Length, ours[i].Length).SequenceEqual(ours[i]), Is.True, $"picture {i}");
    } finally {
      File.Delete(path);
    }
  }

  /// <summary>A chunk that states more bytes than there can be ends the film.</summary>
  [Test]
  [Category("Unit")]
  public void AnEaChunkOfFourGigabytesEndsTheFilm() {
    var film = VideoIO.Mux<EaWriter>([_Stream(16, 16)], [new CodedPacket(0, _Picture(1, 2, _Flat(0)), IsKeyFrame: true)]);
    BinaryPrimitives.WriteUInt32LittleEndian(film.AsSpan(film.Length - 4), 0xFFFFFFF0);
    var stream = VideoFormatRegistry.ReadStreams(film).Single(static s => s.Kind == MediaStreamKind.Video);
    Assert.That(VideoFormatRegistry.ReadPackets(film, stream.Index).Count(), Is.EqualTo(1));
  }

  // ============================================================================================
  // Real films
  // ============================================================================================

  /// <summary>Films of versions 1 to 3 against FFmpeg; <c>samples.ffmpeg.org/game-formats/psx-str</c> and <c>ea-dct</c>.</summary>
  [Test]
  [Category("Conformance")]
  [Explicit("Needs a directory of real films of bitstream versions 1 to 3; point MDEC_SAMPLES at one.")]
  public void EveryPictureOfARealFilmMatchesFFmpeg() => RealSampleComparison.Run("MDEC_SAMPLES", MdecVideoDecoder.Accepts, "yuvj420p");

  /// <summary>
  /// What the motion decoder is fed with, code by code, against jPSXdec, which reads the variants FFmpeg
  /// does not: beside each film a directory <c>&lt;film&gt;.mdec</c> with jPSXdec's <c>-vf mdec</c> output.
  /// </summary>
  [Test]
  [Category("Conformance")]
  [Explicit("Needs real films and jPSXdec's MDEC codes of them; point MDEC_CODES at a directory with both.")]
  public void EveryCodeOfARealFilmMatchesJpsxdec() {
    var root = Environment.GetEnvironmentVariable("MDEC_CODES");
    if (string.IsNullOrWhiteSpace(root))
      Assert.Inconclusive("Set MDEC_CODES to a directory of films and jPSXdec's codes.");
    var pictures = 0;
    foreach (var codes in Directory.GetDirectories(root!, "*.mdec")) {
      var film = File.ReadAllBytes(codes[..^5]);
      var stream = VideoFormatRegistry.ReadStreams(film).First(static s => s.Kind == MediaStreamKind.Video);
      var expected = Directory.GetFiles(codes).Order(StringComparer.Ordinal).ToList();
      var packets = VideoFormatRegistry.ReadPackets(film, stream.Index).ToList();
      // jPSXdec also writes a last picture whose sectors are not all there.
      Assert.That(packets, Has.Count.InRange(expected.Count - 1, expected.Count), codes);
      for (var i = 0; i < packets.Count; ++i, ++pictures) {
        var ours = _Codes(packets[i].Data.Span, stream.Width, stream.Height);
        var theirs = File.ReadAllBytes(expected[i]);
        Assert.That(theirs.AsSpan(0, Math.Min(theirs.Length, ours.Length)).SequenceEqual(ours), Is.True, $"{codes}, picture {i}");
      }
    }

    TestContext.Out.WriteLine($"{pictures} pictures with the same codes");
    Assert.That(pictures, Is.Positive);
  }

  // ============================================================================================
  // Helpers
  // ============================================================================================

  private static byte[] _Codes(ReadOnlySpan<byte> packet, int width, int height) {
    var output = new MemoryStream();
    var stream = new MdecBitstream(packet, width, height);
    for (var block = (width + 15) / 16 * ((height + 15) / 16) * 6; block > 0; --block) {
      var (scale, dc) = stream.ReadStart();
      Put(scale, dc);
      while (stream.TryReadCoefficient(out var run, out var level, out _))
        Put(run, level);
      Put(63, -512);
    }

    return output.ToArray();

    void Put(int high, int low) {
      var code = (high << 10) | (low & 0x3FF);
      output.WriteByte((byte)code);
      output.WriteByte((byte)(code >> 8));
    }
  }

  private static MediaStreamInfo _Stream(int width, int height, string tag = "MDEC") => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters(tag),
    Width = width, Height = height, TimeBase = new Rational(1, 15), FrameRate = new Rational(15, 1),
  };

  private static CodedPacket _Encode(RawImage picture, out MediaStreamInfo stream) {
    var encoder = VideoFormatRegistry.CreateEncoder(_Stream(picture.Width, picture.Height));
    stream = encoder.DescribeStream();
    Assert.That(encoder.TryEncode(picture, 0, out var packet), Is.True);
    return packet;
  }

  private static RawImage _Decode(byte[] packet, int width, int height) {
    Assert.That(MdecVideoDecoder.Create(_Stream(width, height)).TryDecode(new(0, packet), out var picture), Is.True);
    return picture;
  }

  private static int _Luma(RawImage picture, int x, int y) => picture.PixelData[y * picture.Width + x];

  private static string _Dc(int value) => Convert.ToString(value & 0x3FF, 2).PadLeft(10, '0');

  /// <summary>One macroblock of six blocks with the same DC.</summary>
  private static string _Flat(int dc) => string.Concat(Enumerable.Repeat(_Dc(dc) + _END, 6));

  private static byte[] _Picture(int scale, int version, string bits)
    => new byte[] { 0x20, 0, 0x00, 0x38, (byte)scale, 0, (byte)version, 0 }.Concat(_Bytes(bits)).ToArray();

  private static byte[] _Bytes(string bits, bool littleEndian = true) {
    bits = bits.PadRight((bits.Length + 15) / 16 * 16, '0');
    var bytes = Enumerable.Range(0, bits.Length / 8).Select(i => Convert.ToByte(bits.Substring(i * 8, 8), 2)).ToArray();
    if (littleEndian)
      for (var i = 0; i < bytes.Length; i += 2)
        (bytes[i], bytes[i + 1]) = (bytes[i + 1], bytes[i]);
    return bytes;
  }

  private static RawImage _Gradient(int width, int height, int step) {
    var pixels = new byte[width * height * 3];
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x) {
        var at = (y * width + x) * 3;
        pixels[at] = (byte)(40 + 160 * x / width);
        pixels[at + 1] = (byte)(40 + 160 * y / height);
        pixels[at + 2] = (byte)(128 + 60 * Math.Sin((x + y + step * 3) / 19.0));
      }
    return new() { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = pixels };
  }
}
