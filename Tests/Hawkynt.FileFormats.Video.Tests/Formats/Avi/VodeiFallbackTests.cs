using System;
using System.Linq;
using System.Runtime.InteropServices;
using Hawkynt.FileFormats.Video;
using FileFormat.Core;

namespace FileFormat.Avi.Tests;

[TestFixture]
public sealed class VodeiFallbackTests {

  private static byte[] _Fallback() => AviTestContainer.Build(
    "MJPG", 8, 4, 24, [[1, 2, 3, 4], [5, 6, 7, 8]]);

  [Test]
  [Category("Unit")]
  public void GivenFallbackAndOpaqueTrailer_WhenOpened_ThenOnlyFallbackPacketsAreDemuxed() {
    var fallback = _Fallback();
    byte[] trailer = [0x11, 0x22, 0x33, 0x44, 0x55];
    byte[] file = [..fallback, ..trailer];
    var container = AviReader.FromBytes(file);

    Assert.That(VideoFormatRegistry.Detect(file).ToString(), Is.EqualTo("Avi"));
    Assert.That(AviContainer.Streams(container), Has.Count.EqualTo(1));
    Assert.That(AviContainer.ReadPackets(container).Select(p => p.Data.ToArray()),
      Is.EqualTo(new byte[][] { [1, 2, 3, 4], [5, 6, 7, 8] }));
    Assert.That(container.TrailingData.ToArray(), Is.EqualTo(trailer));
    Assert.That(MemoryMarshal.TryGetArray(container.TrailingData, out var segment), Is.True);
    Assert.That(segment.Array, Is.SameAs(file));
    Assert.That(segment.Offset, Is.EqualTo(fallback.Length));
    Assert.That(VideoFormatRegistry.ReadMetadata(file).TextEntries.Any(t =>
      t.Keyword == "AVI trailing data" && t.Text.Contains("Vodei") && t.Text.Contains("unsupported")), Is.True);

    Array.Clear(file, 0, 16);
    Assert.That(AviContainer.MatchesSignature(file), Is.Not.EqualTo(true));
  }

  [Test]
  [Category("Unit")]
  public void GivenPlayableFallback_WhenDecodedOrRemuxed_ThenOnlyTheDeclaredAviIsUsed() {
    var raster = AviTestContainer.BuildBgr24Raster(8, 4,
      [(0, 0, 255), (0, 255, 0), (255, 0, 0), (0, 0, 0)], bottomUp: true);
    var fallback = AviTestContainer.Build("\0\0\0\0", 8, 4, 24, [raster, raster],
      info: [("INAM", "Fallback")]);
    byte[] file = [..fallback, 0xDE, 0xAD, 0xBE, 0xEF];
    var original = AviReader.FromBytes(file);
    var streams = AviContainer.Streams(original);
    var packets = AviContainer.ReadPackets(original).ToArray();

    Assert.That(VideoFormatRegistry.DecodeFrames(file).Select(f => f.Image.ToRgb24()),
      Is.EqualTo(VideoFormatRegistry.DecodeFrames(fallback).Select(f => f.Image.ToRgb24())));
    Assert.That(packets, Has.Length.EqualTo(2));

    var remuxed = VideoFormatRegistry.Mux(VideoFormat.Avi, streams, packets, original.FileMetadata);
    var result = AviReader.FromBytes(remuxed);
    Assert.That(result.TrailingData.IsEmpty, Is.True);
    Assert.That(result.FileMetadata.Title, Is.EqualTo("Fallback"));
    Assert.That(AviContainer.ReadPackets(result).Select(p => p.Data.ToArray()),
      Is.EqualTo(packets.Select(p => p.Data.ToArray())));
    Assert.That(result.FileMetadata.TextEntries.Any(t => t.Keyword == "AVI trailing data"), Is.False);
  }

  [Test]
  [Category("Unit")]
  public void GivenOrdinaryAvi_WhenOpened_ThenNoPrivateTrailerIsReported() {
    var container = AviReader.FromBytes(_Fallback());
    Assert.That(container.TrailingData.IsEmpty, Is.True);
    Assert.That(container.FileMetadata.TextEntries.Any(t => t.Keyword == "AVI trailing data"), Is.False);
  }

  [Test]
  [Category("Unit")]
  public void GivenConsecutiveAvix_WhenOpened_ThenOnlyBytesAfterAvixAreTrailingData() {
    // RIFF AVIX with an empty movi list, followed by two opaque bytes.
    byte[] extension = [.. "RIFF"u8, 16, 0, 0, 0, .. "AVIXLIST"u8, 4, 0, 0, 0, .. "movi"u8];
    byte[] file = [.. _Fallback(), .. extension, 0xAB, 0xCD];
    var container = AviReader.FromBytes(file);
    Assert.That(container.TrailingData.ToArray(), Is.EqualTo(new byte[] { 0xAB, 0xCD }));
    Assert.That(AviContainer.ReadPackets(container).Count(), Is.EqualTo(2));
    Assert.That(AviReader.FromBytes([.. _Fallback(), .. extension]).TrailingData.IsEmpty, Is.True);
  }

  [Test]
  [Category("Unit")]
  public void GivenCutInsideFallbackFrame_WhenWalked_ThenOnlyCompletePacketsAndTruncationAreReported() {
    var file = _Fallback()[..^2];
    var container = AviReader.FromBytes(file);
    Assert.That(container.TrailingData.IsEmpty, Is.True);
    Assert.That(AviContainer.ReadPackets(container).Select(p => p.Data.ToArray()),
      Is.EqualTo(new byte[][] { [1, 2, 3, 4] }));
    Assert.That(container.FileMetadata.TextEntries.Any(t => t.Keyword == "AVI truncation"), Is.True);
  }
}
