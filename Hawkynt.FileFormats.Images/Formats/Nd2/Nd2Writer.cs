using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace FileFormat.Nd2;

/// <summary>Writes version 3.0 ND2 files: signature chunk, one chunk per frame, attributes, picture metadata and the chunk map.</summary>
public static class Nd2Writer {

  /// <summary>NIS-Elements aligns chunks to 4 KiB; an image chunk's name is padded so its pixels start on the boundary.</summary>
  private const int _ALIGNMENT = 4096;

  /// <summary>The name length of an image chunk: header, name and timestamp fill exactly one 4 KiB block.</summary>
  private const int _FRAME_NAME_LENGTH = _ALIGNMENT - Nd2Reader.ChunkHeaderSize - Nd2Reader.FrameTimestampSize;

  public static byte[] ToBytes(Nd2File file) {
    ArgumentNullException.ThrowIfNull(file);
    if (file.Frames.Count == 0)
      throw new ArgumentException("ND2 file needs at least one frame.", nameof(file));
    if (file.BitsPerComponent is not (8 or 16 or 32) || file.Components < 1 || file.Channels < 1 || file.Components % file.Channels != 0)
      throw new ArgumentException("ND2 file's sample layout is not writable.", nameof(file));

    var minimum = checked(file.Width * file.Components * file.BitsPerComponent / 8);
    var rowBytes = Math.Max(file.RowBytes, minimum);
    var map = new List<(string Name, long Offset, long Size)>();
    using var output = new MemoryStream();

    // Signature chunk: its 32-byte name and 64-byte version text, padded to the first boundary.
    var version = new byte[64];
    Encoding.ASCII.GetBytes("Ver3.0").CopyTo(version, 0);
    _Chunk(output, Nd2Reader.FileSignature.ToArray(), 32, version);
    _Pad(output);

    for (var i = 0; i < file.Frames.Count; ++i) {
      var pixels = file.Frame(i);
      var stored = file.IsCompressed ? _Deflate(pixels) : pixels;
      var data = new byte[Nd2Reader.FrameTimestampSize + stored.Length];
      stored.CopyTo(data, Nd2Reader.FrameTimestampSize);
      var name = $"ImageDataSeq|{i}!";
      map.Add((name, output.Position, data.Length));
      _Chunk(output, Encoding.ASCII.GetBytes(name), _FRAME_NAME_LENGTH, data);
      _Pad(output);
    }

    var attributes = new Nd2ClxLite.Builder().Group("SLxImageAttributes", a => a
      .UInt("uiWidth", (uint)file.Width)
      .UInt("uiWidthBytes", (uint)rowBytes)
      .UInt("uiHeight", (uint)file.Height)
      .UInt("uiComp", (uint)file.Components)
      .Int("uiBpcInMemory", file.BitsPerComponent)
      .Int("uiBpcSignificant", Math.Clamp(file.SignificantBits, 1, file.BitsPerComponent))
      .UInt("uiSequenceCount", (uint)file.Frames.Count)
      .UInt("uiTileWidth", (uint)file.Width)
      .UInt("uiTileHeight", (uint)file.Height)
      .Int("eCompression", file.IsCompressed ? 0 : 2)
      .Real("dCompressionParam", file.IsCompressed ? 0 : -1)
      .Int("ePixelType", file.BitsPerComponent == 32 ? 2 : 1)
      .UInt("uiVirtualComponents", (uint)file.Components)).ToArray();
    _Named(output, map, "ImageAttributesLV!", attributes);

    var perChannel = file.Components / file.Channels;
    var metadata = new Nd2ClxLite.Builder().Group("SLxPictureMetadata", m => m
      .Group("sPicturePlanes", p => {
        p.UInt("uiCount", (uint)file.Channels).UInt("uiCompCount", (uint)file.Components);
        p.Group("sPlaneNew", planes => {
          for (var c = 0; c < file.Channels; ++c) {
            var index = c;
            planes.Group($"a{index}", plane => plane
              .Text("sDescription", perChannel == 3 ? "RGB" : $"Channel {index + 1}")
              .UInt("uiCompCount", (uint)perChannel)
              .UInt("uiColor", 0xFFFFFFu));
          }
        });
      })).ToArray();
    _Named(output, map, "ImageMetadataSeqLV|0!", metadata);

    // The chunk map: name, offset and size of every chunk, then its own signature and offset, which end the file.
    var mapOffset = output.Position;
    var entries = new MemoryStream();
    Span<byte> pair = stackalloc byte[16];
    foreach (var (name, offset, size) in map) {
      entries.Write(Encoding.ASCII.GetBytes(name));
      BinaryPrimitives.WriteUInt64LittleEndian(pair, (ulong)offset);
      BinaryPrimitives.WriteUInt64LittleEndian(pair[8..], (ulong)size);
      entries.Write(pair);
    }

    entries.Write(Nd2Reader.ChunkMapSignature);
    BinaryPrimitives.WriteUInt64LittleEndian(pair, (ulong)mapOffset);
    entries.Write(pair[..8]);
    _Chunk(output, Nd2Reader.FileMapSignature.ToArray(), 32, entries.ToArray());
    return output.ToArray();
  }

  /// <summary>A metadata chunk whose name is padded so header, name and data end on a boundary.</summary>
  private static void _Named(MemoryStream output, List<(string, long, long)> map, string name, byte[] data) {
    var bytes = Encoding.ASCII.GetBytes(name);
    var used = Nd2Reader.ChunkHeaderSize + bytes.Length + data.Length;
    var nameLength = bytes.Length + (_ALIGNMENT - used % _ALIGNMENT) % _ALIGNMENT;
    map.Add((name, output.Position, data.Length));
    _Chunk(output, bytes, nameLength, data);
  }

  private static void _Chunk(Stream output, byte[] name, int nameLength, byte[] data) {
    Span<byte> header = stackalloc byte[Nd2Reader.ChunkHeaderSize];
    BinaryPrimitives.WriteUInt32LittleEndian(header, Nd2Reader.ChunkMagic);
    BinaryPrimitives.WriteUInt32LittleEndian(header[4..], (uint)nameLength);
    BinaryPrimitives.WriteUInt64LittleEndian(header[8..], (ulong)data.Length);
    output.Write(header);
    output.Write(name);
    output.Write(new byte[nameLength - name.Length]);
    output.Write(data);
  }

  private static void _Pad(Stream output) {
    var gap = (int)((_ALIGNMENT - output.Position % _ALIGNMENT) % _ALIGNMENT);
    output.Write(new byte[gap]);
  }

  private static byte[] _Deflate(byte[] data) {
    using var buffer = new MemoryStream();
    using (var zlib = new ZLibStream(buffer, CompressionLevel.Optimal, leaveOpen: true))
      zlib.Write(data);
    return buffer.ToArray();
  }
}
