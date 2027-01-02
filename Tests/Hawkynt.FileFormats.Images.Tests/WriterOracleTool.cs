using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.OpenDocumentDrawing;
using FileFormat.Visio;

namespace Hawkynt.FileFormats.Images.Tests;

/// <summary>
/// Runs one of the tools named by <see cref="ConformanceOracle"/> over a file this package wrote.
/// </summary>
/// <remarks>
/// The question every oracle is asked here is the same one, and it is deliberately stronger than
/// "did it exit zero" and stronger than "did it get the geometry back". The tool is made to decode
/// the file into a PNG, and the picture that comes out is then compared, pixel by pixel and with
/// every palette resolved to colour, against what this package wrote and against what this package
/// reads back — <see cref="WriterOracleComparison"/> is where that judgement lives and why it is
/// shaped the way it is.
/// <para/>
/// Geometry alone was the old bar and it was not enough. A tool handed a name it knows and bytes it
/// does not understand may still report a size, several extensions in this registry are claimed by
/// two unrelated formats, and a reader can answer with the right width and height and then hand back
/// a canvas that has nothing of the picture in it — which is the shape the Apple IIgs <c>$C1</c>
/// defect took for as long as it survived.
/// <para/>
/// An absent tool is not a disagreement. Every entry point here answers <see cref="Verdict.Absent"/>
/// rather than failing, so a machine without the tool runs the rest of the suite.
/// </remarks>
internal static class WriterOracleTool {

  /// <summary>What a tool made of the file.</summary>
  internal enum Verdict {

    /// <summary>The tool is not on this machine, so it has not been asked.</summary>
    Absent,

    /// <summary>The tool has no reader for this name and so has no opinion about the bytes.</summary>
    NoOpinion,

    /// <summary>The tool read the file and rebuilt a picture that agrees with what was written.</summary>
    Accepted,

    /// <summary>The tool was asked and would not produce that picture.</summary>
    Rejected,
  }

  private const int _TIMEOUT_MILLISECONDS = 20_000;

  /// <summary>Every oracle this fixture knows how to run, in the order the table prints them.</summary>
  public static readonly ConformanceOracle[] Runnable = [
    ConformanceOracle.Recoil2Png,
    ConformanceOracle.ImageMagick,
    ConformanceOracle.XnView,
    ConformanceOracle.DWebp,
    ConformanceOracle.Djxl,
    ConformanceOracle.OpjDecompress,
    ConformanceOracle.HeifDec,
    ConformanceOracle.AvifDec,
    ConformanceOracle.FFmpeg,
    ConformanceOracle.LibreOffice,
    ConformanceOracle.IrfanView,
    ConformanceOracle.Ghostscript,
    ConformanceOracle.PyEmbroidery,
    ConformanceOracle.FontTools,
    ConformanceOracle.Gdal,
    ConformanceOracle.Basisu,
    ConformanceOracle.Nibabel,
    ConformanceOracle.SimpleItk,
    ConformanceOracle.Vtk,
    ConformanceOracle.MrTrix,
    ConformanceOracle.LibCups,
    ConformanceOracle.LifFile,
    ConformanceOracle.MuPdf,
    ConformanceOracle.Gimp,
    ConformanceOracle.Deark,
    ConformanceOracle.AnsiLove,
  ];

  /// <summary>Where <c>i_view64.exe</c> is, in the shape the platform running it wants.</summary>
  /// <remarks>
  /// IrfanView is a Windows program with no build for anything else, so everywhere but Windows it is
  /// started through Wine and reaches the host filesystem through the <c>Z:</c> drive. Which prefix
  /// it lives in is Wine's business — <c>WINEPREFIX</c> — and not something this has to know.
  /// </remarks>
  private static string? _IrfanView {
    get {
      var configured = Environment.GetEnvironmentVariable("IRFANVIEW");

      return string.IsNullOrWhiteSpace(configured) || !File.Exists(configured) ? null : configured;
    }
  }

  /// <summary>A host path as the Windows program under Wine has to be handed it.</summary>
  private static string _AsWindowsPath(string path)
    => OperatingSystem.IsWindows() ? path : "Z:" + path.Replace('/', '\\');

  /// <summary>Whether this machine has the tool at all.</summary>
  public static bool IsAvailable(ConformanceOracle oracle) => _Executable(oracle) != null;

  /// <summary>
  /// The Python program pyembroidery is driven by: it reads the embroidery file with pyembroidery and
  /// draws the stitch list pyembroidery read as a PNG.
  /// </summary>
  /// <remarks>
  /// pyembroidery's own PNG export draws thread several pixels wide with shading, which is a picture
  /// of the embroidery and not one any decoder would be held to pixel for pixel. What is worth asking
  /// it is how it reads the file — where every needle position is, which moves sew, where the colour
  /// changes fall and which thread each block names — so the drawing here is the plainest there is:
  /// a one-pixel line on white for every stitch and sequin drop, in the thread pyembroidery names for
  /// that block, on the frame spanned by the stitches and the start point. Everything the picture
  /// shows comes from pyembroidery's parse; the line rule is the same Bresenham walk the readers here
  /// use, because a different rule would only measure the difference between two line algorithms.
  /// </remarks>
  internal const string PyEmbroideryRenderer = """
    import struct, sys, zlib
    import pyembroidery as p
    pattern = p.read(sys.argv[1])
    if pattern is None:
        sys.exit("pyembroidery has no reader for " + sys.argv[1])
    entries = [(int(round(x)), int(round(y)), c & p.COMMAND_MASK, ((c & p.NEEDLE_MASK) >> 16) - 1) for x, y, c in pattern.stitches]
    xs = [e[0] for e in entries] + [0]
    ys = [e[1] for e in entries] + [0]
    left, top = min(xs), min(ys)
    width, height = max(xs) - left + 1, max(ys) - top + 1
    if width * height > 1 << 26:
        sys.exit("design too large to draw")
    canvas = bytearray(b"\xff" * (width * height * 3))
    # The named Brother chart without black, as EmbroideryCanvas.FallbackColors and the DST renderer.
    fallback = [
        0x0E1F7C, 0x0A55A3, 0x308777, 0x4B6BAF, 0xED171F, 0xD15C00, 0x913697, 0xE49ACB,
        0x915FAC, 0x9DD67D, 0xE8A900, 0xFEBA35, 0xFFFF00, 0x70BC1F, 0xC09400, 0xA8A8A8,
        0x7B6F00, 0xFFFFB3, 0x4F5556, 0x000000, 0x0B3D91, 0x770176, 0x293133, 0x2A1301,
        0xF64A8A, 0xB27624, 0xFCBBC4, 0xFE370F, 0xF0F0F0, 0x6A1C8A, 0xA8DDC4, 0x2584BB,
        0xFEB343, 0xFFF08D, 0xD0A660, 0xD15400, 0x66BA49, 0x134A46, 0x878787, 0xD8CAC6,
        0x435607, 0xFEE3C5, 0xF993BC, 0x003822, 0xB2AFD4, 0x686AB0, 0xEFE3B9, 0xF73866,
        0xB54C64, 0x132B1A, 0xC70155, 0xFE9E32, 0xA8DEEB, 0x00671A, 0x4E2990, 0x2F7E20,
        0xFDD9DE, 0xFFD911, 0x095BA6, 0xF0F970, 0xE3F35B, 0xFFC864, 0xFFC896, 0xFFC8C8,
    ]
    def colour(i):
        return pattern.threadlist[i].color & 0xFFFFFF if i < len(pattern.threadlist) else fallback[i % len(fallback)]
    def plot(x, y, rgb):
        if 0 <= x < width and 0 <= y < height:
            at = (y * width + x) * 3
            canvas[at:at + 3] = bytes(((rgb >> 16) & 255, (rgb >> 8) & 255, rgb & 255))
    def line(x0, y0, x1, y1, rgb):
        dx, dy = abs(x1 - x0), -abs(y1 - y0)
        sx, sy = (1 if x0 < x1 else -1), (1 if y0 < y1 else -1)
        error = dx + dy
        while True:
            plot(x0, y0, rgb)
            if x0 == x1 and y0 == y1:
                return
            doubled = error * 2
            if doubled >= dy:
                error += dy
                x0 += sx
            if doubled <= dx:
                error += dx
                y0 += sy
    thread, x, y = 0, 0, 0
    for nx, ny, command, needle in entries:
        if command in (p.STITCH, p.SEQUIN_EJECT):
            line(x - left, y - top, nx - left, ny - top, colour(thread))
        elif command in (p.COLOR_CHANGE, p.STOP):
            thread += 1
        elif command == p.NEEDLE_SET:
            thread = needle - 1 if needle >= 1 else thread + 1
        x, y = nx, ny
    rows = b"".join(b"\x00" + bytes(canvas[r * width * 3:(r + 1) * width * 3]) for r in range(height))
    def chunk(kind, data):
        return struct.pack(">I", len(data)) + kind + data + struct.pack(">I", zlib.crc32(kind + data) & 0xFFFFFFFF)
    with open(sys.argv[2], "wb") as out:
        out.write(b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", width, height, 8, 2, 0, 0, 0))
                  + chunk(b"IDAT", zlib.compress(rows)) + chunk(b"IEND", b""))
    """;

