using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using FileFormat.Core;
using FileFormat.FlicVideo;

namespace FileFormat.OriginFlic;

/// <summary>Writes named FLIC animations and opaque resources as an Origin INTR or ENDG archive.</summary>
[VerifiedBy(ConformanceOracle.NaGameTool)]
public sealed class OriginFlicWriter : IVideoContainerWriter<OriginFlicWriter> {

  private sealed class _Object(CodecTag tag, ReadOnlyMemory<byte> name, FliWriter? animation) {
    public CodecTag Tag { get; } = tag;
    public ReadOnlyMemory<byte> Name { get; } = name;
    public FliWriter? Animation { get; } = animation;
    public ReadOnlyMemory<byte>? Resource { get; set; }
  }

  private readonly CodecTag _formType;
  private readonly _Object[] _objects;
  private bool _finished;

  private OriginFlicWriter(CodecTag formType, IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(streams);
    _ValidateForm(formType);
    if (streams.Count == 0 || streams[0].Kind != MediaStreamKind.Video)
      throw new NotSupportedException("The first Origin IFF object must be a FLIC animation.");

    this._formType = formType;
    this._objects = new _Object[streams.Count];
    var names = new ReadOnlyMemory<byte>[streams.Count];
    foreach (var entry in metadata.ContainerEntries)
      if (entry.Container == OriginFlicContainer.METADATA_CONTAINER && entry.Name == OriginFlicContainer.METADATA_NAME
          && entry.StreamIndex is { } index && (uint)index < (uint)names.Length)
        names[index] = entry.Value;

    for (var i = 0; i < streams.Count; ++i) {
      var stream = streams[i];
      if (stream.Index != i)
        throw new NotSupportedException("Origin IFF stream indices must follow archive order from zero.");

      var name = _Name(stream.Name, names[i]);
      this._objects[i] = stream.Kind switch {
        MediaStreamKind.Video => new(OriginFlicContainer.Animation, name, _Animation(stream)),
        MediaStreamKind.Data when stream.Codec != OriginFlicContainer.Animation => new(stream.Codec, name, null),
        _ => throw new NotSupportedException("Origin IFF carries FLIC video and named opaque data objects."),
      };
    }
  }

  /// <summary>The extension used for the game's introduction and ending archives.</summary>
  public static string PrimaryExtension => OriginFlicContainer.PrimaryExtension;

  /// <summary>Recognised filename extensions.</summary>
  public static string[] FileExtensions => OriginFlicContainer.FileExtensions;

  /// <summary>Starts an archive, using its original form type from metadata or INTR by default.</summary>
  public static OriginFlicWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(metadata);
    foreach (var entry in metadata.ContainerEntries)
      if (entry.Container == OriginFlicContainer.METADATA_CONTAINER && entry.Name == OriginFlicContainer.METADATA_FORM
          && entry.StreamIndex == null) {
        if (entry.Value.Length != 4)
          throw new InvalidDataException("Origin IFF form metadata must be four bytes.");
        return new(new CodecTag(BinaryPrimitives.ReadUInt32LittleEndian(entry.Value.Span)), streams, metadata);
      }

