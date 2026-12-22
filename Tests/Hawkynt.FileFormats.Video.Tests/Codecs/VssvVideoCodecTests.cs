using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using FileFormat.Codecs.Vssv;
using FileFormat.Core;
using Hawkynt.FileFormats.Video.Tests;

namespace FileFormat.Codecs.Tests;

/// <summary>The VSSV decoder and encoder, checked against each other and against captured vendor output.</summary>
/// <remarks>
/// The synthetic vectors below are eight 64x48 pictures of gradients with a moving square. The
/// expected stream digest is of this encoder's packets; the expected picture digests were captured
/// from the vendor driver <c>vsslight.dll</c> (VSS Codec Light) run under Wine through a Video for
/// Windows <c>ICDecompress</c> host asking for 24-bit RGB, decoding exactly those packets: SHA-256 over
/// all eight pictures as the driver wrote them, bottom-up rows of 64 x 3 bytes. The driver cannot run
/// in CI, so the digests stand in for it.
/// </remarks>
[TestFixture]
public sealed class VssvVideoCodecTests {

  private const int _WIDTH = 64;
  private const int _HEIGHT = 48;
  private const int _FRAMES = 8;

  // ============================================================================================
  // Headers
  // ============================================================================================

  [Test]
  [Category("Unit")]
  public void SequenceHeaderReadsBackWhatIsWritten() {
    var bytes = VssvSequenceHeader.Write(320, 240);
    var header = VssvSequenceHeader.Parse(bytes);

    Assert.Multiple(() => {
      Assert.That(bytes, Has.Length.EqualTo(21));
      Assert.That(header.Version, Is.EqualTo(19));
      Assert.That(header.Width, Is.EqualTo(320));
      Assert.That(header.Height, Is.EqualTo(240));
      Assert.That(header.Scale, Is.Zero);
      Assert.That(header.Simple, Is.False);
      Assert.That(header.DctIntra, Is.True);
      Assert.That(header.DoubleStrength, Is.False);
      Assert.That(header.Vlc, Is.False);
    });
  }

  [Test]
  [Category("Unit")]
  public void SequenceHeaderPadsTheCodedSizeToMacroblocks() {
    var header = VssvSequenceHeader.Parse(VssvSequenceHeader.Write(37, 23));
    Assert.Multiple(() => {
      Assert.That(header.PaddedWidth, Is.EqualTo(48));
      Assert.That(header.PaddedHeight, Is.EqualTo(32));
    });
  }

  [Test]
  [Category("Unit")]
  public void FrameHeadersReadBackWhatIsWritten() {
    var intraBytes = VssvFrameHeader.WriteIntra(0, 17);
    var intra = VssvFrameHeader.Parse(intraBytes);
    var predictedBytes = VssvFrameHeader.WritePredicted(5, 9);
    var predicted = VssvFrameHeader.Parse(predictedBytes);

    Assert.Multiple(() => {
      Assert.That(intraBytes, Has.Length.EqualTo(5));
      Assert.That(intra.Type, Is.EqualTo(VssvFrameHeader.Intra));
      Assert.That(intra.Quantiser, Is.EqualTo(17));
      Assert.That(predictedBytes, Has.Length.EqualTo(6));
      Assert.That(predicted.Number, Is.EqualTo(5));
      Assert.That(predicted.Type, Is.EqualTo(VssvFrameHeader.Predicted));
      Assert.That(predicted.Quantiser, Is.EqualTo(9));
      Assert.That(predicted.References, Is.EqualTo(new[] { 4 }));
      Assert.That(predicted.EnabledPartitions, Is.EqualTo(1));
      Assert.That(predicted.AlternativeLayer, Is.False);
      Assert.That(predicted.Coded, Is.True);
    });
  }

  [Test]
  [Category("Unit")]
  public void FrameHeaderReferencesWrapAroundTheFrameNumber() {
    // Frame 0, one reference two frames earlier, then the partition bits, layer and coded flags.
    var header = VssvFrameHeader.Parse([0x00, 0x60, 0x4A, 0x02, 0x00, 0x00]);
    Assert.That(header.References, Is.EqualTo(new[] { 254 }));
  }

