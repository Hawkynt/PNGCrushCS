using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Codecs.Smacker;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>
/// Encodes Smacker video (<c>SMK2</c>, or <c>SMK4</c> when asked for) — the writing half of
/// <see cref="SmackerVideoDecoder"/>, producing the stream private data and frame packets
/// <see cref="FileFormat.SmackerVideo.SmackerWriter"/> lays out as a <c>.smk</c> file the way RAD's own
/// files are laid out.
/// </summary>
/// <remarks>
/// <b>A whole film at a time.</b> Smacker states its four Huffman tables once, in the file header, for
/// every frame the file holds, so nothing can be written until every picture has been seen: pictures
/// offered to <see cref="TryEncode"/> are reduced to palette indices and kept, and <see cref="Flush"/>
/// counts every value each table will code, builds the trees (see <see cref="SmackerTableEncoder"/>) and
/// only then hands out the packets — one per picture, in order. <see cref="DescribeStream"/> carries the
/// trees once that has happened.
/// <para/>
/// <b>Lossless over the palette.</b> An <see cref="PixelFormat.Indexed8"/> picture is coded index for
/// index; its palette goes through Smacker's six-bit-a-component ladder, which every palette Smacker
/// itself produced already sits on, so a film decoded from a Smacker file is written back exactly. Any
/// other picture is taken as RGB: where a frame holds at most 256 colours (after the six-bit ladder) it is
/// coded exactly, reusing the previous frame's palette entries wherever its colours are already there so
/// that unchanged blocks stay skippable; a frame with more colours than that is reduced to 256 by median
/// cut, which is the one lossy step.
/// <para/>
/// <b>Palette changes.</b> The first frame always carries a palette chunk; a later frame carries one only
/// when its palette differs, coded as keep, copy and new-colour blocks against the palette before it.
/// <para/>
/// <b>Refused rather than approximated.</b> A picture whose width or height is not a multiple of four,
/// since Smacker codes nothing for a fringe and the decoders refuse such a stream; and a film whose one
/// table would need all 65,536 values as leaves (see <see cref="SmackerTableEncoder"/>). The Y-interlace
/// and Y-double header flags are a player's display hint for a picture stored at half height, not a
/// coding mode, so pictures are coded at the height they are given. Smacker's own DPCM audio is not
/// encoded here.
/// <para/>
/// <b>Measured.</b> FFmpeg's <c>smackvid</c> decoder — the LGPL decoder whose reading of the format
/// <see cref="SmackerVideoDecoder"/> was checked against, frame for frame, on every public sample —
/// decodes this encoder's files to the same palette indices and palette that went in.
/// </remarks>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class SmackerVideoEncoder : IVideoCodecEncoder<SmackerVideoEncoder> {

  private const int _BLOCK = 4;
  private const int _MAXIMUM_DIMENSION = 4096;

  private static readonly CodecTag _SMK2 = CodecTag.FromCharacters("SMK2");
  private static readonly CodecTag _SMK4 = CodecTag.FromCharacters("SMK4");

  private readonly MediaStreamInfo _requested;
  private readonly bool _isVersion4;
  private readonly int _width;
  private readonly int _height;
  private readonly List<(byte[] Pixels, byte[] Palette, long? Timestamp)> _frames = [];
  private byte[] _palette = new byte[SmackerPalette.BYTE_COUNT];
  private byte[] _privateData = [];
  private bool _flushed;

  private SmackerVideoEncoder(MediaStreamInfo requested, bool isVersion4) {
    this._requested = requested;
    this._isVersion4 = isVersion4;
    this._width = requested.Width;
    this._height = requested.Height;
  }

  public static string CodecName => SmackerVideoDecoder.CodecName;

  public static CodecTag Codec => _SMK2;

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);

    return stream.Kind == MediaStreamKind.Video
      && (stream.Codec.EqualsIgnoringCase(_SMK2) || stream.Codec.EqualsIgnoringCase(_SMK4));
  }

  public static SmackerVideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video)
      throw new NotSupportedException("Smacker can only encode a video stream.");
    if (stream.Width is <= 0 or > _MAXIMUM_DIMENSION || stream.Height is <= 0 or > _MAXIMUM_DIMENSION)
      throw new NotSupportedException(
        $"A Smacker picture of {stream.Width}x{stream.Height} is outside the 4..{_MAXIMUM_DIMENSION} pixels "
        + "this encoder takes in each direction.");
    if (stream.Width % _BLOCK != 0 || stream.Height % _BLOCK != 0)
      throw new NotSupportedException(
        $"A Smacker picture of {stream.Width}x{stream.Height} is not a whole number of {_BLOCK}x{_BLOCK} "
        + "blocks. Smacker codes nothing for the pixels such a picture would leave over, and the decoders "
        + "refuse a stream that states one.");

    return new(stream, stream.Codec.EqualsIgnoringCase(_SMK4));
  }

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    if (this._flushed)
      throw new InvalidOperationException("This Smacker encoder has already been flushed.");
    if (frame.Width != this._width || frame.Height != this._height)
      throw new InvalidDataException(
        $"This Smacker stream is {this._width}x{this._height}; a {frame.Width}x{frame.Height} picture was offered.");
    if (!frame.HasEnoughPixelData)
      throw new InvalidDataException("The picture offered does not hold enough pixel data for its size.");

    var (pixels, palette) = frame.Format == PixelFormat.Indexed8 && frame.Palette is { Length: > 0 }
      ? this._FromIndexed(frame)
      : this._FromColour(frame);

    this._palette = palette;
    this._frames.Add((pixels, palette, presentationTimestamp));
    packet = default;
    return false;
  }

  public IEnumerable<CodedPacket> Flush() {
    if (this._flushed || this._frames.Count == 0)
      return [];

    this._flushed = true;
    var tables = new[] {
      new SmackerTableEncoder("MMap"), new SmackerTableEncoder("MClr"),
      new SmackerTableEncoder("Full"), new SmackerTableEncoder("Type"),
    };

    var counter = new _Counter(tables);
    this._Walk(counter);

    foreach (var table in tables)
      table.Build();

    var treeWriter = new SmackerBitWriter();
    foreach (var table in tables)
      table.WriteTree(treeWriter);
    var trees = treeWriter.ToArray();

    var privateData = new byte[16 + trees.Length];
    for (var i = 0; i < 4; ++i)
      BinaryPrimitives.WriteUInt32LittleEndian(privateData.AsSpan(i * 4), tables[i].AllocationSize);
    trees.CopyTo(privateData, 16);
    this._privateData = privateData;

    var packets = new List<CodedPacket>(this._frames.Count);
    var previousPalette = new byte[SmackerPalette.BYTE_COUNT];
    for (var index = 0; index < this._frames.Count; ++index) {
      var (pixels, palette, timestamp) = this._frames[index];
      var writer = new _Writer(tables);
      this._EncodeFrame(index, writer);
      var video = writer.Bits.ToArray();

      // FFmpeg refuses a frame with no picture bytes at all, which a frame of nothing but skipped blocks
      // coded through a one-leaf type table would otherwise be.
      if (video.Length == 0)
        video = [0];

      var hasPalette = index == 0 || !palette.AsSpan().SequenceEqual(previousPalette);
      var chunk = hasPalette ? SmackerPalette.Encode(palette, previousPalette) : [];
      var data = new byte[1 + chunk.Length + video.Length];
      data[0] = (byte)(hasPalette ? 1 : 0);
      chunk.CopyTo(data, 1);
      video.CopyTo(data, 1 + chunk.Length);
      previousPalette = palette;

      packets.Add(new(
        StreamIndex: this._requested.Index,
        Data: data,
        PresentationTimestamp: timestamp,
        DecodeTimestamp: timestamp,
        Duration: 1,
        IsKeyFrame: index == 0));
    }

    this._frames.Clear();
    return packets;
  }

  public MediaStreamInfo DescribeStream() => new() {
    Index = this._requested.Index,
    Kind = MediaStreamKind.Video,
    Codec = this._isVersion4 ? _SMK4 : _SMK2,
    Handler = this._isVersion4 ? _SMK4 : _SMK2,
    TimeBase = this._requested.TimeBase,
    FrameRate = this._requested.FrameRate,
    DeclaredFrameCount = this._requested.DeclaredFrameCount,
    Width = this._width,
    Height = this._height,
    BitsPerPixel = 8,
    CodecPrivateData = this._privateData,
    Language = this._requested.Language,
    Name = this._requested.Name,
  };

  /// <summary>Runs every frame's choices through <paramref name="sink"/>, in file order.</summary>
  private void _Walk(_IFrameSink sink) {
    for (var index = 0; index < this._frames.Count; ++index)
      this._EncodeFrame(index, sink);
  }

  private void _EncodeFrame(int index, _IFrameSink sink) {
    sink.BeginFrame();
    var previous = index == 0 ? ReadOnlySpan<byte>.Empty : this._frames[index - 1].Pixels;
    SmackerPictureEncoder.Encode(
      this._frames[index].Pixels, previous, index == 0, this._isVersion4, this._width, this._height, sink);
  }

  /// <summary>An indexed picture: its indices as they are, its palette onto the six-bit ladder, and any
  /// entries past its own count kept as the previous frame had them.</summary>
  private (byte[] Pixels, byte[] Palette) _FromIndexed(RawImage frame) {
    var count = this._width * this._height;
    var pixels = frame.PixelData.AsSpan(0, count).ToArray();
    var source = frame.Palette!;
    var entries = Math.Min(SmackerPalette.ENTRY_COUNT, frame.PaletteCount > 0 ? frame.PaletteCount : source.Length / 3);
    entries = Math.Min(entries, source.Length / 3);

    var palette = (byte[])this._palette.Clone();
    for (var i = 0; i < entries * 3; ++i)
      palette[i] = SmackerPalette.ToSixBits(source[i]);

    return (pixels, palette);
  }

  /// <summary>A colour picture: exact where its colours fit 256 palette entries, reusing the entries the
  /// previous frame's palette already holds; median cut otherwise.</summary>
  private (byte[] Pixels, byte[] Palette) _FromColour(RawImage frame) {
    var count = this._width * this._height;
    var rgb = frame.ToRgb24();
    var keys = new int[count];
    for (var p = 0; p < count; ++p)
      keys[p] = SmackerPalette.ToSixBits(rgb[p * 3]) << 12
        | SmackerPalette.ToSixBits(rgb[p * 3 + 1]) << 6
        | SmackerPalette.ToSixBits(rgb[p * 3 + 2]);

    var distinct = new HashSet<int>(keys);
    if (distinct.Count <= SmackerPalette.ENTRY_COUNT)
      return _MapExactly(keys, distinct, this._palette);

    var bgra = new byte[count * 4];
    for (var p = 0; p < count; ++p) {
      bgra[p * 4] = SmackerPalette.FromSixBits(keys[p] & 63);
      bgra[p * 4 + 1] = SmackerPalette.FromSixBits(keys[p] >> 6 & 63);
      bgra[p * 4 + 2] = SmackerPalette.FromSixBits(keys[p] >> 12);
      bgra[p * 4 + 3] = 255;
    }

    var quantised = ColorQuantizer.Quantize(bgra, count, SmackerPalette.ENTRY_COUNT);
    var palette = (byte[])this._palette.Clone();
    for (var i = 0; i < Math.Min(quantised.Count, SmackerPalette.ENTRY_COUNT) * 3; ++i)
      palette[i] = SmackerPalette.ToSixBits(quantised.Palette[i]);

    var pixels = new byte[count];
    for (var p = 0; p < count; ++p)
      pixels[p] = (byte)quantised.Indices[p];

    return (pixels, palette);
  }

  private static (byte[] Pixels, byte[] Palette) _MapExactly(int[] keys, HashSet<int> distinct, byte[] previous) {
    var palette = (byte[])previous.Clone();
    var indexOf = new Dictionary<int, int>(distinct.Count);
    var used = new bool[SmackerPalette.ENTRY_COUNT];
    for (var entry = 0; entry < SmackerPalette.ENTRY_COUNT; ++entry) {
      var key = palette[entry * 3] << 12 | palette[entry * 3 + 1] << 6 | palette[entry * 3 + 2];
      if (distinct.Contains(key) && indexOf.TryAdd(key, entry))
        used[entry] = true;
    }

    var free = 0;
    var ordered = new List<int>(distinct);
    ordered.Sort();
    foreach (var key in ordered) {
      if (indexOf.ContainsKey(key))
        continue;
      while (used[free])
        ++free;
      used[free] = true;
      indexOf[key] = free;
      palette[free * 3] = (byte)(key >> 12);
      palette[free * 3 + 1] = (byte)(key >> 6 & 63);
      palette[free * 3 + 2] = (byte)(key & 63);
    }

    var pixels = new byte[keys.Length];
    for (var p = 0; p < keys.Length; ++p)
      pixels[p] = (byte)indexOf[keys[p]];

    return (pixels, palette);
  }

  private interface _IFrameSink : ISmackerSymbolSink {
    void BeginFrame();
  }

  /// <summary>The counting pass: every value goes to its table's statistics; raw bits cost nothing to
  /// count.</summary>
  private sealed class _Counter(SmackerTableEncoder[] tables) : _IFrameSink {
    public void BeginFrame() {
      foreach (var table in tables)
        table.BeginFrame();
    }

    public void Symbol(int table, int value) => tables[table].Count(value);

    public void Bit(int bit) { }
  }

  /// <summary>The writing pass: every value through its table's code, raw bits as they are.</summary>
  private sealed class _Writer(SmackerTableEncoder[] tables) : _IFrameSink {
    public SmackerBitWriter Bits { get; } = new();

    public void BeginFrame() {
      foreach (var table in tables)
        table.BeginFrame();
    }

    public void Symbol(int table, int value) => tables[table].Write(this.Bits, value);

    public void Bit(int bit) => this.Bits.WriteBit(bit);
  }
}
