using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Etv;

/// <summary>Disney Hercules ETV: one-second PCM blocks interleaved with opaque RNC video pictures.</summary>
[FormatMimeType("video/x-etv")]
public sealed class EtvContainer : IVideoContainerReader<EtvContainer> {

  internal const int HeaderSize = 840;
  internal const int MaxSeconds = 200;
  internal static readonly CodecTag VideoCodec = CodecTag.FromCharacters("etv ");

  private readonly ReadOnlyMemory<byte> _data;
  private readonly int _width, _height, _frames, _fps, _channels, _sampleRate, _bits, _audioBytes;

  private EtvContainer(ReadOnlyMemory<byte> data) {
    if (!MatchesSignature(data.Span).GetValueOrDefault() || data.Length < HeaderSize)
      throw new InvalidDataException("ETV signature or 840-byte header is missing.");
    this._data = data;
    this._width = ReadWord(data, 4);
    this._height = ReadWord(data, 8);
    this._frames = ReadWord(data, 12);
    this._fps = ReadWord(data, 16);
    this._channels = ReadWord(data, 20);
    this._sampleRate = ReadWord(data, 24);
    this._bits = ReadWord(data, 28);
    if (this._width <= 0 || this._height <= 0 || this._frames < 0 || this._fps <= 0
        || this._frames > (long)this._fps * MaxSeconds)
      throw new InvalidDataException("ETV picture geometry, rate or frame count is invalid.");
    this._audioBytes = AudioBytes(this._channels, this._sampleRate, this._bits);
  }

  internal static int ReadWord(ReadOnlyMemory<byte> data, int offset)
    => BinaryPrimitives.ReadInt32LittleEndian(data.Span[offset..]);

  internal static int AudioBytes(int channels, int rate, int bits) {
    if (channels == 0)
      return 0;
    if (channels < 0 || rate <= 0 || channels > ushort.MaxValue || bits is not (8 or 16))
      throw new NotSupportedException("ETV requires positive PCM geometry and 8-bit or 16-bit samples.");
    var align = (long)channels * (bits / 8);
    var size = align * rate;
    if (align > ushort.MaxValue || size > int.MaxValue)
      throw new InvalidDataException("ETV PCM block is too large.");
    return (int)size;
  }

  internal static void ValidatePicture(ReadOnlyMemory<byte> picture) {
    if (picture.Length < 5 || (picture.Span[0] != 0 && picture.Length < 5 + 768 + 8192))
      throw new InvalidDataException("ETV picture header or palette/noise table is truncated.");
  }

  public static string PrimaryExtension => ".etv";
  public static string[] FileExtensions => [".etv"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= 4 && header[..4].SequenceEqual("ETV\n"u8) ? true : null;

  public static EtvContainer FromSpan(ReadOnlySpan<byte> data) => new(data.ToArray());

  public static EtvContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return new(data);
  }

  public static EtvContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(EtvContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var video = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = VideoCodec, CodecId = "etv",
      Width = container._width, Height = container._height, BitsPerPixel = 8,
      TimeBase = new(1, container._fps), FrameRate = new(container._fps, 1),
      DeclaredFrameCount = container._frames,
      ContainerPrivateData = container._data.Slice(20, HeaderSize - 20),
    };
    if (container._channels == 0)
      return [video];

