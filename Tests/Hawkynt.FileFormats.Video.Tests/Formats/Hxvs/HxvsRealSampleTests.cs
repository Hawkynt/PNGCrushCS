using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using FileFormat.Core;
using FileFormat.Hxvs;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Hxvs;

/// <summary>FFmpeg FATE's genuine HXVT camera recording and published packet vectors.</summary>
[TestFixture]
public sealed class HxvsRealSampleTests {

  // Source: FFmpeg tests/ref/fate/hxvs-demux (stream-copy framecrc, first three seconds).
  // Only specification/measurement data is reproduced: PTS, size, Adler-32 and key flags
  // (framecrc marks a packet that is not a keyframe with "F=0x0" and prints nothing for a keyframe).
  // FFmpeg rebases timestamps to the first audio PTS; the container retains the original clock.
  private const long _ORIGIN = 562897336;

  private static readonly (long Pts, int Size, uint Checksum, bool Key)[] _Video = [
    (225, 23267, 0x356a00c4u, true),
    (305, 96910, 0x221584d7u, false),
    (385, 45582, 0x459e018fu, true),
    (465, 29130, 0xfa158ab8u, false),
    (545, 24585, 0x1e849e4bu, false),
    (625, 12727, 0x6df49132u, false),
    (705, 16230, 0x46a44bf5u, true),
    (785, 270, 0x22e4706au, false),
    (865, 1688, 0x16a723d0u, false),
    (945, 4818, 0x03555171u, false),
    (1025, 4640, 0x8a1e0a78u, false),
    (1105, 5487, 0xb388a312u, false),
    (1185, 9139, 0xffedec30u, false),
    (1265, 756, 0x556d70d5u, false),
    (1345, 3243, 0x20224c97u, false),
    (1425, 8431, 0x4b7c45e1u, false),
    (1505, 3313, 0x7555594du, false),
    (1585, 11529, 0x2ad94990u, false),
    (1665, 402, 0x4804b096u, false),
    (1745, 1105, 0x146732d3u, false),
    (1825, 1644, 0x335e273bu, false),
    (1905, 10631, 0x1932ae14u, false),
    (1985, 5253, 0x97ac4e85u, false),
    (2065, 3917, 0x95109a5bu, false),
    (2145, 5097, 0x3905f533u, false),
    (2225, 13858, 0xe92a0e09u, false),
    (2305, 1266, 0xb6ac78ddu, false),
    (2385, 1452, 0xbec3c1c7u, false),
    (2465, 746, 0x00d06534u, false),
    (2545, 882, 0x36d3ad81u, false),
    (2625, 969, 0x4549d4c1u, false),
    (2705, 736, 0x9f84568cu, false),
    (2785, 886, 0xf157a913u, false),
    (2865, 944, 0x3cf2c38du, false),
    (2945, 1313, 0x147a786au, false),
    (3025, 1901, 0xdbf8a5f4u, false),
  ];