  /// <summary>The Python program nibabel is driven by: it reads a volume and draws its first slice as a PNG.</summary>
  /// <remarks>
  /// Bytes and unsigned words are the samples as they are, which is what the probe pictures become. ECAT files are
  /// opened with nibabel's ECAT reader, which nibabel.load no longer picks; their scaled numbers, and the stored
  /// numbers of PAR/REC files and the real values of MINC volumes, are taken as bytes or words where they are whole
  /// numbers that fit. MINC has its dimensions in the order of the file, the slowest first. nibabel does not know
  /// the name .mnc2, and reads vectors, which colours become, in MINC 2 only.
  /// </remarks>
  internal const string NibabelRenderer = """
    import struct, sys, zlib
    import nibabel, numpy
    import nibabel.ecat
    path = sys.argv[1]
    colours = 1
    if path.lower().endswith(".v"):
        image = nibabel.ecat.load(path)
        voxels, stored = numpy.asanyarray(image.dataobj), image.get_data_dtype(0)
    elif path.lower().endswith(".par"):
        image = nibabel.load(path)
        voxels = image.dataobj.get_unscaled()
        stored = voxels.dtype
    elif path.lower().endswith((".mnc", ".mnc2")):
        image = nibabel.load(path) if path.lower().endswith(".mnc") else nibabel.Minc2Image.from_file_map({"image": nibabel.FileHolder(path)})
        voxels, stored = numpy.asanyarray(image.dataobj), image.get_data_dtype()
        colours = 3 if voxels.ndim == 4 and voxels.shape[3] == 3 else 1
        voxels = voxels.reshape((-1, voxels.shape[1], voxels.shape[2] * colours)).T
    else:
        voxels = numpy.asanyarray(nibabel.load(path).dataobj)
        stored = None
    if stored is not None and voxels.dtype.kind != "u" and voxels.size and numpy.all(voxels == numpy.round(voxels)) and voxels.min() >= 0 and voxels.max() <= 65535:
        voxels = voxels.astype("uint8" if stored.itemsize == 1 and voxels.max() <= 255 else "uint16")
    if voxels.dtype.newbyteorder("=") not in ("uint8", "uint16"):
        sys.exit("no picture of %s" % voxels.dtype)
    slice = voxels.reshape(voxels.shape[:2] + (-1,), order="F")[..., 0].T
    height, width = slice.shape
    rows = b"".join(b"\x00" + row.astype(row.dtype.newbyteorder(">")).tobytes() for row in slice)
    def chunk(kind, data):
        return struct.pack(">I", len(data)) + kind + data + struct.pack(">I", zlib.crc32(kind + data) & 0xFFFFFFFF)
    with open(sys.argv[2], "wb") as out:
        out.write(b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", width // colours, height, slice.itemsize * 8, colours - 1, 0, 0, 0))
                  + chunk(b"IDAT", zlib.compress(rows)) + chunk(b"IEND", b""))
    """;

  /// <summary>The Python program SimpleITK is driven by: it reads a volume and draws its first slice as a PNG.</summary>
  internal const string SimpleItkRenderer = """
    import struct, sys, zlib
    import numpy, SimpleITK
    image = SimpleITK.ReadImage(sys.argv[1])
    voxels = SimpleITK.GetArrayFromImage(image)
    if image.GetNumberOfComponentsPerPixel() != 1 or voxels.dtype.newbyteorder("=") not in ("uint8", "uint16"):
        sys.exit("no picture of %s" % voxels.dtype)
    slice = voxels.reshape((-1,) + voxels.shape[-2:])[0]
    height, width = slice.shape
    rows = b"".join(b"\x00" + row.astype(row.dtype.newbyteorder(">")).tobytes() for row in slice)
    def chunk(kind, data):
        return struct.pack(">I", len(data)) + kind + data + struct.pack(">I", zlib.crc32(kind + data) & 0xFFFFFFFF)
    with open(sys.argv[2], "wb") as out:
        out.write(b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", width, height, slice.itemsize * 8, 0, 0, 0, 0))
                  + chunk(b"IDAT", zlib.compress(rows)) + chunk(b"IEND", b""))
    """;

  /// <summary>The Python program MuPDF is driven by: it draws the first page, one pixel of the picture to one of the page.</summary>
  internal const string MuPdfRenderer = """
    import sys
    import pymupdf
    with pymupdf.open(sys.argv[1]) as book:
        page = book[0]
        width, height = (page.get_image_info()[0][key] for key in ("width", "height"))
        page.get_pixmap(matrix=pymupdf.Matrix(width / page.rect.width, height / page.rect.height), alpha=False).save(sys.argv[2])
    """;

  /// <summary>The Python program liffile is driven by: it reads the first image and draws its first plane as a PNG.</summary>
  internal const string LifFileRenderer = """
    import struct, sys, zlib
    import liffile, numpy
    with liffile.LifFile(sys.argv[1]) as file:
        image = file.images[0]
        samples, colours = image.asarray(), 3 if "S" in image.sizes else 1
    if samples.dtype.newbyteorder("=") not in ("uint8", "uint16"):
        sys.exit("no picture of %s" % samples.dtype)
    plane = samples.reshape((-1,) + samples.shape[-3 if colours == 3 else -2:])[0]
    height, width = plane.shape[:2]
    rows = b"".join(b"\x00" + row.astype(row.dtype.newbyteorder(">")).tobytes() for row in plane)
    def chunk(kind, data):
        return struct.pack(">I", len(data)) + kind + data + struct.pack(">I", zlib.crc32(kind + data) & 0xFFFFFFFF)
    with open(sys.argv[2], "wb") as out:
        out.write(b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", width, height, plane.itemsize * 8, colours - 1, 0, 0, 0))
                  + chunk(b"IDAT", zlib.compress(rows)) + chunk(b"IEND", b""))
    """;