  [Test]
  [Category("Unit")]
  public void TruncatedHeaderIsRefused()
    => Assert.Throws<InvalidDataException>(() => VssvSequenceHeader.Parse([19, 0x14, 0x00]));

  // ============================================================================================
  // Round trip and the vendor's own output
  // ============================================================================================

  [Test]
  [Category("Unit")]
  public void DescribesAStreamTheDecoderAccepts() {
    var stream = VssvVideoEncoder.Create(_Requested(_WIDTH, _HEIGHT)).DescribeStream();
    var format = stream.CodecPrivateData.ToArray();

    Assert.Multiple(() => {
      Assert.That(stream.Codec, Is.EqualTo(CodecTag.FromCharacters("VSSV")));
      Assert.That(stream.BitsPerPixel, Is.EqualTo(24));
      Assert.That(format, Has.Length.EqualTo(44));
      Assert.That(format[16..20], Is.EqualTo("VSSV"u8.ToArray()), "biCompression");
      Assert.That(BinaryPrimitives.ReadInt32LittleEndian(format.AsSpan(20)), Is.EqualTo(_WIDTH * _HEIGHT * 3), "biSizeImage");
      Assert.That(VssvVideoDecoder.Accepts(stream), Is.True);
    });
  }

  [Test]
  [Category("Unit")]
  public void RoundTripStaysCloseToThePictures() {
    var encoder = VssvVideoEncoder.Create(_Requested(_WIDTH, _HEIGHT));
    var decoder = VssvVideoDecoder.Create(encoder.DescribeStream());
    for (var t = 0; t < _FRAMES; ++t) {
      var picture = _Synthetic(t);
      Assert.That(encoder.TryEncode(picture, t, out var packet), Is.True);
      Assert.That(packet.IsKeyFrame, Is.EqualTo(t == 0), $"picture {t}");
      Assert.That(decoder.TryDecode(packet, out var decoded), Is.True);
      Assert.Multiple(() => {
        Assert.That(decoded.Width, Is.EqualTo(_WIDTH));
        Assert.That(decoded.Height, Is.EqualTo(_HEIGHT));
        Assert.That(decoded.Format, Is.EqualTo(PixelFormat.Bgr24));
      });
      Assert.That(_Psnr(picture, decoded), Is.GreaterThan(28.0), $"picture {t}");
    }
  }

  [Test]
  [Category("Unit")]
  public void EverySequenceLengthStartsAKeyFrame() {
    var encoder = VssvVideoEncoder.Create(_Requested(16, 16));
    var decoder = VssvVideoDecoder.Create(encoder.DescribeStream());
    var flat = new RawImage { Width = 16, Height = 16, Format = PixelFormat.Rgb24, PixelData = new byte[16 * 16 * 3] };
    for (var t = 0; t <= VssvVideoEncoder.SequenceLength; ++t) {
      encoder.TryEncode(flat, t, out var packet);
      Assert.That(packet.IsKeyFrame, Is.EqualTo(t % VssvVideoEncoder.SequenceLength == 0), $"picture {t}");
      Assert.That(decoder.TryDecode(packet, out _), Is.True);
    }
  }

  /// <summary>The pinned vectors: quantiser, stream digest, digest of the vendor driver's pictures.</summary>
  internal static readonly object[][] VendorVectors = [
    [8, "A52F2B484CE59EC0A4122A3D51385A060B9AA10EDB70EDBACCF9CDDAF0EA9B59",
      "FC12535A7793A3AD5F064E8802635E89E6DC2C3CBA3A16F36A505E95218AC869"],
    [16, "AFB8C19750BC987140B74783C7B7128EE20CA43A69B8C9C9C0127BC71BD5DC59",
      "E3F3BBF82A56AA7E92E132C70470DFFA32B9193BA29E1093C426C04F165E9155"],
  ];

  /// <summary>Runs every pinned vector; the encoder oracle fixture calls this for the vendor-codec claim.</summary>
  internal static void VerifyWithVendorCapture() {
    foreach (var vector in VendorVectors)
      new VssvVideoCodecTests().SyntheticStreamDecodesLikeTheVendorDriver((int)vector[0], (string)vector[1], (string)vector[2]);
  }

