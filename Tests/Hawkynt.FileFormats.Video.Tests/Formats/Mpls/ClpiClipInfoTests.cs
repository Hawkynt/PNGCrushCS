using System;
using System.IO;
using System.Linq;
using FileFormat.Mpls;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Mpls;

/// <summary>
/// The clip information model, and above all its EP map: built from entry points, written, read
/// back by this package and — through the committed <c>synthetic.clpi.libbluray.txt</c> — by
/// libbluray, which must find every entry point where it was put.
/// </summary>
[TestFixture]
public sealed class ClpiClipInfoTests {

  /// <summary>
  /// Entry points that cross every boundary the coarse and fine split has: bit 19 of the timestamp
  /// (where the fine entry's top bit and the coarse entry's bottom bit overlap), bit 20 (the first
  /// bit only a coarse entry holds), a source packet past 0x1FFFF, timestamps beyond 32 bits, and a
  /// second video PID.
  /// </summary>
  internal static readonly BluRayEntryPoint[] EntryPoints = [
    new(0x1011, 0, 0),
    new(0x1011, 45045, 96),
    new(0x1011, 0x7FE00, 200),
    new(0x1011, 0x80000, 300),
    new(0x1011, 0x80200, 301),
    new(0x1011, 0xFFE00, 0x1FFFF),
    new(0x1011, 0x100000, 0x20000),
    new(0x1011, 0x100400, 0x20005),
    new(0x1011, 0x100600, 0x40000),
    new(0x1011, 0x1_2345_6789, 0x123456),
    new(0x1012, 0x1_0000_0000, 7),
    new(0x1012, 0x1_0008_0000, 9),
  ];

  /// <summary>A clip information file with three streams and the EP maps of <see cref="EntryPoints"/>.</summary>
  internal static ClpiClipInfo Synthetic() => ClpiClipInfo.Create(
    0x123460,
    0x0100,
    0x1001,
    [
      ClpiProgramStream.Create(0x1011, 0x1B, 6, 1, 3),
      ClpiProgramStream.Create(0x1012, 0x20, 6, 1, 3),
      ClpiProgramStream.Create(0x1100, 0x83, 12, 12, language: "eng"),
      ClpiProgramStream.Create(0x1200, 0x90, language: "deu"),
      ClpiProgramStream.Create(0x1800, 0x92, language: "jpn", characterCode: 1),
    ],
    EntryPoints,
    45000,
    0x7FFFFFFF);

  [Test]
  [Category("Unit")]
  public void TheSyntheticClipIsWhatTheBuilderWrites()
    => Assert.That(Synthetic().ToBytes(), Is.EqualTo(BluRayFacts.Fixture("synthetic.clpi")));

  [Test]
  [Category("Unit")]
  public void LibblurayReadsTheBuiltClipAsThisPackageDoes() {
    var expected = System.IO.File.ReadAllLines(BluRayFacts.FixturePath("synthetic.clpi.libbluray.txt"));
    Assert.That(BluRayFacts.OfClip(BluRayFacts.Fixture("synthetic.clpi")), Is.EqualTo(expected).AsCollection);
  }

  [Test]
  [Category("Unit")]
  public void EveryEntryPointComesBackAtHalfItsTimeToTheMapsResolution() {
    var read = ClpiClipInfo.Parse(Synthetic().ToBytes()).EntryPoints().ToList();
    var expected = EntryPoints.Select(static e => new ClpiEntryPoint(e.Pid, (uint)(((e.Pts & 0x1FFFFFFFFL) >> 9) << 8), e.SourcePacket)).ToList();
    Assert.That(read, Is.EqualTo(expected).AsCollection);
  }

  [Test]
  [Category("Unit")]
  public void ACoarseEntryStartsWhereTheFineEntryCannotHoldTheChange() {
    var map = ClpiEpMapStream.Build(0x1011, 1, EntryPoints.Where(static e => e.Pid == 0x1011).Select(static e => (e.Pts, e.SourcePacket)));

    Assert.Multiple(() => {
      Assert.That(map.Fine, Has.Count.EqualTo(10));
      // Bit 19 set, bit 20 set together with SPN bit 17, SPN bit 18 alone, and the high bits.
      Assert.That(map.Coarse.Select(static c => c.RefEpFineId), Is.EqualTo(new[] { 0, 3, 6, 8, 9 }));
      Assert.That(map.Coarse.Select(static c => c.SpnEp), Is.EqualTo(new uint[] { 0, 300, 0x20000, 0x40000, 0x123456 }));
      Assert.That(map.Fine[3].PtsEp, Is.EqualTo(0x400));
      Assert.That(map.Coarse[1].PtsEp, Is.EqualTo(1));
    });
  }