    var wave = new byte[16];
    BinaryPrimitives.WriteUInt16LittleEndian(wave, 1);
    BinaryPrimitives.WriteUInt16LittleEndian(wave.AsSpan(2), (ushort)container._channels);
    BinaryPrimitives.WriteInt32LittleEndian(wave.AsSpan(4), container._sampleRate);
    BinaryPrimitives.WriteInt32LittleEndian(wave.AsSpan(8), container._audioBytes);
    BinaryPrimitives.WriteUInt16LittleEndian(wave.AsSpan(12), (ushort)(container._channels * (container._bits / 8)));
    BinaryPrimitives.WriteUInt16LittleEndian(wave.AsSpan(14), (ushort)container._bits);
    return [video, new() {
      Index = 1, Kind = MediaStreamKind.Audio, Codec = new(1),
      TimeBase = new(1, container._sampleRate), SampleRate = container._sampleRate,
      Channels = container._channels, BitsPerSample = container._bits, CodecPrivateData = wave,
    }];
  }

  public static VideoMetadata Metadata(EtvContainer container) {
    var streams = Streams(container);
    var metadata = new MediaStreamMetadata[streams.Count];
    for (var i = 0; i < streams.Count; ++i)
      metadata[i] = new(streams[i].Index, streams[i].Kind, streams[i].Codec);
    return new() { Streams = metadata, Duration = new Rational(1, container._fps).Scale(container._frames) };
  }

  public static IEnumerable<CodedPacket> ReadPackets(EtvContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var data = container._data;
    var at = HeaderSize;
    var frame = 0;
    for (var second = 0; frame < container._frames; ++second) {
      var size = ReadWord(data, 40 + second * 4);
      if (size <= 0 || size > int.MaxValue - at)
        throw new InvalidDataException("ETV second-block size is invalid.");
      var end = at + size;
      if (container._audioBytes != 0) {
        if (container._audioBytes > end - at || container._audioBytes > data.Length - at)
          throw new InvalidDataException("ETV PCM block is truncated.");
        var timestamp = (long)second * container._sampleRate;
        yield return new(1, data.Slice(at, container._audioBytes), timestamp, timestamp, container._sampleRate, true);
        at += container._audioBytes;
      }

      var count = Math.Min(container._fps, container._frames - frame);
      for (var i = 0; i < count; ++i, ++frame) {
        if (end - at < 4 || data.Length - at < 4)
          throw new InvalidDataException("ETV picture size is truncated.");
        var chunk = ReadWord(data, at);
        if (chunk < 9 || chunk > end - at || chunk > data.Length - at)
          throw new InvalidDataException("ETV picture crosses a second boundary or the end of the file.");
        var picture = data.Slice(at + 4, chunk - 4);
        ValidatePicture(picture);
        yield return new(0, picture, frame, frame, 1);
        at += chunk;
      }

      if (at != end)
        throw new InvalidDataException("ETV second-block size disagrees with its picture count.");
    }

    if (at != data.Length)
      throw new InvalidDataException("ETV contains bytes after its declared pictures.");
  }

  public static IEnumerable<CodedPacket> ReadPackets(EtvContainer container, int streamIndex) {
    foreach (var packet in ReadPackets(container))
      if (packet.StreamIndex == streamIndex)
        yield return packet;
  }
}

/// <summary>Remuxes already coded ETV pictures and PCM without re-encoding.</summary>
/// <remarks>No external tool has verified this writer yet.</remarks>
[VerifiedBy()]
public sealed class EtvWriter : IVideoContainerWriter<EtvWriter> {

  private readonly MemoryStream _output = new();
  private readonly byte[] _header = new byte[EtvContainer.HeaderSize];
  private readonly int _fps, _audioBytes, _sampleRate;
  private int _frames, _secondStart = EtvContainer.HeaderSize;
  private bool _audioWritten, _finished;

