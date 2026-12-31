using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using FileFormat.Core;
using FileFormat.Mxf;

namespace FileFormat.Imf;

/// <summary>Writes the audio track files of ST 2067-2 section 5.3: 24-bit PCM in one clip, every channel labelled.</summary>
internal static class ImfSound {

  private const int _BYTES_PER_SAMPLE = 3;

  /// <summary>Sound channels a track file is written with; more than any soundfield this package names.</summary>
  private const int _MAXIMUM_CHANNELS = 16;

  private const string _UNDETERMINED = "und";

  /// <summary>ST 382: Wave, clip-wrapped.</summary>
  private static readonly byte[] _WaveClipContainer = [0x06, 0x0E, 0x2B, 0x34, 0x04, 0x01, 0x01, 0x01, 0x0D, 0x01, 0x03, 0x01, 0x02, 0x06, 0x02, 0x00];

  /// <summary>ST 2067-2 Table 5: channels are labelled with the multichannel audio framework.</summary>
  private static readonly byte[] _LabelledChannels = [0x06, 0x0E, 0x2B, 0x34, 0x04, 0x01, 0x01, 0x0D, 0x04, 0x02, 0x02, 0x10, 0x04, 0x01, 0x00, 0x00];

  /// <summary>A channel or soundfield group: bytes 12 to 14 of its universal label, its symbol and its name.</summary>
  private readonly record struct Label(uint Code, string Symbol, string Name);

  // ST 428-12 and ST 2067-8. The channels stand in the order WAVE files store them, which their labels then state.
  private static readonly Label _Left = new(0x010000, "chL", "Left");
  private static readonly Label _Right = new(0x020000, "chR", "Right");
  private static readonly Label _Centre = new(0x030000, "chC", "Center");
  private static readonly Label _LowFrequency = new(0x040000, "chLFE", "LFE");
  private static readonly Label _LeftSurround = new(0x050000, "chLs", "Left Surround");
  private static readonly Label _RightSurround = new(0x060000, "chRs", "Right Surround");
  private static readonly Label _LeftSide = new(0x070000, "chLss", "Left Side Surround");
  private static readonly Label _RightSide = new(0x080000, "chRss", "Right Side Surround");
  private static readonly Label _LeftRear = new(0x090000, "chLrs", "Left Rear Surround");
  private static readonly Label _RightRear = new(0x0A0000, "chRrs", "Right Rear Surround");

  /// <summary>The soundfield a number of channels stands for, or numbered sources where the number does not tell.</summary>
  private static (Label Group, Label[] Channels) _Soundfield(int channels) => channels switch {
    1 => (new(0x050000, "sgM", "1.0 Monaural"), [_Centre]),
    2 => (new(0x200100, "sgST", "Standard Stereo"), [_Left, _Right]),
    5 => (new(0x200600, "sg50", "5.0"), [_Left, _Right, _Centre, _LeftSurround, _RightSurround]),
    6 => (new(0x010000, "sg51", "5.1"), [_Left, _Right, _Centre, _LowFrequency, _LeftSurround, _RightSurround]),
    8 => (new(0x020000, "sg71", "7.1DS"), [_Left, _Right, _Centre, _LowFrequency, _LeftRear, _RightRear, _LeftSide, _RightSide]),
    _ => (new(0x200300, "sgDNS", "Discrete Numbered Sources"),
      [.. Enumerable.Range(1, channels).Select(static n => new Label((uint)(0x200800 | n), $"chNSC{n:D3}", $"Numbered Source Channel {n:D3}"))]),
  };

  /// <summary>Refuses, by name, sound an audio track file cannot hold.</summary>
  internal static void Check(MediaStreamInfo stream) {
    var tag = stream.Codec;
    if (!(tag == CodecTag.FromCharacters("sowt") || tag.Value == 1 || string.Equals(stream.CodecId, "A_PCM/INT/LIT", StringComparison.OrdinalIgnoreCase)))
      throw new NotSupportedException($"IMF sound stream {stream.Index} is '{tag}'{(stream.CodecId is { } id ? $" ({id})" : string.Empty)}; audio track files hold linear PCM, taken here little-endian.");
    if (stream.BitsPerSample is not (16 or 24))
      throw new NotSupportedException($"IMF sound stream {stream.Index} has {stream.BitsPerSample}-bit samples; 24 are stored, and 16 are widened to them.");
    if (stream.SampleRate is not (48000 or 96000))
      throw new NotSupportedException($"IMF sound stream {stream.Index} runs at {stream.SampleRate} Hz; ST 2067-2 allows 48000 and 96000.");
    if (stream.Channels is < 1 or > _MAXIMUM_CHANNELS)
      throw new NotSupportedException($"IMF sound stream {stream.Index} states {stream.Channels} channels; 1 to {_MAXIMUM_CHANNELS} are written.");
  }

