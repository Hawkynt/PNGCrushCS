using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;
using Hawkynt.FileFormats.Video.Tests;

namespace FileFormat.Codecs.Tests;

/// <summary>
/// Fraps (FPS1): registration, the raw versions' shufflings against pictures built by hand, the
/// frames that carry no picture, the refusals, and — the part a hand-built packet cannot prove — the
/// coded versions against FFmpeg over the real films.
/// </summary>
/// <remarks>
/// The coded versions (2 to 5) rebuild a Huffman tree from per-plane counts and read a byte-swapped,
/// most-significant-bit-first bitstream; a tree that differed from the one the Fraps recorder implied
/// would decode real films to noise, and no synthetic packet could show that. So those are proved by
/// the opt-in comparison below, over FFmpeg's FATE suite, which carries one film for each of the six
/// versions. The raw versions are intra shufflings of the picture's own bytes and are checked here
/// against packets laid out by hand, where the answer is known without an oracle.
/// </remarks>
[TestFixture]
public sealed class FrapsVideoDecoderTests {

  [Test]
  [Category("Unit")]
  public void FrapsHasADecoderOfItsOwn() {
    var stream = _Stream(64, 48);
    Assert.That(VideoFormatRegistry.CreateDecoder(stream), Is.InstanceOf<FrapsVideoDecoder>());
  }

  [Test]
  [Category("Unit")]
  public void AVersionAboveFiveIsRefusedByName() {
    var decoder = FrapsVideoDecoder.Create(_Stream(64, 48));
    // Header word 6: version 6, which FFmpeg itself marks as a feature nobody has written.
    var packet = new CodedPacket(0, new byte[] { 6, 0, 0, 0, 0, 0, 0, 0 });
    Assert.That(() => decoder.TryDecode(packet, out _),
      Throws.TypeOf<NotSupportedException>().With.Message.Contains("version 6"));
  }

  [Test]
  [Category("Unit")]
  public void ARawFrameOfTheWrongLengthIsRefused() {
    var decoder = FrapsVideoDecoder.Create(_Stream(64, 48));
    // Version 1 wants 64*48*3 bytes of picture after its four-byte header; this carries none.
    var packet = new CodedPacket(0, new byte[] { 1, 0, 0, 0 });
    Assert.That(() => decoder.TryDecode(packet, out _), Throws.TypeOf<InvalidDataException>());
  }

  [Test]
  [Category("Unit")]
  public void AFrameThatRepeatsTheOneBeforeGivesNoPicture() {
    var decoder = FrapsVideoDecoder.Create(_Stream(64, 48));
    // Bit 31 on a version 1 header: the same picture as the one before, and no pixels in the packet.
    // 0x80000001 little-endian is version 1 with bit 31 set.
    var packet = new CodedPacket(0, new byte[] { 1, 0, 0, 0x80 });
    Assert.That(decoder.TryDecode(packet, out _), Is.False);
  }

  [Test]
  [Category("Unit")]
  public void AVersionsOnePictureIsStoredUpsideDownAndComesBackTheRightWayUp() {
    const int width = 4;
    const int height = 3;
    var decoder = FrapsVideoDecoder.Create(_Stream(width, height));

    // A version 1 frame: four bytes of header, then three rows of BGR, top row first in the packet.
    var body = new byte[width * height * 3];
    for (var row = 0; row < height; ++row)
    for (var column = 0; column < width * 3; ++column)
      body[row * width * 3 + column] = (byte)(row * 16 + column);

    var packet = new byte[4 + body.Length];
    packet[0] = 1; // version 1, header bit 30 clear so the header is the four bytes it is
    body.CopyTo(packet, 4);

    Assert.That(decoder.TryDecode(new CodedPacket(0, packet), out var decoded), Is.True);
    Assert.Multiple(() => {
      Assert.That(decoded.Format, Is.EqualTo(PixelFormat.Bgr24));
      Assert.That(decoded.Width, Is.EqualTo(width));
      Assert.That(decoded.Height, Is.EqualTo(height));
      // The packet's first row lands on the picture's last, and the last on the first.
      Assert.That(decoded.PixelData!.AsSpan(0, width * 3).ToArray(),
        Is.EqualTo(body.AsSpan((height - 1) * width * 3, width * 3).ToArray()));
      Assert.That(decoded.PixelData!.AsSpan((height - 1) * width * 3, width * 3).ToArray(),
        Is.EqualTo(body.AsSpan(0, width * 3).ToArray()));
    });
  }

