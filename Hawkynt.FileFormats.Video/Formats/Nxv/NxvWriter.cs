using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Nxv;

/// <summary>Writes NXV packets into a recording with its original header and block trailers.</summary>
public sealed class NxvWriter : IVideoContainerWriter<NxvWriter> {

  private readonly MemoryStream _output = new();
  private readonly int _videoIndex;
  private readonly int _audioIndex;
  private readonly int _fixedPictureSize;
  private uint _sequence;
  private ushort _pendingPictureSize;
  private bool _finished;

  private NxvWriter(MediaStreamInfo video, MediaStreamInfo audio) {
    var template = NxvContainer.FromSpan(video.ContainerPrivateData.Span);
    var layout = NxvContainer.Streams(template)[0];
    if (layout.CodecId != video.CodecId || layout.Width != video.Width || layout.Height != video.Height)
      throw new InvalidDataException("NXV template header and video stream describe different layouts.");

    this._fixedPictureSize = template.PictureSize;
    this._videoIndex = video.Index;
    this._audioIndex = audio.Index;
    this._output.Write(video.ContainerPrivateData.Span);
  }

  public static string PrimaryExtension => NxvContainer.PrimaryExtension;
  public static string[] FileExtensions => NxvContainer.FileExtensions;

  /// <summary>Creates a version 1.0.0 recording with the NXVBuilder framing.</summary>
  /// <param name="width">Display width in pixels.</param>
  /// <param name="height">Display height in pixels.</param>
  /// <param name="audioBlocksPerPicture">One, two or four 500-byte audio blocks per picture.</param>
  /// <param name="pictures">Big-endian RGB565 pictures in display order.</param>
  /// <param name="audio">MP3 bytes, including any WAVE framing.</param>
  /// <remarks>A partial final audio interval is padded. Output ends when either input is exhausted.</remarks>
  public static byte[] WriteRgb565(int width, int height, int audioBlocksPerPicture,
    IReadOnlyList<ReadOnlyMemory<byte>> pictures, ReadOnlySpan<byte> audio) {
    ArgumentNullException.ThrowIfNull(pictures);
    if (width is < 1 or > byte.MaxValue || height is < 1 or > byte.MaxValue || width * height * 2 > ushort.MaxValue)
      throw new ArgumentOutOfRangeException(nameof(width), "NXV requires byte-sized dimensions and a picture that fits in 65535 bytes.");
    if (audioBlocksPerPicture is not (1 or 2 or 4))
      throw new ArgumentOutOfRangeException(nameof(audioBlocksPerPicture), "NXV uses one, two or four audio blocks per picture.");

    var pictureSize = width * height * 2;
    var intervalSize = NxvContainer.AudioSize * audioBlocksPerPicture;
    var pictureCount = (int)Math.Min(pictures.Count, (audio.Length + (long)intervalSize - 1) / intervalSize);
    using var output = new MemoryStream();
    Span<byte> block = stackalloc byte[NxvContainer.BlockSize];
    block.Clear();
    "NXV File"u8.CopyTo(block);
    "1.0.0"u8.CopyTo(block[12..]);
    block[20] = (byte)width;
    block[21] = (byte)height;
    block[23] = 24;
    block[24] = (byte)audioBlocksPerPicture;
    output.Write(block);

    ReadOnlySpan<byte> audioSignature = "NEXIADEVICE"u8;
    var audioBlock = 0;
    for (var index = 0; index < pictureCount; ++index) {
      var picture = pictures[index].Span;
      if (picture.Length != pictureSize)
        throw new InvalidDataException($"NXV picture {index} does not match the output geometry.");

      for (var i = 0; i < audioBlocksPerPicture; ++i) {
        block.Clear();
        var length = Math.Min(audio.Length, NxvContainer.AudioSize);
        audio[..length].CopyTo(block);
        audio = audio[length..];
        block[NxvContainer.AudioSize] = audioSignature[audioBlock++ % audioSignature.Length];
        if (i == audioBlocksPerPicture - 1) {
          BinaryPrimitives.WriteUInt32BigEndian(block[504..], (uint)index);
          BinaryPrimitives.WriteUInt16LittleEndian(block[508..], (ushort)pictureSize);
          BinaryPrimitives.WriteUInt16LittleEndian(block[510..], (ushort)(pictureSize / 2));
        }
        output.Write(block);
      }

      output.Write(picture);
    }

    return output.ToArray();
  }

  public static NxvWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(streams);
    ArgumentNullException.ThrowIfNull(metadata);
    MediaStreamInfo? video = null, audio = null;
    foreach (var stream in streams) {
      if (stream.Kind == MediaStreamKind.Video && stream.Codec.EqualsIgnoringCase(NxvContainer.VideoCodec) && video == null)
        video = stream;
      else if (stream.Kind == MediaStreamKind.Audio && stream.Codec.EqualsIgnoringCase(NxvContainer.AudioCodec) && audio == null)
        audio = stream;
      else
        throw new NotSupportedException("NXV requires one native video stream and one packetized audio stream.");
    }

    if (video == null || audio == null || video.Index == audio.Index || video.ContainerPrivateData.Length != NxvContainer.BlockSize)
      throw new NotSupportedException("NXV requires distinct native video and audio streams and an original 512-byte header.");
    return new(video, audio);
  }

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("The NXV writer has already been finished.");
    if (packet.StreamIndex == this._videoIndex) {
      if (this._pendingPictureSize == 0 || packet.Data.Length != this._pendingPictureSize)
        throw new InvalidDataException($"NXV picture {this._sequence} does not match the preceding audio block's marker and length.");

      this._output.Write(packet.Data.Span);
      this._pendingPictureSize = 0;
      ++this._sequence;
      return;
    }

    if (packet.StreamIndex != this._audioIndex || packet.Data.Length != NxvContainer.AudioSize ||
        packet.ContainerPrivateData.Length != NxvContainer.BlockSize - NxvContainer.AudioSize)
      throw new InvalidDataException("An NXV audio block requires 500 audio bytes and its 12-byte trailer.");
    if (this._pendingPictureSize != 0)
      throw new InvalidDataException($"NXV audio was provided before picture {this._sequence}.");

    var trailer = packet.ContainerPrivateData.Span;
    if (NxvContainer.HasPicture(trailer, this._sequence)) {
      var size = BinaryPrimitives.ReadUInt16LittleEndian(trailer[8..]);
      if (size == 0 || (this._fixedPictureSize != 0 && size != this._fixedPictureSize))
        throw new InvalidDataException($"NXV picture {this._sequence} has an invalid declared length of {size} bytes.");

      this._pendingPictureSize = size;
    }

    this._output.Write(packet.Data.Span);
    this._output.Write(trailer);
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("The NXV writer has already been finished.");
    if (this._pendingPictureSize != 0)
      throw new InvalidDataException($"NXV recording is missing its final marked picture {this._sequence}.");
    this._finished = true;
    return this._output.ToArray();
  }
}