  [TestCaseSource(nameof(VendorVectors))]
  [Category("Unit")]
  public void SyntheticStreamDecodesLikeTheVendorDriver(int quantiser, string expectedStream, string expectedPictures) {
    var encoder = VssvVideoEncoder.Create(_Requested(_WIDTH, _HEIGHT), quantiser);
    var decoder = VssvVideoDecoder.Create(encoder.DescribeStream());
    using var stream = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    using var pictures = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    for (var t = 0; t < _FRAMES; ++t) {
      encoder.TryEncode(_Synthetic(t), t, out var packet);
      stream.AppendData(packet.Data.Span);
      Assert.That(decoder.TryDecode(packet, out var decoded), Is.True);
      _AppendBottomUp(pictures, decoded);
    }

    Assert.Multiple(() => {
      Assert.That(Convert.ToHexString(stream.GetHashAndReset()), Is.EqualTo(expectedStream), "packets");
      Assert.That(Convert.ToHexString(pictures.GetHashAndReset()), Is.EqualTo(expectedPictures), "pictures");
    });
  }

  [Test]
  [Category("Unit")]
  public void OddSizesAreDecodedAsACropOfTheCodedPicture() {
    // Coded by hand: a 37x23 stream whose one intra frame is coded at the padded 48x32.
    var padded = VssvVideoEncoder.Create(_Requested(48, 32));
    var picture = new RawImage { Width = 48, Height = 32, Format = PixelFormat.Rgb24, PixelData = new byte[48 * 32 * 3] };
    picture.PixelData.AsSpan().Fill(200);
    padded.TryEncode(picture, 0, out var packet);
    var bytes = packet.Data.ToArray();
    var sequence = VssvSequenceHeader.Write(37, 23);
    sequence.CopyTo(bytes, 5);

    var decoder = VssvVideoDecoder.Create(_Stream(37, 23));
    Assert.That(decoder.TryDecode(new(0, bytes), out var decoded), Is.True);
    Assert.Multiple(() => {
      Assert.That(decoded.Width, Is.EqualTo(37));
      Assert.That(decoded.Height, Is.EqualTo(23));
      Assert.That(decoded.PixelData, Has.Length.EqualTo(37 * 23 * 3));
    });
  }

  [Test]
  [Category("Unit")]
  public void EmptyPacketRepeatsThePreviousPicture() {
    var encoder = VssvVideoEncoder.Create(_Requested(_WIDTH, _HEIGHT));
    var decoder = VssvVideoDecoder.Create(encoder.DescribeStream());
    Assert.That(decoder.TryDecode(new(0, Array.Empty<byte>()), out _), Is.False, "nothing to repeat yet");

    encoder.TryEncode(_Synthetic(0), 0, out var packet);
    decoder.TryDecode(packet, out var first);
    Assert.That(decoder.TryDecode(new(0, Array.Empty<byte>()), out var repeated), Is.True);
    Assert.That(repeated.PixelData, Is.EqualTo(first.PixelData));
  }

  // ============================================================================================
  // Refusals
  // ============================================================================================

