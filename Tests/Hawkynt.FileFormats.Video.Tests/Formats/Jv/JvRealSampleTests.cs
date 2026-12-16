using System;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Jv;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Jv;

[TestFixture]
public sealed class JvRealSampleTests {

  [Test]
  [Category("ExternalTool")]
  public void EverySampleRetainsStreamsPacketsDecodedPicturesAndAudio() {
    var directory = Environment.GetEnvironmentVariable("JV_SAMPLE_DIR");
    if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
      Assert.Inconclusive("Set JV_SAMPLE_DIR to the directory containing E_INTRO.JV.");
    StreamingOracle.Require("jv");
    var files = Directory.GetFiles(directory!).Where(p => Path.GetExtension(p).Equals(".jv", StringComparison.OrdinalIgnoreCase)).ToArray();
    Assert.That(files, Is.Not.Empty);
    foreach (var path in files) {
      var original = File.ReadAllBytes(path);
      Assert.That(VideoFormatRegistry.Detect(original), Is.EqualTo(VideoFormat.Jv));
      var container = JvContainer.FromBytes(original);
      var streams = JvContainer.Streams(container);
      var packets = JvContainer.ReadPackets(container).ToArray();
      var oracle = StreamingOracle.Packets(path, "-f jv");
      Assert.That(StreamingOracle.Ours(packets), Is.EqualTo(oracle), path);
      var oracleStreams = StreamingOracle.Streams(path, "-f jv");
      Assert.That(oracleStreams.Select(s => s.Codec), Is.EqualTo(new[] { "pcm_u8", "jv" }));
      Assert.That(oracleStreams[1].Width, Is.EqualTo(streams[1].Width));
      Assert.That(oracleStreams[1].Height, Is.EqualTo(streams[1].Height));
      for (var i = 0; i < streams.Count; ++i) {
        var ratio = oracleStreams[i].TimeBase.Split('/');
        Assert.That(long.Parse(ratio[0]) * streams[i].TimeBase.Denominator,
          Is.EqualTo(long.Parse(ratio[1]) * streams[i].TimeBase.Numerator));
      }

      var scratch = Directory.CreateTempSubdirectory("jv-oracle");
      try {
        File.Copy(path, Path.Combine(scratch.FullName, "original.jv"));
        var muxed = VideoIO.Mux<JvWriter>(streams, packets);
        File.WriteAllBytes(Path.Combine(scratch.FullName, "copy.jv"), muxed);
        Assert.That(StreamingOracle.Packets(Path.Combine(scratch.FullName, "copy.jv"), "-f jv"), Is.EqualTo(oracle));
        foreach (var name in new[] { "original", "copy" }) {
          StreamingOracle.FFmpeg(scratch.FullName, $"-f jv -i {name}.jv -map 0:v:0 -fps_mode passthrough -pix_fmt rgb24 -f framemd5 {name}.md5");
          StreamingOracle.FFmpeg(scratch.FullName, $"-f jv -i {name}.jv -map 0:a:0 -c:a pcm_u8 -f u8 {name}.pcm");
        }
        Assert.That(File.ReadAllLines(Path.Combine(scratch.FullName, "copy.md5")),
          Is.EqualTo(File.ReadAllLines(Path.Combine(scratch.FullName, "original.md5"))));
        var pcm = packets.Where(p => p.StreamIndex == 0).SelectMany(p => p.Data.ToArray()).ToArray();
        Assert.That(File.ReadAllBytes(Path.Combine(scratch.FullName, "original.pcm")), Is.EqualTo(pcm));
        Assert.That(File.ReadAllBytes(Path.Combine(scratch.FullName, "copy.pcm")), Is.EqualTo(pcm));
      } finally {
        scratch.Delete(recursive: true);
      }
    }
  }
}
