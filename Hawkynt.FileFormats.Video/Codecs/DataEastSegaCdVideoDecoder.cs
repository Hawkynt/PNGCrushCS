using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;
using FileFormat.DataEastSegaCd;

namespace FileFormat.Codecs;

/// <summary>Raw Genesis tile pictures and the documented subset of Data East sarc20 tokens.</summary>
public sealed class DataEastSegaCdVideoDecoder : IVideoCodecDecoder<DataEastSegaCdVideoDecoder> {

  private readonly int _width;
  private readonly int _height;
  private readonly CodecTag _tag;

  private DataEastSegaCdVideoDecoder(MediaStreamInfo stream) {
    if (!Accepts(stream))
      throw new NotSupportedException($"Unsupported Data East Sega CD video codec '{stream.Codec}'.");
    if (stream.Width is <= 0 or > 2040 || stream.Height is <= 0 or > 2040
        || (stream.Width & 7) != 0 || (stream.Height & 7) != 0)
      throw new InvalidDataException("Data East Sega CD dimensions must be positive multiples of eight within the tile header range.");
    this._width = stream.Width;
    this._height = stream.Height;
    this._tag = stream.Codec;
  }

  public static string CodecName => "Data East Sega CD FMV";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video
      && (stream.Codec == DataEastSegaCdContainer.VideoTag("avenger")
        || stream.Codec == DataEastSegaCdContainer.VideoTag("ccommand")
        || stream.Codec == DataEastSegaCdContainer.VideoTag("ninja-bin"));
  }

  public static DataEastSegaCdVideoDecoder Create(MediaStreamInfo stream) => new(stream);

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    var visual = packet.Data.Span;
    if (visual.Length < 64)
      throw new InvalidDataException("Truncated Data East Sega CD visual header.");

    var tileBytes = this._width * this._height / 2;
    ReadOnlySpan<byte> tiles;
    if (this._tag == DataEastSegaCdContainer.VideoTag("avenger")) {
      if (visual.Length < 80 || !visual.Slice(64, 8).SequenceEqual("sarc20\0\b"u8))
        throw new InvalidDataException("Missing Data East sarc20 header.");
      this._CheckDimensions(visual.Slice(72, 8));
      tiles = _Expand(visual[80..], tileBytes);
    } else {
      var offset = 64;
      if (this._tag == DataEastSegaCdContainer.VideoTag("ninja-bin")) {
        if (visual.Length < 72)
          throw new InvalidDataException("Truncated Ninja BIN dimension header.");
        this._CheckDimensions(visual.Slice(64, 8));
        offset += 8;
      }
      if (tileBytes > visual.Length - offset)
        throw new InvalidDataException("Truncated Data East Sega CD raw tile plane.");
      tiles = visual.Slice(offset, tileBytes);
    }

    var rgb = new byte[this._width * this._height * 3];
    Span<byte> palette = stackalloc byte[48];
    for (var index = 0; index < 16; ++index) {
      var word = BinaryPrimitives.ReadUInt16BigEndian(visual[(index * 2)..]);
      palette[3 * index] = (byte)((word & 14) * 17);
      palette[3 * index + 1] = (byte)(((word >> 4) & 14) * 17);
      palette[3 * index + 2] = (byte)(((word >> 8) & 14) * 17);
    }

    var tilesPerRow = this._width / 8;
    for (var tile = 0; tile < tileBytes / 32; ++tile) {
      var tileX = tile % tilesPerRow * 8;
      var tileY = tile / tilesPerRow * 8;
      for (var y = 0; y < 8; ++y)
        for (var x = 0; x < 8; ++x) {
          var packed = tiles[tile * 32 + y * 4 + x / 2];
          var index = (x & 1) == 0 ? packed >> 4 : packed & 15;
          palette.Slice(3 * index, 3).CopyTo(rgb.AsSpan(3 * ((tileY + y) * this._width + tileX + x), 3));
        }
    }

    frame = new() {
      Width = this._width, Height = this._height, Format = PixelFormat.Rgb24, PixelData = rgb,
    };
    return true;
  }

  private void _CheckDimensions(ReadOnlySpan<byte> header) {
    if (header[0] != 1 || header[1] != 1 || header[2] * 8 != this._width || header[3] * 8 != this._height
        || BinaryPrimitives.ReadUInt32BigEndian(header[4..]) != 0)
      throw new InvalidDataException("Changed or malformed Data East Sega CD picture dimensions.");
  }

  private static byte[] _Expand(ReadOnlySpan<byte> source, int length) {
    if (source.Length < 2)
      throw new InvalidDataException("Truncated sarc20 token count.");
    var count = BinaryPrimitives.ReadUInt16BigEndian(source);
    if (2 + 2 * count + 2 * ((count + 15) / 16) > source.Length)
      throw new InvalidDataException("Truncated sarc20 token groups.");

    var tiles = new byte[length];
    var position = 0;
    var input = 2;
    for (var group = 0; group < count; group += 16) {
      var flags = BinaryPrimitives.ReadUInt16BigEndian(source[input..]);
      input += 2;
      for (var bit = 0; bit < Math.Min(16, count - group); ++bit) {
        var token = BinaryPrimitives.ReadUInt16BigEndian(source[input..]);
        input += 2;
        if ((flags & (0x8000 >> bit)) == 0) {
          if (length - position < 2)
            throw new InvalidDataException("sarc20 literal overruns the tile plane.");
          BinaryPrimitives.WriteUInt16BigEndian(tiles.AsSpan(position), token);
          position += 2;
          continue;
        }

        if (token >= 0xc000)
          throw new NotSupportedException($"Unresolved sarc20 token 0x{token:X4} (0xc000 mode).");
        var run = token < 0x8000 ? 2 * ((token >> 8) + 1) : 2 * ((token & 15) + 2);
        if (run > length - position)
          throw new InvalidDataException("sarc20 run overruns the tile plane.");
        var destination = tiles.AsSpan(position, run);
        if (token < 0x8000)
          destination.Fill((byte)token);
        else {
          var origin = ((token & 0x3ff0) >> 4) * 2;
          if (origin > position - run)
            throw new NotSupportedException($"Unresolved sarc20 reference 0x{token:X4} outside the decoded tile prefix.");
          tiles.AsSpan(origin, run).CopyTo(destination);
        }
        position += run;
      }
    }

    if (position != length)
      throw new InvalidDataException("sarc20 tokens do not reconstruct the complete tile plane.");
    return tiles;
  }
}
