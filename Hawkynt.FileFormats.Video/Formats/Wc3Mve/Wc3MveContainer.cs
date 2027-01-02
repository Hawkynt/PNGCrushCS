using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Codecs;
using FileFormat.Codecs.Xan;
using FileFormat.Core;

namespace FileFormat.Wc3Mve;

/// <summary>Origin's MVE films of <i>Wing Commander III</i>, which share nothing but the extension with Interplay's.</summary>
/// <remarks>
/// Converted from FFmpeg <c>libavformat/wc3movie.c</c> (The FFmpeg project, 2003; LGPL-2.1-or-later); see <c>SPEC.md</c>
/// and <c>THIRD-PARTY-NOTICE.Wc3Mve.txt</c>.
/// </remarks>
[FormatMimeType("video/x-wc3-mve")]
public sealed class Wc3MveContainer : IVideoContainerReader<Wc3MveContainer> {

  internal const int PicturesPerSecond = 15;
  internal const int SampleRate = 22050;
  internal const int SamplesPerPicture = SampleRate / PicturesPerSecond;
  internal const int FormHeaderSize = 12;
  internal const int UsualWidth = 320, UsualHeight = 165;

  internal static readonly CodecTag TextTag = CodecTag.FromCharacters("TEXT");

  /// <summary>A chunk in the file. <c>Start</c> is where its data begins.</summary>
  private readonly record struct Chunk(uint Name, int Start, int Length);

  private readonly ReadOnlyMemory<byte> _data;
  private readonly List<Chunk> _chunks = [];
  private readonly string? _damage;
  private readonly int _width = UsualWidth, _height = UsualHeight, _pictures, _sounds, _texts;
  private readonly byte[] _palettes;
  private readonly byte[] _header;
  private readonly string? _title;

  private Wc3MveContainer(ReadOnlyMemory<byte> data) {
    var file = data.Span;
    if (MatchesSignature(file) != true)
      throw new InvalidDataException("Not a film of Wing Commander III: it does not begin with FORM and MOVE.");
    if (file[FormHeaderSize..].StartsWith("3DO_"u8))
      throw new NotSupportedException("Films of Wing Commander III for the 3DO console are not supported.");

    this._data = data;
    using MemoryStream palettes = new(), header = new();
    var end = (int)Math.Min(file.Length, 8L + BinaryPrimitives.ReadUInt32BigEndian(file[4..]));
    var isHeader = true;
    for (var at = FormHeaderSize; at < end;) {
      if (end - at < XanWc3Packet.ChunkHeaderSize) {
        this._damage = "the film is cut off within a chunk header";
        break;
      }

      var name = BinaryPrimitives.ReadUInt32BigEndian(file[at..]);
      var size = BinaryPrimitives.ReadUInt32BigEndian(file[(at + 4)..]);
      var start = at + XanWc3Packet.ChunkHeaderSize;
      if (size > end - start) {
        this._damage = $"the film is cut off within its chunk '{_Text(name)}' at {at}";
        break;
      }

      var content = file.Slice(start, (int)size);
      if (isHeader && name != Names.Branch) {
        this._ReadHeader(name, content, palettes, header, ref this._width, ref this._height, ref this._title);
      } else {
        isHeader = false;
        switch (name) {
          case Names.Picture: ++this._pictures; break;
          case Names.Sound: ++this._sounds; break;
          case Names.Text: ++this._texts; break;
          case Names.Branch or Names.Shot: break;
          default: this._damage = $"the film holds an unknown chunk '{_Text(name)}' at {at}"; break;
        }

        if (this._damage != null)
          break;
        this._chunks.Add(new(name, start, (int)size));
      }

      at = (int)Math.Min(end, (long)start + size + (size & 1));
    }

    if (isHeader)
      throw new InvalidDataException(this._damage is null ? "A film of Wing Commander III has no branch." : $"In the header {this._damage}.");

    (this._palettes, this._header) = (palettes.ToArray(), header.ToArray());
  }

  /// <summary>The names of the chunks as big-endian numbers.</summary>
  internal static class Names {
    public const uint Version = 0x5F50435F, SoundKind = 0x534F4E44, Title = 0x424E414D, Size = 0x53495A45, Palette = 0x50414C54, Index = 0x494E4458;
    public const uint Branch = 0x42524348, Shot = 0x53484F54, Picture = 0x56474120, Sound = 0x41554449, Text = 0x54455854;
  }

  public static string PrimaryExtension => ".mve";
  public static string[] FileExtensions => [".mve"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= FormHeaderSize && header.StartsWith("FORM"u8) && header[8..].StartsWith("MOVE"u8);

  public static Wc3MveContainer FromSpan(ReadOnlySpan<byte> data) => new(data.ToArray());

  public static Wc3MveContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return new(data);
  }

  public static Wc3MveContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(Wc3MveContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    List<MediaStreamInfo> streams = [new() {
      Index = 0, Kind = MediaStreamKind.Video, Codec = XanWc3VideoDecoder.Tag, CodecId = XanWc3VideoDecoder.CodecId,
      Width = container._width, Height = container._height, BitsPerPixel = 8,
      TimeBase = new(1, PicturesPerSecond), FrameRate = new(PicturesPerSecond, 1), DeclaredFrameCount = container._pictures,
      CodecPrivateData = container._palettes, ContainerPrivateData = container._header,
    }];
    if (container._sounds > 0)
      streams.Add(new() {
        Index = 1, Kind = MediaStreamKind.Audio, Codec = new(1), CodecId = "pcm_s16le",
        SampleRate = SampleRate, Channels = 1, BitsPerSample = 16, TimeBase = new(1, SampleRate),
      });
    if (container._texts > 0)
      streams.Add(new() {
        Index = streams.Count, Kind = MediaStreamKind.Subtitle, Codec = TextTag, TimeBase = new(1, PicturesPerSecond),
        Name = "English, German, French",
      });

    return streams;
  }