  /// <summary>
  /// Writes one sound stream and says how many samples the file has. Sound shorter than the <paramref name="needed"/>
  /// samples of the picture is filled up with silence; longer sound is kept.
  /// </summary>
  internal static (byte[] File, long Samples) Write(MediaStreamInfo stream, IEnumerable<CodedPacket> packets, long needed, Rational imageRate, VideoMetadata metadata) {
    using var collected = new MemoryStream();
    foreach (var packet in packets)
      collected.Write(packet.Data.Span);

    var pcm = collected.GetBuffer().AsSpan(0, (int)collected.Length);
    var sourceBytes = stream.BitsPerSample / 8;
    var blockAlign = stream.Channels * _BYTES_PER_SAMPLE;
    var stored = pcm.Length / (sourceBytes * stream.Channels);
    var samples = Math.Max(stored, needed);
    var sound = new byte[checked(samples * blockAlign)];
    if (sourceBytes == _BYTES_PER_SAMPLE)
      pcm[..(stored * blockAlign)].CopyTo(sound);
    else
      for (var i = 0; i < stored * stream.Channels; ++i)
        pcm.Slice(2 * i, 2).CopyTo(sound.AsSpan(3 * i + 1)); // the added low byte stays zero (5.3.2.3)

    var language = _LanguageTag(stream.Language);
    var title = string.IsNullOrWhiteSpace(stream.Name) ? string.IsNullOrWhiteSpace(metadata.Title) ? "Untitled" : metadata.Title : stream.Name;
    using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    hash.AppendData(sound);
    hash.AppendData(Encoding.UTF8.GetBytes($"{stream.SampleRate} {stream.Channels} {imageRate} {language} {title} {metadata.Title} {metadata.CreationTime:O}"));

    var file = new MxfTrackFile(hash.GetHashAndReset(), metadata)
      .WriteSound(sound, blockAlign, stream.SampleRate, _WaveClipContainer, f => _Describe(f, stream, samples, imageRate, language, title));
    return (file, samples);
  }

  private static byte[] _Describe(MxfTrackFile file, MediaStreamInfo stream, long samples, Rational imageRate, string language, string title) {
    var rate = new Rational(stream.SampleRate, 1);
    var blockAlign = stream.Channels * _BYTES_PER_SAMPLE;
    var descriptor = file.NewDescriptor(MxfLabels.SetWaveDescriptor, rate, samples, _WaveClipContainer, out var uid);
    descriptor.Rational(0x3D03, rate);
    descriptor.UInt8(0x3D02, 0);
    descriptor.UInt32(0x3D07, (uint)stream.Channels);
    descriptor.UInt32(0x3D01, 8 * _BYTES_PER_SAMPLE);
    descriptor.UInt16(0x3D0A, (ushort)blockAlign);
    descriptor.UInt32(0x3D09, (uint)(blockAlign * stream.SampleRate));
    descriptor.Bytes(0x3D32, _LabelledChannels);
    descriptor.Rational(MxfWriter.REFERENCE_IMAGE_EDIT_RATE, imageRate);

    var (soundfield, channels) = _Soundfield(stream.Channels);
    var groupLink = file.Uuid("soundfield group");
    var labels = new List<byte[]>();
    var group = file.NewSet(MxfLabels.SetSoundfieldGroupLabelSubDescriptor, out var groupUid);
    _Label(group, 0x02, soundfield, groupLink, language);
    group.Text(MxfWriter.MCA_TITLE, title);
    group.Text(MxfWriter.MCA_TITLE_VERSION, "1");
    group.Text(MxfWriter.MCA_CONTENT_KIND, "PRM");
    group.Text(MxfWriter.MCA_ELEMENT_KIND, "FCMP");
    labels.Add(groupUid);

    for (var c = 0; c < channels.Length; ++c) {
      var channel = file.NewSet(MxfLabels.SetAudioChannelLabelSubDescriptor, out var channelUid);
      _Label(channel, 0x01, channels[c], file.Uuid($"channel {c}"), language);
      channel.UInt32(MxfWriter.MCA_CHANNEL_ID, (uint)(c + 1));
      channel.Bytes(MxfWriter.MCA_SOUNDFIELD_GROUP_LINK_ID, groupLink);
      labels.Add(channelUid);
    }

    descriptor.Batch(MxfWriter.SUB_DESCRIPTORS, labels);
    return uid;
  }

