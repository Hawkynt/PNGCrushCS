using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Video.Tests;

namespace FileFormat.Codecs.Tests;

/// <summary>Compares GDV decoder RGB24 output directly with FFmpeg, with zero tolerance.</summary>
/// <remarks>
/// Native demuxing is separately tracked in #1273. The fixture extracts the packets of the published
/// format solely to exercise the codec; it does not register a container or expose a second demux API.
/// Download ace.gdv and chptr1.gdv from https://fate-suite.ffmpeg.org/gdv/ and iplogo.gdv from
/// https://samples.ffmpeg.org/game-formats/gdv/ into GDV_SAMPLES for the explicit corpus test.
/// </remarks>
[TestFixture]
[Category("Conformance")]
public sealed class GdvRealSampleOracleTests {
  [Test]
  [Category("ExternalTool")]
  public void ConstructedNativeFilmMatchesFFmpeg() {
    FFmpegOracle.RequireAvailable();

    var palette = new byte[768];
    palette[3] = 63;
    palette[7 * 3 + 1] = 63;
    var updated = (byte[])palette.Clone();
    updated[7 * 3 + 2] = 63;
    byte[][] packets = [
      [0x42, 0, 0, 0, 0x10, 7, 0xF0, 0xFF], // method 2, four pixels
      [0, 0, 0, 0, .. updated],                // palette only
      [5, 0, 0, 0, 0x20, 1, 0],              // literal and end
      [6, 0, 0, 0, 0x90, 7, 0, 0, 7, 0xFF], // literal and end
      [8, 0, 0, 0, 0x90, 7, 0, 0, 1, 0xFF],
      [3, 0, 0, 0],                          // held image
      [1, 0, 0, 0, .. palette],              // new palette, cleared indices
      [0x15, 0, 0, 0, 0x20, 7, 0],           // half-width literal and end
      [3, 0, 0, 0],                          // expand reference to full width
    ];

    var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".gdv");
    try {
      WriteNativeFilm(path, 4, 1, palette, packets);

      _Compare(path);
    } finally {
      File.Delete(path);
    }
  }

  // A test fixture, not a production muxer; the native container is developed in #1273.
  internal static void WriteNativeFilm(string path, int width, int height, byte[] palette, byte[][] packets) {
    using var output = File.Create(path);
    using var writer = new BinaryWriter(output);
    writer.Write(0x29111994u);
    writer.Write((ushort)0);
    writer.Write((ushort)packets.Length);
    writer.Write((ushort)25);
    writer.Write((ushort)0); // silent
    writer.Write((ushort)0);
    writer.Write((ushort)1); // PAL8
    writer.Write((ushort)Math.Max(1, packets.Max(packet => packet.Length - 4)));
    writer.Write((ushort)0);
    writer.Write((ushort)width);
    writer.Write((ushort)height);
    writer.Write(palette);
    foreach (var packet in packets) {
      writer.Write((ushort)0x1305);
      writer.Write((ushort)(packet.Length - 4));
      writer.Write(packet);
    }
  }

  [Test]
  [Explicit("Point GDV_SAMPLES at the published ace.gdv, chptr1.gdv and iplogo.gdv corpus.")]
  public void EveryPictureOfThePublishedCorpusMatchesFFmpeg() {
    var directory = Environment.GetEnvironmentVariable("GDV_SAMPLES");
    if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
      Assert.Inconclusive("Set GDV_SAMPLES to a directory holding the published GDV corpus.");
    FFmpegOracle.RequireAvailable();

    var files = Directory.GetFiles(directory!, "*", SearchOption.AllDirectories)
      .Where(static path => string.Equals(Path.GetExtension(path), ".gdv", StringComparison.OrdinalIgnoreCase))
      .ToArray();
    foreach (var name in new[] { "ace.gdv", "chptr1.gdv", "iplogo.gdv" })
      Assert.That(files.Any(path => string.Equals(Path.GetFileName(path), name, StringComparison.OrdinalIgnoreCase)),
        Is.True, $"GDV_SAMPLES is missing {name}.");
    foreach (var path in files)
      _Compare(path);
  }

  private static void _Compare(string path) {
    var data = File.ReadAllBytes(path);
    var header = data.AsSpan();
    Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(header), Is.EqualTo(0x29111994u));
    var fps = _Word(header, 8);
    var soundFlags = _Word(header, 10);
    var sampleRate = _Word(header, 12);
    Assert.That(_Word(header, 14) & 7, Is.EqualTo(1), "Only PAL8 fixtures are supported.");
    int width = _Word(header, 20), height = _Word(header, 22);
    if (width == 0 || height == 0)
      (width, height) = _Word(header, 4) switch {
        0 => (320, 200), 1 => (640, 200), 2 => (320, 167), 3 => (320, 180),
        4 => (320, 400), 5 => (320, 170), 6 => (160, 85), 7 => (160, 83),
        8 => (160, 90), 9 => (280, 128), 10 => (320, 240), 11 => (320, 201),
        16 => (640, 400), 17 => (640, 200), 18 => (640, 180), 19 => (640, 167),
        20 => (640, 170), 21 => (320, 240),
        var id => throw new InvalidDataException($"Unknown GDV size ID {id}."),
      };

    var audioBytes = (soundFlags & 1) == 0 ? 0 : (sampleRate / fps) * (1 + ((soundFlags >> 1) & 1))
      * (1 + ((soundFlags >> 2) & 1)) / (1 + ((soundFlags >> 3) & 1));
    var decoder = GdvVideoDecoder.Create(new() {
      Index = 0, Kind = MediaStreamKind.Video, CodecId = "gdv", Width = width, Height = height,
      BitsPerPixel = 8, CodecPrivateData = data.AsMemory(24, 768),
    });

    using var ours = new MemoryStream();
    var count = 0;
    for (var at = 24 + 768; at < data.Length; ++count) {
      at += audioBytes;
      Assert.That(data.Length - at, Is.GreaterThanOrEqualTo(8), $"{path}: frame {count} header");
      Assert.That(_Word(header, at), Is.EqualTo(0x1305), $"{path}: frame {count} marker");
      var length = 4 + _Word(header, at + 2);
      at += 4;
      Assert.That(data.Length - at, Is.GreaterThanOrEqualTo(length), $"{path}: frame {count} payload");
      Assert.That(decoder.TryDecode(new(0, data.AsMemory(at, length)), out var frame), Is.True);
      ours.Write(frame.PixelData);
      at += length;
    }

    Assert.That(count, Is.GreaterThan(0));
    var (decoded, detail, reference) = FFmpegOracle.TryDecodePictures(path, width, height, count, "gdv");
    Assert.That(decoded, Is.True, detail);
    var actual = ours.ToArray();
    var frameBytes = checked(width * height * 3);
    for (var i = 0; i < count; ++i)
      Assert.That(actual.AsSpan(i * frameBytes, frameBytes).SequenceEqual(reference.AsSpan(i * frameBytes, frameBytes)),
        Is.True, $"{Path.GetFileName(path)} frame {i} differs from FFmpeg.");
  }

  private static int _Word(ReadOnlySpan<byte> data, int at) => BinaryPrimitives.ReadUInt16LittleEndian(data[at..]);
}
