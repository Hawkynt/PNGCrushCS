using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;
using FileFormat.Mpeg4Video;

namespace FileFormat.Iv8;

/// <summary>Read-only IndigoVision 8000 recording: fragmented MPEG-4 Part 2 video with a 90 kHz clock.</summary>
/// <remarks>
/// Record framing converted from FFmpeg's LGPL-2.1-or-later iv8.c (Michael Niedermayer, 2009).
/// The observed opening signature is the only supported automatic probe. No audio codec, native
/// index or writer is documented; type 0x0102 is skipped as in the reference implementation.
/// </remarks>
[FormatDetectionPriority(0)]
[FormatMimeType("video/x-iv8")]
public sealed class Iv8Container : IVideoContainerReader<Iv8Container> {

  private const int _HEADER_SIZE = 16;
  private const ushort _VIDEO = 0x0101;
  private const ushort _SKIPPED = 0x0102;
  private const ushort _END_FRAME = 0x0080;
  private static readonly CodecTag _Codec = CodecTag.FromCharacters("mp4v");

  private Iv8Container(ReadOnlyMemory<byte> data) => this.Data = data;

  /// <summary>The recording bytes, retained for lazy packet enumeration.</summary>
  public ReadOnlyMemory<byte> Data { get; }

  public static string PrimaryExtension => ".iv8";
  public static string[] FileExtensions => [".iv8"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.StartsWith((ReadOnlySpan<byte>)[0x01, 0x01, 0x03, 0xB8, 0x80, 0x60]) ? true : null;

  public static Iv8Container FromSpan(ReadOnlySpan<byte> data) => _Open(data.ToArray());

  public static Iv8Container FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return _Open(data);
  }

  public static Iv8Container FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(Iv8Container container) {
    ArgumentNullException.ThrowIfNull(container);
    var width = 0;
    var height = 0;
    var rate = Rational.Unknown;
    foreach (var packet in ReadPackets(container)) {
      if (Mpeg4VideoReader.LooksLikeByteStream(packet.Data.Span)) {
        var stream = Mpeg4VideoContainer.Streams(Mpeg4VideoContainer.FromSpan(packet.Data.Span))[0];
        width = stream.Width;
        height = stream.Height;
        rate = stream.FrameRate;
      }

      break;
    }

    return [new() {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = _Codec,
      CodecId = "mp4v",
      TimeBase = new Rational(1, 90000),
      FrameRate = rate,
      Width = width,
      Height = height,
    }];
  }

  public static VideoMetadata Metadata(Iv8Container container) {
    ArgumentNullException.ThrowIfNull(container);
    return new() { Streams = [new(0, MediaStreamKind.Video, _Codec)] };
  }

  public static IEnumerable<CodedPacket> ReadPackets(Iv8Container container) {
    ArgumentNullException.ThrowIfNull(container);
    var data = container.Data;
    var position = 0;
    var fragments = new List<ReadOnlyMemory<byte>>();
    var frameLength = 0;
    long pts = 0;

    while (position < data.Length) {
      if (!_TryReadHeader(data.Span[position..], out var header)) {
        // A recording cut off inside its last record ends there, dropping the unfinished frame.
        if (_IsCutOffRecord(data.Span[position..]))
          yield break;

        fragments.Clear();
        frameLength = 0;
        var recovered = _FindFrameStart(data.Span, position + 1);
        if (recovered < 0)
          throw new InvalidDataException($"Malformed or truncated IV8 record at offset {position}.");
        position = recovered;
        continue;
      }

      var payload = data.Slice(position + _HEADER_SIZE, header.PayloadLength);
      position += _HEADER_SIZE + header.PayloadLength;
      if (header.Type == _SKIPPED)
        continue;

      if (fragments.Count == 0)
        pts = header.Pts;
      fragments.Add(payload);
      frameLength += payload.Length;

      if ((header.Flags & _END_FRAME) == 0)
        continue;

      ReadOnlyMemory<byte> frame = fragments[0];
      int[]? offsets = null;
      if (fragments.Count > 1) {
        var bytes = new byte[frameLength];
        offsets = new int[fragments.Count];
        var offset = 0;
        for (var i = 0; i < fragments.Count; ++i) {
          offsets[i] = offset;
          fragments[i].CopyTo(bytes.AsMemory(offset));
          offset += fragments[i].Length;
        }

        frame = bytes;
      }

      var key = false;
      foreach (var vop in Mpeg4VideoReader.Split(frame)) {
        key = vop.IsKeyFrame;
        break;
      }

      fragments.Clear();
      frameLength = 0;
      yield return new(0, frame, PresentationTimestamp: pts, IsKeyFrame: key, FragmentOffsets: offsets);
    }

    // Fragments without the end-of-frame record are what a recording cut off mid-frame leaves; the
    // unfinished picture is dropped, as FFmpeg flags its copy of it corrupt.
  }

  public static IEnumerable<CodedPacket> ReadPackets(Iv8Container container, int streamIndex)
    => streamIndex == 0 ? ReadPackets(container) : [];

  private static Iv8Container _Open(ReadOnlyMemory<byte> data) {
    if (!_TryReadHeader(data.Span, out var header) || header.Type != _VIDEO)
      throw new InvalidDataException("Invalid or truncated opening IV8 video record.");

    return new(data);
  }

  private static bool _TryReadHeader(ReadOnlySpan<byte> data, out _RecordHeader header) {
    header = default;
    if (data.Length < _HEADER_SIZE)
      return false;

    var type = BinaryPrimitives.ReadUInt16BigEndian(data);
    var length = BinaryPrimitives.ReadUInt16BigEndian(data[2..]) - 12;
    if (type is not (_VIDEO or _SKIPPED) || length <= 0 || length > data.Length - _HEADER_SIZE)
      return false;

    header = new(type, length, BinaryPrimitives.ReadUInt16BigEndian(data[4..]),
      BinaryPrimitives.ReadInt32BigEndian(data[8..]));
    return true;
  }

  private static bool _IsCutOffRecord(ReadOnlySpan<byte> rest) {
    if (rest.Length < 4)
      return true;

    var type = BinaryPrimitives.ReadUInt16BigEndian(rest);
    var length = BinaryPrimitives.ReadUInt16BigEndian(rest[2..]) - 12;
    return type is _VIDEO or _SKIPPED && length > 0 && length > rest.Length - _HEADER_SIZE;
  }

  private static int _FindFrameStart(ReadOnlySpan<byte> data, int start) {
    for (var i = start; i <= data.Length - _HEADER_SIZE - 4; ++i) {
      if (data[i] != 1 || data[i + 1] != 1)
        continue;
      if (_TryReadHeader(data[i..], out var header)
          && (header.Flags & ~_END_FRAME) == 0x8060
          && Mpeg4VideoReader.IsValidPacketStart(data.Slice(i + _HEADER_SIZE, header.PayloadLength)))
        return i;
    }

    return -1;
  }

  private readonly record struct _RecordHeader(ushort Type, int PayloadLength, ushort Flags, int Pts);
}
