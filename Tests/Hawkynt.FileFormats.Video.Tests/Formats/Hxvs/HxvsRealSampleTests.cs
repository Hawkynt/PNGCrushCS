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
  // Only specification/measurement data is reproduced: PTS, size, Adler-32 and key flags.
  // FFmpeg rebases timestamps to the first audio PTS; the container retains the original clock.
  private const long _ORIGIN = 562897336;

  private static readonly (long Pts, int Size, uint Checksum, bool Key)[] _Video = [
    (225, 23267, 0x356a00c4u, false),
    (305, 96910, 0x221584d7u, true),
    (385, 45582, 0x459e018fu, false),
    (465, 29130, 0xfa158ab8u, true),
    (545, 24585, 0x1e849e4bu, true),
    (625, 12727, 0x6df49132u, true),
    (705, 16230, 0x46a44bf5u, false),
    (785, 270, 0x22e4706au, true),
    (865, 1688, 0x16a723d0u, true),
    (945, 4818, 0x03555171u, true),
    (1025, 4640, 0x8a1e0a78u, true),
    (1105, 5487, 0xb388a312u, true),
    (1185, 9139, 0xffedec30u, true),
    (1265, 756, 0x556d70d5u, true),
    (1345, 3243, 0x20224c97u, true),
    (1425, 8431, 0x4b7c45e1u, true),
    (1505, 3313, 0x7555594du, true),
    (1585, 11529, 0x2ad94990u, true),
    (1665, 402, 0x4804b096u, true),
    (1745, 1105, 0x146732d3u, true),
    (1825, 1644, 0x335e273bu, true),
    (1905, 10631, 0x1932ae14u, true),
    (1985, 5253, 0x97ac4e85u, true),
    (2065, 3917, 0x95109a5bu, true),
    (2145, 5097, 0x3905f533u, true),
    (2225, 13858, 0xe92a0e09u, true),
    (2305, 1266, 0xb6ac78ddu, true),
    (2385, 1452, 0xbec3c1c7u, true),
    (2465, 746, 0x00d06534u, true),
    (2545, 882, 0x36d3ad81u, true),
    (2625, 969, 0x4549d4c1u, true),
    (2705, 736, 0x9f84568cu, true),
    (2785, 886, 0xf157a913u, true),
    (2865, 944, 0x3cf2c38du, true),
    (2945, 1313, 0x147a786au, true),
    (3025, 1901, 0xdbf8a5f4u, true),
  ];

  private static readonly (long Pts, int Size, uint Checksum, bool Key)[] _Audio = [
    (0, 160, 0x8a615ea0u, false),
    (20, 160, 0xd37063a0u, false),
    (40, 160, 0xb53b7520u, false),
    (60, 160, 0x7c3b75a0u, false),
    (80, 160, 0x1a7f6d20u, false),
    (100, 160, 0xf48e7120u, false),
    (120, 160, 0x41e16520u, false),
    (140, 160, 0x7dac70a0u, false),
    (160, 160, 0x2f8e6ba0u, false),
    (180, 160, 0xe4d26420u, false),
    (200, 160, 0xd7526220u, false),
    (220, 160, 0x3ce16520u, false),
    (240, 160, 0xabf06a20u, false),
    (260, 160, 0xdd8e6f20u, false),
    (280, 160, 0x76ac70a0u, false),
    (300, 160, 0x559d70a0u, false),
    (320, 160, 0xcff06920u, false),
    (340, 160, 0x2b7f6920u, false),
    (360, 160, 0x8e3b72a0u, false),
    (380, 160, 0x96ac6ca0u, false),
    (400, 160, 0xfa0e7120u, false),
    (420, 160, 0x64bb73a0u, false),
    (440, 160, 0x93ff6aa0u, false),
    (460, 160, 0x22597b20u, false),
    (480, 160, 0xd71d71a0u, false),
    (500, 160, 0x3f3b7220u, false),
    (520, 160, 0x938e7120u, false),
    (540, 160, 0x19ac74a0u, false),
    (560, 160, 0xf78e70a0u, false),
    (580, 160, 0xb8ac74a0u, false),
    (600, 160, 0x86d97c20u, false),
    (620, 160, 0x654a7a20u, false),
    (640, 160, 0xb69d7320u, false),
    (660, 160, 0x722c7220u, false),
    (680, 160, 0x976161a0u, false),
    (700, 160, 0xc3ff65a0u, false),
    (720, 160, 0x099d70a0u, false),
    (740, 160, 0x41bb7320u, false),
    (760, 160, 0x71bb78a0u, false),
    (780, 160, 0xcf1d7020u, false),
    (800, 160, 0x978e6ea0u, false),
    (820, 160, 0x0e7069a0u, false),
    (840, 160, 0xba265a8au, false),
    (860, 160, 0xc3a65e16u, false),
    (880, 160, 0xb84a5c6du, false),
    (900, 160, 0x80ba5f86u, false),
    (920, 160, 0x4a16611cu, false),
    (940, 160, 0x2dc364a0u, false),
    (960, 160, 0xe52d6091u, false),
    (980, 160, 0x801d6da0u, false),
    (1000, 160, 0x239d73a0u, false),
    (1020, 160, 0xa28e7020u, false),
    (1040, 160, 0xbc5268a0u, false),
    (1060, 160, 0xc72c7220u, false),
    (1080, 160, 0xe14a79a0u, false),
    (1100, 160, 0x853b71a0u, false),
    (1120, 160, 0x919d6fa0u, false),
    (1140, 160, 0x59706720u, false),
    (1160, 160, 0x017f6920u, false),
    (1180, 160, 0xb01d72a0u, false),
    (1200, 160, 0xcd0e7320u, false),
    (1220, 160, 0x3dff6da0u, false),
    (1240, 160, 0x6cd06115u, false),
    (1260, 160, 0xcc345f9eu, false),
    (1280, 160, 0x06436220u, false),
    (1300, 160, 0x410e63a0u, false),
    (1320, 160, 0x161d6ea0u, false),
    (1340, 160, 0xb5bb78a0u, false),
    (1360, 160, 0x899d74a0u, false),
    (1380, 160, 0x48bb75a0u, false),
    (1400, 160, 0x0c3b6fa0u, false),
    (1420, 160, 0x4eca7920u, false),
    (1440, 160, 0x188e6b20u, false),
    (1460, 160, 0x108e7020u, false),
    (1480, 160, 0x417f7120u, false),
    (1500, 160, 0x9dca79a0u, false),
    (1520, 160, 0x449d6f20u, false),
    (1540, 160, 0x0c8e6ca0u, false),
    (1560, 160, 0x174a79a0u, false),
    (1580, 160, 0xfed97fa0u, false),
    (1600, 160, 0x291d6f20u, false),
    (1620, 160, 0x481d6e20u, false),
    (1640, 160, 0x67bb7720u, false),
    (1660, 160, 0x77d97920u, false),
    (1680, 160, 0xd00e6e20u, false),
    (1700, 160, 0x928e6920u, false),
    (1720, 160, 0x4b3b71a0u, false),
    (1740, 160, 0xbe9d7320u, false),
    (1760, 160, 0x908e7020u, false),
    (1780, 160, 0xf52c75a0u, false),
    (1800, 160, 0x5d687f20u, false),
    (1820, 160, 0x37597b20u, false),
    (1840, 160, 0x202c7620u, false),
    (1860, 160, 0x594a77a0u, false),
    (1880, 160, 0x58ca7ba0u, false),
    (1900, 160, 0x54bb7820u, false),
    (1920, 160, 0x1a3b76a0u, false),
    (1940, 160, 0x0d3b76a0u, false),
    (1960, 160, 0x94bb7720u, false),
    (1980, 160, 0x48597e20u, false),
    (2000, 160, 0x5e4a7820u, false),
    (2020, 160, 0xf3687ea0u, false),
    (2040, 160, 0x96bb7920u, false),
    (2060, 160, 0x35d97b20u, false),
    (2080, 160, 0x423b7620u, false),
    (2100, 160, 0x9d3b7720u, false),
    (2120, 160, 0x373b77a0u, false),
    (2140, 160, 0xdbca7ba0u, false),
    (2160, 160, 0xf07f6f20u, false),
    (2180, 160, 0x233b6da0u, false),
    (2200, 160, 0xa97f7520u, false),
    (2220, 160, 0x24966020u, false),
    (2240, 160, 0x35ac7320u, false),
    (2260, 160, 0x3eac7420u, false),
    (2280, 160, 0x681d74a0u, false),
    (2300, 160, 0xc8ac73a0u, false),
    (2320, 160, 0x741d6fa0u, false),
    (2340, 160, 0x80ff66a0u, false),
    (2360, 160, 0x92ff6c20u, false),
    (2380, 160, 0x7bbb78a0u, false),
    (2400, 160, 0x7e0e6d20u, false),
    (2420, 160, 0x8cbb72a0u, false),
    (2440, 160, 0x446f669du, false),
    (2460, 160, 0xe0b45ca0u, false),
    (2480, 160, 0x957f6ea0u, false),
    (2500, 160, 0x122c6fa0u, false),
    (2520, 160, 0x1bbb7720u, false),
    (2540, 160, 0x31e164a0u, false),
    (2560, 160, 0x0d3b74a0u, false),
    (2580, 160, 0x0dac75a0u, false),
    (2600, 160, 0xc73b78a0u, false),
    (2620, 160, 0xceca78a0u, false),
    (2640, 160, 0xe1ff6ba0u, false),
    (2660, 160, 0xc1597ba0u, false),
    (2680, 160, 0x62d97c20u, false),
    (2700, 160, 0x554a7320u, false),
    (2720, 160, 0x31616920u, false),
    (2740, 160, 0x3c526820u, false),
    (2760, 160, 0x935268a0u, false),
    (2780, 160, 0xa04a7ba0u, false),
    (2800, 160, 0xf91d7220u, false),
    (2820, 160, 0xe29d7020u, false),
    (2840, 160, 0xb31d75a0u, false),
    (2860, 160, 0x253b7920u, false),
    (2880, 160, 0x678e6ea0u, false),
    (2900, 160, 0xb53b78a0u, false),
    (2920, 160, 0x4f597c20u, false),
    (2940, 160, 0xd3ac7720u, false),
    (2960, 160, 0xd9f06020u, false),
    (2980, 160, 0x649d6ca0u, false),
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
