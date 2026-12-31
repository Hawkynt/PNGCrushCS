using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml.Linq;
using FileFormat.Core;
using FileFormat.Imf;
using Hawkynt.FileFormats.Video.Tests.Formats;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Imf;

[TestFixture]
public sealed class ImfContainerTests {

  private static readonly XNamespace _Cpl = "http://www.smpte-ra.org/schemas/2067-3/2016";

  /// <summary>An MPEG-2 clip, one picture per edit unit.</summary>
  private static (MediaStreamInfo Stream, List<CodedPacket> Packets) _Clip(int frames) {
    var (stream, packets) = StreamingOracle.Clip("MPG2", frames);
    return (stream, packets);
  }

  /// <summary>The package <see cref="ImfWriter.FinishFiles"/> makes, stored in a new folder.</summary>
  private static (DirectoryInfo Folder, string Cpl) _Package(int frames) {
    var (stream, packets) = _Clip(frames);
    var writer = ImfWriter.Create([stream], new() { Title = "package" });
    foreach (var packet in packets)
      writer.WritePacket(packet);

    var folder = Directory.CreateTempSubdirectory("imf-");
    var files = writer.FinishFiles(Path.Combine(folder.FullName, "CPL_test.xml"));
    foreach (var file in files)
      File.WriteAllBytes(file.Name, file.Data);

    return (folder, files[0].Name);
  }

  /// <summary>Replaces the CPL's one resource by the given resources on the same track file.</summary>
  private static void _Retime(string cplPath, params (int Entry, int Duration, int Repeat)[] resources) {
    var cpl = XDocument.Load(cplPath);
    var list = cpl.Descendants(_Cpl + "ResourceList").Single();
    var template = list.Elements().Single();
    list.RemoveAll();
    var n = 0;
    foreach (var (entry, duration, repeat) in resources) {
      var resource = new XElement(template);
      resource.Element(_Cpl + "Id")!.Value = $"urn:uuid:00000000-0000-4000-8000-{++n:D12}";
      resource.Element(_Cpl + "EntryPoint")!.Value = entry.ToString();
      resource.Element(_Cpl + "SourceDuration")!.Value = duration.ToString();
      if (repeat != 1)
        resource.Element(_Cpl + "SourceDuration")!.AddAfterSelf(new XElement(_Cpl + "RepeatCount", repeat));
      list.Add(resource);
    }

    cpl.Save(cplPath);
  }

  [Test]
  [Category("Unit")]
  public void WrittenPackagePlaysEveryPictureAndOpensFromItsBytesAlone() {
    var (stream, packets) = _Clip(12);
    var (folder, cpl) = _Package(12);
    try {
      var fromFile = ImfContainer.FromFile(new(cpl));
      var read = ImfContainer.ReadPackets(fromFile).ToArray();
      var selfContained = ImfContainer.ReadSelfContained(new(cpl));
      var writer = ImfWriter.Create([stream], VideoMetadata.Empty);
      foreach (var packet in packets)
        writer.WritePacket(packet);
      var inline = ImfContainer.FromBytes(writer.Finish());
      Assert.Multiple(() => {
        Assert.That(VideoFormatRegistry.Detect(File.ReadAllBytes(cpl)), Is.EqualTo(VideoFormat.Imf));
        Assert.That(Directory.GetFiles(folder.FullName).Select(Path.GetFileName), Has.Member("ASSETMAP.xml"));
        Assert.That(fromFile.ContentTitle, Is.EqualTo("package"));
        Assert.That(fromFile.EditRate, Is.EqualTo(new Rational(25, 1)));
        Assert.That(ImfContainer.Streams(fromFile).Single().Width, Is.EqualTo(64));
        Assert.That(read.Select(static p => p.Data.ToArray()), Is.EqualTo(packets.Select(static p => p.Data.ToArray())));
        Assert.That(read.Select(static p => p.DecodeTimestamp), Is.Ordered);
        Assert.That(ImfContainer.ReadPackets(ImfContainer.FromBytes(selfContained)).Count(), Is.EqualTo(12));
        Assert.That(ImfContainer.ReadPackets(inline).Select(static p => p.Data.Length), Is.EqualTo(read.Select(static p => p.Data.Length)));
      });
    } finally {
      folder.Delete(true);
    }
  }

  [Test]
  [Category("Unit")]
  public void EntryPointsDurationsAndRepeatsArePlayedInTimelineOrder() {
    var (_, packets) = _Clip(8);
    var (folder, cpl) = _Package(8);
    try {
      _Retime(cpl, (2, 3, 1), (0, 1, 3), (6, 2, 1));
      var read = ImfContainer.ReadPackets(ImfContainer.FromFile(new(cpl))).ToArray();
      int[] frames = [2, 3, 4, 0, 0, 0, 6, 7];
      Assert.Multiple(() => {
        Assert.That(read.Select(static p => p.Data.ToArray()), Is.EqualTo(frames.Select(f => packets[f].Data.ToArray())));
        Assert.That(read.Select(static p => p.DecodeTimestamp), Is.Ordered.And.Unique, "each resource shifted to its place on the timeline");
        Assert.That(ImfContainer.Metadata(ImfContainer.FromFile(new(cpl))).Duration, Is.EqualTo(TimeSpan.FromSeconds(8 / 25.0)));
      });
    } finally {
      folder.Delete(true);
    }
  }