  private EtvWriter(IReadOnlyList<MediaStreamInfo> streams) {
    ArgumentNullException.ThrowIfNull(streams);
    if (streams.Count is < 1 or > 2 || streams[0].Index != 0 || streams[0].Kind != MediaStreamKind.Video
        || !streams[0].Codec.EqualsIgnoringCase(EtvContainer.VideoCodec))
      throw new NotSupportedException("ETV needs coded etv video at stream zero and optionally PCM audio at stream one.");
    var video = streams[0];
    var rate = video.FrameRate;
    if (video.Width <= 0 || video.Height <= 0 || rate.Denominator != 1
        || rate.Numerator is <= 0 or > int.MaxValue || video.TimeBase != new Rational(1, rate.Numerator))
      throw new NotSupportedException("ETV requires positive dimensions and an integer picture rate with matching time base.");
    this._fps = (int)rate.Numerator;
    if (!video.ContainerPrivateData.IsEmpty) {
      if (video.ContainerPrivateData.Length != EtvContainer.HeaderSize - 20)
        throw new NotSupportedException("ETV stream private data must contain the audio geometry, two unknown words and size table.");
      video.ContainerPrivateData.Span.CopyTo(this._header.AsSpan(20));
    }
    "ETV\n"u8.CopyTo(this._header);
    this._SetWord(4, video.Width);
    this._SetWord(8, video.Height);
    this._SetWord(16, this._fps);
    if (streams.Count == 2) {
      var audio = streams[1];
      if (audio.Index != 1 || audio.Kind != MediaStreamKind.Audio || audio.Codec != new CodecTag(1)
          || audio.Channels <= 0 || audio.TimeBase != new Rational(1, audio.SampleRate)
          || !audio.ContainerPrivateData.IsEmpty)
        throw new NotSupportedException("ETV audio must be PCM with a sample-based time base.");
      this._audioBytes = EtvContainer.AudioBytes(audio.Channels, audio.SampleRate, audio.BitsPerSample);
      this._sampleRate = audio.SampleRate;
      this._SetWord(20, audio.Channels);
      this._SetWord(24, audio.SampleRate);
      this._SetWord(28, audio.BitsPerSample);
    }

    if (streams.Count == 1)
      this._SetWord(20, 0); // Retain otherwise unused rate and bit depth from the original header.
    this._output.Write(this._header);
  }

  public static string PrimaryExtension => ".etv";
  public static string[] FileExtensions => [".etv"];

  public static EtvWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(metadata);
    return new(streams);
  }

  private void _SetWord(int offset, int value)
    => BinaryPrimitives.WriteInt32LittleEndian(this._header.AsSpan(offset), value);

  private void _CloseSecond() {
    var second = (this._frames - 1) / this._fps;
    var end = checked((int)this._output.Length);
    this._SetWord(40 + second * 4, end - this._secondStart);
    this._secondStart = end;
    this._audioWritten = false;
  }

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("The ETV writer has already finished.");
    if (this._frames == int.MaxValue || this._frames / this._fps >= EtvContainer.MaxSeconds)
      throw new InvalidDataException("ETV has no remaining picture slots.");
    if (!packet.ContainerPrivateData.IsEmpty || packet.FragmentOffsets != null)
      throw new NotSupportedException("ETV cannot represent additional packet framing.");
    if (packet.StreamIndex == 1) {
      var timestamp = (long)(this._frames / this._fps) * this._sampleRate;
      if (this._audioBytes == 0 || this._audioWritten || this._frames % this._fps != 0
          || packet.Data.Length != this._audioBytes || packet.PresentationTimestamp != timestamp
          || (packet.DecodeTimestamp != null && packet.DecodeTimestamp != timestamp)
          || (packet.Duration != null && packet.Duration != this._sampleRate))
        throw new InvalidDataException("ETV requires one full, correctly timed PCM block before each second of video.");
      this._output.Write(packet.Data.Span);
      this._audioWritten = true;
      return;
    }

    if (packet.StreamIndex != 0 || (this._audioBytes != 0 && !this._audioWritten)
        || packet.PresentationTimestamp != this._frames
        || (packet.DecodeTimestamp != null && packet.DecodeTimestamp != this._frames)
        || (packet.Duration != null && packet.Duration != 1))
      throw new InvalidDataException("ETV requires consecutive pictures following their second's PCM block.");
    EtvContainer.ValidatePicture(packet.Data);
    Span<byte> size = stackalloc byte[4];
    BinaryPrimitives.WriteInt32LittleEndian(size, checked(packet.Data.Length + 4));
    this._output.Write(size);
    this._output.Write(packet.Data.Span);
    ++this._frames;
    if (this._frames % this._fps == 0)
      this._CloseSecond();
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("The ETV writer has already finished.");
    if (this._frames % this._fps != 0)
      this._CloseSecond();
    else if (this._audioWritten)
      throw new InvalidDataException("ETV cannot end with a PCM block lacking pictures.");
    this._finished = true;
    this._SetWord(12, this._frames);
    this._output.Position = 0;
    this._output.Write(this._header);
    return this._output.ToArray();
  }
}