  /// <summary>The Python program libcups is driven by: it reads the first page and draws it as a PNG.</summary>
  /// <remarks>
  /// libcups 2 gives the header out in the machine's byte order, and the samples too. Only the colour spaces the
  /// writers here use are drawn: black ink, grey, RGB and RGB with opacity, in chunked colours.
  /// </remarks>
  internal const string LibCupsRenderer = """
    import ctypes, ctypes.util, os, struct, sys, zlib
    cups = ctypes.CDLL(ctypes.util.find_library("cups"))
    cups.cupsRasterOpen.restype = ctypes.c_void_p
    cups.cupsRasterReadHeader2.argtypes = [ctypes.c_void_p, ctypes.c_char_p]
    cups.cupsRasterReadPixels.argtypes = [ctypes.c_void_p, ctypes.c_char_p, ctypes.c_uint]
    raster = cups.cupsRasterOpen(os.open(sys.argv[1], os.O_RDONLY), 0)
    header = ctypes.create_string_buffer(1796)
    if not raster or not cups.cupsRasterReadHeader2(raster, header):
        sys.exit("no page")
    number = lambda at: struct.unpack_from("=I", header.raw, at)[0]
    width, height, depth, stride, order, space = (number(at) for at in (372, 376, 384, 392, 396, 400))
    kind = {0: 0, 3: 0, 18: 0, 1: 2, 19: 2, 20: 2, 2: 6}.get(space)
    if kind is None or order != 0:
        sys.exit("no picture of colour space %d" % space)
    line = ctypes.create_string_buffer(stride)
    rows = []
    for y in range(height):
        if cups.cupsRasterReadPixels(raster, line, stride) != stride:
            sys.exit("line %d is missing" % y)
        row = bytearray(line.raw)
        if depth == 16 and sys.byteorder == "little":
            row[0::2], row[1::2] = row[1::2], row[0::2]
        rows.append(b"\x00" + (bytes(255 - b for b in row) if space == 3 else bytes(row)))
    def chunk(kind, data):
        return struct.pack(">I", len(data)) + kind + data + struct.pack(">I", zlib.crc32(kind + data) & 0xFFFFFFFF)
    with open(sys.argv[2], "wb") as out:
        out.write(b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", width, height, depth, kind, 0, 0, 0))
                  + chunk(b"IDAT", zlib.compress(b"".join(rows))) + chunk(b"IEND", b""))
    """;

  /// <summary>The Python program that runs inside GIMP 3: it opens a file and draws the first layer or brush as a PNG.</summary>
  /// <remarks>GIMP hands a batch command no arguments, so the two names are put in by <see cref="_GimpCommand"/>.</remarks>
  internal const string GimpRenderer = """
    import os, shutil, struct, zlib
    import gi
    gi.require_version("Babl", "0.1")
    from gi.repository import Babl, Gegl, Gimp, Gio
    def samples(buffer, width, height, name):
        return bytes(buffer.get(Gegl.Rectangle.new(0, 0, width, height), 1.0, name, Gegl.AbyssPolicy.NONE))
    if INPUT.lower().endswith(".abr"):
        # GIMP has no picture for these: the file becomes one of its brush files for a moment, and paint is drawn black.
        known = {brush.get_id() for brush in Gimp.brushes_get_list("")}
        folder = os.path.join(Gimp.directory(), "brushes")
        os.makedirs(folder, exist_ok=True)
        copy = os.path.join(folder, "oracle-%d.abr" % os.getpid())
        shutil.copyfile(INPUT, copy)
        try:
            Gimp.brushes_refresh()
            brush = min((b for b in Gimp.brushes_get_list("") if b.get_id() not in known), key=lambda b: b.get_id())
            width, height, depth, kind = brush.get_info().width, brush.get_info().height, 1, 0
            mask = brush.get_mask(width, height, Babl.format("Y' u8"))
            data = bytes(255 - paint for paint in samples(mask, width, height, "Y' u8"))
        finally:
            os.remove(copy)
    else:
        layer = Gimp.file_load(Gimp.RunMode.NONINTERACTIVE, Gio.File.new_for_path(INPUT)).get_layers()[0]
        width, height, depth = layer.get_width(), layer.get_height(), layer.get_bpp()
        kind, name = {1: (0, "Y' u8"), 2: (4, "Y'A u8"), 3: (2, "R'G'B' u8"), 4: (6, "R'G'B'A u8")}[depth]
        data = samples(layer.get_buffer(), width, height, name)
    rows = b"".join(b"\x00" + data[y * width * depth:(y + 1) * width * depth] for y in range(height))
    def chunk(kind, data):
        return struct.pack(">I", len(data)) + kind + data + struct.pack(">I", zlib.crc32(kind + data) & 0xFFFFFFFF)
    with open(OUTPUT, "wb") as out:
        out.write(b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", width, height, 8, kind, 0, 0, 0))
                  + chunk(b"IDAT", zlib.compress(rows)) + chunk(b"IEND", b""))
    """;

  /// <summary>The program with the names of both files, each as a Python literal.</summary>
  private static string _GimpCommand(string input, string output) {
    static string Literal(string text) => "'" + text.Replace("\\", "\\\\").Replace("'", "\\'") + "'";
    return $"INPUT, OUTPUT = {Literal(input)}, {Literal(output)}\n{GimpRenderer}";
  }

  /// <summary>GIMP 3 without its window, from <c>GIMP</c> or the path, or null; earlier ones have another Python.</summary>
  private static readonly Lazy<string?> _gimpConsole = new(static () => {
    var configured = Environment.GetEnvironmentVariable("GIMP");
    var gimp = !string.IsNullOrWhiteSpace(configured) && File.Exists(configured)
      ? configured
      : _OnPath("gimp-console-3") ?? _OnPath("gimp-console");
    if (gimp == null)
      return null;

    var (exitCode, version) = _Run(gimp, ["--version"], ConformanceOracle.Gimp);
    return exitCode == 0 && version.Contains(" 3.", StringComparison.Ordinal) ? gimp : null;
  });

  /// <summary>The Python program VTK is driven by: it reads image data and draws its first slice as a PNG.</summary>
  /// <remarks>Row 0 is y = 0; one component is grey, three are RGB and four RGBA.</remarks>
  internal const string VtkRenderer = """
    import struct, sys, zlib
    import numpy, vtk
    from vtk.util import numpy_support
    path = sys.argv[1]
    reader = vtk.vtkXMLImageDataReader() if path.lower().endswith(".vti") else vtk.vtkStructuredPointsReader()
    reader.SetFileName(path)
    reader.Update()
    data = reader.GetOutput()
    scalars = data.GetPointData().GetScalars() or data.GetPointData().GetArray(0)
    if scalars is None:
        sys.exit("no point data")
    width, height, _ = data.GetDimensions()
    voxels = numpy_support.vtk_to_numpy(scalars)
    components = scalars.GetNumberOfComponents()
    if voxels.dtype.newbyteorder("=") not in ("uint8", "uint16") or components not in (1, 3, 4) or (components > 1 and voxels.dtype != numpy.uint8):
        sys.exit("no picture of %s x %d" % (voxels.dtype, components))
    slice = voxels.reshape(-1, height, width, components)[0]
    rows = b"".join(b"\x00" + row.astype(row.dtype.newbyteorder(">")).tobytes() for row in slice)
    def chunk(kind, data):
        return struct.pack(">I", len(data)) + kind + data + struct.pack(">I", zlib.crc32(kind + data) & 0xFFFFFFFF)
    with open(sys.argv[2], "wb") as out:
        out.write(b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", width, height, slice.itemsize * 8, {1: 0, 3: 2, 4: 6}[components], 0, 0, 0))
                  + chunk(b"IDAT", zlib.compress(rows)) + chunk(b"IEND", b""))
    """;

