using System;
using System.IO;

namespace FileFormat.Spider;

/// <summary>Writes SPIDER images, volumes and stacks.</summary>
public static class SpiderWriter {

  /// <summary>The ISTACK an overall stack header gets where none was read; EMAN2 writes the same.</summary>
  private const int _STACK = 2;

  /// <summary>Writes the file in the byte order it has.</summary>
  /// <remarks>
  /// Header words are kept as read, so angles, statistics, date, time and title survive; the words that describe
  /// the layout are written anew. IREC is LABREC + NY × NZ, as SPIDER's documentation and EMAN2 have it.
  /// </remarks>
  public static byte[] ToBytes(SpiderFile file) {
    ArgumentNullException.ThrowIfNull(file);
    file.Validate();

    var record = checked(file.Width * 4);
    var records = (SpiderHeader.Size + record - 1) / record;
    var headerBytes = checked(records * record);
    var imageBytes = file.Images[0].Voxels.Length;
    var isStack = file.Layout != SpiderLayout.Simple;
    var indexBytes = file.Layout == SpiderLayout.IndexedStack ? file.IndexRecords.Length : 0;
    if (file.Layout == SpiderLayout.IndexedStack && (indexBytes == 0 || indexBytes % record != 0))
      throw new InvalidDataException($"The index of an indexed stack is whole records of {record} bytes, not {indexBytes} bytes.");

    var total = isStack ? checked(headerBytes + indexBytes + (long)(headerBytes + imageBytes) * file.Images.Count) : checked((long)headerBytes + imageBytes);
    if (total > Array.MaxLength)
      throw new InvalidDataException($"A SPIDER file of {total} bytes is too large to write.");

    var result = new byte[total];
    var overall = result.AsSpan(0, headerBytes);
    _Header(overall, file.Header, file, records, headerBytes);
    if (!isStack) {
      file.Images[0].Voxels.CopyTo(result, headerBytes);
      return result;
    }

    var stack = (int)(file.Header?[SpiderHeader.ISTACK] ?? 0);
    if (file.Layout == SpiderLayout.IndexedStack)
      // -MAXINDX: as many index slots as the records hold at most, unless the file said fewer.
      stack = stack < 0 && -stack <= indexBytes / 4 ? stack : -(indexBytes / 4);
    else if (stack <= 0)
      stack = _STACK;

    _Set(overall, file, SpiderHeader.ISTACK, stack);
    _Set(overall, file, SpiderHeader.MAXIM, file.Images.Count);
    _Set(overall, file, SpiderHeader.IMGNUM, 0);
    file.IndexRecords.AsSpan(0, indexBytes).CopyTo(result.AsSpan(headerBytes));

    var at = headerBytes + indexBytes;
    for (var k = 0; k < file.Images.Count; ++k) {
      var image = file.Images[k];
      var own = result.AsSpan(at, headerBytes);
      _Header(own, image.Header, file, records, headerBytes);
      _Set(own, file, SpiderHeader.ISTACK, 0);
      _Set(own, file, SpiderHeader.MAXIM, 0);
      _Set(own, file, SpiderHeader.IMGNUM, image.Header?.ImageNumber ?? k + 1);
      image.Voxels.CopyTo(result, at + headerBytes);
      at += headerBytes + imageBytes;
    }

    return result;
  }

  private static void _Header(Span<byte> target, SpiderHeader? kept, SpiderFile file, int records, int headerBytes) {
    if (kept != null && kept.IsBigEndian == file.IsBigEndian)
      kept.Bytes.AsSpan(0, Math.Min(kept.Bytes.Length, headerBytes)).CopyTo(target);
    else if (kept != null)
      // The same words in the other byte order; the characters stay as they are.
      for (var word = 1; word <= Math.Min(kept.Bytes.Length, headerBytes) / 4; ++word)
        SpiderHeader.SetWord(target, word, file.IsBigEndian, kept[word]);
    else {
      _Set(target, file, SpiderHeader.SIG, -1);
      _Set(target, file, SpiderHeader.SCALE, 1);
      SpiderHeader.SetText(target, DateTime.Now.ToString("dd-MMM-yyyy", System.Globalization.CultureInfo.InvariantCulture).ToUpperInvariant(),
        DateTime.Now.ToString("HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture), string.Empty);
    }

    if (kept != null && kept.IsBigEndian != file.IsBigEndian && Math.Min(kept.Bytes.Length, headerBytes) > 211 * 4)
      kept.Bytes.AsSpan(211 * 4, Math.Min(kept.Bytes.Length, headerBytes) - 211 * 4).CopyTo(target[(211 * 4)..]);

    _Set(target, file, SpiderHeader.NZ, file.Depth);
    _Set(target, file, SpiderHeader.NY, file.Height);
    _Set(target, file, SpiderHeader.IREC, records + file.Height * file.Depth);
    _Set(target, file, SpiderHeader.IFORM, (int)file.Form);
    _Set(target, file, SpiderHeader.NX, file.Width);
    _Set(target, file, SpiderHeader.LABREC, records);
    _Set(target, file, SpiderHeader.LABBYT, headerBytes);
    _Set(target, file, SpiderHeader.LENBYT, file.Width * 4);
  }

  private static void _Set(Span<byte> header, SpiderFile file, int word, float value) => SpiderHeader.SetWord(header, word, file.IsBigEndian, value);
}