  /// <summary>States what a channel and a soundfield group have in common; <paramref name="facet"/>, 1 or 2, tells the two apart in the label.</summary>
  private static void _Label(MxfWriter.SetWriter set, byte facet, Label label, byte[] link, string language) {
    set.Bytes(MxfWriter.MCA_LABEL_DICTIONARY_ID, [
      0x06, 0x0E, 0x2B, 0x34, 0x04, 0x01, 0x01, 0x0D, 0x03, 0x02, facet, (byte)(label.Code >> 16), (byte)(label.Code >> 8), (byte)label.Code, 0x00, 0x00,
    ]);
    set.Bytes(MxfWriter.MCA_LINK_ID, link);
    set.Text(MxfWriter.MCA_TAG_SYMBOL, label.Symbol);
    set.Text(MxfWriter.MCA_TAG_NAME, label.Name);
    set.Bytes(MxfWriter.MCA_SPOKEN_LANGUAGE, Encoding.ASCII.GetBytes(language));
  }

  /// <summary>ISO 639-2 codes that RFC 5646 writes with the two letters of ISO 639-1: three letters, then the two.</summary>
  private const string _SHORT_LANGUAGE_CODES =
    "aaraa abkab afraf akaak albsq amham araar argan armhy asmas avaav aveae aymay azeaz bakba bambm baqeu belbe benbn bisbi bodbo bosbs brebr bulbg "
    + "burmy catca cescs chach chece chizh chucu chvcv corkw cosco crecr cymcy czecs danda deude divdv dutnl dzodz ellel engen epoeo estet euseu eweee "
    + "faofo fasfa fijfj finfi frafr frefr fryfy fulff geoka gerde glagd glega glggl glvgv greel grngn gujgu hatht hauha hebhe herhz hinhi hmoho hrvhr "
    + "hunhu hyehy iboig iceis idoio iiiii ikuiu ileie inaia indid ipkik islis itait javjv jpnja kalkl kankn kasks katka kaukr kazkk khmkm kikki kinrw "
    + "kirky komkv konkg korko kuakj kurku laolo latla lavlv limli linln litlt ltzlb lublu luglg macmk mahmh malml maomi marmr mayms mkdmk mlgmg mltmt "
    + "monmn mrimi msams myamy nauna navnv nblnr ndend ndong nepne nldnl nnonn nobnb norno nyany ocioc ojioj orior ormom ossos panpa perfa plipi polpl "
    + "porpt pusps quequ rohrm ronro rumro runrn rusru sagsg sansa sinsi slksk slosk slvsl smese smosm snasn sndsd somso sotst spaes sqisq srdsc srpsr "
    + "sswss sunsu swasw swesv tahty tamta tattt telte tgktg tgltl thath tibbo tirti tonto tsntn tsots tuktk turtr twitw uigug ukruk urdur uzbuz venve "
    + "vievi volvo welcy wlnwa wolwo xhoxh yidyi yoryo zhaza zhozh zulzu ";

  /// <summary>The RFC 5646 tag of a stream's language: ISO 639-2 codes shortened, other tags as they are, <c>und</c> for none.</summary>
  private static string _LanguageTag(string? language) {
    if (string.IsNullOrWhiteSpace(language) || !language.All(static c => char.IsAsciiLetterOrDigit(c) || c == '-'))
      return _UNDETERMINED;
    if (language.Length != 3)
      return language;

    var code = language.ToLowerInvariant();
    for (var i = 0; i < _SHORT_LANGUAGE_CODES.Length; i += 6)
      if (_SHORT_LANGUAGE_CODES.AsSpan(i, 3).SequenceEqual(code))
        return _SHORT_LANGUAGE_CODES.Substring(i + 3, 2);
    return code;
  }
}