  /// <summary>
  /// The Python program MRtrix3 is driven by: <c>mrconvert</c> reads the image and writes it as NIfTI in its own
  /// order, which nibabel only unpacks; the first slice becomes a PNG. Its own PNG export crashes.
  /// </summary>
  internal const string MrTrixRenderer = """
    import os, struct, subprocess, sys, tempfile, zlib
    import nibabel, numpy
    with tempfile.TemporaryDirectory() as scratch:
        converted = os.path.join(scratch, "converted.nii")
        subprocess.run([sys.argv[3], "-quiet", "-strides", "1,2,3,4", sys.argv[1], converted], check=True)
        voxels = numpy.asanyarray(nibabel.load(converted).dataobj).copy()
    if voxels.dtype.newbyteorder("=") not in ("uint8", "uint16"):
        sys.exit("no picture of %s" % voxels.dtype)
    if voxels.ndim < 3:
        voxels = voxels.reshape(voxels.shape + (1,) * (3 - voxels.ndim))
    slice = voxels.reshape(voxels.shape[:2] + (-1,), order="F")[..., 0].T
    height, width = slice.shape
    rows = b"".join(b"\x00" + row.astype(row.dtype.newbyteorder(">")).tobytes() for row in slice)
    def chunk(kind, data):
        return struct.pack(">I", len(data)) + kind + data + struct.pack(">I", zlib.crc32(kind + data) & 0xFFFFFFFF)
    with open(sys.argv[2], "wb") as out:
        out.write(b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", width, height, slice.itemsize * 8, 0, 0, 0, 0))
                  + chunk(b"IDAT", zlib.compress(rows)) + chunk(b"IEND", b""))
    """;

  /// <summary>A Python that can import a module, or null; the variable names one off the path.</summary>
  private static string? _PythonWith(string variable, string module, ConformanceOracle oracle) {
    var configured = Environment.GetEnvironmentVariable(variable);
    var python = !string.IsNullOrWhiteSpace(configured) && File.Exists(configured)
      ? configured
      : _OnPath("python3") ?? _OnPath("python");
    if (python == null)
      return null;

    var (exitCode, _) = _Run(python, ["-I", "-c", "import " + module], oracle);
    return exitCode == 0 ? python : null;
  }

  private static readonly Lazy<string?> _simpleItkPython = new(static () => _PythonWith("SIMPLEITK_PYTHON", "SimpleITK", ConformanceOracle.SimpleItk));

  private static readonly Lazy<string?> _vtkPython = new(static () => _PythonWith("VTK_PYTHON", "vtk", ConformanceOracle.Vtk));

  private static readonly Lazy<string?> _lifFilePython = new(static () => _PythonWith("LIFFILE_PYTHON", "liffile", ConformanceOracle.LifFile));

  private static readonly Lazy<string?> _muPdfPython = new(static () => _PythonWith("PYMUPDF_PYTHON", "pymupdf", ConformanceOracle.MuPdf));

  /// <summary><c>mrconvert</c>, from <c>MRCONVERT</c> or the path, or null.</summary>
  private static string? _MrConvert {
    get {
      var configured = Environment.GetEnvironmentVariable("MRCONVERT");
      return !string.IsNullOrWhiteSpace(configured) && File.Exists(configured) ? configured : _OnPath("mrconvert");
    }
  }

  /// <summary>A Python that can import nibabel, or null; <c>NIBABEL_PYTHON</c> names one off the path.</summary>
  private static readonly Lazy<string?> _nibabelPython = new(static () => {
    var configured = Environment.GetEnvironmentVariable("NIBABEL_PYTHON");
    var python = !string.IsNullOrWhiteSpace(configured) && File.Exists(configured)
      ? configured
      : _OnPath("python3") ?? _OnPath("python");
    if (python == null)
      return null;

    var (exitCode, _) = _Run(python, ["-I", "-c", "import nibabel"], ConformanceOracle.Nibabel);
    return exitCode == 0 ? python : null;
  });

  /// <summary>A Python on a machine that has libcups, or null; <c>PYTHON</c> names one off the path.</summary>
  private static readonly Lazy<string?> _libCupsPython = new(static () => {
    var configured = Environment.GetEnvironmentVariable("PYTHON");
    var python = !string.IsNullOrWhiteSpace(configured) && File.Exists(configured)
      ? configured
      : _OnPath("python3") ?? _OnPath("python");
    if (python == null)
      return null;

    var (exitCode, _) = _Run(
      python, ["-I", "-c", "import ctypes, ctypes.util; ctypes.CDLL(ctypes.util.find_library('cups') or 'missing').cupsRasterReadHeader2"],
      ConformanceOracle.LibCups);
    return exitCode == 0 ? python : null;
  });

  /// <summary>Whether this machine's Python can import pyembroidery, asked once.</summary>
  private static readonly Lazy<bool> _pyEmbroideryImportable = new(static () => {
    var python = _OnPath(OperatingSystem.IsWindows() ? "python" : "python3");
    var configured = Environment.GetEnvironmentVariable("PYTHON");
    if (!string.IsNullOrWhiteSpace(configured) && File.Exists(configured))
      python = configured;
    if (python == null)
      return false;

    var (exitCode, _) = _Run(python, ["-c", "import pyembroidery"], ConformanceOracle.PyEmbroidery);
    return exitCode == 0;
  });

  /// <summary>
  /// The extensions it is worth asking this tool about, or null where the tool reads many formats
  /// and the only way to find out is to ask.
  /// </summary>
  /// <remarks>
  /// A single-format decoder handed something else spends a process start to say what its own name
  /// already said. The general-purpose tools have no such list here on purpose: RECOIL's catalogue
  /// and ImageMagick's are both older than their binaries and each misses formats it reads
  /// perfectly well, so the file is handed over and the tool speaks for itself.
  /// <para/>
  /// IrfanView is in that second group for a reason worth stating, because its documentation invites
  /// the opposite conclusion: the extension it is handed does not decide which reader it uses. A PNG
  /// renamed to an extension it has never heard of comes back decoded, so a list of names would only
  /// hide answers it is willing to give.
  /// <para/>
  /// Ghostscript has one because it is not general-purpose at all. It reads the PostScript language
  /// and nothing else, and the names below are every one the four formats in that family go by.
  /// </remarks>
  public static IReadOnlyCollection<string>? OnlyForExtensions(ConformanceOracle oracle) => oracle switch {
    ConformanceOracle.DWebp => new[] { ".webp" },
    ConformanceOracle.Djxl => new[] { ".jxl" },
    ConformanceOracle.OpjDecompress => new[] { ".jp2", ".j2k", ".jpc", ".jpf", ".jpx", ".j2c" },
    ConformanceOracle.HeifDec => new[] { ".heic", ".heif", ".hif", ".avci" },
    ConformanceOracle.AvifDec => new[] { ".avif", ".avifs" },
    // WOFF2 is a Brotli stream, which fontTools hands to a module of its own that need not be there.
    ConformanceOracle.FontTools => _fontToolsUnpacksBrotli.Value
      ? new[] { ".otf", ".ttf", ".ttc", ".otc", ".woff", ".pfb", ".pfa", ".woff2" }
      : new[] { ".otf", ".ttf", ".ttc", ".otc", ".woff", ".pfb", ".pfa" },
    ConformanceOracle.Basisu => new[] { ".basis" },
    // nibabel has readers for more; the renderer draws what these hold.
    ConformanceOracle.Nibabel => new[] { ".mgh", ".mgz", ".v", ".par", ".mnc", ".mnc2" },
    ConformanceOracle.SimpleItk => new[] { ".gipl" },
    ConformanceOracle.Vtk => new[] { ".vtk", ".vti" },
    ConformanceOracle.MrTrix => new[] { ".mif", ".mih" },
    ConformanceOracle.LibCups => new[] { ".cups", ".pwg" },
    ConformanceOracle.LifFile => new[] { ".lif", ".lof", ".xlef", ".xlif", ".xlcf" },
    // MuPDF opens far more; in this table it stands for comic books, of which it reads the packings written here.
    ConformanceOracle.MuPdf => new[] { ".cbz", ".cbt" },
    // GIMP opens far more; it takes seconds to start and is asked about brushes only.
    ConformanceOracle.Gimp => new[] { ".gih", ".abr" },
    // Deark opens far more, and names what it writes differently for each; the names are known for resource forks.
    ConformanceOracle.Deark => new[] { ".rsrc" },
    // ansilove takes any other name than these for an ANSI file, and of .bin files it does not read the width.
    ConformanceOracle.AnsiLove => new[] { ".adf", ".ans", ".idf", ".nfo", ".pcb", ".tnd", ".xb" },
    ConformanceOracle.Ghostscript => new[] {
      ".ps", ".ps1", ".ps2", ".ps3", ".prn", ".pdx",
      ".eps", ".epsf", ".epsi", ".epi", ".ept",
      ".ai", ".pdf",
    },
    // The embroidery formats pyembroidery 1.5.1 reads. It picks its reader by the name alone.
    ConformanceOracle.PyEmbroidery => new[] {
      ".dst", ".pes", ".pec", ".exp", ".jef", ".vp3", ".xxx", ".u01", ".tbf", ".tap", ".shv", ".sew", ".hus",
    },
    _ => null,
  };

