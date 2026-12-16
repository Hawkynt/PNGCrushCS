using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;
using Hawkynt.FileFormats.Video.Tests;

namespace FileFormat.Codecs.Tests;

[TestFixture]
public sealed class Hnm4VideoOracleTests {

  [TestCase(320, 200, false)]
  [TestCase(640, 480, true)]
  [Category("ExternalTool")]
  [Category("FFmpegOracle")]
  public void NativeChunksDecodeToTheSameRgbPictures(int width, int height, bool variantA) {
    FFmpegOracle.RequireAvailable();
    var decoder = Hnm4VideoDecoder.Create(new() {
      Index = 0, Kind = MediaStreamKind.Video, CodecId = "hnm4video",
      Width = width, Height = height, BitsPerPixel = 8,
      CodecPrivateData = new byte[] { variantA ? (byte)0x4a : (byte)0x40 },
    });

    var palette = new byte[2 + 256 * 3 + 2];
    for (var i = 0; i < 256; ++i) {
      palette[2 + 3 * i] = (byte)(variantA ? i : i & 63);
      palette[3 + 3 * i] = (byte)(i & 31);
      palette[4 + 3 * i] = (byte)(i & 15);
    }
    palette[^2] = palette[^1] = 255;

    var size = width * height;
    var intra = new byte[4 + size + size / 8];
    BinaryPrimitives.WriteUInt16LittleEndian(intra, (ushort)width);
    intra[2] = (byte)height;
    intra[3] = 0xfe;
    for (var i = 0; i < size; i += 32) {
      var at = 4 + i + i / 8;
      intra.AsSpan(at, 4).Fill(255);
      for (var j = 0; j < 32; ++j)
        intra[at + 4 + j] = (byte)((i + j) % 251);
    }

    var pl = _Chunk("PL", palette, variantA ? (byte)0x80 : (byte)0);
    var iz = _Chunk("IZ", intra);
    var iu = _Chunk("IU", variantA
      ? [0x40, 4, 9, 0x41, 0, 0, 0xc0]
      : [0x60, 3, 9, 0x21, 0, 0x80, 0x80]);
    var next = _Chunk("IU", variantA ? [0xc0] : [0x80]);

    using var expected = new MemoryStream();
    foreach (var chunk in new[] { pl, iz, iu, next }) {
      if (!decoder.TryDecode(new(0, chunk), out var frame))
        continue;
      foreach (var index in frame.PixelData)
        expected.Write(frame.Palette!, index * 3, 3);
    }

    var first = _Superchunk(pl, iz);
    var second = _Superchunk(iu);
    var third = _Superchunk(next);
    var header = new byte[64];
    "HNM4"u8.CopyTo(header);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(8), (ushort)width);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(10), (ushort)height);
    BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(12), header.Length + first.Length + second.Length + third.Length);
    BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(16), 3);
    BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(28), size);
    "-Copyright CRYO-"u8.CopyTo(header.AsSpan(48));

    var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".hnm");
    try {
      using (var file = File.Create(path)) {
        file.Write(header, 0, header.Length);
        file.Write(first, 0, first.Length);
        file.Write(second, 0, second.Length);
        file.Write(third, 0, third.Length);
      }
      var result = FFmpegOracle.TryDecodePictures(path, width, height, 3, "hnm");
      Assert.That(result.Decoded, Is.True, result.Output);
      Assert.That(result.Pictures, Is.EqualTo(expected.ToArray()), "RGB24, zero tolerance");
    } finally {
      File.Delete(path);
    }
  }

  private static byte[] _Chunk(string id, byte[] payload, byte flags = 0) {
    var bytes = new byte[8 + payload.Length];
    BinaryPrimitives.WriteInt32LittleEndian(bytes, bytes.Length);
    bytes[4] = (byte)id[0];
    bytes[5] = (byte)id[1];
    bytes[7] = flags;
    payload.CopyTo(bytes, 8);
    return bytes;
  }

  private static byte[] _Superchunk(params byte[][] chunks) {
    var length = 4;
    foreach (var chunk in chunks)
      length += chunk.Length;
    var bytes = new byte[length];
    BinaryPrimitives.WriteInt32LittleEndian(bytes, length);
    var at = 4;
    foreach (var chunk in chunks) {
      chunk.CopyTo(bytes, at);
      at += chunk.Length;
    }
    return bytes;
  }
}