  [Test]
  [Category("Unit")]
  public void ABuiltClipStatesWhatItWasBuiltFrom() {
    var clip = ClpiClipInfo.Parse(Synthetic().ToBytes());

    Assert.Multiple(() => {
      Assert.That(clip.Version, Is.EqualTo("0200"));
      Assert.That(clip.SourcePacketCount, Is.EqualTo(0x123460u));
      Assert.That(clip.TsFormatId, Is.EqualTo("HDMV"));
      Assert.That(clip.AtcSequences.Single().StcSequences.Single().PcrPid, Is.EqualTo(0x1001));
      Assert.That(clip.AtcSequences.Single().StcSequences.Single().PresentationStartTime, Is.EqualTo(45000u));
      var streams = clip.Programs.Single().Streams;
      Assert.That(streams.Select(static s => s.Pid), Is.EqualTo(new ushort[] { 0x1011, 0x1012, 0x1100, 0x1200, 0x1800 }));
      Assert.That((streams[0].Format, streams[0].Rate, streams[0].Aspect), Is.EqualTo((6, 1, 3)));
      Assert.That(streams[2].Language, Is.EqualTo("eng"));
      Assert.That(streams[3].Language, Is.EqualTo("deu"));
      Assert.That((streams[4].CharacterCode, streams[4].Language), Is.EqualTo((1, "jpn")));
      Assert.That(streams[0].Isrc, Is.EqualTo(new byte[12]));
      Assert.That(clip.Cpi!.Streams.Select(static s => (s.Pid, s.EpStreamType)), Is.EqualTo(new[] { ((ushort)0x1011, (byte)1), ((ushort)0x1012, (byte)1) }));
    });
  }

  [Test]
  [Category("Unit")]
  public void EntryPointsOnANonVideoStreamAreRefused()
    => Assert.That(() => ClpiClipInfo.Create(10, 0x100, 0x1001, [ClpiProgramStream.Create(0x1100, 0x81)], [new(0x1100, 0, 0)], 0, 1),
      Throws.ArgumentException);

  [Test]
  [Category("Unit")]
  public void EntryPointsOutOfPacketOrderAreRefused()
    => Assert.That(() => ClpiEpMapStream.Build(0x1011, 1, [(0L, 10u), (3600L, 5u)]), Throws.ArgumentException);

  [Test]
  [Category("Unit")]
  public void GapsAndTailsAreKept() {
    var clip = Synthetic();
    clip.GapBeforeSequenceInfo = [1, 2, 3];
    clip.ClipInfoTrailing = [9];
    clip.Cpi!.Streams[1].GapBefore = [7, 7];
    clip.Cpi.Streams[0].GapBeforeFine = [5];
    clip.Cpi.Trailing = [4, 4, 4];
    clip.ClipMark = [0, 0];
    clip.ExtensionData = [0, 0, 0, 0];

    var bytes = clip.ToBytes();
    var again = ClpiClipInfo.Parse(bytes);
    Assert.Multiple(() => {
      Assert.That(again.ToBytes(), Is.EqualTo(bytes));
      Assert.That(again.GapBeforeSequenceInfo, Is.EqualTo(new byte[] { 1, 2, 3 }));
      Assert.That(again.Cpi!.Streams[1].GapBefore, Is.EqualTo(new byte[] { 7, 7 }));
      Assert.That(again.EntryPoints(), Is.EqualTo(clip.EntryPoints()).AsCollection);
    });
  }

  [Test]
  [Category("Unit")]
  public void AnAbsurdFineEntryCountIsRefusedBeforeAnythingIsAllocated() {
    var bytes = Synthetic().ToBytes();
    var cpi = (int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(16));
    // CPI length, reserved and type, EP map reserved and count, then the first stream: PID, then the
    // 48 bits holding the counts — the fine count is the low 18.
    var counts = cpi + 4 + 2 + 2 + 2;
    bytes[counts + 3] |= 0x03;
    bytes[counts + 4] = 0xFF;
    bytes[counts + 5] = 0xFF;
    Assert.That(() => ClpiClipInfo.Parse(bytes), Throws.InstanceOf<InvalidDataException>());
  }

  [Test]
  [Category("Unit")]
  public void EveryTruncationIsRefused() {
    var bytes = Synthetic().ToBytes();
    for (var length = 0; length < bytes.Length; length += 7)
      Assert.That(() => ClpiClipInfo.Parse(bytes.AsSpan(0, length)), Throws.InstanceOf<InvalidDataException>(), $"truncated to {length}");
  }

  [TestCase("HDMV0400")]
  [TestCase("MPLS0200")]
  [TestCase("HDMW0200")]
  [Category("Unit")]
  public void AForeignSignatureIsRefused(string signature) {
    var bytes = Synthetic().ToBytes();
    System.Text.Encoding.ASCII.GetBytes(signature).CopyTo(bytes, 0);
    Assert.That(() => ClpiClipInfo.Parse(bytes), Throws.InstanceOf<InvalidDataException>());
  }

  [Test]
  [Category("Unit")]
  public void DamagedClipsAreReadOrRefusedCleanly()
    => MalformedInputProbe.Run(Synthetic().ToBytes(), static bytes => {
      var clip = ClpiClipInfo.Parse(bytes);
      _ = clip.ToBytes();
      _ = clip.EntryPoints().Count();
      foreach (var stream in clip.Programs.SelectMany(static p => p.Streams))
        _ = (stream.Language, stream.Isrc, stream.Format);
    });
}
