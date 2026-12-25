using System;
using FileFormat.Core;

namespace FileFormat.Mpls;

/// <summary>
/// The user operations a Blu-ray playlist or play item may forbid, one bit each of its 64-bit mask.
/// </summary>
/// <remarks>
/// Bit order and names from libbluray's <c>uo_mask.c</c>: the first operation is the most
/// significant bit of the first byte. A set bit forbids the operation. Bits 41, 31 and 29 down to 0
/// are reserved.
/// </remarks>
[Flags]
public enum BluRayUserOperations : ulong {
  None = 0,
  MenuCall = 1UL << 63,
  TitleSearch = 1UL << 62,
  ChapterSearch = 1UL << 61,
  TimeSearch = 1UL << 60,
  SkipToNextPoint = 1UL << 59,
  SkipToPreviousPoint = 1UL << 58,
  PlayFirstPlay = 1UL << 57,
  Stop = 1UL << 56,
  PauseOn = 1UL << 55,
  PauseOff = 1UL << 54,
  StillOff = 1UL << 53,
  Forward = 1UL << 52,
  Backward = 1UL << 51,
  Resume = 1UL << 50,
  MoveUp = 1UL << 49,
  MoveDown = 1UL << 48,
  MoveLeft = 1UL << 47,
  MoveRight = 1UL << 46,
  Select = 1UL << 45,
  Activate = 1UL << 44,
  SelectAndActivate = 1UL << 43,
  PrimaryAudioChange = 1UL << 42,
  AngleChange = 1UL << 40,
  PopupOn = 1UL << 39,
  PopupOff = 1UL << 38,
  PresentationGraphicsEnableDisable = 1UL << 37,
  PresentationGraphicsChange = 1UL << 36,
  SecondaryVideoEnableDisable = 1UL << 35,
  SecondaryVideoChange = 1UL << 34,
  SecondaryAudioEnableDisable = 1UL << 33,
  SecondaryAudioChange = 1UL << 32,
  PipPresentationGraphicsChange = 1UL << 30,
}

/// <summary>
/// What the coding type numbers of a Blu-ray STN table and clip information file stand for.
/// </summary>
/// <remarks>
/// The numbers, and the video format, frame rate and audio rate codes, are libbluray's
/// <c>bdparse.h</c> and <c>bluray.h</c> constants, copied exactly. A coding type is the same
/// number the clip's program map gives as its stream type.
/// </remarks>
internal static class BluRayCoding {

  public const byte MPEG1_VIDEO = 0x01;
  public const byte MPEG2_VIDEO = 0x02;
  public const byte MPEG1_AUDIO = 0x03;
  public const byte MPEG2_AUDIO = 0x04;
  public const byte LPCM = 0x80;
  public const byte AC3 = 0x81;
  public const byte DTS = 0x82;
  public const byte TRUEHD = 0x83;
  public const byte AC3_PLUS = 0x84;
  public const byte DTS_HD = 0x85;
  public const byte DTS_HD_MASTER = 0x86;
  public const byte AC3_PLUS_SECONDARY = 0xA1;
  public const byte DTS_HD_SECONDARY = 0xA2;
  public const byte VC1 = 0xEA;
  public const byte H264 = 0x1B;
  public const byte H264_MVC = 0x20;
  public const byte HEVC = 0x24;
  public const byte PRESENTATION_GRAPHICS = 0x90;
  public const byte INTERACTIVE_GRAPHICS = 0x91;
  public const byte TEXT_SUBTITLE = 0x92;

  /// <summary>The coding types whose attributes are a video format and frame rate.</summary>
  public static bool IsVideo(byte coding) => coding is MPEG1_VIDEO or MPEG2_VIDEO or VC1 or H264 or HEVC;

  /// <summary>The coding types whose attributes are an audio format, sample rate and language.</summary>
  public static bool IsAudio(byte coding)
    => coding is MPEG1_AUDIO or MPEG2_AUDIO or LPCM or AC3 or DTS or TRUEHD or AC3_PLUS or DTS_HD or DTS_HD_MASTER
      or AC3_PLUS_SECONDARY or DTS_HD_SECONDARY;

  /// <summary>The graphics coding types, whose attributes are a language alone.</summary>
  public static bool IsGraphics(byte coding) => coding is PRESENTATION_GRAPHICS or INTERACTIVE_GRAPHICS;

  public static MediaStreamKind Kind(byte coding) {
    if (IsVideo(coding) || coding == H264_MVC)
      return MediaStreamKind.Video;
    if (IsAudio(coding))
      return MediaStreamKind.Audio;

    return coding switch {
      PRESENTATION_GRAPHICS or TEXT_SUBTITLE => MediaStreamKind.Subtitle,
      // Interactive graphics are menus and buttons, not a subtitle anyone reads along with the film.
      INTERACTIVE_GRAPHICS => MediaStreamKind.Data,
      _ => MediaStreamKind.Unknown,
    };
  }