    return new(OriginFlicContainer.Intro, streams, metadata);
  }

  /// <summary>Starts a new archive with the specified INTR or ENDG form type.</summary>
  public static OriginFlicWriter Create(CodecTag formType, IReadOnlyList<MediaStreamInfo> streams)
    => new(formType, streams, VideoMetadata.Empty);

  /// <summary>Wraps complete named objects and preserves their bytes, including any alignment byte.</summary>
  public static byte[] Pack(CodecTag formType, IReadOnlyList<OriginFlicObject> objects) {
    ArgumentNullException.ThrowIfNull(objects);
    _ValidateForm(formType);
    if (objects.Count == 0 || objects[0].Tag != OriginFlicContainer.Animation)
      throw new NotSupportedException("The first Origin IFF object must be a FLIC animation.");

    var size = 12;
    foreach (var obj in objects) {
      if (obj.NameBytes.Length != 8)
        throw new InvalidDataException("An Origin IFF object name field must be eight bytes.");
      if (obj.Tag == OriginFlicContainer.Animation
          && FliReader.ReadHeader(obj.Payload.Span).Magic is not (FliReader.MAGIC_FLI or FliReader.MAGIC_FLC))
        throw new NotSupportedException("Origin IFF FLIC objects use Autodesk AF11 or AF12.");

      size = checked(size + 16 + obj.Payload.Length + (obj.Payload.Length & 1));
    }

    var data = new byte[size];
    "FORM"u8.CopyTo(data);
    BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(4), (uint)(data.Length - 8));
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(8), formType.Value);
    var at = 12;
    foreach (var obj in objects) {
      BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(at), obj.Tag.Value);
      BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(at + 4), (uint)(8 + obj.Payload.Length));
      obj.NameBytes.Span.CopyTo(data.AsSpan(at + 8, 8));
      obj.Payload.Span.CopyTo(data.AsSpan(at + 16));
      at += 16 + obj.Payload.Length;
      if ((obj.Payload.Length & 1) != 0)
        data[at++] = obj.AlignmentByte;
    }

    return data;
  }

  /// <summary>Appends a coded FLIC picture or the single packet of an opaque object.</summary>
  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("Origin IFF writer has already been finished.");
    if ((uint)packet.StreamIndex >= (uint)this._objects.Length)
      throw new ArgumentOutOfRangeException(nameof(packet));

    var obj = this._objects[packet.StreamIndex];
    if (obj.Animation is { } animation)
      animation.WritePacket(packet with { StreamIndex = 0 });
    else if (obj.Resource != null)
      throw new InvalidDataException("An Origin IFF data object takes exactly one packet.");
    else
      obj.Resource = packet.Data;
  }

  /// <summary>Serializes the named objects in their original stream order.</summary>
  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("Origin IFF writer has already been finished.");

    foreach (var obj in this._objects)
      if (obj.Animation == null && obj.Resource == null)
        throw new InvalidDataException("An Origin IFF data object is missing its packet.");

    this._finished = true;
    var objects = new OriginFlicObject[this._objects.Length];
    for (var i = 0; i < objects.Length; ++i) {
      var obj = this._objects[i];
      var payload = obj.Animation is { } animation ? animation.Finish() : obj.Resource!.Value;
      objects[i] = new(obj.Tag, obj.Name, payload);
    }

    return Pack(this._formType, objects);
  }

  private static FliWriter _Animation(MediaStreamInfo stream) => FliWriter.CreateAutodesk([
    new() {
      Index = 0,
      Kind = stream.Kind,
      Codec = stream.Codec,
      Width = stream.Width,
      Height = stream.Height,
      BitsPerPixel = stream.BitsPerPixel,
      TimeBase = stream.TimeBase,
      FrameRate = stream.FrameRate,
    },
  ], VideoMetadata.Empty, originalFli: stream.TimeBase.IsKnown
      && (Int128)stream.TimeBase.Numerator * 70 == stream.TimeBase.Denominator);

  private static ReadOnlyMemory<byte> _Name(string? name, ReadOnlyMemory<byte> original) {
    if (!original.IsEmpty) {
      if (original.Length != 8)
        throw new InvalidDataException("Origin IFF name metadata must be eight bytes.");
      if (name == null || name == Encoding.ASCII.GetString(original.Span).TrimEnd('\0'))
        return original;
    }

    var padded = new byte[8];
    if (name == null)
      return padded;
    if (name.Length > padded.Length)
      throw new NotSupportedException("An Origin IFF name can have at most eight ASCII characters.");

    for (var i = 0; i < name.Length; ++i) {
      var c = name[i];
      if (c is '\0' or > '\x7F')
        throw new NotSupportedException("An Origin IFF name must use ASCII.");
      padded[i] = (byte)c;
    }

    return padded;
  }

  private static void _ValidateForm(CodecTag formType) {
    if (formType != OriginFlicContainer.Intro && formType != OriginFlicContainer.Ending)
      throw new NotSupportedException("Origin IFF forms use the INTR or ENDG type.");
  }
}
