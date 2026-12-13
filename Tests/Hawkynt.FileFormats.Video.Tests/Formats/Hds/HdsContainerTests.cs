using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.Core;
using FileFormat.Flv;
using FileFormat.Hds;
using NUnit.Framework;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Hds;

[TestFixture]
public sealed class HdsContainerTests {
  [Test]
  [Category("Unit")]
  public void Fragment_PreservesFlvTagsAndRejectsTruncation() {
    // One video tag, timestamp 0x01000002, payload 0x12 0x42, previous tag size 13.
    var fragment = Convert.FromHexString("000000196D646174090000020000020100000012420000000D");
    var flv = HdsContainer.ReconstructFlv(fragment);
    Assert.That(flv[13..], Is.EqualTo(fragment[8..]));
    var packet = HdsContainer.ReadPackets(HdsContainer.FromBytes(fragment)).Single();
    Assert.Multiple(() => {
      Assert.That(packet.Data.ToArray(), Is.EqualTo(new byte[] { 0x42 }));
      Assert.That(packet.DecodeTimestamp, Is.EqualTo(0x01000002));
      Assert.That(packet.IsKeyFrame, Is.True);
    });
    Assert.Throws<InvalidDataException>(() => HdsContainer.ReconstructFlv(fragment[..^1]));
  }

  [Test]
  [Category("Unit")]
  public void Manifest_RefusesInvalidBootstrapAndNetworkReferences() {
    var malformed = Encoding.UTF8.GetBytes("""
      <manifest xmlns="http://ns.adobe.com/f4m/1.0">
        <bootstrapInfo id="b" profile="named">!!!!</bootstrapInfo>
        <media url="stream" bootstrapInfoId="b"/>
      </manifest>
      """);
    Assert.Throws<InvalidDataException>(() => HdsContainer.Streams(HdsContainer.FromBytes(malformed)));
    var remote = Encoding.UTF8.GetBytes("""
      <manifest xmlns="http://ns.adobe.com/f4m/1.0">
        <bootstrapInfo id="b" profile="named" url="https://example.invalid/stream.abst"/>
        <media url="stream" bootstrapInfoId="b"/>
      </manifest>
      """);
    Assert.Throws<NotSupportedException>(() => HdsContainer.Streams(HdsContainer.FromBytes(remote)));
  }

  [Test]
  [Category("Unit")]
  public void Writer_RecordedManifestRemuxAndRegistryPreservePackets() {
    var original = HdsContainer.FromBytes(Convert.FromHexString("000000196D646174090000020000020100000012420000000D"));
    var packets = HdsContainer.ReadPackets(original).ToArray();
    var directory = Directory.CreateTempSubdirectory("hds");
    try {
      var writer = HdsWriter.Create(HdsContainer.Streams(original), VideoMetadata.Empty);
      foreach (var packet in packets)
        writer.WritePacket(packet);
      var manifest = new FileInfo(Path.Combine(directory.FullName, "clip.f4m"));
      VideoIO.WriteFiles(manifest, writer.FinishFiles(manifest.Name));
      var read = HdsContainer.ReadPackets(HdsContainer.FromFile(manifest)).Single();
      Assert.Multiple(() => {
        Assert.That(read.Data.ToArray(), Is.EqualTo(packets[0].Data.ToArray()));
        Assert.That(read.DecodeTimestamp, Is.EqualTo(packets[0].DecodeTimestamp));
        Assert.That(read.IsKeyFrame, Is.EqualTo(packets[0].IsKeyFrame));
        Assert.That(HdsContainer.ReadPackets(HdsContainer.FromBytes(HdsContainer.ReadSelfContained(manifest))).Count(), Is.EqualTo(1));
      });
    } finally {
      directory.Delete(recursive: true);
    }
  }

  [Test]
  [Category("Oracle")]
  public void Oracle_FfmpegHdsMatchesOriginalFlvAndReconstructedOutputDecodes() {
    FFmpegOracle.RequireAvailable();
    var directory = Directory.CreateTempSubdirectory("hds-oracle");
    try {
      var source = Path.Combine(directory.FullName, "source.flv");
      var output = Path.Combine(directory.FullName, "hds");
      _Run($"-f lavfi -i testsrc2=size=64x48:rate=5 -t 2 -an -c:v flv -b:v 100k -g 5 -f flv \"{source}\"");
      _Run($"-i \"{source}\" -c copy -f hds -min_frag_duration 500000 \"{output}\"");
      var expected = FlvContainer.ReadPackets(FlvContainer.FromFile(new FileInfo(source))).ToArray();
      var container = HdsContainer.FromFile(new FileInfo(Path.Combine(output, "index.f4m")));
      var actual = HdsContainer.ReadPackets(container).ToArray();
      Assert.That(actual.Length, Is.EqualTo(expected.Length));
      for (var i = 0; i < expected.Length; ++i) {
        Assert.That(actual[i].Data.ToArray(), Is.EqualTo(expected[i].Data.ToArray()), $"packet {i}");
        Assert.That(actual[i].DecodeTimestamp, Is.EqualTo(expected[i].DecodeTimestamp), $"DTS {i}");
        Assert.That(actual[i].PresentationTimestamp, Is.EqualTo(expected[i].PresentationTimestamp), $"PTS {i}");
        Assert.That(actual[i].IsKeyFrame, Is.EqualTo(expected[i].IsKeyFrame), $"key frame {i}");
      }

      var writer = HdsWriter.Create(HdsContainer.Streams(container), HdsContainer.Metadata(container));
      foreach (var packet in actual)
        writer.WritePacket(packet);
      var target = Path.Combine(directory.FullName, "reconstructed.flv");
      File.WriteAllBytes(target, HdsContainer.ReconstructFlv(writer.Finish()));
      _Run($"-i \"{target}\" -f null -");
    } finally {
      directory.Delete(recursive: true);
    }
  }

  private static void _Run(string arguments) {
    var start = new ProcessStartInfo(FFmpegOracle.ExecutablePath!) {
      Arguments = "-hide_banner -loglevel error -y " + arguments,
      RedirectStandardError = true,
      UseShellExecute = false,
    };
    using var process = Process.Start(start)!;
    var errors = process.StandardError.ReadToEnd();
    process.WaitForExit();
    Assert.That(process.ExitCode, Is.Zero, errors);
  }
}
