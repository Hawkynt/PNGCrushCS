using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Codecs;
using FileFormat.Codecs.Xan;
using FileFormat.Core;
using static FileFormat.Wc3Mve.Wc3MveContainer;

namespace FileFormat.Wc3Mve;

/// <summary>Writes films of <i>Wing Commander III</i> from coded pictures, 16-bit mono sound of 22050 Hz and subtitles.</summary>
/// <remarks>A silent film gets silence, since players count time by the sound. Palettes go from the packets to the header.</remarks>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class Wc3MveWriter : IVideoContainerWriter<Wc3MveWriter> {

  private const int _SOUND_BYTES = 2 * SamplesPerPicture;

  /// <summary>FFmpeg takes no longer subtitles.</summary>
  private const int _LONGEST_TEXT = 1024;

  private sealed record Text(long Time, bool IsBehindPicture, CodedPacket Packet);

  private readonly MediaStreamInfo _video;
  private readonly int _soundStream = -1;
  private readonly int _textStream = -1;
  private readonly List<ReadOnlyMemory<byte>> _palettes = [];
  private readonly List<(XanWc3Packet Content, int Branches)> _pictures = [];
  private readonly List<CodedPacket> _sounds = [];
  private readonly Queue<Text> _texts = new();
  private long _samples;
  private bool _isPaired = true, _isContinuous = true;
  private bool _isFinished;

  private Wc3MveWriter(IReadOnlyList<MediaStreamInfo> streams) {
    ArgumentNullException.ThrowIfNull(streams);
    if (streams.Count == 0 || streams[0].Index != 0 || !XanWc3VideoDecoder.Accepts(streams[0]))
      throw new NotSupportedException("A film of Wing Commander III needs a stream of its own pictures at index 0.");

    this._video = streams[0];
    _ = XanWc3Picture.SizeOf(this._video);
    var rate = this._video.TimeBase is { IsKnown: true } tick ? new Rational(tick.Denominator, tick.Numerator) : this._video.FrameRate;
    if (!rate.IsKnown || (Int128)rate.Numerator != (Int128)rate.Denominator * PicturesPerSecond)
      throw new NotSupportedException($"Films of Wing Commander III have {PicturesPerSecond} pictures a second, not {rate.Numerator}/{rate.Denominator}.");

    this._palettes.AddRange(XanWc3Packet.PalettesOf(this._video));
    for (var i = 1; i < streams.Count; ++i) {
      var stream = streams[i];
      if (stream.Index == i && stream.Kind == MediaStreamKind.Audio && this._soundStream < 0
          && (stream.Codec == new CodecTag(1) || stream.Codec.EqualsIgnoringCase(CodecTag.FromCharacters("sowt")) || stream.CodecId == "pcm_s16le")
          && stream.SampleRate == SampleRate && stream.Channels == 1 && stream.BitsPerSample is 0 or 16)
        this._soundStream = i;
      else if (stream.Index == i && stream.Kind == MediaStreamKind.Subtitle && this._textStream < 0 && stream.Codec.EqualsIgnoringCase(TextTag))
        this._textStream = i;
      else
        throw new NotSupportedException($"A film of Wing Commander III has one sound stream, 16-bit mono PCM of {SampleRate} Hz, and one of its own subtitles; stream {i} is neither.");
    }
  }

  public static string PrimaryExtension => Wc3MveContainer.PrimaryExtension;
  public static string[] FileExtensions => Wc3MveContainer.FileExtensions;

  public static Wc3MveWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) => new(streams);

  public void WritePacket(CodedPacket packet) {
    if (this._isFinished)
      throw new InvalidOperationException("The film is already finished.");

    if (packet.StreamIndex == 0)
      this._AddPicture(packet);
    else if (packet.StreamIndex > 0 && packet.StreamIndex == this._soundStream)
      this._AddSound(packet);
    else if (packet.StreamIndex > 0 && packet.StreamIndex == this._textStream)
      this._AddText(packet);
    else
      throw new NotSupportedException($"The film has no stream {packet.StreamIndex}.");
  }

  public byte[] Finish() {
    if (this._isFinished)
      throw new InvalidOperationException("The film is already finished.");

    this._isFinished = true;
    var sounds = this._CutSound();
    using var file = new MemoryStream();
    file.Write("FORM\0\0\0\0MOVE"u8);
    var indexAt = this._WriteHeader(file);

    List<int> branches = [];
    void Branch(int count) {
      for (; count > 0; --count) {
        branches.Add(checked((int)file.Length));
        XanWc3Packet.WriteChunk(file, "BRCH"u8, default);
      }
    }

    void Texts(long time, bool isBehindPicture) {
      while (this._texts.TryPeek(out var text) && (text.Time < time || text.Time == time && (isBehindPicture || !text.IsBehindPicture))) {
        Branch(_BranchesOf(text.Packet));
        XanWc3Packet.WriteChunk(file, "TEXT"u8, this._texts.Dequeue().Packet.Data.Span);
      }
    }

    // A film is a sequence of branches, so one begins where no packet says so.
    if (this._StatesNoBranchFirst())
      Branch(1);
    for (var i = 0; i < Math.Max(this._pictures.Count, sounds.Count); ++i) {
      Texts(i, false);
      if (i < this._pictures.Count) {
        var (content, before) = this._pictures[i];
        Branch(before);
        if (content.Shot is { } shot)
          XanWc3Packet.WriteShot(file, shot);
        XanWc3Packet.WriteChunk(file, "VGA "u8, content.Picture.Span);
      }

      Texts(i, true);
      if (i < sounds.Count) {
        Branch(sounds[i].Branches);
        XanWc3Packet.WriteChunk(file, "AUDI"u8, sounds[i].Data.Span);
      }
    }

    Texts(long.MaxValue, true);
    if (file.Length > Array.MaxLength)
      throw new NotSupportedException("The film exceeds the size of a managed array.");

    // The index comes before what it points to, so it is put in last and moves all of that by its own size.
    var result = new byte[checked((int)file.Length + 4 * branches.Count)];
    var written = file.GetBuffer().AsSpan(0, (int)file.Length);
    written[..indexAt].CopyTo(result);
    written[indexAt..].CopyTo(result.AsSpan(indexAt + 4 * branches.Count));
    BinaryPrimitives.WriteInt32BigEndian(result.AsSpan(indexAt - 4), 4 * branches.Count);
    for (var i = 0; i < branches.Count; ++i)
      BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(indexAt + 4 * i), branches[i] + 4 * branches.Count);

    BinaryPrimitives.WriteInt32BigEndian(result.AsSpan(4), result.Length - 8);
    return result;
  }

  private void _AddPicture(CodedPacket packet) {
    var time = packet.PresentationTimestamp ?? packet.DecodeTimestamp ?? this._pictures.Count;
    if (time != this._pictures.Count || packet.Duration is not (null or 0 or 1))
      throw new NotSupportedException("A film of Wing Commander III shows one picture after the other, without gaps.");

    var content = XanWc3Packet.Parse(packet.Data);
    if (this._palettes.Count + content.Palettes.Count > XanPalette.Most)
      throw new NotSupportedException($"A film of Wing Commander III has at most {XanPalette.Most} palettes.");

    this._palettes.AddRange(content.Palettes);
    if (content.Shot is { } shot && shot >= this._palettes.Count)
      throw new InvalidDataException($"A shot asks for palette {shot}; there are {this._palettes.Count}.");

    this._pictures.Add((content, _BranchesOf(packet)));
  }

  private void _AddSound(CodedPacket packet) {
    if (packet.Data.Length % 2 != 0)
      throw new InvalidDataException("A packet of 16-bit sound has an odd number of bytes.");

    // Sound of such a film keeps its pieces, each of which begins with its picture; any other has to go on without gaps.
    var time = packet.PresentationTimestamp;
    this._isPaired &= packet.Data.Length <= _SOUND_BYTES
      && (time is null ? packet.Data.Length == _SOUND_BYTES : time == (long)this._sounds.Count * SamplesPerPicture);
    this._isContinuous &= time is null || time == this._samples;
    if (!this._isPaired && !this._isContinuous)
      throw new NotSupportedException("The sound of a Wing Commander III film has to go on without gaps.");

    this._samples += packet.Data.Length / 2;
    this._sounds.Add(packet);
  }

  private void _AddText(CodedPacket packet) {
    if (packet.Data.Length > _LONGEST_TEXT)
      throw new NotSupportedException($"A subtitle of a Wing Commander III film has at most {_LONGEST_TEXT} bytes, not {packet.Data.Length}.");

    var time = packet.PresentationTimestamp ?? Math.Max(0, this._pictures.Count - 1);
    if (time < 0 || this._texts.Count > 0 && time < this._texts.Last().Time)
      throw new NotSupportedException("The subtitles of a Wing Commander III film follow each other in time.");

    this._texts.Enqueue(new(time, this._pictures.Count > time, packet));
  }

  /// <summary>A piece of sound for each picture, and more where the sound is longer.</summary>
  private List<(ReadOnlyMemory<byte> Data, int Branches)> _CutSound() {
    List<(ReadOnlyMemory<byte>, int)> pieces = [];
    if (this._isPaired)
      pieces.AddRange(this._sounds.Select(static s => (s.Data, _BranchesOf(s))));
    else {
      var all = new byte[checked((int)((this._samples + SamplesPerPicture - 1) / SamplesPerPicture * _SOUND_BYTES))];
      var at = 0;
      foreach (var sound in this._sounds) {
        sound.Data.Span.CopyTo(all.AsSpan(at));
        at += sound.Data.Length;
      }

      for (at = 0; at < all.Length; at += _SOUND_BYTES)
        pieces.Add((all.AsMemory(at, _SOUND_BYTES), 0));
    }

    while (pieces.Count < this._pictures.Count)
      pieces.Add((new byte[_SOUND_BYTES], 0));

    return pieces;
  }

  /// <summary>Writes the header up to an empty index and returns where that one's entries belong.</summary>
  private int _WriteHeader(MemoryStream file) {
    var kept = this._video.ContainerPrivateData;
    using var usual = new MemoryStream();
    if (kept.IsEmpty) {
      XanWc3Packet.WriteChunk(usual, "_PC_"u8, [1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0]);
      XanWc3Packet.WriteChunk(usual, "SOND"u8, [3, 0, 0, 0]);
      kept = usual.ToArray();
    }

    var (hasSize, hasPalettes, indexAt) = (false, false, -1);
    void Size() {
      Span<byte> size = stackalloc byte[8];
      BinaryPrimitives.WriteInt32LittleEndian(size, this._video.Width);
      BinaryPrimitives.WriteInt32LittleEndian(size[4..], this._video.Height);
      if (!hasSize && (this._video.Width, this._video.Height) != (UsualWidth, UsualHeight))
        XanWc3Packet.WriteChunk(file, "SIZE"u8, size);
      hasSize = true;
    }

    void Palettes() {
      Size();
      if (!hasPalettes)
        foreach (var palette in this._palettes)
          XanWc3Packet.WriteChunk(file, "PALT"u8, palette.Span);
      hasPalettes = true;
    }

    void Index() {
      Palettes();
      if (indexAt >= 0)
        return;
      XanWc3Packet.WriteChunk(file, "INDX"u8, default);
      indexAt = (int)file.Length;
    }

    while (kept.Length >= XanWc3Packet.ChunkHeaderSize) {
      var chunk = kept.Span;
      var size = BinaryPrimitives.ReadUInt32BigEndian(chunk[4..]);
      if (size > kept.Length - XanWc3Packet.ChunkHeaderSize)
        throw new InvalidDataException("The header kept with the stream is damaged.");

      var content = chunk.Slice(XanWc3Packet.ChunkHeaderSize, (int)size);
      switch (BinaryPrimitives.ReadUInt32BigEndian(chunk)) {
        case Names.Palette: Palettes(); break;
        case Names.Index: Index(); break;
        case Names.Size: Size(); break;
        case Names.Version when size >= 12:
          var version = content.ToArray();
          BinaryPrimitives.WriteInt32LittleEndian(version.AsSpan(8), this._palettes.Count);
          XanWc3Packet.WriteChunk(file, chunk[..4], version);
          break;
        default: XanWc3Packet.WriteChunk(file, chunk[..4], content); break;
      }

      kept = kept[(int)Math.Min(kept.Length, XanWc3Packet.ChunkHeaderSize + size + (size & 1))..];
    }

    Index();
    return indexAt;
  }

  private bool _StatesNoBranchFirst() {
    if (this._texts.TryPeek(out var text) && text is { Time: 0, IsBehindPicture: false })
      return _BranchesOf(text.Packet) == 0;
    return this._pictures.Count > 0 ? this._pictures[0].Branches == 0 : this._sounds.Count == 0 || _BranchesOf(this._sounds[0]) == 0;
  }

  /// <summary>How many branches begin before a packet, as the reader of these films notes it.</summary>
  private static int _BranchesOf(CodedPacket packet) => packet.ContainerPrivateData is { Length: 1 } mark ? mark.Span[0] : 0;
}