  /// <summary>The four-character code the rest of this package names the coding by, or the number itself.</summary>
  /// <remarks>
  /// The same codes the transport stream reader gives the same stream types, so a stream reads the
  /// same whether it was reached through the playlist or through the clip on its own.
  /// </remarks>
  public static CodecTag Tag(byte coding) => coding switch {
    MPEG1_VIDEO => CodecTag.FromCharacters("MPG1"),
    MPEG2_VIDEO => CodecTag.FromCharacters("MPG2"),
    H264 => CodecTag.FromCharacters("H264"),
    HEVC => CodecTag.FromCharacters("HEVC"),
    VC1 => CodecTag.FromCharacters("WVC1"),
    AC3 => CodecTag.FromCharacters("ac-3"),
    AC3_PLUS or AC3_PLUS_SECONDARY => CodecTag.FromCharacters("ec-3"),
    DTS or DTS_HD or DTS_HD_MASTER or DTS_HD_SECONDARY => CodecTag.FromCharacters("dts "),
    _ => new(coding),
  };

  /// <summary>FFmpeg's name for the codec, which is how its own demuxer reports the same stream.</summary>
  public static string? CodecId(byte coding) => coding switch {
    MPEG1_VIDEO => "mpeg1video",
    MPEG2_VIDEO => "mpeg2video",
    H264 or H264_MVC => "h264",
    HEVC => "hevc",
    VC1 => "vc1",
    MPEG1_AUDIO or MPEG2_AUDIO => "mp2",
    LPCM => "pcm_bluray",
    AC3 => "ac3",
    DTS or DTS_HD or DTS_HD_MASTER or DTS_HD_SECONDARY => "dts",
    TRUEHD => "truehd",
    AC3_PLUS or AC3_PLUS_SECONDARY => "eac3",
    PRESENTATION_GRAPHICS => "hdmv_pgs_subtitle",
    TEXT_SUBTITLE => "hdmv_text_subtitle",
    _ => null,
  };

  /// <summary>The picture size a video format code stands for, or nothing for a code that is none.</summary>
  public static (int Width, int Height) Size(byte format) => format switch {
    1 or 3 => (720, 480),   // 480i, 480p
    2 or 7 => (720, 576),   // 576i, 576p
    4 or 6 => (1920, 1080), // 1080i, 1080p
    5 => (1280, 720),       // 720p
    8 => (3840, 2160),      // 2160p
    _ => (0, 0),
  };

  /// <summary>The video format code for a picture size, or zero where it is not one of Blu-ray's.</summary>
  public static byte FormatOf(int width, int height, bool interlaced = false) => (width, height) switch {
    (720, 480) => interlaced ? (byte)1 : (byte)3,
    (720, 576) => interlaced ? (byte)2 : (byte)7,
    (1920, 1080) => interlaced ? (byte)4 : (byte)6,
    (1280, 720) => 5,
    (3840, 2160) => 8,
    _ => 0,
  };

  public static Rational FrameRate(byte rate) => rate switch {
    1 => new(24000, 1001),
    2 => new(24, 1),
    3 => new(25, 1),
    4 => new(30000, 1001),
    6 => new(50, 1),
    7 => new(60000, 1001),
    _ => Rational.Unknown,
  };

  /// <summary>The frame rate code for a frame rate, or zero where it is not one of Blu-ray's.</summary>
  public static byte RateOf(Rational rate) {
    for (byte code = 1; code <= 7; ++code) {
      var candidate = FrameRate(code);
      if (candidate.IsKnown && rate.IsKnown && candidate.Numerator * rate.Denominator == rate.Numerator * candidate.Denominator)
        return code;
    }

    return 0;
  }

  /// <summary>The sample rate an audio rate code stands for.</summary>
  /// <remarks>
  /// The two combination codes are a lossless stream with a lossy core at a lower rate; the higher
  /// rate, the one the full stream decodes at, is reported.
  /// </remarks>
  public static int SampleRate(byte rate) => rate switch {
    1 => 48000,
    4 => 96000,
    5 or 12 => 192000,
    14 => 96000,
    _ => 0,
  };

  public static byte SampleRateOf(int sampleRate) => sampleRate switch {
    48000 => 1,
    96000 => 4,
    192000 => 5,
    _ => 0,
  };

  /// <summary>The channel count an audio format code states, where it states one.</summary>
  public static int Channels(byte format) => format switch {
    1 => 1,
    3 => 2,
    _ => 0,
  };

  /// <summary>A language code as a stream reports it: nothing where the field is empty.</summary>
  public static string? Language(string? code) {
    var trimmed = code?.Trim('\0', ' ');
    return string.IsNullOrEmpty(trimmed) ? null : trimmed;
  }
}