  private static readonly (long Pts, int Size, uint Checksum, bool Key)[] _Audio = [
    (0, 160, 0x8a615ea0u, true),
    (20, 160, 0xd37063a0u, true),
    (40, 160, 0xb53b7520u, true),
    (60, 160, 0x7c3b75a0u, true),
    (80, 160, 0x1a7f6d20u, true),
    (100, 160, 0xf48e7120u, true),
    (120, 160, 0x41e16520u, true),
    (140, 160, 0x7dac70a0u, true),
    (160, 160, 0x2f8e6ba0u, true),
    (180, 160, 0xe4d26420u, true),
    (200, 160, 0xd7526220u, true),
    (220, 160, 0x3ce16520u, true),
    (240, 160, 0xabf06a20u, true),
    (260, 160, 0xdd8e6f20u, true),
    (280, 160, 0x76ac70a0u, true),
    (300, 160, 0x559d70a0u, true),
    (320, 160, 0xcff06920u, true),
    (340, 160, 0x2b7f6920u, true),
    (360, 160, 0x8e3b72a0u, true),
    (380, 160, 0x96ac6ca0u, true),
    (400, 160, 0xfa0e7120u, true),
    (420, 160, 0x64bb73a0u, true),
    (440, 160, 0x93ff6aa0u, true),
    (460, 160, 0x22597b20u, true),
    (480, 160, 0xd71d71a0u, true),
    (500, 160, 0x3f3b7220u, true),
    (520, 160, 0x938e7120u, true),
    (540, 160, 0x19ac74a0u, true),
    (560, 160, 0xf78e70a0u, true),
    (580, 160, 0xb8ac74a0u, true),
    (600, 160, 0x86d97c20u, true),
    (620, 160, 0x654a7a20u, true),
    (640, 160, 0xb69d7320u, true),
    (660, 160, 0x722c7220u, true),
    (680, 160, 0x976161a0u, true),
    (700, 160, 0xc3ff65a0u, true),
    (720, 160, 0x099d70a0u, true),
    (740, 160, 0x41bb7320u, true),
    (760, 160, 0x71bb78a0u, true),
    (780, 160, 0xcf1d7020u, true),
    (800, 160, 0x978e6ea0u, true),
    (820, 160, 0x0e7069a0u, true),
    (840, 160, 0xba265a8au, true),
    (860, 160, 0xc3a65e16u, true),
    (880, 160, 0xb84a5c6du, true),
    (900, 160, 0x80ba5f86u, true),
    (920, 160, 0x4a16611cu, true),
    (940, 160, 0x2dc364a0u, true),
    (960, 160, 0xe52d6091u, true),
    (980, 160, 0x801d6da0u, true),
    (1000, 160, 0x239d73a0u, true),
    (1020, 160, 0xa28e7020u, true),
    (1040, 160, 0xbc5268a0u, true),
    (1060, 160, 0xc72c7220u, true),
    (1080, 160, 0xe14a79a0u, true),
    (1100, 160, 0x853b71a0u, true),
    (1120, 160, 0x919d6fa0u, true),
    (1140, 160, 0x59706720u, true),
    (1160, 160, 0x017f6920u, true),
    (1180, 160, 0xb01d72a0u, true),
    (1200, 160, 0xcd0e7320u, true),
    (1220, 160, 0x3dff6da0u, true),
    (1240, 160, 0x6cd06115u, true),
    (1260, 160, 0xcc345f9eu, true),
    (1280, 160, 0x06436220u, true),
    (1300, 160, 0x410e63a0u, true),
    (1320, 160, 0x161d6ea0u, true),
    (1340, 160, 0xb5bb78a0u, true),
    (1360, 160, 0x899d74a0u, true),
    (1380, 160, 0x48bb75a0u, true),
    (1400, 160, 0x0c3b6fa0u, true),
    (1420, 160, 0x4eca7920u, true),
    (1440, 160, 0x188e6b20u, true),
    (1460, 160, 0x108e7020u, true),
    (1480, 160, 0x417f7120u, true),
    (1500, 160, 0x9dca79a0u, true),
    (1520, 160, 0x449d6f20u, true),
    (1540, 160, 0x0c8e6ca0u, true),
    (1560, 160, 0x174a79a0u, true),
    (1580, 160, 0xfed97fa0u, true),
    (1600, 160, 0x291d6f20u, true),
    (1620, 160, 0x481d6e20u, true),
    (1640, 160, 0x67bb7720u, true),
    (1660, 160, 0x77d97920u, true),
    (1680, 160, 0xd00e6e20u, true),
    (1700, 160, 0x928e6920u, true),
    (1720, 160, 0x4b3b71a0u, true),
    (1740, 160, 0xbe9d7320u, true),
    (1760, 160, 0x908e7020u, true),
    (1780, 160, 0xf52c75a0u, true),
    (1800, 160, 0x5d687f20u, true),
    (1820, 160, 0x37597b20u, true),
    (1840, 160, 0x202c7620u, true),
    (1860, 160, 0x594a77a0u, true),
    (1880, 160, 0x58ca7ba0u, true),
    (1900, 160, 0x54bb7820u, true),
    (1920, 160, 0x1a3b76a0u, true),
    (1940, 160, 0x0d3b76a0u, true),
    (1960, 160, 0x94bb7720u, true),
    (1980, 160, 0x48597e20u, true),
    (2000, 160, 0x5e4a7820u, true),
    (2020, 160, 0xf3687ea0u, true),
    (2040, 160, 0x96bb7920u, true),
    (2060, 160, 0x35d97b20u, true),
    (2080, 160, 0x423b7620u, true),
    (2100, 160, 0x9d3b7720u, true),
    (2120, 160, 0x373b77a0u, true),
    (2140, 160, 0xdbca7ba0u, true),
    (2160, 160, 0xf07f6f20u, true),
    (2180, 160, 0x233b6da0u, true),
    (2200, 160, 0xa97f7520u, true),
    (2220, 160, 0x24966020u, true),
    (2240, 160, 0x35ac7320u, true),
    (2260, 160, 0x3eac7420u, true),
    (2280, 160, 0x681d74a0u, true),
    (2300, 160, 0xc8ac73a0u, true),
    (2320, 160, 0x741d6fa0u, true),
    (2340, 160, 0x80ff66a0u, true),
    (2360, 160, 0x92ff6c20u, true),
    (2380, 160, 0x7bbb78a0u, true),
    (2400, 160, 0x7e0e6d20u, true),
    (2420, 160, 0x8cbb72a0u, true),
    (2440, 160, 0x446f669du, true),
    (2460, 160, 0xe0b45ca0u, true),
    (2480, 160, 0x957f6ea0u, true),
    (2500, 160, 0x122c6fa0u, true),
    (2520, 160, 0x1bbb7720u, true),
    (2540, 160, 0x31e164a0u, true),
    (2560, 160, 0x0d3b74a0u, true),
    (2580, 160, 0x0dac75a0u, true),
    (2600, 160, 0xc73b78a0u, true),
    (2620, 160, 0xceca78a0u, true),
    (2640, 160, 0xe1ff6ba0u, true),
    (2660, 160, 0xc1597ba0u, true),
    (2680, 160, 0x62d97c20u, true),
    (2700, 160, 0x554a7320u, true),
    (2720, 160, 0x31616920u, true),
    (2740, 160, 0x3c526820u, true),
    (2760, 160, 0x935268a0u, true),
    (2780, 160, 0xa04a7ba0u, true),
    (2800, 160, 0xf91d7220u, true),
    (2820, 160, 0xe29d7020u, true),
    (2840, 160, 0xb31d75a0u, true),
    (2860, 160, 0x253b7920u, true),
    (2880, 160, 0x678e6ea0u, true),
    (2900, 160, 0xb53b78a0u, true),
    (2920, 160, 0x4f597c20u, true),
    (2940, 160, 0xd3ac7720u, true),
    (2960, 160, 0xd9f06020u, true),
    (2980, 160, 0x649d6ca0u, true),
  ];

