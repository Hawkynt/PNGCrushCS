using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Siff;

/// <summary>Assembles Beam Software VB, FCP and SON files from native picture and PCM packets.</summary>
[VerifiedBy(ConformanceOracle.NaGameTool)]
public sealed class SiffWriter : IVideoContainerWriter<SiffWriter> {
  private enum _Variant { Vb, Fcp, Sound }

  private static readonly CodecTag _VbTag = CodecTag.FromCharacters("VBV1");
  private static readonly CodecTag _FcpTag = CodecTag.FromCharacters("FCPK");
  private readonly _Variant _variant;
  private readonly MediaStreamInfo? _video;
  private readonly MediaStreamInfo? _audio;
  private readonly byte[] _header;
  private readonly int _version;
  private readonly bool _fcpMotion;
  private readonly bool _hasSoundHeader;
  private readonly MemoryStream _body = new();
  private readonly MemoryStream _vbPcm = new();
  private bool _hasVbPcm;
  private byte[]? _pendingFcp;
  private bool _fcpSidecar;
  private int _frames;
  private byte[]? _finished;

  private SiffWriter(IReadOnlyList<MediaStreamInfo> streams) {
    ArgumentNullException.ThrowIfNull(streams);
    if (streams.Count == 1 && streams[0].Kind == MediaStreamKind.Audio) {
      this._variant = _Variant.Sound;
      this._audio = streams[0];
      _ValidatePcm(this._audio);
      this._hasSoundHeader = !this._audio.ContainerPrivateData.IsEmpty;
      this._header = _Header(this._audio, 8);
      this._WritePcmDescription(4, 6);
      return;
    }

    if (streams.Count is < 1 or > 2 || streams[0].Kind != MediaStreamKind.Video)
      throw new NotSupportedException("SIFF needs a video stream with optional PCM, or a single PCM stream.");

    this._video = streams[0];
    this._audio = streams.Count == 2 ? streams[1] : null;
    if (this._audio != null) {
      _ValidatePcm(this._audio);
      if (this._audio.Index == this._video.Index)
        throw new ArgumentException("SIFF stream indices must be distinct.", nameof(streams));
    }

    var video = this._video;
    if (video.Width is < 1 or > ushort.MaxValue || video.Height is < 1 or > ushort.MaxValue)
      throw new NotSupportedException("SIFF dimensions must fit the 16-bit picture header.");

    if (video.Codec.EqualsIgnoringCase(_FcpTag)) {
      if (video.BitsPerPixel is not (0 or 8)
          || this._audio is { } pcm && (pcm.BitsPerSample != 8 || pcm.SampleRate != 22050 || pcm.Channels != 1))
        throw new NotSupportedException("SIFF FCP needs indexed pictures and optional 22050 Hz unsigned 8-bit mono PCM.");

      this._variant = _Variant.Fcp;
      this._header = _Header(video, 16);
      if (!video.CodecPrivateData.IsEmpty) {
        if (video.CodecPrivateData.Length != 2)
          throw new ArgumentException("SIFF FCP requires two FCHD flag bytes.", nameof(streams));

        video.CodecPrivateData.Span.CopyTo(this._header);
      }

      this._fcpMotion = (BinaryPrimitives.ReadUInt16LittleEndian(this._header) & 0x2000) != 0;
    } else {
      if (!video.Codec.EqualsIgnoringCase(_VbTag) || video.BitsPerPixel is not (0 or 8 or 16))
        throw new NotSupportedException("SIFF VB needs VBV1 indexed or RGB555 packets.");

      this._variant = _Variant.Vb;
      this._version = video.BitsPerPixel == 16 ? 2 : 1;
      this._header = _Header(video, 32);
      BinaryPrimitives.WriteUInt16LittleEndian(this._header, (ushort)this._version);
      this._WritePcmDescription(14, 12);
    }

    BinaryPrimitives.WriteUInt16LittleEndian(this._header.AsSpan(2), (ushort)video.Width);
    BinaryPrimitives.WriteUInt16LittleEndian(this._header.AsSpan(4), (ushort)video.Height);
  }

  public static string PrimaryExtension => SiffContainer.PrimaryExtension;
  public static string[] FileExtensions => SiffContainer.FileExtensions;

