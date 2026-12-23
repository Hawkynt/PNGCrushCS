using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using FileFormat.Core;
using FileFormat.Vgm;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Vgm;

/// <summary>
/// Reads VGM1 files with the vendor's own Java demuxer (the <c>DMXDM2</c> class of the VideoGram
/// player applet <c>jpl_dm2.zip</c>) through a small harness, and compares every packet it hands
/// out with this package's reader.
/// </summary>
/// <remarks>
/// The vendor classes are not committed. Set <c>VGM_JAVA_PLAYER</c> to the folder the applet
/// archive was extracted to; a JDK must be on the path. Otherwise the check is inconclusive.
/// </remarks>
[TestFixture]
[Category("Conformance")]
[Category("ExternalTool")]
public sealed class VgmVendorOracle {

  // The harness only drives the vendor's demuxer; it decodes nothing.
  private const string _HARNESS = """
    import java.io.*;
    import java.security.*;
    public class VgmDump {
      public static void main(String[] a) throws Exception {
        DMXDM2 d = new DMXDM2(null, null, null, null);
        StreamsHeadersDM2 h = new StreamsHeadersDM2();
        java.lang.reflect.Field fs = DMXDM2.class.getDeclaredField("Source");
        java.lang.reflect.Field fi = DMXDM2.class.getDeclaredField("IS");
        fs.setAccessible(true); fi.setAccessible(true);
        InputStream is = new FileInputStream(a[0]); fi.set(d, is); fs.set(d, new BufferedInputStream(is));
        if (d.readStreamsHeaders(h) != 0) { System.out.println("refused"); return; }
        System.out.println("streams " + h.StreamNumber);
        MessageDigest md = MessageDigest.getInstance("SHA-256");
        for (StreamFrameDM2 f; (f = d.readNextFrame()) != null;) {
          StringBuilder sb = new StringBuilder();
          for (byte b : md.digest(f.FrameSource)) sb.append(String.format("%02x", b));
          System.out.println("pkt " + f.StreamID + " " + f.Time + " " + f.Size + " " + sb);
        }
      }
    }
    """;

  [Test]
  public void VendorDemuxerReadsTheWritersVersion1File() => Verify();

  /// <summary>Writes a VGM1 file and has the vendor demuxer read it back.</summary>
  internal static void Verify() {
    var player = Environment.GetEnvironmentVariable("VGM_JAVA_PLAYER");
    if (string.IsNullOrWhiteSpace(player) || !File.Exists(Path.Combine(player, "DMXDM2.class")))
      Assert.Inconclusive("Set VGM_JAVA_PLAYER to the extracted VideoGram Java player (jpl_dm2.zip).");

    var file = _Version1File();
    var work = Directory.CreateTempSubdirectory("vgm-oracle");
    try {
      var path = Path.Combine(work.FullName, "written.vgm");
      File.WriteAllBytes(path, file);
      var expected = _Expected(file);
      Assert.That(_Vendor(player!, work.FullName, path), Is.EqualTo(expected));

      // A remux of a real file, when one is supplied, must also read the same in both.
      var samples = Environment.GetEnvironmentVariable("VGM_SAMPLES");
      var real = samples == null ? null : Path.Combine(samples, "cruise48.vgm");
      if (real == null || !File.Exists(real))
        return;
      var original = File.ReadAllBytes(real);
      var source = VgmContainer.FromBytes(original);
      var remux = VideoIO.Mux<VgmWriter>(VgmContainer.Streams(source), VgmContainer.ReadPackets(source).ToArray(), VgmContainer.Metadata(source));
      Assert.That(remux, Is.EqualTo(original));
      File.WriteAllBytes(path, remux);
      Assert.That(_Vendor(player!, work.FullName, path), Is.EqualTo(_Expected(remux)));
    } finally {
      work.Delete(true);
    }
  }

  private static byte[] _Version1File() {
    // VGM1 records as the reader keeps them: name length, name, ID, codec, priority, header size.
    static byte[] Record(string name, byte id, uint codec, uint priority) {
      var record = new byte[14 + name.Length];
      record[0] = (byte)name.Length;
      System.Text.Encoding.ASCII.GetBytes(name, record.AsSpan(1));
      record[1 + name.Length] = id;
      System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(record.AsSpan(2 + name.Length), codec);
      System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(record.AsSpan(6 + name.Length), priority);
      return record;
    }

    var audio = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Audio, Codec = new CodecTag(5), TimeBase = new(1, 1000),
      CodecPrivateData = new byte[] { 0, 3, 1, 0, 0x40, 0x1F, 0, 0 },
      ContainerPrivateData = Record("Muzip2", 0, 5, 0),
    };
    var video = new MediaStreamInfo {
      Index = 1, Kind = MediaStreamKind.Video, Codec = new CodecTag(0x010002), TimeBase = new(1, 1000),
      CodecPrivateData = new byte[] { 0xB0, 0, 0x90, 0, 0xDE, 2, 3 },
      ContainerPrivateData = Record("Domen", 1, 0x010002, 1),
    };
    var random = new Random(1496);
    var packets = new List<CodedPacket>();
    for (var i = 0; i < 12; ++i) {
      var payload = new byte[i % 3 == 0 ? 544 : 1 + random.Next(900)];
      random.NextBytes(payload);
      packets.Add(new(i % 3 == 0 ? 0 : 1, payload, PresentationTimestamp: i * 40L));
    }
    return VideoIO.Mux<VgmWriter>([audio, video], packets, new VideoMetadata { Duration = TimeSpan.FromMilliseconds(480) });
  }

  private static string[] _Expected(byte[] file) {
    var container = VgmContainer.FromBytes(file);
    return [
      $"streams {VgmContainer.Streams(container).Count}",
      .. VgmContainer.ReadPackets(container).Select(p =>
        $"pkt {p.ContainerPrivateData.Span[0]} {p.PresentationTimestamp} {p.Data.Length} {Convert.ToHexString(SHA256.HashData(p.Data.Span)).ToLowerInvariant()}"),
    ];
  }

  private static string[] _Vendor(string player, string work, string file) {
    var source = Path.Combine(work, "VgmDump.java");
    File.WriteAllText(source, _HARNESS);
    _Run("javac", ["-cp", player, "-d", work, source]);
    var classPath = work + Path.PathSeparator + player;
    return _Run("java", ["-cp", classPath, "VgmDump", file]).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
  }

  private static string _Run(string tool, string[] arguments) {
    var start = new ProcessStartInfo(tool) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
    foreach (var argument in arguments)
      start.ArgumentList.Add(argument);
    Process process;
    try {
      process = Process.Start(start)!;
    } catch (System.ComponentModel.Win32Exception) {
      Assert.Inconclusive($"{tool} is not on the path.");
      throw;
    }

    using (process) {
      var output = process.StandardOutput.ReadToEndAsync();
      var error = process.StandardError.ReadToEndAsync();
      if (!process.WaitForExit(120_000)) {
        process.Kill(true);
        Assert.Fail($"{tool} did not finish.");
      }
      Assert.That(process.ExitCode, Is.Zero, error.Result);
      return output.Result;
    }
  }
}
