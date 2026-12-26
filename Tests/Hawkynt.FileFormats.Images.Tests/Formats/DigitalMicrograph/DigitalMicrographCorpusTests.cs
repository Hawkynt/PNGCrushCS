using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;

namespace FileFormat.DigitalMicrograph.Tests;

/// <summary>Compares this reader with RosettaSciIO on the DigitalMicrograph test files of the RosettaSciIO repository.</summary>
/// <remarks>
/// The files are GPL-licensed test data and are not committed. The expected values were captured with
/// RosettaSciIO 0.16.0 (<c>rsciio.digitalmicrograph.file_reader</c>, CPython 3.11, numpy 2.4): for every
/// signal it returned, the SHA-256 of its samples little-endian in stored order (x fastest), RGB(A)
/// reordered back to the stored B, G, R, A bytes. RosettaSciIO unpacks the packed-complex types, so
/// those files are only decoded. Point <c>DM_CORPUS</c> at
/// <c>rsciio/tests/data/digitalmicrograph</c> to run them.
/// </remarks>
[TestFixture]
[Explicit("Needs the RosettaSciIO DigitalMicrograph test files; set DM_CORPUS to rsciio/tests/data/digitalmicrograph.")]
[Category("Conformance")]
public sealed class DigitalMicrographCorpusTests {

  private const string _VARIABLE = "DM_CORPUS";