  public static SiffWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(metadata);
    return new(streams);
  }

  public void WritePacket(CodedPacket packet) {
    if (this._finished != null)
      throw new InvalidOperationException("The SIFF writer has finished.");

    if (this._audio is { } audio && packet.StreamIndex == audio.Index) {
      SiffContainer.PcmSampleCount(packet.Data.Length, audio.BitsPerSample, audio.Channels);
      switch (this._variant) {
        case _Variant.Sound:
          this._body.Write(packet.Data.Span);
          break;
        case _Variant.Fcp:
          this._AttachFcpAudio(packet.Data.Span);
          break;
        case _Variant.Vb:
          this._vbPcm.Write(packet.Data.Span);
          this._hasVbPcm = true;
          break;
      }

      return;
    }

    if (this._video == null || packet.StreamIndex != this._video.Index)
      throw new ArgumentException("The packet does not name a SIFF stream.", nameof(packet));

    if (this._frames + (this._pendingFcp != null ? 1 : 0) >= ushort.MaxValue)
      throw new InvalidDataException("A SIFF movie can contain at most 65535 frames.");

    if (this._variant == _Variant.Fcp) {
      SiffContainer.FcpFields(packet.Data.Span, this._fcpMotion);
      if (packet.Data.Length > ushort.MaxValue - 2)
        throw new InvalidDataException("The FCP picture exceeds the 16-bit frame length.");

      var pending = packet.Data.ToArray();
      this._FlushFcpFrame();
      this._pendingFcp = pending;
    } else
      this._WriteVbFrame(packet.Data.Span);
  }

  private void _WriteVbFrame(ReadOnlySpan<byte> picture) {
    if (picture.Length < 2)
      throw new InvalidDataException("SIFF VB frame flags are truncated.");

    var flags = BinaryPrimitives.ReadUInt16LittleEndian(picture);
    var prefix = (flags & 1) != 0 ? 6 : 2;
    if (picture.Length < prefix)
      throw new InvalidDataException("SIFF VB motion vector is truncated.");

    SiffContainer.VbDuration(picture, prefix, flags, this._version);
    if ((flags & 4) != 0 && !this._hasVbPcm)
      throw new InvalidDataException("The SIFF VB picture declares an audio chunk. Supply its PCM packet before the picture.");

    var audioLength = this._hasVbPcm ? checked((uint)(this._vbPcm.Length + 4)) : 0;
    this._WriteUInt32(checked(4u + (uint)picture.Length + audioLength));
    this._WriteUInt16((ushort)(flags | (this._hasVbPcm ? 4 : 0)));
    this._body.Write(picture[2..prefix]);
    if (this._hasVbPcm) {
      this._WriteUInt32(audioLength);
      this._vbPcm.WriteTo(this._body);
      this._vbPcm.SetLength(0);
      this._hasVbPcm = false;
    }

    this._body.Write(picture[prefix..]);
    ++this._frames;
  }

  private void _AttachFcpAudio(ReadOnlySpan<byte> pcm) {
    if (this._pendingFcp == null || this._fcpSidecar)
      throw new InvalidDataException("One FCP PCM packet may follow its picture.");

    var frame = this._pendingFcp.AsSpan();
    var (offset, length, _) = SiffContainer.FcpFields(frame, this._fcpMotion);
    if (length != 0) {
      if (!frame.Slice(offset, length).SequenceEqual(pcm))
        throw new InvalidDataException("The FCP PCM packet disagrees with the audio embedded in the picture packet.");
    } else {
      if (pcm.Length > ushort.MaxValue - 2 - frame.Length)
        throw new InvalidDataException("The FCP picture and audio exceed the 16-bit frame length.");

      var joined = new byte[frame.Length + pcm.Length];
      frame[..offset].CopyTo(joined);
      pcm.CopyTo(joined.AsSpan(offset));
      frame[offset..].CopyTo(joined.AsSpan(offset + pcm.Length));
      BinaryPrimitives.WriteUInt16LittleEndian(joined, (ushort)pcm.Length);
      this._pendingFcp = joined;
    }

    this._fcpSidecar = true;
  }

  private void _FlushFcpFrame() {
    if (this._pendingFcp is not { } picture)
      return;

    this._WriteUInt16((ushort)(picture.Length + 2));
    this._body.Write(picture);
    this._pendingFcp = null;
    this._fcpSidecar = false;
    ++this._frames;
  }

  public byte[] Finish() {
    if (this._finished != null)
      return this._finished;

    if (this._hasVbPcm)
      throw new InvalidDataException("A SIFF VB audio packet must be followed by its picture.");

    this._FlushFcpFrame();
    ReadOnlySpan<byte> type;
    switch (this._variant) {
      case _Variant.Sound:
        type = "SOUNSHDR"u8;
        if (!this._hasSoundHeader) {
          var count = SiffContainer.PcmSampleCount(checked((int)this._body.Length), this._audio!.BitsPerSample, this._audio.Channels);
          BinaryPrimitives.WriteUInt32LittleEndian(this._header, checked((uint)count));
        }

        break;
      case _Variant.Fcp:
        type = "FCPKFCHD"u8;
        this._WriteFrameCount(6);
        break;
      default:
        type = "VBV1VBHD"u8;
        this._WriteFrameCount(10);
        break;
    }

    var file = new byte[checked(28 + this._header.Length + (int)this._body.Length)];
    "SIFF"u8.CopyTo(file);
    BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(4), (uint)(file.Length - 8));
    type.CopyTo(file.AsSpan(8));
    BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(16), (uint)this._header.Length);
    this._header.CopyTo(file, 20);
    var body = file.AsSpan(20 + this._header.Length);
    "BODY"u8.CopyTo(body);
    BinaryPrimitives.WriteUInt32BigEndian(body[4..], (uint)this._body.Length);
    this._body.GetBuffer().AsSpan(0, (int)this._body.Length).CopyTo(body[8..]);
    return this._finished = file;
  }

  private void _WriteFrameCount(int offset) {
    if (this._frames == 0)
      throw new InvalidDataException("A SIFF movie needs at least one frame.");

    BinaryPrimitives.WriteUInt16LittleEndian(this._header.AsSpan(offset), (ushort)this._frames);
  }

  private void _WriteUInt16(ushort value) {
    Span<byte> bytes = stackalloc byte[2];
    BinaryPrimitives.WriteUInt16LittleEndian(bytes, value);
    this._body.Write(bytes);
  }

  private void _WriteUInt32(uint value) {
    Span<byte> bytes = stackalloc byte[4];
    BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
    this._body.Write(bytes);
  }

  private static byte[] _Header(MediaStreamInfo stream, int minimum) {
    if (stream.ContainerPrivateData.IsEmpty)
      return new byte[minimum];

    if (stream.ContainerPrivateData.Length < minimum)
      throw new ArgumentException("The original SIFF header is truncated.", nameof(stream));

    return stream.ContainerPrivateData.ToArray();
  }

  private static void _ValidatePcm(MediaStreamInfo audio) {
    if (audio.Kind != MediaStreamKind.Audio || audio.SampleRate is < 1 or > ushort.MaxValue
        || audio.Channels is not (1 or 2) || audio.BitsPerSample is not (8 or 12 or 16))
      throw new NotSupportedException("SIFF audio needs 8-, 12- or 16-bit mono or stereo PCM with a 16-bit sample rate.");

    var code = CodecTag.FromCharacters(audio.BitsPerSample switch { 8 => "U8  ", 12 => "S12L", _ => "S16L" });
    if (!audio.Codec.EqualsIgnoringCase(code) && audio.Codec != CodecTag.None
        && (audio.Codec != new CodecTag(1) || audio.BitsPerSample == 12))
      throw new NotSupportedException("The SIFF audio codec tag does not match the PCM sample layout.");
  }

  private void _WritePcmDescription(int rateOffset, int depthOffset) {
    BinaryPrimitives.WriteUInt16LittleEndian(this._header.AsSpan(rateOffset), (ushort)(this._audio?.SampleRate ?? 0));
    this._header[depthOffset] = (byte)(this._audio?.BitsPerSample ?? 0);
    var flags = this._header[depthOffset + 1] & ~1;
    this._header[depthOffset + 1] = (byte)(flags | (this._audio?.Channels == 2 ? 1 : 0));
  }
}
