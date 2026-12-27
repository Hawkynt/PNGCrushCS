using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;

namespace FileFormat.Mlv;

/// <summary>Writes MLV v2.0 as one recording file or split into numbered parts, preserving original coded packets.</summary>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class MlvWriter : IVideoContainerWriter<MlvWriter> {

  private readonly MemoryStream _output = new();
  private readonly byte[] _header;
  private readonly MediaStreamInfo[] _streams;
  private readonly ushort _videoClass;
  private readonly ushort _audioClass;
  private readonly Rational _fps;
  private uint _videoCount;
  private uint _audioCount;
  private bool _finished;
  private readonly List<(long Offset, int Length, bool Video)> _frames = [];
  private readonly long _preambleLength;

  private MlvWriter(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(streams);
    ArgumentNullException.ThrowIfNull(metadata);
    if (streams.Count is < 1 or > 2 || streams.Where((s, i) => s.Index != i).Any())
      throw new NotSupportedException("MLV requires one video and/or one audio stream with consecutive indices.");

    var video = streams.FirstOrDefault(s => s.Kind == MediaStreamKind.Video);
    var audio = streams.FirstOrDefault(s => s.Kind == MediaStreamKind.Audio);
    if ((video == null ? 0 : 1) + (audio == null ? 0 : 1) != streams.Count
        || video is { Index: not 0 })
      throw new NotSupportedException("MLV can carry one video stream followed by one audio stream, not additional tracks.");

    this._streams = streams.ToArray();
    foreach (var stream in streams)
      if (!stream.TimeBase.IsKnown || stream.TimeBase.Numerator is <= 0 or > uint.MaxValue
          || stream.TimeBase.Denominator is <= 0 or > uint.MaxValue)
        throw new NotSupportedException("MLV requires a positive time base with 32-bit terms.");

    this._fps = video == null ? new(0, 1) : video.FrameRate.IsKnown ? video.FrameRate
      : new(video.TimeBase.Denominator, video.TimeBase.Numerator);
    if (video != null && (this._fps.Numerator is <= 0 or > uint.MaxValue || this._fps.Denominator is <= 0 or > uint.MaxValue))
      throw new NotSupportedException("MLV requires a positive frame rate with 32-bit terms.");

    var template = streams[0].ContainerPrivateData;
    if (streams.Skip(1).Any(s => !s.ContainerPrivateData.IsEmpty))
      throw new NotSupportedException("MLV auxiliary blocks must be carried by the first stream.");

    if (!template.IsEmpty) {
      var original = MlvContainer._ReadHeader(template.Span);
      if ((original.VideoClass != 0) != (video != null) || (original.AudioClass != 0) != (audio != null)
          || (video != null && MlvContainer.VideoCodec(original.VideoClass) != video.Codec))
        throw new NotSupportedException("MLV preserved headers do not describe the supplied streams.");
      this._videoClass = original.VideoClass;
      this._audioClass = original.AudioClass;
      this._header = template[..original.Size].ToArray();
      this._output.Write(this._header);
      var hasRaw = false;
      var hasWave = false;
      foreach (var block in MlvContainer.Blocks(template[original.Size..])) {
        if (block.Type is "MLVI" or "VIDF" or "AUDF")
          throw new InvalidDataException("MLV stream-private data contains a packet or another recording header.");
        if (block.Type == "RAWI") {
          if (video == null || block.Data.Length < 180
              || MlvContainer.U16(block.Data.Span, 16) != video.Width
              || MlvContainer.U16(block.Data.Span, 18) != video.Height
              || MlvContainer.I32(block.Data.Span, 44) != video.BitsPerPixel)
            throw new InvalidDataException("Preserved RAWI does not match the MLV video stream.");
          hasRaw = true;
        }
        if (block.Type == "WAVI") {
          if (audio == null || block.Data.Length < 32
              || MlvContainer.I32(block.Data.Span, 20) != audio.SampleRate
              || MlvContainer.U16(block.Data.Span, 18) != audio.Channels
              || MlvContainer.U16(block.Data.Span, 30) != audio.BitsPerSample)
            throw new InvalidDataException("Preserved WAVI does not match the MLV audio stream.");
          hasWave = true;
        }
        if (block.Type is not ("NULL" or "XREF"))
          this._output.Write(block.Data.Span);
      }

      if ((this._videoClass & 0x0f) == 1 && !hasRaw)
        throw new InvalidDataException("MLV RAW video is missing its preserved RAWI block.");
      if ((this._audioClass & 0x7f) == 1 && !hasWave)
        throw new InvalidDataException("MLV WAVE audio is missing its preserved WAVI block.");
    } else {
      this._videoClass = video == null ? (ushort)0
        : video.Codec == MlvContainer.RawCodec ? (ushort)1
        : video.Codec == MlvContainer.Lj92Codec ? (ushort)0x21
        : throw new NotSupportedException($"New MLV video must be packed RAW or LJ92, not {video.Codec}.");
      this._audioClass = audio == null ? (ushort)0 : (ushort)1;
      this._header = _Block("MLVI", 52, 0);
      "v2.0\0"u8.CopyTo(this._header.AsSpan(8));
      _U64(this._header, 16, BinaryPrimitives.ReadUInt64LittleEndian(Guid.NewGuid().ToByteArray()));
      this._output.Write(this._header);
      if (video != null)
        this._output.Write(_RawInfo(video));
      if (audio != null)
        this._output.Write(_WaveInfo(audio));
      if (!string.IsNullOrEmpty(metadata.Title)) {
        var title = System.Text.Encoding.UTF8.GetBytes(metadata.Title);
        var info = _Block("INFO", checked(17 + title.Length), 0);
        title.CopyTo(info, 16);
        this._output.Write(info);
      }
    }
    this._preambleLength = this._output.Length;
  }

  public static string PrimaryExtension => MlvContainer.PrimaryExtension;
  public static string[] FileExtensions => MlvContainer.FileExtensions;

  public static MlvWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata)
    => new(streams, metadata);

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("The MLV writer has already been finished.");
    if ((uint)packet.StreamIndex >= (uint)this._streams.Length)
      throw new InvalidDataException($"MLV has no stream {packet.StreamIndex}.");
    var stream = this._streams[packet.StreamIndex];
    var video = stream.Kind == MediaStreamKind.Video;
    var minimum = video ? 32 : 24;
    var frameCount = video ? this._videoCount : this._audioCount;
    if (frameCount == uint.MaxValue)
      throw new InvalidDataException("MLV frame count exceeds its 32-bit field.");

    byte[] prefix;
    if (!packet.ContainerPrivateData.IsEmpty) {
      var original = packet.ContainerPrivateData.Span;
      if (original.Length < minimum || !original[..4].SequenceEqual(video ? "VIDF"u8 : "AUDF"u8)
          || MlvContainer.U32(original, minimum - 4) != original.Length - minimum)
        throw new InvalidDataException("MLV packet has invalid preserved framing.");
      prefix = original.ToArray();
    } else {
      prefix = _Block(video ? "VIDF" : "AUDF", minimum, 0);
      var pts = packet.PresentationTimestamp;
      var time = pts is { } value
        ? (Int128)value * stream.TimeBase.Numerator * 1_000_000 / stream.TimeBase.Denominator
        : video ? (Int128)frameCount * this._fps.Denominator * 1_000_000 / this._fps.Numerator
        : throw new InvalidDataException("MLV audio packets need timestamps.");
      if (time < 0 || time > ulong.MaxValue)
        throw new InvalidDataException("MLV packet timestamp is outside the unsigned 64-bit hardware clock.");
      _U64(prefix, 8, (ulong)time);

      var number = video && pts.HasValue
        ? (Int128)pts.Value * stream.TimeBase.Numerator * this._fps.Numerator
          / ((Int128)stream.TimeBase.Denominator * this._fps.Denominator)
        : frameCount;
      if (number < 0 || number > uint.MaxValue)
        throw new InvalidDataException("MLV packet frame number is outside its 32-bit field.");
      _U32(prefix, 16, (uint)number);
    }

    if (video && this._videoClass == 1) {
      var minimumBytes = ((long)stream.Width * stream.Height * stream.BitsPerPixel + 7) / 8;
      if (minimumBytes <= 0 || packet.Data.Length < minimumBytes)
        throw new InvalidDataException($"MLV packed RAW frame needs at least {minimumBytes} bytes.");
    }

    if ((long)prefix.Length + packet.Data.Length > uint.MaxValue)
      throw new InvalidDataException("MLV packet exceeds the 32-bit block size.");
    if (this._output.Length + prefix.Length + packet.Data.Length > int.MaxValue)
      throw new NotSupportedException("MLV output exceeds the single byte-array container API's size limit.");

    _U32(prefix, 4, (uint)((long)prefix.Length + packet.Data.Length));
    this._frames.Add((this._output.Length, prefix.Length + packet.Data.Length, video));
    this._output.Write(prefix);
    this._output.Write(packet.Data.Span);
    if (video)
      ++this._videoCount;
    else
      ++this._audioCount;
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("The MLV writer has already been finished.");
    this._finished = true;
    this._output.Position = 0;
    this._output.Write(this._PartHeader(0, 1, this._videoCount, this._audioCount));
    return this._output.ToArray();
  }

  /// <summary>Finishes the recording split the way Magic Lantern splits at the FAT32 file-size limit.</summary>
  /// <param name="partLimit">The largest size of one file in bytes; Magic Lantern uses 4 GiB - 1.</param>
  /// <returns>The files in order: the primary <c>.MLV</c>, then <c>.M00</c>, <c>.M01</c> and so on (see <see cref="PartPath"/>).</returns>
  /// <remarks>
  /// Every file begins with an MLVI header that carries the recording's GUID, its part number, the
  /// number of parts and the video and audio frame counts of that file. The format and metadata blocks
  /// are written once, in the primary file, as Magic Lantern writes them; frames are split at block
  /// boundaries and never across files.
  /// </remarks>
  public IReadOnlyList<byte[]> FinishSpanned(long partLimit) {
    if (this._finished)
      throw new InvalidOperationException("The MLV writer has already been finished.");
    var ranges = new List<(int First, int Count, long Bytes)>();
    var first = 0;
    var size = this._preambleLength;
    for (var i = 0; i < this._frames.Count; ++i) {
      var length = this._frames[i].Length;
      if (size + length > partLimit && i > first) {
        ranges.Add((first, i - first, size));
        first = i;
        size = this._header.Length;
      }
      if (size + length > partLimit)
        throw new ArgumentOutOfRangeException(nameof(partLimit), $"An MLV part of {partLimit} bytes cannot hold its headers and one frame.");
      size += length;
    }
    if (size > partLimit)
      throw new ArgumentOutOfRangeException(nameof(partLimit), $"An MLV part of {partLimit} bytes cannot hold the recording's headers.");
    ranges.Add((first, this._frames.Count - first, size));
    if (ranges.Count > 100)
      throw new NotSupportedException("MLV numbers at most 100 sibling files, .M00 to .M99.");
    this._finished = true;

    var output = this._output.GetBuffer();
    var parts = new byte[ranges.Count][];
    for (var p = 0; p < ranges.Count; ++p) {
      var (start, count, bytes) = ranges[p];
      var frames = this._frames.GetRange(start, count);
      var part = parts[p] = new byte[bytes];
      var header = this._PartHeader(p, ranges.Count, (uint)frames.Count(f => f.Video), (uint)frames.Count(f => !f.Video));
      header.CopyTo(part, 0);
      var at = header.Length;
      if (p == 0) {
        output.AsSpan(header.Length, (int)this._preambleLength - header.Length).CopyTo(part.AsSpan(at));
        at = (int)this._preambleLength;
      }
      foreach (var (offset, length, _) in frames) {
        output.AsSpan((int)offset, length).CopyTo(part.AsSpan(at));
        at += length;
      }
    }
    return parts;
  }

  /// <summary>The file name of a recording part: the primary file for part 0, else <c>.M00</c> to <c>.M99</c>.</summary>
  public static string PartPath(string primaryPath, int part) {
    ArgumentNullException.ThrowIfNull(primaryPath);
    if (part is < 0 or > 100)
      throw new ArgumentOutOfRangeException(nameof(part), "MLV recordings have a primary file and at most 100 siblings.");
    if (part == 0)
      return primaryPath;
    var extension = Path.GetExtension(primaryPath);
    var letter = extension.Length > 1 && char.IsLower(extension[1]) ? 'm' : 'M';
    return Path.ChangeExtension(primaryPath, $"{letter}{part - 1:D2}");
  }

  private byte[] _PartHeader(int number, int count, uint videoFrames, uint audioFrames) {
    var header = (byte[])this._header.Clone();
    _U16(header, 24, (ushort)number);
    _U16(header, 26, (ushort)count);
    _U16(header, 32, this._videoClass);
    _U16(header, 34, this._audioClass);
    _U32(header, 36, videoFrames);
    _U32(header, 40, audioFrames);
    _U32(header, 44, (uint)this._fps.Numerator);
    _U32(header, 48, (uint)this._fps.Denominator);
    return header;
  }

  internal static byte[] _RawInfo(MediaStreamInfo stream) {
    if (stream.Width is <= 0 or > ushort.MaxValue || stream.Height is <= 0 or > ushort.MaxValue
        || stream.BitsPerPixel is not (10 or 12 or 14 or 16))
      throw new NotSupportedException("MLV RAWI requires 16-bit dimensions and 10-, 12-, 14- or 16-bit Bayer samples.");

    if (!stream.CodecPrivateData.IsEmpty) {
      var info = stream.CodecPrivateData.Span;
      if (info.Length < 180 || !info[..4].SequenceEqual("RAWI"u8)
          || MlvContainer.U32(info, 4) != info.Length || MlvContainer.U16(info, 16) != stream.Width
          || MlvContainer.U16(info, 18) != stream.Height || MlvContainer.I32(info, 44) != stream.BitsPerPixel)
        throw new InvalidDataException("MLV RAWI codec-private data does not match the stream.");
      return info.ToArray();
    }

    var rowBits = (long)stream.Width * stream.BitsPerPixel;
    if (rowBits % 16 != 0 || rowBits / 8 * stream.Height > int.MaxValue)
      throw new NotSupportedException("New packed MLV RAW rows must contain whole 16-bit words and fit the 32-bit frame size.");

    var block = _Block("RAWI", 180, 0);
    _U16(block, 16, (ushort)stream.Width);
    _U16(block, 18, (ushort)stream.Height);
    _U32(block, 20, 1); // raw API version
    _U32(block, 28, (uint)stream.Height);
    _U32(block, 32, (uint)stream.Width);
    _U32(block, 36, (uint)(rowBits / 8));
    _U32(block, 40, (uint)(rowBits / 8 * stream.Height));
    _U32(block, 44, (uint)stream.BitsPerPixel);
    _U32(block, 52, (1u << stream.BitsPerPixel) - 1);
    _U32(block, 64, (uint)stream.Width);
    _U32(block, 68, (uint)stream.Height);
    _U32(block, 80, (uint)stream.Height);
    _U32(block, 84, (uint)stream.Width);
    _U32(block, 92, 1); // exposure bias denominator
    _U32(block, 96, 0x02010100); // RGGB
    _U32(block, 100, 21); // D65
    for (var i = 0; i < 9; ++i) {
      _U32(block, 104 + i * 8, i % 4 == 0 ? 1u : 0u);
      _U32(block, 108 + i * 8, 1);
    }
    return block;
  }

  private static byte[] _WaveInfo(MediaStreamInfo stream) {
    if (stream.Codec.Value is not (1 or 6 or 7) || stream.Channels is <= 0 or > ushort.MaxValue
        || stream.SampleRate <= 0 || stream.BitsPerSample is not (8 or 16 or 24 or 32))
      throw new NotSupportedException("New MLV WAVI requires PCM, A-law or mu-law with valid audio geometry.");
    var align = (long)stream.Channels * stream.BitsPerSample / 8;
    var bytesPerSecond = align * stream.SampleRate;
    if (align > ushort.MaxValue || bytesPerSecond > uint.MaxValue || (stream.Codec.Value != 1 && stream.BitsPerSample != 8))
      throw new NotSupportedException("MLV WAVI audio geometry does not fit its WAVEFORMAT fields.");
    var block = _Block("WAVI", 32, 0);
    _U16(block, 16, (ushort)stream.Codec.Value);
    _U16(block, 18, (ushort)stream.Channels);
    _U32(block, 20, (uint)stream.SampleRate);
    _U32(block, 24, (uint)bytesPerSecond);
    _U16(block, 28, (ushort)align);
    _U16(block, 30, (ushort)stream.BitsPerSample);
    return block;
  }

  private static byte[] _Block(string type, int size, ulong timestamp) {
    var block = new byte[size];
    System.Text.Encoding.ASCII.GetBytes(type).CopyTo(block, 0);
    _U32(block, 4, (uint)size);
    _U64(block, 8, timestamp);
    return block;
  }

  private static void _U16(Span<byte> data, int offset, ushort value) => BinaryPrimitives.WriteUInt16LittleEndian(data[offset..], value);
  private static void _U32(Span<byte> data, int offset, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(data[offset..], value);
  private static void _U64(Span<byte> data, int offset, ulong value) => BinaryPrimitives.WriteUInt64LittleEndian(data[offset..], value);
}