  // file, signal index, geometry (x first), RosettaSciIO dtype, SHA-256 of the samples.
  private static readonly (string File, int Index, string Geometry, string Kind, string Sha256)[] _Expected = [
    ("Fei HAADF-DE_location.dm3", 0, "16x4", "uint16", "d2e4720809c923b34969292d9b9f8489131d629d152fed5ad485c3906f2ad1c3"),
    ("Fei HAADF-FR_location.dm3", 0, "16x4", "uint16", "9944847a18db0633f2cdfde5f123d44221e33516342220031b68c03b6e0e5e8e"),
    ("Fei HAADF-MX_location.dm3", 0, "16x4", "uint16", "e42efde091aff76449c6f096350b97aed4fe380e23c5b9516def12393129003c"),
    ("Fei HAADF-UK_location.dm3", 0, "16x4", "uint16", "d7039b01e14c808e7a4500cafcb60309181645f344b4974eeb89c020fcde7211"),
    ("test_stackbuilder_imagestack.dm3", 0, "16x2x3", "uint32", "fc3ef4e53a4bf72bc1d5460283a4c55d22cda89c8ab5cc545de28e27c4de9881"),
    ("1D/test-1.dm3", 0, "2", "int16", "7b11c1133330cd161071bf23a0c9b6ce5320a8f3a0f83620035a72be46df4104"),
    ("1D/test-1.dm4", 0, "2", "int16", "7b11c1133330cd161071bf23a0c9b6ce5320a8f3a0f83620035a72be46df4104"),
    ("1D/test-10.dm3", 0, "2", "uint16", "7b11c1133330cd161071bf23a0c9b6ce5320a8f3a0f83620035a72be46df4104"),
    ("1D/test-10.dm4", 0, "2", "uint16", "7b11c1133330cd161071bf23a0c9b6ce5320a8f3a0f83620035a72be46df4104"),
    ("1D/test-11.dm3", 0, "2", "uint32", "34fb5c825de7ca4aea6e712f19d439c1da0c92c37b423936c5f618545ca4fa1f"),
    ("1D/test-11.dm4", 0, "2", "uint32", "34fb5c825de7ca4aea6e712f19d439c1da0c92c37b423936c5f618545ca4fa1f"),
    ("1D/test-12.dm3", 0, "2", "float64", "dc91ce9a50ddc828740aa26743716897fdb2bb64f1db662fe263a59be56145ae"),
    ("1D/test-12.dm4", 0, "2", "float64", "dc91ce9a50ddc828740aa26743716897fdb2bb64f1db662fe263a59be56145ae"),
    ("1D/test-13.dm3", 0, "2", "complex128", "7bc2af3338ff44da6d974c1f3a6f5fa85cf6a3c661631aa55c9227c398ac02a0"),
    ("1D/test-13.dm4", 0, "2", "complex128", "7bc2af3338ff44da6d974c1f3a6f5fa85cf6a3c661631aa55c9227c398ac02a0"),
    ("1D/test-14.dm3", 0, "2", "bool", "9dcf97a184f32623d11a73124ceb99a5709b083721e878a16d78f596718ba7b2"),
    ("1D/test-14.dm4", 0, "2", "bool", "9dcf97a184f32623d11a73124ceb99a5709b083721e878a16d78f596718ba7b2"),
    ("1D/test-2.dm3", 0, "2", "float32", "b9c80b5adeca450753a16950c3cc655d271f7bef7a485bc83f112b72fef21d37"),
    ("1D/test-2.dm4", 0, "2", "float32", "b9c80b5adeca450753a16950c3cc655d271f7bef7a485bc83f112b72fef21d37"),
    ("1D/test-23.dm3", 0, "2", "bgra", "0cc69a0dccd2d36375c602deccd1514bc4da702c21f16184b6a78a37bfab24af"),
    ("1D/test-23.dm4", 0, "2", "bgra", "0cc69a0dccd2d36375c602deccd1514bc4da702c21f16184b6a78a37bfab24af"),
    ("1D/test-27.dm4", 0, "2", "complex64", "f890f95e235a852addd9ce49715b31db07714b63b490acfa8adac22458c9712e"),
    ("1D/test-28.dm4", 0, "2", "complex128", "7bc2af3338ff44da6d974c1f3a6f5fa85cf6a3c661631aa55c9227c398ac02a0"),
    ("1D/test-3.dm3", 0, "2", "complex64", "f890f95e235a852addd9ce49715b31db07714b63b490acfa8adac22458c9712e"),
    ("1D/test-3.dm4", 0, "2", "complex64", "f890f95e235a852addd9ce49715b31db07714b63b490acfa8adac22458c9712e"),
    ("1D/test-5.dm3", 0, "2", "complex64", "f890f95e235a852addd9ce49715b31db07714b63b490acfa8adac22458c9712e"),
    ("1D/test-5.dm4", 0, "2", "complex64", "f890f95e235a852addd9ce49715b31db07714b63b490acfa8adac22458c9712e"),
    ("1D/test-6.dm3", 0, "2", "uint8", "a12871fee210fb8619291eaea194581cbd2531e4b23759d225f6806923f63222"),
    ("1D/test-6.dm4", 0, "2", "uint8", "a12871fee210fb8619291eaea194581cbd2531e4b23759d225f6806923f63222"),
    ("1D/test-7.dm3", 0, "2", "int32", "34fb5c825de7ca4aea6e712f19d439c1da0c92c37b423936c5f618545ca4fa1f"),
    ("1D/test-7.dm4", 0, "2", "int32", "34fb5c825de7ca4aea6e712f19d439c1da0c92c37b423936c5f618545ca4fa1f"),
    ("1D/test-8.dm3", 0, "2", "bgra", "0cc69a0dccd2d36375c602deccd1514bc4da702c21f16184b6a78a37bfab24af"),
    ("1D/test-8.dm4", 0, "2", "bgra", "0cc69a0dccd2d36375c602deccd1514bc4da702c21f16184b6a78a37bfab24af"),
    ("1D/test-9.dm3", 0, "2", "int8", "a12871fee210fb8619291eaea194581cbd2531e4b23759d225f6806923f63222"),
    ("1D/test-9.dm4", 0, "2", "int8", "a12871fee210fb8619291eaea194581cbd2531e4b23759d225f6806923f63222"),
    ("1D/test-EDS_spectrum.dm3", 0, "4096", "uint32", "a820625546d7c366452cd164edfe0210080a09ac4f4cef0d152b546d61cbc493"),
    ("1D/test-EELS_spectrum.dm3", 0, "2048", "float32", "f98eb4c9bd718f008cc3a108793316c5468986f01a51a6a3b94064c5ad548ef4"),
    ("1D/test-MonarcCL_spectrum-ccd.dm4", 0, "668", "float32", "cd7070e95290c2747834de861cdb4233a34d6fcfb76d1f87a9f2983a843af156"),
    ("1D/test-MonarcCL_spectrum-pmt.dm4", 0, "170x1", "float32", "bb2704a4051fec6569ee48a61e32c01299fc3a8b0659429c50df06f55b760dd0"),
    ("1D/test-MonoCL_spectrum-ccd.dm4", 0, "1336", "float32", "f85d8a5e7624113402143bfc61873269f028a0ae6bb1bed5a848bc6dc6eb8db4"),
    ("1D/test-MonoCL_spectrum-pmt.dm4", 0, "320x1", "float32", "a1d3d8da131d9490d0f9c5f39c974622fca842e062e067f6fee7e94ccf2f8ffc"),
    ("2D/multi_signal.dm3", 0, "512x512", "uint16", "588eab7983d6e155e4bd23c7cfb12ac4bc918ce795a381f95e69fd1c92dfa465"),
    ("2D/multi_signal.dm3", 1, "512", "float32", "8b23d756a64d666dc9f9b3b7f241ddc4d114afbc37713fb884004c90112bf8cc"),
    ("2D/test-1.dm3", 0, "2x2", "int16", "ea99f710d9d0b8ba192295c969a63ed7ce8fc5743da20d2057fa2b6d2c404bfb"),
    ("2D/test-1.dm4", 0, "2x2", "int16", "ea99f710d9d0b8ba192295c969a63ed7ce8fc5743da20d2057fa2b6d2c404bfb"),
    ("2D/test-10.dm3", 0, "2x2", "uint16", "ea99f710d9d0b8ba192295c969a63ed7ce8fc5743da20d2057fa2b6d2c404bfb"),
    ("2D/test-10.dm4", 0, "2x2", "uint16", "ea99f710d9d0b8ba192295c969a63ed7ce8fc5743da20d2057fa2b6d2c404bfb"),
    ("2D/test-11.dm3", 0, "2x2", "uint32", "cf97adeedb59e05bfd73a2b4c2a8885708c4f4f70c84c64b27120e72ab733b72"),
    ("2D/test-11.dm4", 0, "2x2", "uint32", "cf97adeedb59e05bfd73a2b4c2a8885708c4f4f70c84c64b27120e72ab733b72"),
    ("2D/test-12.dm3", 0, "2x2", "float64", "6bab56d2f81d4b5a2dbf102bf6a6ff7d5211a475fc5f97813f977e8ba714b07d"),
    ("2D/test-12.dm4", 0, "2x2", "float64", "6bab56d2f81d4b5a2dbf102bf6a6ff7d5211a475fc5f97813f977e8ba714b07d"),
    ("2D/test-13.dm3", 0, "2x2", "complex128", "6af1a0ee4afd329a95987df317ad822f74f9b20118e51f0da1c2ea63aa03f294"),
    ("2D/test-13.dm4", 0, "2x2", "complex128", "6af1a0ee4afd329a95987df317ad822f74f9b20118e51f0da1c2ea63aa03f294"),
    ("2D/test-14.dm3", 0, "2x2", "bool", "27ecd0a598e76f8a2fd264d427df0a119903e8eae384e478902541756f089dd1"),
    ("2D/test-14.dm4", 0, "2x2", "bool", "27ecd0a598e76f8a2fd264d427df0a119903e8eae384e478902541756f089dd1"),
    ("2D/test-2.dm3", 0, "2x2", "float32", "ad73b9acd6e4a74b2f5bb5386658ce3bb146cd040a1867646ab3b973fb6632b1"),
    ("2D/test-2.dm4", 0, "2x2", "float32", "ad73b9acd6e4a74b2f5bb5386658ce3bb146cd040a1867646ab3b973fb6632b1"),
    ("2D/test-23.dm3", 0, "2x2", "bgra", "007ef97817cc52734ea745f7562b69939e3d91c647b6d208a5c4e864a33b8e0e"),
    ("2D/test-23.dm4", 0, "2x2", "bgra", "007ef97817cc52734ea745f7562b69939e3d91c647b6d208a5c4e864a33b8e0e"),
    ("2D/test-27.dm4", 0, "2x2", "complex64", "4484cb1026189572698a1637b7daadcdaa4f958456f8f65775c64bf05f3beb10"),
    ("2D/test-28.dm4", 0, "2x2", "complex128", "6af1a0ee4afd329a95987df317ad822f74f9b20118e51f0da1c2ea63aa03f294"),
    ("2D/test-3.dm3", 0, "2x2", "complex64", "4484cb1026189572698a1637b7daadcdaa4f958456f8f65775c64bf05f3beb10"),
    ("2D/test-3.dm4", 0, "2x2", "complex64", "4484cb1026189572698a1637b7daadcdaa4f958456f8f65775c64bf05f3beb10"),
    ("2D/test-5.dm3", 0, "2x2", "complex64", "4484cb1026189572698a1637b7daadcdaa4f958456f8f65775c64bf05f3beb10"),
    ("2D/test-5.dm4", 0, "2x2", "complex64", "4484cb1026189572698a1637b7daadcdaa4f958456f8f65775c64bf05f3beb10"),
    ("2D/test-6.dm3", 0, "2x2", "uint8", "9f64a747e1b97f131fabb6b447296c9b6f0201e79fb3c5356e6c77e89b6a806a"),
    ("2D/test-6.dm4", 0, "2x2", "uint8", "9f64a747e1b97f131fabb6b447296c9b6f0201e79fb3c5356e6c77e89b6a806a"),
    ("2D/test-7.dm3", 0, "2x2", "int32", "cf97adeedb59e05bfd73a2b4c2a8885708c4f4f70c84c64b27120e72ab733b72"),
    ("2D/test-7.dm4", 0, "2x2", "int32", "cf97adeedb59e05bfd73a2b4c2a8885708c4f4f70c84c64b27120e72ab733b72"),
    ("2D/test-8.dm3", 0, "2x2", "bgra", "007ef97817cc52734ea745f7562b69939e3d91c647b6d208a5c4e864a33b8e0e"),
    ("2D/test-8.dm4", 0, "2x2", "bgra", "007ef97817cc52734ea745f7562b69939e3d91c647b6d208a5c4e864a33b8e0e"),
    ("2D/test-9.dm3", 0, "2x2", "int8", "9f64a747e1b97f131fabb6b447296c9b6f0201e79fb3c5356e6c77e89b6a806a"),
    ("2D/test-9.dm4", 0, "2x2", "int8", "9f64a747e1b97f131fabb6b447296c9b6f0201e79fb3c5356e6c77e89b6a806a"),
    ("2D/test-MonarcCL_mono-image.dm4", 0, "2x2", "uint16", "7f3e5bc590d00b5f4ea446d4be3976d56f64db82bf989ee0b6aad7af967fb347"),
    ("2D/test-MonarcCL_spectrum-SI.dm4", 0, "3x3x670", "float32", "5f640325d6f6c6dd2b20d046676f59feef504d48ce8465e7f08a5720ca9f657c"),
    ("2D/test-MonoCL_spectrum-SI.dm4", 0, "1336x67", "float32", "6d5aff2afca193ed0a8bca55d6b420d2ea8eda30fbb219f118b44e105a335ef3"),
    ("2D/test_STEM_image.dm3", 0, "68x68", "uint32", "6537058151245e5ccb592d9b7f25bda16d72f083aae0ef8416758c9d00422319"),
    ("2D/test_diffraction_pattern.dm3", 0, "87x87", "int32", "eb4c0128ff4f06c2f434635a2e87242a7352414378868f742b70078d1f1d0e17"),
    ("2D/test_diffraction_pattern_tags_removed.dm3", 0, "87x87", "int32", "eb4c0128ff4f06c2f434635a2e87242a7352414378868f742b70078d1f1d0e17"),
    ("2D/test_fft_packed_complex8.dm4", 0, "4x5", "complex64", "011b5e225b52113870e638e74b4d38e6f343703147b917e234cabe03b1f92381"),
    ("3D/EELS_SI.dm4", 0, "2x2x2048", "float32", "470995627ca53a6f31f6db63ce64e24b089db66660559b68808da832710ec203"),
    ("3D/test-1.dm3", 0, "2x2x2", "int16", "e3fd6a0a483c5b121ce5f2ca94a5a3b5115f6a02a4605cd7c903f9b76f3ec7db"),
    ("3D/test-1.dm4", 0, "2x2x2", "int16", "e3fd6a0a483c5b121ce5f2ca94a5a3b5115f6a02a4605cd7c903f9b76f3ec7db"),
    ("3D/test-10.dm3", 0, "2x2x2", "uint16", "e3fd6a0a483c5b121ce5f2ca94a5a3b5115f6a02a4605cd7c903f9b76f3ec7db"),
    ("3D/test-10.dm4", 0, "2x2x2", "uint16", "e3fd6a0a483c5b121ce5f2ca94a5a3b5115f6a02a4605cd7c903f9b76f3ec7db"),
    ("3D/test-11.dm3", 0, "2x2x2", "uint32", "8b4b2444e57aed8c2d05a1293255da1b048c63224317d4666230760935fa4a18"),
    ("3D/test-11.dm4", 0, "2x2x2", "uint32", "8b4b2444e57aed8c2d05a1293255da1b048c63224317d4666230760935fa4a18"),
    ("3D/test-12.dm3", 0, "2x2x2", "float64", "e521e21cbe4bcd4565351f5d355732f72f7d335ee4b22190fe65de4a2d4d791d"),
    ("3D/test-12.dm4", 0, "2x2x2", "float64", "e521e21cbe4bcd4565351f5d355732f72f7d335ee4b22190fe65de4a2d4d791d"),
    ("3D/test-13.dm3", 0, "2x2x2", "complex128", "34fb0b1166910b70c1d79fdcca1ade6d5c7cb2a9b26cef48b56ca745a110ae48"),
    ("3D/test-13.dm4", 0, "2x2x2", "complex128", "34fb0b1166910b70c1d79fdcca1ade6d5c7cb2a9b26cef48b56ca745a110ae48"),
    ("3D/test-14.dm3", 0, "2x2x2", "bool", "04abc8821a06e5a30937967d11ad10221cb5ac3b5273e434f1284ee87129a061"),
    ("3D/test-14.dm4", 0, "2x2x2", "bool", "04abc8821a06e5a30937967d11ad10221cb5ac3b5273e434f1284ee87129a061"),
    ("3D/test-2.dm3", 0, "2x2x2", "float32", "af7de0621354bafceb193edf0fcf5d421cf21de7146580062fff53c7907f54e5"),
    ("3D/test-2.dm4", 0, "2x2x2", "float32", "af7de0621354bafceb193edf0fcf5d421cf21de7146580062fff53c7907f54e5"),
    ("3D/test-23.dm3", 0, "2x2x2", "bgra", "541d962996b3477ffbc6f4e5cdbefc67e00b5910f2db45dc89fb77f95f1d18c8"),
    ("3D/test-23.dm4", 0, "2x2x2", "bgra", "541d962996b3477ffbc6f4e5cdbefc67e00b5910f2db45dc89fb77f95f1d18c8"),
    ("3D/test-27.dm4", 0, "2x2x2", "complex64", "30c1ab982850d2a2b16f81e3b74db814f423ad058b90fd9dcab5feab109a6f26"),
    ("3D/test-28.dm4", 0, "2x2x2", "complex128", "34fb0b1166910b70c1d79fdcca1ade6d5c7cb2a9b26cef48b56ca745a110ae48"),
    ("3D/test-3.dm3", 0, "2x2x2", "complex64", "30c1ab982850d2a2b16f81e3b74db814f423ad058b90fd9dcab5feab109a6f26"),
    ("3D/test-3.dm4", 0, "2x2x2", "complex64", "30c1ab982850d2a2b16f81e3b74db814f423ad058b90fd9dcab5feab109a6f26"),
    ("3D/test-5.dm3", 0, "2x2x2", "complex64", "30c1ab982850d2a2b16f81e3b74db814f423ad058b90fd9dcab5feab109a6f26"),
    ("3D/test-5.dm4", 0, "2x2x2", "complex64", "30c1ab982850d2a2b16f81e3b74db814f423ad058b90fd9dcab5feab109a6f26"),
    ("3D/test-6.dm3", 0, "2x2x2", "uint8", "66840dda154e8a113c31dd0ad32f7f3a366a80e8136979d8f5a101d3d29d6f72"),
    ("3D/test-6.dm4", 0, "2x2x2", "uint8", "66840dda154e8a113c31dd0ad32f7f3a366a80e8136979d8f5a101d3d29d6f72"),
    ("3D/test-7.dm3", 0, "2x2x2", "int32", "8b4b2444e57aed8c2d05a1293255da1b048c63224317d4666230760935fa4a18"),
    ("3D/test-7.dm4", 0, "2x2x2", "int32", "8b4b2444e57aed8c2d05a1293255da1b048c63224317d4666230760935fa4a18"),
    ("3D/test-8.dm3", 0, "2x2x2", "bgra", "541d962996b3477ffbc6f4e5cdbefc67e00b5910f2db45dc89fb77f95f1d18c8"),
    ("3D/test-8.dm4", 0, "2x2x2", "bgra", "541d962996b3477ffbc6f4e5cdbefc67e00b5910f2db45dc89fb77f95f1d18c8"),
    ("3D/test-9.dm3", 0, "2x2x2", "int8", "66840dda154e8a113c31dd0ad32f7f3a366a80e8136979d8f5a101d3d29d6f72"),
    ("3D/test-9.dm4", 0, "2x2x2", "int8", "66840dda154e8a113c31dd0ad32f7f3a366a80e8136979d8f5a101d3d29d6f72"),
  ];