  [Test]
  [Category("Unit")]
  public void ForeignPacketIsRefused() {
    var decoder = VssvVideoDecoder.Create(_Stream(_WIDTH, _HEIGHT));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, "RIFF\0\0\0\0AVI "u8.ToArray()), out _));
  }

  [Test]
  [Category("Unit")]
  public void PredictedFrameWithoutItsReferenceIsRefused() {
    var packets = _Encode(2);
    var decoder = VssvVideoDecoder.Create(_Stream(_WIDTH, _HEIGHT));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(packets[1], out _), "no sequence header yet");
  }

  [Test]
  [Category("Unit")]
  public void TruncatedPacketsAreRefused() {
    var key = _Encode(1)[0].Data.ToArray();
    // Every cut that removes part of a header or a stated section length.
    foreach (var length in new[] { 1, 3, 4, 5, 10, 25, 28, 30, 40, key.Length - 10 }) {
      var decoder = VssvVideoDecoder.Create(_Stream(_WIDTH, _HEIGHT));
      Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, key[..length]), out _), $"cut to {length} bytes");
    }
  }

  [Test]
  [Category("Unit")]
  public void AbsurdSectionLengthIsRefusedBeforeAnythingIsRead() {
    var key = _Encode(1)[0].Data.ToArray();
    var section = _MacroblockSection(key);
    BinaryPrimitives.WriteUInt32LittleEndian(key.AsSpan(section + 1), uint.MaxValue);
    var decoder = VssvVideoDecoder.Create(_Stream(_WIDTH, _HEIGHT));
    Assert.That(Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, key), out _))!.Message, Does.Contain("4294967295"));
  }

  [Test]
  [Category("Unit")]
  public void SequenceSizeDisagreeingWithTheStreamIsRefused() {
    var key = _Encode(1)[0].Data.ToArray();
    VssvSequenceHeader.Write(4095, 4095).CopyTo(key, 5);
    var decoder = VssvVideoDecoder.Create(_Stream(_WIDTH, _HEIGHT));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, key), out _));
  }

  [TestCase(0, 4096)]
  [TestCase(5000, 16)]
  [TestCase(0, 16)]
  [Category("Unit")]
  public void AbsurdGeometryIsRefused(int width, int height)
    => Assert.That(Assert.Throws<NotSupportedException>(() => VssvVideoDecoder.Create(_Stream(width, height)))!.Message, Does.Contain("VSSV"));

  [TestCase(37, 23)]
  [TestCase(4096, 16)]
  [Category("Unit")]
  public void EncoderRefusesSizesTheVendorDriverCannotOpen(int width, int height)
    => Assert.That(Assert.Throws<NotSupportedException>(() => VssvVideoEncoder.Create(_Requested(width, height)))!.Message, Does.Contain("VSSV"));

  [Test]
  [Category("Unit")]
  public void UnimplementedFeaturesAreRefusedByName() {
    Assert.Multiple(() => {
      Assert.That(_RefusalOf(_WithSequenceBits(0, 8, 20)), Does.Contain("VSSV").And.Contain("version 20"));
      Assert.That(_RefusalOf(_WithSequenceBits(32, 3, 1)), Does.Contain("VSSV").And.Contain("reduced-resolution"));
      Assert.That(_RefusalOf(_WithSequenceBits(85, 1, 1)), Does.Contain("VSSV").And.Contain("variable-length"));
      Assert.That(_RefusalOf(_WithFrameType(2)), Does.Contain("VSSV").And.Contain("bidirectionally"));
      Assert.That(_RefusalOf(_WithFrameType(3)), Does.Contain("VSSV").And.Contain("skip frames"));
    });
  }

  [Test]
  [Category("Unit")]
  public void UnimplementedWaveletFiltersAreRefusedByName() {
    foreach (var (filter, name) in new[] { ((byte)'a', "'a'"), ((byte)'c', "'c'") }) {
      byte[] plane = [0x13, 50, filter, 0, 0, 0, 0, 0, 0];
      var message = Assert.Throws<NotSupportedException>(() => VssvWaveletPlane.Decode(plane, 0, new byte[64], 8, 8))!.Message;
      Assert.That(message, Does.Contain("VSSV").And.Contain(name));
    }
  }

  [Test]
  [Category("Unit")]
  public void ArbitraryWaveletDataDecodesOrIsRefused() {
    var random = new Random(7);
    for (var i = 0; i < 50; ++i) {
      var data = new byte[random.Next(0, 300)];
      random.NextBytes(data);
      if (data.Length >= 6) {
        data[0] = 0x13;
        data[2] = (byte)"b65"[i % 3];
        data[3] = (byte)(i % 5);
      }
      try {
        VssvWaveletPlane.Decode(data, 0, new byte[64 * 48], 64, 48);
      } catch (InvalidDataException) {
      } catch (NotSupportedException) {
      }
    }
  }

  [Test]
  [Category("Unit")]
  public void DamagedKeyPacketsAreDecodedOrRefused() {
    var key = _Encode(1)[0].Data.ToArray();
    MalformedInputProbe.Run(key, static bytes => {
      var decoder = VssvVideoDecoder.Create(_Stream(_WIDTH, _HEIGHT));
      decoder.TryDecode(new(0, bytes), out _);
    });
  }

  [Test]
  [Category("Unit")]
  public void DamagedPredictedPacketsAreDecodedOrRefused() {
    var packets = _Encode(2);
    var key = packets[0];
    MalformedInputProbe.Run(packets[1].Data.ToArray(), bytes => {
      var decoder = VssvVideoDecoder.Create(_Stream(_WIDTH, _HEIGHT));
      decoder.TryDecode(key, out _);
      decoder.TryDecode(new(0, bytes), out _);
    });
  }

  // ============================================================================================
  // Helpers
  // ============================================================================================

  private static MediaStreamInfo _Requested(int width, int height) => new() {
    Index = 0,
    Kind = MediaStreamKind.Video,
    Codec = CodecTag.FromCharacters("VSSV"),
    TimeBase = new Rational(1, 25),
    FrameRate = new Rational(25, 1),
    Width = width,
    Height = height,
  };

  private static MediaStreamInfo _Stream(int width, int height) => _Requested(width, height);

  /// <summary>The synthetic picture t: gradients with a 16x16 square moving three pixels right and two down per picture.</summary>
  private static RawImage _Synthetic(int t) {
    var pixels = new byte[_WIDTH * _HEIGHT * 3];
    for (var y = 0; y < _HEIGHT; ++y)
      for (var x = 0; x < _WIDTH; ++x) {
        int r = 40 + 2 * x + t, g = 60 + 3 * y, b = 128 + (((x * y) >> 4) & 63);
        int bx = 8 + 3 * t, by = 10 + 2 * t;
        if (x >= bx && x < bx + 16 && y >= by && y < by + 16)
          (r, g, b) = (230, 40, 90);
        var o = (y * _WIDTH + x) * 3;
        pixels[o] = (byte)r;
        pixels[o + 1] = (byte)g;
        pixels[o + 2] = (byte)b;
      }
    return new() { Width = _WIDTH, Height = _HEIGHT, Format = PixelFormat.Rgb24, PixelData = pixels };
  }

  private static CodedPacket[] _Encode(int count) {
    var encoder = VssvVideoEncoder.Create(_Requested(_WIDTH, _HEIGHT));
    var packets = new CodedPacket[count];
    for (var t = 0; t < count; ++t)
      encoder.TryEncode(_Synthetic(t), t, out packets[t]);
    return packets;
  }

  private static void _AppendBottomUp(IncrementalHash hash, RawImage picture) {
    var row = picture.Width * 3;
    for (var y = picture.Height - 1; y >= 0; --y)
      hash.AppendData(picture.PixelData, y * row, row);
  }

  private static double _Psnr(RawImage rgb, RawImage bgr) {
    double error = 0;
    for (var i = 0; i < rgb.PixelData.Length; i += 3)
      for (var c = 0; c < 3; ++c) {
        var d = rgb.PixelData[i + c] - bgr.PixelData[i + 2 - c];
        error += d * d;
      }
    error /= rgb.PixelData.Length;
    return 10 * Math.Log10(255.0 * 255.0 / Math.Max(error, 1e-9));
  }

  /// <summary>Where the macroblock section of an encoder-written key packet starts: after the sequence and frame headers and the empty wavelet section.</summary>
  private static int _MacroblockSection(byte[] key) {
    var frame = 5 + key[4];
    return frame + 4 + 1 + key[frame + 4] + 5;
  }

  /// <summary>An encoder-written key packet with <paramref name="count"/> bits of its sequence header from bit <paramref name="bit"/> replaced.</summary>
  private static byte[] _WithSequenceBits(int bit, int count, int value) {
    var key = _Encode(1)[0].Data.ToArray();
    for (var k = 0; k < count; ++k) {
      var at = bit + k;
      var mask = (byte)(0x80 >> (at & 7));
      if ((value >> (count - 1 - k) & 1) != 0)
        key[5 + (at >> 3)] |= mask;
      else
        key[5 + (at >> 3)] &= (byte)~mask;
    }
    return key;
  }

  /// <summary>An encoder-written key packet whose frame claims the given type.</summary>
  private static byte[] _WithFrameType(int type) {
    var key = _Encode(1)[0].Data.ToArray();
    var header = 5 + key[4] + 5;
    key[header + 1] = (byte)((key[header + 1] & 0x3F) | type << 6);
    return key;
  }

  private static string _RefusalOf(byte[] packet) {
    var decoder = VssvVideoDecoder.Create(_Stream(_WIDTH, _HEIGHT));
    return Assert.Throws<NotSupportedException>(() => decoder.TryDecode(new(0, packet), out _))!.Message;
  }
}