  [Test]
  [Category("Oracle")]
  public void RealHxvtMatchesPublishedFatePacketVectors() {
    // The sample is not redistributed: point to the original recording or the FFmpeg FATE copy.
    var path = Environment.GetEnvironmentVariable("HXVS_FATE_SAMPLE");
    if (string.IsNullOrEmpty(path) || !File.Exists(path)) {
      Assert.Inconclusive("Set HXVS_FATE_SAMPLE to hxvs/A231130_171422_171436.bin from FFmpeg FATE or the original .265 recording documented in FORMAT.md.");
      return;
    }

    var data = File.ReadAllBytes(path);
    Assert.That(Convert.ToHexString(MD5.HashData(data)), Is.EqualTo("699C55ABDDE89766A046C9B0F2555024"),
      "The fixture must be the exact FATE recording.");
    Assert.That(VideoFormatRegistry.Detect(data), Is.EqualTo(VideoFormat.Hxvs));
    var container = HxvsContainer.FromBytes(data);
    var streams = HxvsContainer.Streams(container);
    Assert.Multiple(() => {
      Assert.That(streams[0].Codec, Is.EqualTo(CodecTag.FromCharacters("hvc1")));
      Assert.That(streams[0].Width, Is.EqualTo(2560));
      Assert.That(streams[0].Height, Is.EqualTo(1920));
      Assert.That(streams[1].CodecId, Is.EqualTo("pcm_alaw"));
      Assert.That(streams[1].SampleRate, Is.EqualTo(8000));
      Assert.That(HxvsContainer.Metadata(container).Duration, Is.EqualTo(TimeSpan.FromMilliseconds(13920)));
      Assert.That(HxvsContainer.Seek(container, 562897561), Is.EqualTo(16));
      Assert.That(HxvsContainer.Seek(container, 562897721), Is.EqualTo(121713));
      Assert.That(HxvsContainer.Seek(container, 562898041), Is.EqualTo(236729));
      Assert.That(HxvsContainer.Seek(container, 562906681), Is.EqualTo(583988));
      Assert.That(HxvsContainer.ReadRecords(container).Count(), Is.EqualTo(883));
    });
    var video = HxvsContainer.ReadPackets(container, 0).ToArray();
    var audio = HxvsContainer.ReadPackets(container, 1).ToArray();
    Assert.That(video, Has.Length.EqualTo(175));
    Assert.That(audio, Has.Length.EqualTo(696));
    Assert.That(video.Sum(p => p.Data.Length), Is.EqualTo(936022));
    Assert.That(audio.Sum(p => p.Data.Length), Is.EqualTo(111360));
    _Compare(video, _Video);
    _Compare(audio, _Audio);

    // Destroy the second HXVF marker and the next 4 KiB of the coded picture.
    // The following intact HXAF and next random-access picture must still be found.
    data.AsSpan(24067, 4096).Clear();
    var damaged = HxvsContainer.FromBytes(data);
    var recovered = HxvsContainer.ReadPackets(damaged, 0).Take(2).ToArray();
    Assert.That(recovered.Select(p => p.PresentationTimestamp),
      Is.EqualTo(new long?[] { 562897561, 562897721 }));
    Assert.That(recovered[1].Data.Length, Is.EqualTo(45582));
    Assert.That(_Adler32(recovered[1].Data.Span), Is.EqualTo(0x459e018fu));
    Assert.That(HxvsContainer.ReadRecords(damaged).Any(p => p.StreamIndex == 1 && p.PresentationTimestamp == 562897416), Is.True);
  }

  private static void _Compare(CodedPacket[] packets, (long Pts, int Size, uint Checksum, bool Key)[] expected) {
    var actual = packets.Take(expected.Length).Select(p => (
      Pts: p.PresentationTimestamp!.Value - _ORIGIN,
      Size: p.Data.Length,
      Checksum: _Adler32(p.Data.Span),
      Key: p.IsKeyFrame));
    Assert.That(actual, Is.EqualTo(expected));
  }

  // FFmpeg's framecrc muxer uses an Adler-32 accumulator seeded with zero.
  private static uint _Adler32(ReadOnlySpan<byte> data) {
    uint lo = 0, hi = 0;
    foreach (var b in data) {
      lo = (lo + b) % 65521;
      hi = (hi + lo) % 65521;
    }
    return hi << 16 | lo;
  }
}