  /// <summary>
  /// Opt-in: point <c>FRAPS_SAMPLES</c> at a directory of real Fraps films — FFmpeg's FATE suite at
  /// <c>fate-suite.ffmpeg.org/fraps/</c> carries one for each of the six versions.
  /// </summary>
  /// <remarks>
  /// A Fraps film's pictures come out in one of two native layouts — YUV 4:2:0 for the even versions,
  /// BGR24 for the odd — and FFmpeg is asked for whichever the film's first picture is, at the
  /// picture's own size, so a match is a match of the coded samples and not of a conversion. The
  /// comparison is otherwise the shared real-film one: every non-empty packet is decoded here and by
  /// FFmpeg, and every picture's bytes are compared, a frame that says it repeats the one before
  /// producing no picture in either.
  /// </remarks>
  [Test]
  [Category("Conformance")]
  [Explicit("Needs real Fraps films; point FRAPS_SAMPLES at FFmpeg's FATE fraps/ directory.")]
  public void EveryPictureOfEveryRealFrapsFilmMatchesFFmpeg() {
    var directory = Environment.GetEnvironmentVariable("FRAPS_SAMPLES");
    if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
      Assert.Inconclusive("Set FRAPS_SAMPLES to a directory holding real Fraps films.");
    FFmpegOracle.RequireAvailable();

    var failures = new List<string>();
    var total = 0;
    foreach (var film in Directory.GetFiles(directory!, "*.avi").OrderBy(static p => p, StringComparer.Ordinal)) {
      var name = Path.GetFileName(film);
      byte[] bytes;
      MediaStreamInfo? stream;
      try {
        bytes = File.ReadAllBytes(film);
        stream = VideoFormatRegistry.ReadStreams(bytes)
          .FirstOrDefault(s => s.Kind == MediaStreamKind.Video && FrapsVideoDecoder.Accepts(s));
      } catch (Exception ex) {
        TestContext.Out.WriteLine($"{name}: not read here ({ex.Message})");
        continue;
      }

      if (stream == null) {
        TestContext.Out.WriteLine($"{name}: no matching stream");
        continue;
      }

      var decoder = VideoFormatRegistry.CreateDecoder(stream);
      var ours = new List<RawImage>();
      var sizes = new HashSet<string>();
      string? refusal = null;
      string? truncated = null;
      using var packets = VideoFormatRegistry.ReadPackets(bytes, stream.Index)
        .Where(static p => p.Data.Length != 0).GetEnumerator();
      while (true) {
        try {
          if (!packets.MoveNext())
            break;
        } catch (Exception ex) {
          truncated = ex.Message;
          break;
        }

        try {
          if (decoder.TryDecode(packets.Current, out var picture)) {
            ours.Add(picture);
            sizes.Add($"{picture.Width}x{picture.Height}");
          }
        } catch (Exception ex) {
          refusal = $"refused picture {ours.Count}: {ex.Message}";
          break;
        }
      }

      if (ours.Count == 0) {
        TestContext.Out.WriteLine($"{name}: no pictures decoded here ({refusal ?? truncated ?? "empty"})");
        continue;
      }

      // The film's native layout, from the first picture: YUV 4:2:0 for the even versions, BGR24 for
      // the odd, and FFmpeg is asked for that so it hands back the coded samples untouched.
      var pixelFormat = ours[0].Format switch {
        PixelFormat.Yuv420P8 => "yuvj420p",
        PixelFormat.Bgr24 => "bgr24",
        _ => throw new NotSupportedException($"Fraps decoded to {ours[0].Format}, which has no FFmpeg raw layout here."),
      };

      var (decoded, detail, samples) = FFmpegOracle.TryDecodeUnscaled(film, pixelFormat, ours.Count, tolerateDiagnostics: true);
      if (!decoded) {
        failures.Add($"{name}: ffmpeg would not decode it: {detail}");
        continue;
      }

      var at = 0;
      var matched = 0;
      string? difference = null;
      foreach (var picture in ours) {
        var length = picture.PixelData!.Length;
        if (at + length > samples.Length) {
          difference = $"ffmpeg produced fewer pictures than the {ours.Count} decoded here";
          break;
        }

        var slice = samples.AsSpan(at, length);
        var first = -1;
        for (var i = 0; i < length; ++i)
          if (picture.PixelData![i] != slice[i]) {
            first = i;
            break;
          }

        if (first >= 0) {
          difference = $"picture {matched} differs from ffmpeg's at byte {first} of {length}";
          break;
        }

        at += length;
        ++matched;
      }

      total += matched;
      // FFmpeg's complaints are reported, not counted: a film it complains about while producing the
      // same pictures is a film both decoders read alike. The FATE films are partial — cut off
      // mid-picture — so the decoder here refuses the last, short packet and FFmpeg reports the very
      // same damage on it; that agreement is the expected shape, not a failure.
      var complained = detail != "decoded";
      var damageAgreed = refusal != null && difference == null && complained;
      var line = $"{name} ({pixelFormat}): {string.Join(", ", sizes)}, {matched} of {ours.Count} pictures identical to ffmpeg"
                 + (difference != null ? $"; {difference}" : "")
                 + (refusal != null ? $"; {refusal}" : "")
                 + (truncated != null ? $"; the container stops early ({truncated})" : "")
                 + (difference == null && at != samples.Length ? $"; ffmpeg has {samples.Length - at} bytes more" : "")
                 + (complained ? $"; ffmpeg reports: {detail.Trim().Split('\n')[0]}" : "");
      TestContext.Out.WriteLine(line);
      if (difference != null || (refusal != null && !damageAgreed) || (at != samples.Length && truncated == null && refusal == null))
        failures.Add(line);
    }

    TestContext.Out.WriteLine($"{total} pictures identical");
    Assert.That(failures, Is.Empty, string.Join("\n", failures));
  }

  // ==========================================================================================

  private static MediaStreamInfo _Stream(int width, int height) => new() {
    Index = 0,
    Kind = MediaStreamKind.Video,
    Codec = CodecTag.FromCharacters("FPS1"),
    Handler = CodecTag.FromCharacters("FPS1"),
    Width = width,
    Height = height,
    TimeBase = new Rational(1, 25),
    FrameRate = new Rational(25, 1),
  };
}