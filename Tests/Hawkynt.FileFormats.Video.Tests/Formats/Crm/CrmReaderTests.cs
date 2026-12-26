using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Mp4.Tests;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Crm.Tests;

[TestFixture]
public sealed class CrmReaderTests {

  [Test]
  [Category("Unit")]
  public void CanonMovieIdentityIsDistinctFromStillAndMp4() {
    var movie = _Fixture("CanonCRM");
    var still = _Fixture("CanonCR3");
    var mp4 = Mp4TestContainer.Build("jpeg", 8, 4, [[1, 2]]);
    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.Detect(movie), Is.EqualTo(VideoFormat.Crm));
      Assert.That(VideoFormatRegistry.Detect(still), Is.EqualTo(VideoFormat.Unknown));
      Assert.That(VideoFormatRegistry.Detect(mp4), Is.EqualTo(VideoFormat.Mp4));
      Assert.That(VideoFormatRegistry.GetEntry(VideoFormat.Crm)!.Mux, Is.Not.Null, "packet-copy CRM writer");
    });
    Assert.Throws<InvalidDataException>(() => CrmContainer.FromBytes(still));
  }

  [Test]
  [Category("Unit")]
  public void ReadsAllTracksAndCorrectsLegacyPcmSampleStride() {
    var bytes = _Fixture("CanonCRM");
    var clip = CrmContainer.FromBytes(bytes);
    var streams = CrmContainer.Streams(clip);
    Assert.Multiple(() => {
      Assert.That(streams.Select(s => s.Codec.ToString()), Is.EqualTo(new[] { "CRAW", "twos", "tmcd", "CTMD" }));
      Assert.That(streams.Select(s => s.Kind), Is.EqualTo(new[] { MediaStreamKind.Video, MediaStreamKind.Audio, MediaStreamKind.Data, MediaStreamKind.Data }));
      Assert.That(streams[0].Width, Is.EqualTo(4096));
      Assert.That(streams[0].Height, Is.EqualTo(2160));
      Assert.That(streams[0].FrameRate, Is.EqualTo(new Rational(60000, 1001)));
      Assert.That(streams[1].Channels, Is.EqualTo(1));
      Assert.That(streams[1].BitsPerSample, Is.EqualTo(16));
      Assert.That(streams[1].SampleRate, Is.EqualTo(48000));
      Assert.That(streams[1].DeclaredFrameCount, Is.EqualTo(3));
      Assert.That(clip.CanonMetadataBox.ToArray(), Is.EqualTo(_Metadata("CanonCRM")));
    });

    var frames = CrmContainer.ReadPackets(clip, 0).ToArray();
    var audio = CrmContainer.ReadPackets(clip, 1).ToArray();
    Assert.Multiple(() => {
      Assert.That(frames.Select(p => p.Data.ToArray()), Is.EqualTo(new byte[][] { [1, 2, 3], [4, 5] }));
      Assert.That(frames.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 1001 }));
      Assert.That(frames.All(p => p.IsKeyFrame), Is.True);
      Assert.That(audio.Select(p => p.Data.ToArray()), Is.EqualTo(new byte[][] { [11, 12], [13, 14], [15, 16] }));
      Assert.That(audio.Select(p => p.Duration), Is.EqualTo(new long?[] { 1, 1, 1 }));
      Assert.That(CrmContainer.ReadPackets(clip, 3).Single().Data.ToArray(), Is.EqualTo(new byte[] { 31, 32, 33 }));
      Assert.That(CrmContainer.ReadPackets(clip).Count(), Is.EqualTo(7));
    });
  }

  [Test]
  [Category("Unit")]
  public void DistinguishesDisplayAndCodedGeometryAndRetainsCanonBlocks() {
    // The C200 capture reports 4096x2160 display, 4112x2176 readout,
    // a 10-bit mosaic and inclusive active bounds (8,8)..(4103,2167).
    var cmp1 = new byte[32];
    BinaryPrimitives.WriteUInt16BigEndian(cmp1.AsSpan(4), 0x100);
    BinaryPrimitives.WriteUInt32BigEndian(cmp1.AsSpan(8), 4112);
    BinaryPrimitives.WriteUInt32BigEndian(cmp1.AsSpan(12), 2176);
    BinaryPrimitives.WriteUInt32BigEndian(cmp1.AsSpan(16), 4112);
    BinaryPrimitives.WriteUInt32BigEndian(cmp1.AsSpan(20), 2176);
    cmp1[24] = 10;
    cmp1[25] = 0x40;
    var iad1 = new byte[32];
    BinaryPrimitives.WriteUInt16BigEndian(iad1.AsSpan(16), 8);
    BinaryPrimitives.WriteUInt16BigEndian(iad1.AsSpan(18), 8);
    BinaryPrimitives.WriteUInt16BigEndian(iad1.AsSpan(20), 4103);
    BinaryPrimitives.WriteUInt16BigEndian(iad1.AsSpan(22), 2167);
    var privateBoxes = new byte[][] {
      _Box("CMP1", cmp1), _Box("CDI1", [0, 0, 0, 0, .. _Box("IAD1", iad1)]),
    };

    var bytes = _WithMetadata(Mp4TestContainer.Build([
      new Mp4TestTrack { Codec = "CRAW", Width = 4096, Height = 2160,
        Samples = [[1]], SampleEntryExtension = privateBoxes.SelectMany(b => b).ToArray() },
    ], brand: "crx "), "CanonCRM");
    var clip = CrmContainer.FromBytes(bytes);
    var stream = CrmContainer.Streams(clip).Single();
    var geometry = clip.CompressionInfo(0);
    Assert.That(geometry, Is.Not.Null);
    Assert.Multiple(() => {
      Assert.That(stream.Width, Is.EqualTo(4096));
      Assert.That(stream.Height, Is.EqualTo(2160));
      Assert.That(stream.BitsPerPixel, Is.EqualTo(10));
      Assert.That(geometry!.CodedWidth, Is.EqualTo(4112));
      Assert.That(geometry.CodedHeight, Is.EqualTo(2176));
      Assert.That(geometry.BitsPerSample, Is.EqualTo(10));
      Assert.That(geometry.PlaneCount, Is.EqualTo(4));
      Assert.That(geometry.ActiveArea, Is.EqualTo(new CrmActiveArea(8, 8, 4096, 2160)));
      Assert.That(clip.MetadataBlocks.Select(b => b.Type), Is.EqualTo(new[] { "CNCV", "CMT1", "CMT2", "CMT3", "CMT4" }));
      Assert.That(clip.MetadataBlocks[2].Data.ToArray(), Is.EqualTo(new byte[] { 2 }));
    });
  }

  [Test]
  [Category("Unit")]
  public void IndexedReadsMatchSequentialPacketsWithoutReadingEarlierMedia() {
    var bytes = _Fixture("CanonCRM");
    var clip = CrmContainer.FromBytes(bytes);
    foreach (var stream in CrmContainer.Streams(clip)) {
      var packets = CrmContainer.ReadPackets(clip, stream.Index).ToArray();
      for (var index = packets.Length - 1; index >= 0; --index) {
        var actual = clip.ReadPacket(stream.Index, index);
        var expected = packets[index];
        Assert.Multiple(() => {
          Assert.That(actual.Data.ToArray(), Is.EqualTo(expected.Data.ToArray()));
          Assert.That(actual.PresentationTimestamp, Is.EqualTo(expected.PresentationTimestamp));
          Assert.That(actual.DecodeTimestamp, Is.EqualTo(expected.DecodeTimestamp));
          Assert.That(actual.Duration, Is.EqualTo(expected.Duration));
          Assert.That(actual.IsKeyFrame, Is.EqualTo(expected.IsKeyFrame));
        });
      }
      Assert.Throws<ArgumentOutOfRangeException>(() => clip.ReadPacket(stream.Index, -1));
      Assert.Throws<ArgumentOutOfRangeException>(() => clip.ReadPacket(stream.Index, packets.Length));
    }
    Assert.Throws<ArgumentOutOfRangeException>(() => clip.ReadPacket(-1, 0));

    // Damage the first chunk offset. Directly reading the second chunk
    // must not read or validate the first chunk's media payload.
    var co64 = bytes.AsSpan().IndexOf("co64"u8);
    BinaryPrimitives.WriteUInt64BigEndian(bytes.AsSpan(co64 + 12, 8), ulong.MaxValue);
    var damaged = CrmContainer.FromBytes(bytes);
    Assert.Throws<InvalidDataException>(() => damaged.ReadPacket(0, 0));
    Assert.That(damaged.ReadPacket(0, 1).Data.ToArray(), Is.EqualTo(new byte[] { 4, 5 }));
  }

  [Test]
  [Category("Unit")]
  public void IndexedReadsHandleChunkRunsCompositionOffsetsAndSyncFlags() {
    var bytes = _WithMetadata(Mp4TestContainer.Build([
      new Mp4TestTrack {
        Codec = "CRAW", Samples = [[1], [2, 3], [4], [5, 6, 7], [8, 9]],
        ChunkRuns = [(1, 2), (2, 1)], SampleDuration = 1001,
        CompositionOffsets = [0, 2, -1, 3, 0], SyncSamples = [1, 4], ChunkOffsets64 = true,
      },
    ], brand: "crx "), "CanonCRM");
    var clip = CrmContainer.FromBytes(bytes);
    var packets = CrmContainer.ReadPackets(clip, 0).ToArray();
    foreach (var index in new[] { 4, 1, 3, 0, 2 }) {
      var actual = clip.ReadPacket(0, index);
      Assert.That(actual, Is.EqualTo(packets[index]));
    }
  }

  [Test]
  [Category("Unit")]
  public void RejectsPacketOutsideTheFile() {
    var bytes = _Fixture("CanonCRM");
    var co64 = bytes.AsSpan().IndexOf("co64"u8);
    BinaryPrimitives.WriteUInt64BigEndian(bytes.AsSpan(co64 + 12, 8), ulong.MaxValue);
    var clip = CrmContainer.FromBytes(bytes);
    Assert.Throws<InvalidDataException>(() => CrmContainer.ReadPackets(clip, 0).ToArray());
  }

  [Test]
  [Category("Unit")]
  public void RejectsPacketPointingIntoAHeader() {
    var bytes = _Fixture("CanonCRM");
    var co64 = bytes.AsSpan().IndexOf("co64"u8);
    BinaryPrimitives.WriteUInt64BigEndian(bytes.AsSpan(co64 + 12, 8), 4);
    var clip = CrmContainer.FromBytes(bytes);
    Assert.Throws<InvalidDataException>(() => CrmContainer.ReadPackets(clip, 0).ToArray());
  }

  [Test]
  [Category("Unit")]
  public void RejectsTruncatedTopLevelBoxesAndSampleTables() {
    var bytes = _Fixture("CanonCRM");
    Assert.Throws<InvalidDataException>(() => CrmContainer.FromBytes(bytes[..^1]));

    var stsz = bytes.AsSpan().IndexOf("stsz"u8);
    BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(stsz + 12, 4), uint.MaxValue);
    Assert.Throws<InvalidDataException>(() => CrmContainer.FromBytes(bytes));
  }

  [Test]
  [Category("Unit")]
  public void RegistryFindsAMovieHeaderBeyondTheProbeWindow() {
    var bytes = _WithMetadata(Mp4TestContainer.Build([
      new Mp4TestTrack { Codec = "CRAW", Samples = [new byte[8192]] },
    ], brand: "crx "), "CanonCRM");
    Assert.That(VideoFormatRegistry.Detect(bytes), Is.EqualTo(VideoFormat.Crm));
    var file = Path.GetTempFileName();
    try {
      File.WriteAllBytes(file, bytes);
      var info = new FileInfo(file);
      Assert.That(VideoFormatRegistry.Detect(info), Is.EqualTo(VideoFormat.Crm));
      Assert.That(VideoFormatRegistry.ReadStreams(info).Single().Codec.ToString(), Is.EqualTo("CRAW"));
    } finally {
      File.Delete(file);
    }
  }

  [Test]
  [Category("Unit")]
  public void FileBackedWalkMatchesTheArrayReader() {
    var bytes = _Fixture("CanonCRM");
    var file = Path.GetTempFileName();
    try {
      File.WriteAllBytes(file, bytes);
      var clip = CrmContainer.FromFile(new FileInfo(file));
      var expected = CrmContainer.ReadPackets(CrmContainer.FromBytes(bytes)).ToArray();
      var actual = CrmContainer.ReadPackets(clip).ToArray();
      Assert.That(actual.Select(p => p.StreamIndex), Is.EqualTo(expected.Select(p => p.StreamIndex)));
      Assert.That(actual.Select(p => p.Data.ToArray()), Is.EqualTo(expected.Select(p => p.Data.ToArray())));
      Assert.That(CrmContainer.ReadPackets(clip, 0).Select(p => p.Data.ToArray()), Is.EqualTo(expected.Where(p => p.StreamIndex == 0).Select(p => p.Data.ToArray())));
    } finally {
      File.Delete(file);
    }
  }

  [Test]
  [Category("Unit")]
  public void FileBackedCo64CanAddressMediaBeyondTwoGiB() {
    if (!OperatingSystem.IsLinux())
      Assert.Inconclusive("Sparse-file test requires a Linux filesystem.");

    var bytes = _WithMetadata(Mp4TestContainer.Build([
      new Mp4TestTrack { Codec = "CRAW", Samples = [[1, 2, 3]], ChunkOffsets64 = true },
    ], brand: "crx "), "CanonCRM");
    const long mediaOffset = 0x80000000L;
    var co64 = bytes.AsSpan().IndexOf("co64"u8);
    BinaryPrimitives.WriteUInt64BigEndian(bytes.AsSpan(co64 + 12, 8), (ulong)(mediaOffset + 8));

    var file = Path.GetTempFileName();
    try {
      using (var stream = File.OpenWrite(file)) {
        stream.Write(bytes);
        Span<byte> free = stackalloc byte[16];
        BinaryPrimitives.WriteUInt32BigEndian(free, 1);
        "free"u8.CopyTo(free[4..]);
        BinaryPrimitives.WriteUInt64BigEndian(free[8..], (ulong)(mediaOffset - bytes.Length));
        stream.Write(free);
        stream.Position = mediaOffset;
        stream.Write(_Box("mdat", [51, 52, 53]));
      }

      var clip = CrmContainer.FromFile(new FileInfo(file));
      Assert.That(CrmContainer.ReadPackets(clip, 0).Single().Data.ToArray(), Is.EqualTo(new byte[] { 51, 52, 53 }));
      Assert.That(clip.ReadPacket(0, 0).Data.ToArray(), Is.EqualTo(new byte[] { 51, 52, 53 }));
      Assert.That(VideoFormatRegistry.ReadStreams(new FileInfo(file)).Single().Codec.ToString(), Is.EqualTo("CRAW"));
    } finally {
      File.Delete(file);
    }
  }

  // The structure follows the published C200 box dump, with small invented
  // payloads. These are structural tests, not camera-original oracle tests.
  internal static byte[] _Fixture(string compressor) {
    var file = Mp4TestContainer.Build([
      new Mp4TestTrack { Codec = "CRAW", Width = 4096, Height = 2160, Timescale = 60000,
        SampleDuration = 1001, Samples = [[1, 2, 3], [4, 5]], ChunkOffsets64 = true },
      new Mp4TestTrack { Handler = "soun", Codec = "twos", Timescale = 48000,
        Samples = [[11, 12], [13, 14], [15, 16]], SamplesPerChunk = 3, FixedSampleSize = true },
      new Mp4TestTrack { Handler = "tmcd", Codec = "tmcd", Samples = [[21, 22, 23, 24]] },
      new Mp4TestTrack { Handler = "meta", Codec = "CTMD", Samples = [[31, 32, 33]] },
    ], brand: "crx ");

    var twos = file.AsSpan().IndexOf("twos"u8);
    BinaryPrimitives.WriteUInt16BigEndian(file.AsSpan(twos + 20, 2), 1);
    BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(twos + 28, 4), 48000u << 16);
    var stsz = file.AsSpan(twos).IndexOf("stsz"u8) + twos;
    BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(stsz + 8, 4), 1);

    return _WithMetadata(file, compressor);
  }

  private static byte[] _WithMetadata(byte[] file, string compressor) {
    // moov is last, so appending a child does not move any chunk offsets.
    var moov = file.AsSpan().IndexOf("moov"u8) - 4;
    var metadata = _Metadata(compressor);
    BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(moov, 4), (uint)(file.Length - moov + metadata.Length));
    return [.. file, .. metadata];
  }

  private static byte[] _Metadata(string compressor) {
    byte[] uuid = [0x85, 0xc0, 0xb6, 0x87, 0x82, 0x0f, 0x11, 0xe0, 0x81, 0x11, 0xf4, 0xce, 0x46, 0x2b, 0x6a, 0x48];
    var cncv = _Box("CNCV", System.Text.Encoding.ASCII.GetBytes(compressor + "0001"));
    return _Box("uuid", [.. uuid, .. cncv, .. _Box("CMT1", [1]), .. _Box("CMT2", [2]), .. _Box("CMT3", [3]), .. _Box("CMT4", [4])]);
  }

  private static byte[] _Box(string type, byte[] payload) {
    var result = new byte[8 + payload.Length];
    BinaryPrimitives.WriteUInt32BigEndian(result, (uint)result.Length);
    System.Text.Encoding.ASCII.GetBytes(type).CopyTo(result, 4);
    payload.CopyTo(result, 8);
    return result;
  }
}