  [Test]
  [Category("Unit")]
  public void ASupplementalPackageFindsTheTrackFilesOfTheOneItAddsTo() {
    // Given a package, and beside it another whose playlist plays the first one's track file and whose asset map lists none.
    var root = Directory.CreateTempSubdirectory("imf-vf-");
    var (original, cpl) = _Package(4);
    try {
      var map = File.ReadAllText(Path.Combine(original.FullName, "ASSETMAP.xml"));
      var empty = XDocument.Parse(map);
      empty.Descendants().Where(static e => e.Name.LocalName == "Asset").Remove();
      var supplement = root.CreateSubdirectory("VF");
      var version = Path.Combine(supplement.FullName, "CPL_vf.xml");
      File.Copy(cpl, version);
      empty.Save(Path.Combine(supplement.FullName, "ASSETMAP.xml"));

      // Then nothing is found alone, but with the other asset map given, and with the other package next to it.
      var alone = Assert.Throws<InvalidDataException>(() => ImfContainer.FromFile(new(version)));
      Assert.That(alone!.Message, Does.Contain(XDocument.Load(cpl).Descendants(_Cpl + "TrackFileId").Single().Value[9..]).IgnoreCase, "the missing file is named");
      Assert.That(ImfContainer.ReadPackets(ImfContainer.FromFile(new(version), [new(Path.Combine(original.FullName, "ASSETMAP.xml"))])).Count(), Is.EqualTo(4));

      File.WriteAllText(Path.Combine(root.CreateSubdirectory("A").FullName, "ASSETMAP.xml"), "not a map");
      var beside = root.CreateSubdirectory("OV");
      foreach (var file in original.GetFiles())
        file.CopyTo(Path.Combine(beside.FullName, file.Name));
      Assert.That(ImfContainer.ReadPackets(ImfContainer.FromFile(new(version))).Count(), Is.EqualTo(4));
    } finally {
      original.Delete(true);
      root.Delete(true);
    }
  }

  [Test]
  [Category("Unit")]
  public void BrokenOrHostileCompositionsAreRefused() {
    var (folder, cpl) = _Package(4);
    try {
      var text = File.ReadAllText(cpl);
      var unlocated = Encoding.UTF8.GetBytes(text);
      var malformed = Encoding.UTF8.GetBytes(text[..(text.Length / 2)]);
      _Retime(cpl, (0, 1, int.MaxValue));
      Assert.Multiple(() => {
        Assert.Throws<InvalidDataException>(() => ImfContainer.FromBytes(unlocated), "no asset map travels with bare bytes");
        Assert.Throws<InvalidDataException>(() => ImfContainer.FromBytes(malformed));
        Assert.Throws<InvalidDataException>(() => ImfContainer.FromFile(new(cpl)), "a repeat count past the resource bound");
        Assert.That(() => ImfContainer.FromBytes("<?xml version=\"1.0\"?><MPD xmlns=\"urn:mpeg:dash:schema:mpd:2011\"/>"u8.ToArray()), Throws.InstanceOf<NotSupportedException>());
        Assert.That(VideoFormatRegistry.Detect("<?xml version=\"1.0\"?><AssetMap xmlns=\"http://www.smpte-ra.org/schemas/429-9/2007/AM\"/>"u8.ToArray()), Is.Not.EqualTo(VideoFormat.Imf));
      });
    } finally {
      folder.Delete(true);
    }
  }

  [Test]
  [Category("ExternalTool")]
  [Category("Conformance")]
  public void FFmpegPlaysTheWrittenPackageToTheSamePackets() {
    StreamingOracle.Require("imf", "mxf");
    var (folder, cpl) = _Package(10);
    try {
      // Entry points stay at 0: FFmpeg cannot seek into the MXF writer's long-GOP track file ("Could not seek").
      _Retime(cpl, (0, 4, 1), (0, 1, 2), (0, 3, 1));
      var ours = ImfContainer.ReadPackets(ImfContainer.FromFile(new(cpl))).Select(static p => (p.StreamIndex, p.PresentationTimestamp, p.DecodeTimestamp, p.Data.Length)).ToArray();
      var theirs = StreamingOracle.Packets(cpl, "-f imf").Select(static p => (p.Stream, p.Pts, p.Dts, p.Size)).ToArray();
      Assert.That(ours, Is.EqualTo(theirs));
      var (decoded, output) = FFmpegOracle.TryDecodeFirstFrame(cpl, 64, 48, "imf");
      Assert.That(decoded, Is.True, output);
    } finally {
      folder.Delete(true);
    }
  }

  /// <summary>
  /// Real IMF packages (e.g. FFmpeg's FATE <c>imf/countdown</c> and <c>imf/countdown-audio</c>; not committed),
  /// one per sub-folder of <c>IMF_SAMPLES</c>: every CPL plays like FFmpeg's IMF demuxer plays it.
  /// </summary>
  [Test]
  [Category("ExternalTool")]
  [Category("Conformance")]
  public void RealPackagesPlayLikeFFmpeg() {
    var root = Environment.GetEnvironmentVariable("IMF_SAMPLES");
    if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
      Assert.Inconclusive("Set IMF_SAMPLES to a folder of IMF package folders.");

    StreamingOracle.Require("imf", "mxf");
    var cpls = Directory.GetFiles(root!, "CPL_*.xml", SearchOption.AllDirectories);
    Assert.That(cpls, Is.Not.Empty);
    foreach (var cpl in cpls) {
      var container = ImfContainer.FromFile(new(cpl));
      var ours = ImfContainer.ReadPackets(container).Select(static p => (p.StreamIndex, p.PresentationTimestamp, p.DecodeTimestamp, p.Data.Length)).ToArray();
      var theirs = StreamingOracle.Packets(cpl, "-f imf").Select(static p => (p.Stream, p.Pts, p.Dts, p.Size)).ToArray();
      Assert.That(ours, Is.EqualTo(theirs), cpl);
    }
  }
}
