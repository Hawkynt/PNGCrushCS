using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using FileFormat.Core;
using FileFormat.MpegTs;
using FileFormat.Mpls;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Mpls;

/// <summary>
/// A disc tree from <see cref="BluRayDisc.WriteTree"/> opened by libbluray: its <c>bd_info</c> and
/// <c>bd_list_titles</c> tools must find the HDMV title and list the playlist with the clip and
/// duration written, and FFmpeg's <c>bluray:</c> protocol, which reads the playlist's clips through
/// libbluray, must hand out the packets <see cref="MplsContainer.ReadPackets"/> hands out.
/// </summary>
[TestFixture]
[Category("ExternalTool")]
public sealed class MplsOracleTests {

  private DirectoryInfo _directory = null!;

  [SetUp]
  public void SetUp() => this._directory = Directory.CreateTempSubdirectory("mpls-oracle");

  [TearDown]
  public void TearDown() {
    try {
      this._directory.Delete(recursive: true);
    } catch (IOException) {
      // A leftover temporary folder is not a test failure.
    }
  }

  private static string? _Tool(string name) {
    foreach (var folder in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator)) {
      var candidate = Path.Combine(folder, OperatingSystem.IsWindows() ? name + ".exe" : name);
      if (File.Exists(candidate))
        return candidate;
    }

    return null;
  }

  [Test]
  public void LibblurayListsThePlaylistWithItsClipAndDuration() {
    var listTitles = _Tool("bd_list_titles");
    var bdInfo = _Tool("bd_info");
    if (listTitles == null || bdInfo == null) {
      Assert.Inconclusive("libbluray's bd_info and bd_list_titles are not on the PATH.");
      return;
    }

    var (stream, _, ts) = MplsContainerTests.Clip(50);
    BluRayDisc.WriteTree(this._directory, ts, [stream]);
    var item = MplsPlaylist.Parse(File.ReadAllBytes(Path.Combine(this._directory.FullName, "BDMV", "PLAYLIST", "00000.mpls"))).PlayItems.Single();

    var (infoExit, info, infoError) = StreamingOracle.Run(bdInfo, $"\"{this._directory.FullName}\"", null);
    var (exit, output, error) = StreamingOracle.Run(listTitles, $"-a \"{this._directory.FullName}\"", null);
    Assert.Multiple(() => {
      Assert.That(infoExit, Is.Zero, infoError + info);
      Assert.That(exit, Is.Zero, error + output);
    });

    // bd_list_titles prints every title as "index: n duration: hh:mm:ss chapters: n angles: n clips: n
    // (playlist: 00000.mpls) V:n A:n ..."; the duration is truncated to whole seconds.
    var title = Regex.Match(output, @"duration:\s*(\d\d):(\d\d):(\d\d)\s+chapters:\s*(\d+)\s+angles:\s*(\d+)\s+clips:\s*(\d+)\s+\(playlist:\s*00000\.mpls\)\s+V:(\d+)");
    Assert.That(title.Success, Is.True, output);
    int Group(int i) => int.Parse(title.Groups[i].Value, CultureInfo.InvariantCulture);
    Assert.Multiple(() => {
      Assert.That(Group(1) * 3600 + Group(2) * 60 + Group(3), Is.EqualTo((int)(item.Length / 45000)), output);
      Assert.That((Group(4), Group(5), Group(6), Group(7)), Is.EqualTo((1, 1, 1, 1)), output);
      Assert.That(info, Does.Contain("BluRay detected     : yes"), info);
      Assert.That(info, Does.Contain("First Play supported: yes"), info);
      Assert.That(info, Does.Contain("HDMV titles         : 1"), info);
    });
  }

  [Test]
  public void FFprobeThroughLibblurayReadsThePacketsThePlaylistReads() {
    StreamingOracle.Require("mpegts");
    var (protocols, listing, _) = StreamingOracle.Run(FFmpegOracle.ExecutablePath!, "-hide_banner -protocols", null);
    if (protocols != 0 || !listing.Split('\n').Any(static l => l.Trim() == "bluray"))
      Assert.Inconclusive("this ffmpeg was built without the bluray protocol.");

    // FFmpeg asks libbluray only for titles of at least three minutes, so the clip's fifty pictures are
    // repeated, one copy after another, to 200 seconds.
    var (stream, packets) = StreamingOracle.Clip("MPG2", 50);
    var span = packets.Max(static p => p.PresentationTimestamp!.Value) + 1;
    var repeated = Enumerable.Range(0, 100).SelectMany(r => packets.Select(p => p with {
      PresentationTimestamp = p.PresentationTimestamp + r * span, DecodeTimestamp = p.DecodeTimestamp + r * span,
    })).ToList();
    var ts = VideoIO.Mux<TransportStreamWriter>([stream], repeated);
    BluRayDisc.WriteTree(this._directory, ts, [stream]);
    var playlist = new FileInfo(Path.Combine(this._directory.FullName, "BDMV", "PLAYLIST", "00000.mpls"));
    var container = MplsContainer.FromFile(playlist);
    var shift = 2L * container.Playlist.PlayItems[0].InTime;

    var (exit, output, error) = StreamingOracle.Run(StreamingOracle.ProbePath!,
      $"-v error -playlist 0 -show_entries packet=stream_index,pts,dts,size,flags -of csv=p=0 \"bluray:{this._directory.FullName}\"",
      this._directory.FullName);
    Assert.That(exit, Is.Zero, error);

    var theirs = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(static line => {
      var f = line.Split(',');
      return new ProbedPacket(int.Parse(f[0], CultureInfo.InvariantCulture), _Long(f[1]), _Long(f[2]), int.Parse(f[3], CultureInfo.InvariantCulture), f[4].StartsWith('K'));
    }).ToList();
    var ours = StreamingOracle.Ours(MplsContainer.ReadPackets(container).Select(p => p with {
      PresentationTimestamp = p.PresentationTimestamp + shift, DecodeTimestamp = p.DecodeTimestamp + shift,
    }));

    Assert.That(theirs, Is.Not.Empty);
    Assert.That(ours, Is.EqualTo(theirs).AsCollection);
  }

  private static long? _Long(string text) => long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : null;
}
