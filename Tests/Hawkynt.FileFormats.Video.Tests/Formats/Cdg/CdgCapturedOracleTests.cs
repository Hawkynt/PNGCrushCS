using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using FileFormat.Cdg;
using FileFormat.Codecs;
using FileFormat.Core;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Cdg;

/// <summary>Independent FFmpeg 7.1.5 (Debian 7.1.5-0+deb13u1) RGB24 framemd5 and ffprobe vectors.
/// Generated from original synthetic packets, not by the managed implementation.
/// See Formats/Cdg/SPEC.md for the reproduction commands.</summary>
[TestFixture]
public sealed class CdgCapturedOracleTests {

  private static readonly string[] _Commands = [
    "000000000000000000000000000000000000000000000000",
    "091E000000003C000330000F3F3F3F303C0F033F00000000",
    "091F0000042311161E092A3C372F0C211914260700000000",
    "090100000100000000000000000000000000000000000000",
    "090100000201000000000000000000000000000000000000",
    "090200000900000000000000000000000000000000000000",
    "09060000020302312A152A152A152A152A152A1500000000",
    "0926000001040231152A152A152A152A152A152A00000000",
    "091800000010000000000000000000000000000000000000",
    "091400000500100000000000000000000000000000000000",
    "091800000002030000000000000000000000000000000000",
    "09060000080703043F3F3F3F3F3F3F3F3F3F3F3F00000000",
    "091800000021120000000000000000000000000000000000",
    "091C0000000102030405060708090A0B0C0D0E0F00000000",
    "091E00000000000F3C0003303F3F3F303C0F033F00000000",
    "093F00000000000000000000000000000000000000000000",
    "000000000000000000000000000000000000000000000000",
  ];

  private static readonly string[] _CommandHashes = [
    "8576c81d94ab6a3b1e46ec86c4b826a4",
    "8576c81d94ab6a3b1e46ec86c4b826a4",
    "6af8b7c17c37873829bc281acdacf6eb",
    "6af8b7c17c37873829bc281acdacf6eb",
    "ec12132d6f7a36cb2eaeca270c6427ad",
    "80d98c7e54b8b5f3602338e0614232f6",
    "6b9536d668b280960235b0d801fa23c4",
    "c6813594dc6c9d5d83c7c109df29b86d",
    "aab67b9f5a046f77b6854745bcb2f0c0",
    "0744bcab59fd788da37a4a443962bf7b",
    "fd35f82e7a245433ef3384a5110676c9",
    "b0bfe4c23f1d277d0f4b71556b029fa8",
    "b0bfe4c23f1d277d0f4b71556b029fa8",
    "3efd6af1055c1b9b6cf99c34e145b4ae",
    "3efd6af1055c1b9b6cf99c34e145b4ae",
  ];

  private static string _Hash(RawImage image) => Convert.ToHexString(MD5.HashData(image.ToRgb24())).ToLowerInvariant();

  [Test]
  [Category("Unit")]
  public void AllCommandsMatchCapturedFFmpegPicturesAndFfprobeTiming() {
    var bytes = Convert.FromHexString(string.Concat(_Commands));
    var container = CdgContainer.FromBytes(bytes);
    var streams = CdgContainer.Streams(container);
    var stream = streams.Single();
    var packets = CdgContainer.ReadPackets(container).ToArray();
    Assert.That(stream.CodecId, Is.EqualTo("cdgraphics"));
    Assert.That(stream.Width, Is.EqualTo(300));
    Assert.That(stream.Height, Is.EqualTo(216));
    Assert.That(stream.TimeBase, Is.EqualTo(new Rational(1, 300)));
    Assert.That(stream.FrameRate, Is.EqualTo(new Rational(300, 1)));
    Assert.That(packets, Has.Length.EqualTo(17));
    Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(Enumerable.Range(0, 17).Select(i => (long?)i)));
    Assert.That(packets.Select(p => p.DecodeTimestamp), Is.EqualTo(packets.Select(p => p.PresentationTimestamp)));
    Assert.That(packets.Select(p => p.Duration), Is.All.EqualTo(1));
    Assert.That(packets.Select(p => p.Data.Length), Is.All.EqualTo(24));
    Assert.That(packets.Where(p => p.IsKeyFrame).Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 3 }));
    var muxed = VideoIO.Mux<CdgWriter>(streams, packets);
    Assert.That(Convert.ToHexString(SHA256.HashData(muxed)), Is.EqualTo("0da08cf0f9f9025821cc66aa391ca773527d56a30396bc95f14f7d280b32b1d5").IgnoreCase);
    var frames = VideoFormatRegistry.DecodeFrames(muxed).ToArray();
    Assert.That(frames.Select(f => f.PresentationTimestamp), Is.EqualTo(Enumerable.Range(1, 15).Select(i => (long?)i)));
    Assert.That(frames.Select(f => f.Image.Width), Is.All.EqualTo(300));
    Assert.That(frames.Select(f => f.Image.Height), Is.All.EqualTo(216));
    Assert.That(frames.Select(f => _Hash(f.Image)), Is.EqualTo(_CommandHashes));
  }

  [Test]
  [Category("Unit")]
  public void TruncatedCommandPreservesEarlierOracleFrames() {
    var bytes = Convert.FromHexString(string.Concat(_Commands))[..(12 * 24 + 9)];
    using var frames = VideoFormatRegistry.DecodeFrames(bytes).GetEnumerator();
    for (var i = 0; i < 11; ++i) {
      Assert.That(frames.MoveNext(), Is.True);
      Assert.That(_Hash(frames.Current.Image), Is.EqualTo(_CommandHashes[i]), $"Frame {i}");
    }
    Assert.Throws<InvalidDataException>(() => frames.MoveNext());
  }

  [Test]
  [Category("Unit")]
  public void EncoderAndMuxProduceTheFFmpegVerifiedMulticolourTileStream() {
    var rgb = new byte[300 * 216 * 3];
    for (var y = 12; y < 24; ++y)
      for (var x = 6; x < 12; ++x)
        rgb[(y * 300 + x) * 3 + x % 3] = 255;

    var encoder = CdgVideoEncoder.Create(new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("CDG "),
      Width = 300, Height = 216, FrameRate = new(25, 1), TimeBase = new(1, 25),
    });
    var packets = encoder.EncodePackets(new RawImage {
      Width = 300, Height = 216, Format = PixelFormat.Rgb24, PixelData = rgb,
    }, 0).ToArray();
    var bytes = VideoIO.Mux<CdgWriter>([encoder.DescribeStream()], packets);
    // Exact 120-byte stream independently decoded by FFmpeg. Any changed packet requires new evidence.
    Assert.That(Convert.ToHexString(SHA256.HashData(bytes)), Is.EqualTo("7ac1f971c24d91404fcff05c0977a64aedc865ea1700a644e36ad4a6e33d91b0").IgnoreCase);
    var frames = VideoFormatRegistry.DecodeFrames(bytes).ToArray();
    Assert.That(frames.Select(f => _Hash(f.Image)), Is.EqualTo(new[] {
      "8576c81d94ab6a3b1e46ec86c4b826a4",
      "8576c81d94ab6a3b1e46ec86c4b826a4",
      "8576c81d94ab6a3b1e46ec86c4b826a4",
      "ec952755c8010651b4f51dfda75146a2",
      "f70badc3fc5b28c7672a49a78781283c",
    }));
    Assert.That(frames[^1].Image.ToRgb24(), Is.EqualTo(rgb));
  }
}