  /// <summary>Hands one written file to one tool and asks what it makes of it.</summary>
  /// <param name="oracle">The tool to ask.</param>
  /// <param name="path">The file this package's writer produced.</param>
  /// <param name="entry">The format that wrote it, whose own reader is the second opinion.</param>
  /// <param name="source">The picture that was handed to the writer.</param>
  public static (Verdict Verdict, string Detail) Ask(ConformanceOracle oracle, string path, FormatEntry entry, RawImage source) {
    var executable = _Executable(oracle);
    if (executable == null)
      return (Verdict.Absent, "not installed here");

    var extensions = OnlyForExtensions(oracle);
    if (extensions != null && !extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase))
      return (Verdict.NoOpinion, "reads no format that goes by this name");

    var output = _OutputPath(oracle, path);
    try {
      var (exitCode, diagnostics) = _Run(executable, _Arguments(oracle, path, output), oracle);
      if (exitCode == null)
        return (Verdict.Rejected, diagnostics.Length == 0 ? "it would not run" : _FirstLine(diagnostics));

      // The several ways of saying "I have never heard of this format", which is the tool declining
      // to judge rather than judging. Blaming the writer for them would measure the tool's build.
      if (_IsNoOpinion(diagnostics) || _NeverHeardOfTheName(oracle, diagnostics))
        return (Verdict.NoOpinion, _FirstLine(diagnostics));

      var rebuilt = _ReadPng(output);
      if (rebuilt == null)
        return (Verdict.Rejected, diagnostics.Length == 0 ? "it produced no picture" : _FirstLine(diagnostics));

      return WriterOracleComparison.Judge(entry, path, source, rebuilt);
    } finally {
      _DeleteOutput(oracle, output);
    }
  }

  /// <summary>
  /// A file of this format that somebody else produced, carried in this repository, and what it is.
  /// </summary>
  /// <remarks>
  /// The control in <see cref="CannotReadThisFormatAtAll"/>. It has to be a file this package did not
  /// write, or the question it answers is circular; and it has to be the same shape as what the
  /// writer produces, or a refusal of it says nothing about a refusal of ours. For HEIF,
  /// <c>main10.heic</c> is libheif's, branded
  /// <c>heix</c>/<c>miaf</c> where this writer brands <c>heic</c>/<c>mif1</c>, and it carries the
  /// same thing inside — one intra-coded HEVC item.
  /// <para/>
  /// Aseprite has one because ImageMagick's reader stopped reading the format. The specification
  /// gives the header's magic as the little-endian word 0xA5E0, the bytes E0 A5 on disk, and
  /// Aseprite, LibreSprite and every independent reader check for exactly that. ImageMagick's
  /// <c>ase.c</c> compared against 0xA5E0 too until its commit 816368f007 (2026-10-22, its answer
  /// to issue #9057, which was about the swapped byte order of its format-detection signature in
  /// <c>ase.h</c>), which swapped the constant in the reader instead. From 7.1.2-36 on it refuses
  /// every real sprite with "improper image header", and writes its own with the bytes reversed.
  /// <c>aseprite_py_control.aseprite</c> is a 4x3 RGBA sprite written by aseprite-py 0.1.1
  /// (Apache-2.0), an implementation of the specification independent of this one, which reads it
  /// and reads what this writer produces pixel for pixel. A build that refuses it cannot read
  /// Aseprite at all, and a build that reads it is still held to this writer's output.
  /// <para/>
  /// Visio has one because LibreOffice reads it with a module that also needs libwpg. Where that library
  /// is missing, it says nothing of the kind but opens the file as text and makes a picture of the letters.
  /// </remarks>
  private static (string File, string What)? _ControlFileFor(FormatEntry entry) => entry.Format switch {
    ImageFormat.Heif => (
      Path.Combine(AppContext.BaseDirectory, "Fixtures", "Heif", "main10.heic"),
      "a HEIC libheif wrote, not this package"),
    ImageFormat.Aseprite => (
      Path.Combine(AppContext.BaseDirectory, "Fixtures", "Aseprite", "aseprite_py_control.aseprite"),
      "an Aseprite sprite aseprite-py wrote to the specification, not this package"),
    ImageFormat.Visio => (
      Path.Combine(AppContext.BaseDirectory, "VisioFixtures", "Visio6TextFieldsWithUnits.vsd"),
      "a drawing Visio wrote, not this package"),
    _ => null,
  };

  /// <summary>
  /// Whether the tool has no reader for this format at all, proven by handing it a file of that
  /// format that this package did not write.
  /// </summary>
  /// <remarks>
  /// <see cref="_IsNoOpinion"/> catches the tools that say so in words. FFmpeg does not: a build
  /// without HEIF support probes the file as MP4, finds no <c>moov</c>, and answers <c>moov atom not
  /// found</c> — which is also what it would say about an MP4 this package had truncated, so the
  /// words cannot be told apart and a check keyed to them would be keyed to a guess. What can be told
  /// apart is what the tool does with somebody else's file. A build that refuses libheif's HEIC
  /// refuses ours for a reason that has nothing to do with ours; a build that reads libheif's and
  /// refuses ours has read the format and disagreed, which is the whole worth of the column, and is
  /// still a failure.
  /// <para/>
  /// So this narrows nothing away on a capable machine. The control is a fixed file no writer here
  /// can influence, and while it decodes, every rejection of our output is reported as one.
  /// </remarks>
  public static bool CannotReadThisFormatAtAll(ConformanceOracle oracle, FormatEntry entry, out string detail) {
    detail = string.Empty;

    var control = _ControlFileFor(entry);
    var executable = _Executable(oracle);
    if (control == null || executable == null || !File.Exists(control.Value.File))
      return false;

    var output = _OutputPath(oracle, control.Value.File);
    try {
      var (exitCode, diagnostics) = _Run(executable, _Arguments(oracle, control.Value.File, output), oracle);

      // It read a file nobody here wrote, so its refusal of ours is about ours.
      if (exitCode == 0 && _ReadPng(output) != null && !_TookItForText(oracle, diagnostics))
        return false;

      detail = $"handed {Path.GetFileName(control.Value.File)} — {control.Value.What} — it answered "
               + (diagnostics.Length == 0 ? "with no picture at all" : _FirstLine(diagnostics));

      return true;
    } finally {
      _DeleteOutput(oracle, output);
    }
  }

  /// <summary>Whether LibreOffice opened a drawing as a letter, which it does with files it has no reader for.</summary>
  private static bool _TookItForText(ConformanceOracle oracle, string diagnostics)
    => oracle == ConformanceOracle.LibreOffice && diagnostics.Contains("as a Writer document", StringComparison.Ordinal);

  /// <summary>The tool's own account of which build it is, so a skip can name the binary that could not.</summary>
  /// <remarks>
  /// Reported, never acted on. Nothing here compares a version against a number: a build number is a
  /// guess at a capability and a wrong one as soon as a distribution backports a patch, so what a
  /// check acts on is what the binary did when it was asked and this is only how the answer is
  /// attributed.
  /// </remarks>
  public static string Identify(ConformanceOracle oracle) {
    var executable = _Executable(oracle);
    if (executable == null)
      return $"{oracle.DisplayName()} is not on this machine";

    if (oracle != ConformanceOracle.FFmpeg)
      return executable;

    var (_, banner) = _Run(executable, ["-hide_banner", "-version"], oracle);

    return banner.Trim().Length == 0 ? executable : _FirstLine(banner);
  }

  /// <summary>
  /// Hands one written file to one tool and returns the picture the tool rebuilt from it, or
  /// <c>null</c> where the tool is absent, has no reader for the name, or would not decode it.
  /// </summary>
  /// <remarks>
  /// <see cref="Ask"/> reaches a verdict and reports it in words. A caller that wants to measure the
  /// samples itself — the WebP fixture compares channel for channel against a reference of its own —
  /// needs the picture rather than the verdict, and this is where it gets it.
  /// </remarks>
  public static RawImage? Rebuild(ConformanceOracle oracle, string path) {
    var executable = _Executable(oracle);
    if (executable == null)
      return null;

    var output = _OutputPath(oracle, path);
    try {
      var (exitCode, _) = _Run(executable, _Arguments(oracle, path, output), oracle);
      if (exitCode is not 0 || !File.Exists(output))
        return null;

      return FormatRegistry.GetEntry(ImageFormat.Png)?.LoadRawImageFromBytes(File.ReadAllBytes(output));
    } catch (IOException) {
      return null;
    } finally {
      _DeleteOutput(oracle, output);
    }
  }

  private static string _OutputPath(ConformanceOracle oracle, string input) {
    // basisu -unpack names its PNGs after the input; with -output_path the
    // first image's first level lands at a name that can be known in advance, in a directory of its own.
    if (oracle == ConformanceOracle.Basisu) {
      var unpackDirectory = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
      Directory.CreateDirectory(unpackDirectory);
      return Path.Combine(unpackDirectory, Path.GetFileNameWithoutExtension(input) + "_unpacked_rgba_RGBA32_0_0000.png");
    }

    // deark numbers its files: a colour icon comes second, behind the same in black and white.
    if (oracle == ConformanceOracle.Deark) {
      var extractDirectory = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
      Directory.CreateDirectory(extractDirectory);
      return Path.Combine(extractDirectory, "deark.001.cicn.png");
    }

    if (oracle != ConformanceOracle.LibreOffice)
      return Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".png");

    // soffice chooses the output file name from the input stem; isolate each invocation so parallel
    // tests cannot collide and so an already-running desktop instance cannot steal the conversion.
    var directory = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
    Directory.CreateDirectory(directory);
    return Path.Combine(directory, Path.GetFileNameWithoutExtension(input) + ".png");
  }

  private static void _DeleteOutput(ConformanceOracle oracle, string output) {
    try { File.Delete(output); } catch { /* best effort */ }

    if (oracle is ConformanceOracle.LibreOffice or ConformanceOracle.Basisu or ConformanceOracle.Deark)
      try { Directory.Delete(Path.GetDirectoryName(output)!, recursive: true); } catch { /* best effort */ }
  }

  private static string _FirstLine(string text) {
    var trimmed = text.Trim();
    var end = trimmed.IndexOf('\n');

    return end < 0 ? trimmed : trimmed[..end].Trim();
  }

  /// <summary>
  /// Whether the tool declined to look rather than looked and disagreed.
  /// </summary>
  /// <remarks>
  /// The difference is the whole value of the oracle column, and it is not always obvious from the
  /// exit code: a tool that reads a format by shelling out to another program reports a missing
  /// helper the same way it reports a corrupt file. ImageMagick reads PDF through Ghostscript and
  /// says <c>FailedToExecuteCommand</c> when it is not installed, which is what the Windows runner
  /// does — the same file it accepts on a machine that has it. Counting that as a rejection would
  /// make the claim look false on one platform and true on another, when nothing about the bytes
  /// changed.
  /// </remarks>
  private static bool _IsNoOpinion(string diagnostics)
    => diagnostics.Contains("no decode delegate", StringComparison.OrdinalIgnoreCase)
      || diagnostics.Contains("must specify image size", StringComparison.OrdinalIgnoreCase)
      || diagnostics.Contains("delegate failed", StringComparison.OrdinalIgnoreCase)
      || diagnostics.Contains("FailedToExecuteCommand", StringComparison.OrdinalIgnoreCase)
      || diagnostics.Contains("DelegateLibrarySupportNotBuiltIn", StringComparison.OrdinalIgnoreCase)
      || diagnostics.Contains("NoDecodeDelegateForThisImageFormat", StringComparison.OrdinalIgnoreCase)
      || diagnostics.Contains("UnableToOpenBlob", StringComparison.OrdinalIgnoreCase);

  /// <summary>Whether a tool that chooses its reader by content has declined to look at all.</summary>
  /// <remarks>
  /// <c>nconvert</c> picks a loader by sniffing the bytes and not by the name — a PNG called
  /// <c>.xyzzy</c> converts — and what it says on failure records how far it got. A loader that
  /// claimed the file and then could not follow it answers <c>Can't read file</c>, or complains in
  /// its own words about the field it did not like; that is a reader disagreeing, and it is a
  /// rejection. <c>Don't know how to read this picture</c> is the other answer and means no loader
  /// claimed the bytes at all.
  /// <para/>
  /// That second answer covers two cases which cannot be told apart from here: a format XnView has
  /// never implemented, and a header so wrong that the loader which would have read it did not
  /// recognise the file as its own. The column's claim is specifically that the tool read the file
  /// and disagreed, so the ambiguous answer is recorded as no opinion rather than guessed at.
  /// <para/>
  /// The catalogue beside the binary was the obvious tie-breaker — <c>Formats.txt</c>, which
  /// <c>Conformance.Recoil.Tests.XnViewOracle</c> reads for its own gating — and measuring it over
  /// this registry is what ruled it out. An extension in that table is not a reader for the format
  /// that goes by it here: taking a listed extension as proof XnView implements the format turned
  /// 120 formats it has plainly never heard of into writers it rejects, purely on our spelling of a
  /// name colliding with somebody else's.
  /// <para/>
  /// What survives the rule is the case worth having: a writer whose container is right and whose
  /// payload is not gets its loader claimed and then refused, which is the shape the defects this
  /// column exists to find actually take.
  /// </remarks>
  private static bool _NeverHeardOfTheName(ConformanceOracle oracle, string diagnostics)
    => oracle == ConformanceOracle.XnView
      && diagnostics.Contains("know how to read", StringComparison.OrdinalIgnoreCase);

  private static string[] _Arguments(ConformanceOracle oracle, string input, string output) => oracle switch {
    ConformanceOracle.Recoil2Png => ["-o", output, input],
    ConformanceOracle.ImageMagick => [input + "[0]", "png:" + output],
    // -noholder keeps it from reading a '#' or a '%' in a temporary name as a placeholder to expand,
    // and -overwrite stops it stalling on a name that already exists.
    ConformanceOracle.XnView => ["-quiet", "-noholder", "-overwrite", "-out", "png", "-o", output, input],
    ConformanceOracle.DWebp => [input, "-o", output],
    ConformanceOracle.Djxl => [input, output],
    ConformanceOracle.OpjDecompress => ["-i", input, "-o", output],
    ConformanceOracle.HeifDec => [input, output],
    ConformanceOracle.AvifDec => [input, output],
    ConformanceOracle.FFmpeg => ["-hide_banner", "-loglevel", "error", "-y", "-i", input, "-frames:v", "1", output],
    ConformanceOracle.LibreOffice => _LibreOfficeArguments(input, output),
    ConformanceOracle.Basisu => ["-unpack", "-no_ktx", "-output_path", Path.GetDirectoryName(output)!, input],

    // fontTools reads the font and a small rasteriser beside it fills the outlines on the sheet the
    // font formats here draw. See Formats/OpenTypeCff/Fixtures/fonttools_sheet.py.
    ConformanceOracle.FontTools => ["-I", _FontToolsSheetScript, "sheet", input, output],

    // Everywhere but Windows the executable is Wine and the program is its first argument. /silent
    // is what makes it usable with nobody present: without it a file it cannot read raises a dialog
    // and the process waits forever for somebody to dismiss it.
    ConformanceOracle.IrfanView => OperatingSystem.IsWindows()
      ? [input, "/convert=" + output, "/silent"]
      : [_IrfanView!, _AsWindowsPath(input), "/convert=" + _AsWindowsPath(output), "/silent"],

    ConformanceOracle.PyEmbroidery => ["-c", PyEmbroideryRenderer, input, output],
    ConformanceOracle.Nibabel => ["-I", "-c", NibabelRenderer, input, output],
    ConformanceOracle.SimpleItk => ["-I", "-c", SimpleItkRenderer, input, output],
    ConformanceOracle.Vtk => ["-I", "-c", VtkRenderer, input, output],
    ConformanceOracle.MrTrix => ["-I", "-c", MrTrixRenderer, input, output, _MrConvert!],
    ConformanceOracle.LibCups => ["-I", "-c", LibCupsRenderer, input, output],
    ConformanceOracle.LifFile => ["-I", "-c", LifFileRenderer, input, output],
    ConformanceOracle.MuPdf => ["-I", "-c", MuPdfRenderer, input, output],
    ConformanceOracle.Gimp => ["-i", "-d", "-f", "-s", "--batch-interpreter=python-fu-eval", "-b", _GimpCommand(input, output), "--quit"],
    ConformanceOracle.Deark => ["-q", "-m", "macrsrc", "-od", Path.GetDirectoryName(output)!, "-o", "deark", input],
    // Only for .ans, .nfo and .tnd does ansilove need to be told to take width and grounds from SAUCE, and for others it means more than that.
    ConformanceOracle.AnsiLove => Path.GetExtension(input).ToLowerInvariant() is ".ans" or ".nfo" or ".tnd" ? ["-q", "-S", "-o", output, input] : ["-q", "-o", output, input],
    ConformanceOracle.Ghostscript => [
      "-dQUIET", "-dBATCH", "-dNOPAUSE", "-dSAFER",
      "-sDEVICE=png16m",
      // The bounding box the file states rather than whatever medium the interpreter defaults to,
      // so the size that comes back is the size the file claims and not the size of a sheet of A4.
      "-dEPSCrop", "-dUseCropBox",
      "-dFirstPage=1", "-dLastPage=1",
      // One point to the pixel, which is what all four writers in this family mean: each states a
      // box the size of the picture in points, and each stretches the picture over exactly that box.
      // The PostScript and Illustrator writers used to scale by three quarters instead, as though a
      // point were a pixel at ninety-six to the inch, so that no single resolution could match both
      // conventions; they now say the same thing as the EPS and PDF writers beside them.
      "-r72",
      "-sOutputFile=" + output,
      // A page painted black before the file gets to it. Ghostscript's default sheet is white, and
      // a file that draws nothing at all therefore comes back as a white rectangle of exactly the
      // right size — which is indistinguishable from a decode to anything looking at geometry, and
      // one of the writers here does precisely that. Starting from black makes an undrawn page an
      // empty one, which is what it is.
      "-c", "<</BeginPage{pop gsave 0 0 0 setrgbcolor clippath fill grestore}>> setpagedevice",
      "-f", input,
    ],
    // GDAL_PAM_ENABLED=NO keeps it from leaving an .aux.xml beside either file.
    // NTv2 has four numbers for each node, which GDAL would take for red, green, blue and opacity.
    ConformanceOracle.Gdal when Path.GetExtension(input).Equals(".gsb", StringComparison.OrdinalIgnoreCase)
      => ["-q", "--config", "GDAL_PAM_ENABLED", "NO", "-b", "1", "-of", "PNG", input, output],
    ConformanceOracle.Gdal => ["-q", "--config", "GDAL_PAM_ENABLED", "NO", "-of", "PNG", input, output],
    _ => throw new NotSupportedException($"{oracle} has no runner here."),
  };

  private static string[] _LibreOfficeArguments(string input, string output) {
    var directory = Path.GetDirectoryName(output)!;
    var profile = new Uri(Path.GetFullPath(Path.Combine(directory, "profile"))).AbsoluteUri;
    return [$"-env:UserInstallation={profile}", "--headless", .. _LibreOfficeConversion(input, directory)];
  }

  /// <summary>What to convert into what.</summary>
  /// <remarks>
  /// A metafile opened by itself is put somewhere on a sheet of A4 and the sheet is exported. So it
  /// is handed over inside a drawing whose page it fills, and exported with the size its header states.
  /// </remarks>
  private static string[] _LibreOfficeConversion(string input, string directory) {
    // A drawing states its page to a hundredth of a millimetre, so the pixels are asked for by number.
    if (Path.GetExtension(input).ToLowerInvariant() is ".odg" or ".otg" or ".fodg" or ".sxd" or ".std") {
      var info = OpenDocumentDrawingFile.ReadImageInfo(File.ReadAllBytes(input))!.Value;
      return ["--convert-to", _PngOf(info.Width, info.Height), "--outdir", directory, input];
    }

    if (Path.GetExtension(input).ToLowerInvariant() is ".vsdx" or ".vdx" or ".vsd") {
      var info = VisioFile.ReadImageInfo(File.ReadAllBytes(input))!.Value;
      return ["--convert-to", _PngOf(info.Width, info.Height), "--outdir", directory, input];
    }

    if (!input.EndsWith(".emf", StringComparison.OrdinalIgnoreCase))
      return ["--convert-to", "png", "--outdir", directory, input];

    var file = File.ReadAllBytes(input);
    var width = Math.Round(BitConverter.ToInt32(file, 32) * 96 / 2540.0);
    var height = Math.Round(BitConverter.ToInt32(file, 36) * 96 / 2540.0);
    var page = Path.Combine(directory, Path.GetFileNameWithoutExtension(input) + ".fodg");
    File.WriteAllText(page, $"""
      <?xml version="1.0" encoding="UTF-8"?>
      <office:document xmlns:office="urn:oasis:names:tc:opendocument:xmlns:office:1.0" xmlns:style="urn:oasis:names:tc:opendocument:xmlns:style:1.0" xmlns:draw="urn:oasis:names:tc:opendocument:xmlns:drawing:1.0" xmlns:svg="urn:oasis:names:tc:opendocument:xmlns:svg-compatible:1.0" xmlns:fo="urn:oasis:names:tc:opendocument:xmlns:xsl-fo-compatible:1.0" office:version="1.3" office:mimetype="application/vnd.oasis.opendocument.graphics">
      <office:automatic-styles><style:page-layout style:name="P"><style:page-layout-properties fo:margin="0cm" fo:page-width="21cm" fo:page-height="29.7cm"/></style:page-layout></office:automatic-styles>
      <office:master-styles><style:master-page style:name="M" style:page-layout-name="P"/></office:master-styles>
      <office:body><office:drawing><draw:page draw:master-page-name="M"><draw:frame svg:x="0cm" svg:y="0cm" svg:width="21cm" svg:height="29.7cm"><draw:image draw:mime-type="image/x-emf"><office:binary-data>{Convert.ToBase64String(file)}</office:binary-data></draw:image></draw:frame></draw:page></office:drawing></office:body></office:document>
      """);
    return ["--convert-to", _PngOf(width, height), "--outdir", directory, page];

    static string _PngOf(double width, double height) => $$$"""png:draw_png_Export:{"PixelWidth":{"type":"long","value":"{{{width}}}"},"PixelHeight":{"type":"long","value":"{{{height}}}"}}""";
  }

  /// <summary>Where the tool is, or null when the machine has not got it.</summary>
  /// <remarks>
  /// The environment variable comes first for every one of them, so a build that keeps its oracles
  /// somewhere other than the path can point at them one by one.
  /// </remarks>
  private static string? _Executable(ConformanceOracle oracle) {
    // The one oracle that is not a program of its own here: a Windows binary whose whereabouts is
    // IRFANVIEW and which everywhere else is started by Wine, so both have to be present.
    if (oracle == ConformanceOracle.IrfanView) {
      var irfanView = _IrfanView;

      return irfanView == null ? null : OperatingSystem.IsWindows() ? irfanView : _OnPath("wine");
    }

    // pyembroidery is a Python package rather than a program: the executable is Python, and it only
    // counts as present where that Python can import the package.
    if (oracle == ConformanceOracle.PyEmbroidery) {
      if (!_pyEmbroideryImportable.Value)
        return null;

      var configuredPython = Environment.GetEnvironmentVariable("PYTHON");
      return !string.IsNullOrWhiteSpace(configuredPython) && File.Exists(configuredPython)
        ? configuredPython
        : _OnPath(OperatingSystem.IsWindows() ? "python" : "python3");
    }

    if (oracle == ConformanceOracle.FontTools)
      return _FontToolsPython.Value;

    if (oracle == ConformanceOracle.Nibabel)
      return _nibabelPython.Value;

    if (oracle == ConformanceOracle.SimpleItk)
      return _simpleItkPython.Value;

    if (oracle == ConformanceOracle.Vtk)
      return _vtkPython.Value;

    if (oracle == ConformanceOracle.MrTrix)
      return _MrConvert == null ? null : _nibabelPython.Value;

    if (oracle == ConformanceOracle.LibCups)
      return _libCupsPython.Value;

    if (oracle == ConformanceOracle.LifFile)
      return _lifFilePython.Value;

    if (oracle == ConformanceOracle.MuPdf)
      return _muPdfPython.Value;

    if (oracle == ConformanceOracle.Gimp)
      return _gimpConsole.Value;

    var (variable, name) = oracle switch {
      ConformanceOracle.Recoil2Png => ("RECOIL2PNG", "recoil2png"),
      ConformanceOracle.ImageMagick => ("IMAGEMAGICK", "magick"),
      ConformanceOracle.XnView => ("NCONVERT", "nconvert"),
      ConformanceOracle.DWebp => ("DWEBP", "dwebp"),
      ConformanceOracle.Djxl => ("DJXL", "djxl"),
      ConformanceOracle.OpjDecompress => ("OPJ_DECOMPRESS", "opj_decompress"),
      ConformanceOracle.HeifDec => ("HEIF_DEC", "heif-dec"),
      ConformanceOracle.AvifDec => ("AVIFDEC", "avifdec"),
      ConformanceOracle.FFmpeg => ("FFMPEG", "ffmpeg"),
      ConformanceOracle.LibreOffice => ("LIBREOFFICE", "soffice"),
      ConformanceOracle.Basisu => ("BASISU", "basisu"),
      ConformanceOracle.Deark => ("DEARK", "deark"),
      ConformanceOracle.AnsiLove => ("ANSILOVE", "ansilove"),
      ConformanceOracle.Ghostscript => ("GHOSTSCRIPT", OperatingSystem.IsWindows() ? "gswin64c" : "gs"),
      ConformanceOracle.Gdal => ("GDAL_TRANSLATE", "gdal_translate"),
      _ => (null, null),
    };

    if (name == null)
      return null;

    var configured = Environment.GetEnvironmentVariable(variable!);
    if (!string.IsNullOrWhiteSpace(configured) && File.Exists(configured))
      return configured;

    return _OnPath(name);
  }

  /// <summary>The script that draws a font's glyph sheet through fontTools.</summary>
  private static string _FontToolsSheetScript => Path.Combine(AppContext.BaseDirectory, "Fixtures", "OpenTypeCff", "fonttools_sheet.py");

  /// <summary>
  /// A Python that has fontTools and numpy, or null. Python on its own is not the tool: the claim is
  /// fontTools', so a machine whose Python lacks it has not got the oracle.
  /// </summary>
  private static readonly Lazy<string?> _FontToolsPython = new(static () => {
    var configured = Environment.GetEnvironmentVariable("FONTTOOLS_PYTHON");
    var python = !string.IsNullOrWhiteSpace(configured) && File.Exists(configured)
      ? configured
      : _OnPath("python3") ?? _OnPath("python");
    if (python == null || !File.Exists(_FontToolsSheetScript))
      return null;

    var (exitCode, _) = _Run(python, ["-I", "-c", "import fontTools.ttLib, numpy"], ConformanceOracle.FontTools);
    return exitCode == 0 ? python : null;
  });

  private static readonly Lazy<bool> _fontToolsUnpacksBrotli = new(static ()
    => _FontToolsPython.Value is { } python && _Run(python, ["-I", "-c", "import brotli"], ConformanceOracle.FontTools).ExitCode == 0);

  private static string? _OnPath(string name) {
    var candidates = OperatingSystem.IsWindows() ? new[] { name + ".exe", name } : [name];

    foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)) {
      if (string.IsNullOrWhiteSpace(directory))
        continue;

      foreach (var candidate in candidates) {
        try {
          var full = Path.Combine(directory, candidate);
          if (File.Exists(full))
            return full;
        } catch (ArgumentException) {
          // A PATH entry with characters a path cannot hold. Not a place the tool is.
        }
      }
    }

    return null;
  }

  private static (int? ExitCode, string Diagnostics) _Run(string executable, string[] arguments, ConformanceOracle oracle) {
    var startInfo = new ProcessStartInfo(executable) {
      RedirectStandardOutput = true,
      RedirectStandardError = true,
      UseShellExecute = false,
    };

    foreach (var argument in arguments)
      startInfo.ArgumentList.Add(argument);

    // ImageMagick reads its policy and delegate configuration from the environment, and a machine
    // whose delegates shell out can take far longer than the picture warrants.
    if (oracle == ConformanceOracle.ImageMagick)
      startInfo.Environment["MAGICK_DEBUG"] = "None";

    // Wine's own commentary is louder than anything IrfanView says, and what it says is the answer
    // this is after.
    if (oracle == ConformanceOracle.IrfanView)
      startInfo.Environment["WINEDEBUG"] = "-all";

    try {
      using var process = Process.Start(startInfo);
      if (process == null)
        return (null, string.Empty);

      var stdout = process.StandardOutput.ReadToEndAsync();
      var stderr = process.StandardError.ReadToEndAsync();

      if (!process.WaitForExit(_TIMEOUT_MILLISECONDS)) {
        try { process.Kill(entireProcessTree: true); } catch { /* already gone */ }
        return (null, "timed out");
      }

      return (process.ExitCode, string.Concat(stdout.Result, stderr.Result));
    } catch (Win32Exception) {
      return (null, string.Empty);
    } catch (Exception exception) {
      return (null, exception.Message);
    }
  }

  /// <summary>The picture the tool rebuilt, read with this package's own PNG reader.</summary>
  /// <remarks>
  /// PNG is the one format here it is sound to read with our own code in this fixture: it has more
  /// independent checks on it than anything else in the registry, and the file being read was
  /// written by the tool under examination rather than by us. What is done with the picture
  /// afterwards is <see cref="WriterOracleComparison"/>'s business.
  /// </remarks>
  private static RawImage? _ReadPng(string path) {
    try {
      return !File.Exists(path)
        ? null
        : FormatRegistry.GetEntry(ImageFormat.Png)?.LoadRawImageFromBytes(File.ReadAllBytes(path));
    } catch (IOException) {
      return null;
    } catch (Exception) {
      // A PNG the tool wrote that our reader will not follow is the tool's answer being unreadable
      // rather than the writer being wrong, and either way there is no picture to compare.
      return null;
    }
  }
}