  public static VideoMetadata Metadata(Wc3MveContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return new() {
      Title = container._title,
      Duration = TimeSpan.FromTicks(Math.Max(container._pictures, container._sounds) * TimeSpan.TicksPerSecond / PicturesPerSecond),
      Streams = [.. Streams(container).Select(static s => new MediaStreamMetadata(s.Index, s.Kind, s.Codec))],
    };
  }

  public static IEnumerable<CodedPacket> ReadPackets(Wc3MveContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return container._Walk();
  }

  public static IEnumerable<CodedPacket> ReadPackets(Wc3MveContainer container, int streamIndex) {
    ArgumentNullException.ThrowIfNull(container);
    return container._Walk().Where(p => p.StreamIndex == streamIndex);
  }

  private IEnumerable<CodedPacket> _Walk() {
    var text = this._sounds > 0 ? 2 : 1;
    var (pictures, sounds, branches, shot) = (0, 0, 0, default(Chunk?));
    foreach (var chunk in this._chunks) {
      var data = this._data.Slice(chunk.Start, chunk.Length);
      switch (chunk.Name) {
        case Names.Branch:
          ++branches;
          continue;

        case Names.Shot:
          shot = chunk;
          continue;

        case Names.Picture:
          // A shot right before its picture, as everywhere in the films of the game, makes one piece with it.
          var packet = this._data[(chunk.Start - XanWc3Packet.ChunkHeaderSize)..(chunk.Start + chunk.Length)];
          if (shot is { } start)
            packet = start.Start + start.Length + (start.Length & 1) + XanWc3Packet.ChunkHeaderSize == chunk.Start
              ? this._data[(start.Start - XanWc3Packet.ChunkHeaderSize)..(chunk.Start + chunk.Length)]
              : _Join(this._data.Slice(start.Start, start.Length), packet);
          yield return new(0, packet, pictures, pictures, 1, shot != null, ContainerPrivateData: _Mark(branches));
          shot = null;
          ++pictures;
          break;

        case Names.Sound:
          var time = (long)sounds++ * SamplesPerPicture;
          yield return new(1, data, time, time, chunk.Length / 2, true, ContainerPrivateData: _Mark(branches));
          break;

        default:
          long shown = this._sounds > 0 ? Math.Min(pictures, sounds) : pictures;
          yield return new(text, data, shown, shown, null, true, ContainerPrivateData: _Mark(branches));
          break;
      }

      branches = 0;
    }

    if (this._damage != null)
      throw new InvalidDataException($"After {pictures} pictures {this._damage}.");
  }

  /// <summary>Takes the header apart, and keeps what the writer needs to put it together again in the same order.</summary>
  private void _ReadHeader(uint name, ReadOnlySpan<byte> content, MemoryStream palettes, MemoryStream header, ref int width, ref int height, ref string? title) {
    switch (name) {
      case Names.Palette:
        if (content.Length != XanPalette.Size || palettes.Length == XanPalette.Most * XanPalette.Size)
          throw new InvalidDataException($"A film of Wing Commander III has up to {XanPalette.Most} palettes of {XanPalette.Size} bytes.");
        if (palettes.Length == 0)
          _Keep(header, name, default);
        palettes.Write(content);
        return;

      case Names.Index:
        _Keep(header, name, default);
        return;

      case Names.Size:
        if (content.Length < 8)
          throw new InvalidDataException("The picture size of a Wing Commander III film is cut off.");
        var (w, h) = (BinaryPrimitives.ReadUInt32LittleEndian(content), BinaryPrimitives.ReadUInt32LittleEndian(content[4..]));
        if (w is 0 or > int.MaxValue || h is 0 or > int.MaxValue)
          throw new InvalidDataException($"A film of Wing Commander III states a picture size of {w}x{h}.");
        (width, height) = ((int)w, (int)h);
        break;

      case Names.Title:
        var length = content.IndexOf((byte)0);
        title = System.Text.Encoding.Latin1.GetString(length < 0 ? content : content[..length]);
        break;

      case Names.Version or Names.SoundKind:
        break;

      default:
        throw new InvalidDataException($"The header of a Wing Commander III film holds an unknown chunk '{_Text(name)}'.");
    }

    _Keep(header, name, content);
  }

  private static void _Keep(MemoryStream header, uint name, ReadOnlySpan<byte> content) {
    Span<byte> letters = stackalloc byte[4];
    BinaryPrimitives.WriteUInt32BigEndian(letters, name);
    XanWc3Packet.WriteChunk(header, letters, content);
  }

  /// <summary>How many branches begin right before a packet, where any does.</summary>
  private static ReadOnlyMemory<byte> _Mark(int branches) => branches == 0 ? default : new[] { (byte)Math.Min(branches, byte.MaxValue) };

  private static ReadOnlyMemory<byte> _Join(ReadOnlyMemory<byte> shot, ReadOnlyMemory<byte> picture) {
    using var output = new MemoryStream();
    XanWc3Packet.WriteChunk(output, "SHOT"u8, shot.Span);
    output.Write(picture.Span);
    return output.ToArray();
  }

  private static string _Text(uint name) => new([.. new[] { 24, 16, 8, 0 }.Select(s => (char)(name >> s & 255)).Select(static c => c is >= ' ' and <= '~' ? c : '?')]);
}
