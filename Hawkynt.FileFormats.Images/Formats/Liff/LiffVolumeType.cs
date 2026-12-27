namespace FileFormat.Liff;

/// <summary>What a plane of an Openlab file holds (the volume type of its image tag).</summary>
public enum LiffVolumeType : ushort {
  Mac1Bit = 1,
  Mac4Greys = 2,
  Mac16Greys = 3,
  Mac16Colors = 4,
  Mac256Greys = 5,
  Mac256Colors = 6,
  Mac16BitColor = 7,
  Mac24BitColor = 8,
  DeepGrey9 = 9,
  DeepGrey10 = 10,
  DeepGrey11 = 11,
  DeepGrey12 = 12,
  DeepGrey13 = 13,
  DeepGrey14 = 14,
  DeepGrey15 = 15,
  DeepGrey16 = 16,
}