  private static IEnumerable<TestCaseData> _Files() {
    foreach (var group in _Expected.GroupBy(static e => e.File))
      yield return new TestCaseData(group.Key).SetName("DM corpus " + group.Key);
  }

  [TestCaseSource(nameof(_Files))]
  public void SamplesMatchRosettaSciIO(string name) {
    var root = Environment.GetEnvironmentVariable(_VARIABLE);
    if (string.IsNullOrEmpty(root) || !Directory.Exists(root))
      Assert.Ignore($"Set {_VARIABLE} to rsciio/tests/data/digitalmicrograph.");

    var file = DigitalMicrographReader.FromBytes(File.ReadAllBytes(Path.Combine(root, name)));
    var pages = file.Images.Where(static i => !i.IsThumbnail).ToArray();
    foreach (var expected in _Expected.Where(e => e.File == name)) {
      var image = pages[expected.Index];
      Assert.That(() => DigitalMicrographFile.ToRawImage(image, 0), Throws.Nothing);
      if (image.DataType is 27 or 28)
        continue;

      var geometry = string.Join('x', image.Dimensions.Where(static d => d != 1).DefaultIfEmpty(1));
      Assert.That(geometry, Is.EqualTo(string.Join('x', expected.Geometry.Split('x').Where(static d => d != "1").DefaultIfEmpty("1"))), $"{name} #{expected.Index} geometry");
      Assert.That(Convert.ToHexStringLower(SHA256.HashData(image.Samples)), Is.EqualTo(expected.Sha256), $"{name} #{expected.Index} samples");
    }
  }
}
