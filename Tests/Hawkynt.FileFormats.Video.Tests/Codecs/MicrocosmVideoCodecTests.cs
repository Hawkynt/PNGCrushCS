using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using FileFormat.Core;
using FileFormat.Matroska;
using FileFormat.Mp4;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Codecs.Tests;

/// <summary>
/// Digital Anarchy Microcosm (Mczm). No vendor oracle could be run, so the pinned vectors come from
/// the reference model written alongside <c>microcosm-codec-spec.md</c>, the same model that decodes
/// all 164 frames of the public sample and re-creates its packets 0-152 byte for byte (see
/// <see cref="MicrocosmRealSampleTests"/>). The pictures are rebuilt here by <see cref="_Picture"/>.
/// </summary>
[TestFixture]
public sealed class MicrocosmVideoCodecTests {

  private static readonly CodecTag _Tag = CodecTag.FromCharacters("Mczm");

  /// <summary>The sample description of the public sample (320x136, ARGB source), byte for byte.</summary>
  private const string _SAMPLE_ENTRY =
    "0000006a4d637a6d000000000000000100010001546872790000000000000400014000880048000000480000000000000001094d6963726f636f736d"
    + "000000000000000000000000000000000000000000000020ffff000000104d637a6d000100010000002000000000";

  // ============================================================================================
  // Encoder decisions and layout, pinned against the reference model
  // ============================================================================================

  /// <summary>
  /// For each sequence: the SHA-256 of its packets (each preceded by its length as a little-endian
  /// 32-bit number) in the layout of the public sample and in the 1.3 layout. <paramref name="transform"/>
  /// and <paramref name="prediction"/> are 1 off, 2 on, 3 automatic; together the cases code every
  /// storage method with and without prediction, with and without the colour transform, at both sample
  /// widths and all channel counts. The 1.3 hashes are those of the model's <c>cap/*.pkt</c> files.
  /// </summary>
  [TestCase(0, "flat", 16, 8, 1, 8, 1, 3, 3, "f8b309dfb4c93cefa8e6ce1a9e3cbc59170768ee9f847e943944e6f85ab22b98", "8c506c122c0806e405f374b76f91c5f6951305dc973538acf25f4636e54cfe12")]
  [TestCase(1, "ramp", 17, 13, 1, 8, 1, 3, 3, "c100eec666c696de8bb61458078e61a01ac22af76369c7ebbf3c4b759006207d", "4769423ab0d24ffbadb213046cd6c54adc699e91ade523fdcc0b52230f74debc")]
  [TestCase(2, "noise", 9, 7, 1, 8, 1, 3, 3, "ac267e828d1a2d46b8b9267f6e9ff0d7ab4d5e0b072a6317cda40c5d33178a17", "615ff468d1831586a3bd6abe2c2e5768db582a263cd8db91c677979f96ee8bbe")]
  [TestCase(3, "photo", 33, 21, 1, 8, 8, 3, 3, "ab3f2b956667d599b063c47ae4493094fd76493e0b0a8968dc948fc3796e275f", "5418df60f200db72ba9ab674d75046a443faa66d3fce89192fc2ff7203e27bbd")]
  [TestCase(4, "photo", 33, 21, 1, 8, 2, 1, 1, "2135b4e77ab07b11b58f9c3ceaaf90b643b30b9577b822c54a2521aacb9739ec", "4b62979e23aa4780c254d3fd435f61d5ea83be4ba82b7355de376b38c33aa820")]
  [TestCase(5, "photo", 33, 21, 1, 8, 2, 2, 2, "5da2fb76c31c2327ad0ff096f883787c0f31389823427ae9e5eb966fac6149a1", "061976cc5acccc72790bcb25bb9b244e25007bfb40acfce8b1b63162ee6adac2")]
  [TestCase(6, "smallnoise", 40, 10, 1, 8, 1, 2, 2, "39ef741037fb19dcb2d1a69f9d10e8b83783ba74eaa10ff9aa51518eaec33321", "d72601066c0e0a798dd53f7cd5a801142eda721961dfaa601cb804ed26bd341b")]
  [TestCase(7, "flat", 2, 2, 1, 8, 1, 1, 1, "0f120cafe2e8a7bed86d5f5d254ebc0019cd358408bac8d28cd7823808cac703", "607907780dc09e1645533655d45a321d36182a11075dc4e96ae10f23b5dc1891")]
  [TestCase(8, "noise", 1, 1, 1, 8, 1, 3, 3, "a68ae5698e81d456b580ff8f5a9d6732d9aea752b2a625793fe5bac762774941", "a80e01091ed909ef994b5e44255267b7e1d091e89999e07193a9dfaff30a6041")]
  [TestCase(9, "noise", 1, 5, 1, 8, 1, 3, 3, "3e8dac2df4def4572fdc71de341cc5a9087b50b29e817e7e8df1d3763be35fe4", "12e263fa5de880ec762df787bc1ba753f95fbec0ce0afd8dce4445a8146847fd")]
  [TestCase(10, "ramp", 7, 1, 1, 8, 1, 3, 3, "ea9d7d6e58624d13d7f70276b3b0f246b0614ab18f0551dbb235bb856bad8246", "56f5c26b7c4121e29773b692c4b038f4e8e2f62c575f3a47707f255acee6a0fa")]
  [TestCase(11, "flat", 16, 8, 1, 16, 1, 3, 3, "a20cf13f7b9a6a644760aab379750eb4ee91e851e3253b28ab98433ce020212f", "dfe42637a3519fee37c46c0d6c49a4fef8fba164ba4c3ee330e8ead9cb7fbb2f")]
  [TestCase(12, "ramp", 17, 13, 1, 16, 1, 3, 3, "1b7432cc8846b5d6b740d45ddb1af1d9dea8af90e12a412a8314a2ef690cb2d8", "499a3a0c0b504c8e357e9c4c2f79dbda20b0102f610feb81faed6e21bac62e25")]
  [TestCase(13, "noise", 9, 7, 1, 16, 1, 3, 3, "0583be508067ea8271082f99acb1796d06169f236616ecc1d6284a52790cd603", "2df6056c2475cfa460b4d779d93d035df9bce2b2d588e8ad5dd793a90a89cc8a")]
  [TestCase(14, "photo", 33, 21, 1, 16, 8, 3, 3, "119d721a10cf01cf454607485d60e011915ee42971834a05f1b1b17baaf1053d", "6c4f3f9ffdd6a6c6dddfe2e4bda0a92ddefc18639e74eb5284b1749741aa13bb")]
  [TestCase(15, "photo", 33, 21, 1, 16, 2, 1, 1, "5edc2fc68932d8f020a2f04417b40e4c99be807bb3d2948e23a835a57a94462d", "7b36f01148a47345a9d86f5937820a4c66ac7f20e6747f604f398b7d7b6bd45a")]
  [TestCase(16, "photo", 33, 21, 1, 16, 2, 2, 2, "6af75f931d64474140da9e635c0ae1b8956ef662adb11a26b8d9bd5b04293729", "872987319aea00fd955f86909de3e5780176680270b780258fc428cf32500dec")]
  [TestCase(17, "smallnoise", 40, 10, 1, 16, 1, 2, 2, "5e2e7fff574e924e1e0f25a4ed98f407885b38f03593b30333d2dd5c022d3b41", "1a49259200696c05c8d75817e0c60adc6797e129fea95c14c8d639e4c78d0fc4")]
  [TestCase(18, "flat", 2, 2, 1, 16, 1, 1, 1, "255020f42897fa59f50e85df88b5b63660a90c5bd3980e1bb54efb716b72786c", "336442095d23e13a68210811b77fc68eaf828a5713a67f74268d00b434fe9a42")]
  [TestCase(19, "noise", 1, 1, 1, 16, 1, 3, 3, "817be19d18aad201f5a218d37589424b38ffc5602fbbeebdf86965f04bf2aa12", "c80a18351946b0b7691c12f27c4fe969efba740d42186c6fd31c0134a4c85e50")]
  [TestCase(20, "noise", 1, 5, 1, 16, 1, 3, 3, "83c2c88442fc34f869472c894b50162c77587254f4c78211ca79996850041283", "735abbb54bf10fd3f20f8aade23ed35a320bd12bb15da5ec1f28144338acf26c")]
  [TestCase(21, "ramp", 7, 1, 1, 16, 1, 3, 3, "a3d60a8057f917553040e6cc73beeca211fbdb2b6a4f12057f9fbd0feae8aab8", "f4e83538f62df2e922b42f82356b92f8003d49b16633ee6eeb7d15a0cb5c6151")]
  [TestCase(22, "flat", 16, 8, 3, 8, 1, 3, 3, "9f238ddad5d5b88b07c9540fc45f8a9bcef52365f41a9bf1d13c945393493e90", "1d54e68ce459e7ef1004bc57fe19fea1f8690741363a5c9e3e8f4b39730079c0")]
  [TestCase(23, "ramp", 17, 13, 3, 8, 1, 3, 3, "e1f42e2517d00f83b9ae79a6881a7304b58a9f408ef90f11fc525361d3b8e48f", "fde87e7ce5a8c3853277917634015ada90fbca24a0333a06ff2efa6e3c141250")]
  [TestCase(24, "noise", 9, 7, 3, 8, 1, 3, 3, "cf01d835bcc3f344d54e796b75a29c0b45ab2ce30d292dfaf3c72155525a3b10", "2329ad3321d185cd555ee040477af27e0fa7d801175aa13d17d051fe20efea84")]
  [TestCase(25, "photo", 33, 21, 3, 8, 8, 3, 3, "11981a4dc38f2bf054e2cd4af1cb5f9474497c6be04f07c3f9e95ed743216f03", "fe28299503bb87c73456898b12e48bdb076517c393ebc1429bf8f0326fb31e1c")]
  [TestCase(26, "photo", 33, 21, 3, 8, 2, 1, 1, "1dcbfa9b1cf12ceffae20a55f98e6c4d153d638be4c2bf6cec65d197b316350d", "16db629b0bfeca988ef54e6532ffe5517b8a0581adc4a6cb1ed60949306c2737")]
  [TestCase(27, "photo", 33, 21, 3, 8, 2, 2, 2, "3d7a4dd58e3819e3cc3b2f8bf12c5bf34011be4751dc47adc502c15651802dc5", "943a46e97b5cd9a3e8d1ee851c02886c4d7c40231d9acf0999f2f800aff2715c")]
  [TestCase(28, "smallnoise", 40, 10, 3, 8, 1, 2, 2, "e27453587737e327ae223be19b88501eff702cbfac2940b188bdf65754c357f6", "0754ae44191d87076b6fd1bab4dc02c53baef6f474b2878683237cc55758838b")]
  [TestCase(29, "flat", 2, 2, 3, 8, 1, 1, 1, "04aa968b96420b08e126ed574695961c9a1485ba89a03564066374ee64f95176", "7d8aa6351addbf29ad0df5e7fdd6d57902e66b96271961aa8a39e2ad7a4a2999")]
  [TestCase(30, "noise", 1, 1, 3, 8, 1, 3, 3, "c416da90dc1ceb640d95f1f174ae9c377edf819691e58302a29246a18e232480", "b02844f7a67b343628f4de8dc6628c971e88004db2b7380869cf1d324b98a415")]
  [TestCase(31, "noise", 1, 5, 3, 8, 1, 3, 3, "c906672b8ec079746049daf69da0ecb873d1c4d26aae0ff8f1b0b9c14f6af76c", "26b9cc3e5ab85beb9486c4958c63003238eea7616913bd29265613bc77f2567f")]
  [TestCase(32, "ramp", 7, 1, 3, 8, 1, 3, 3, "3a11c0eb9ef742d01f5fadd5e0fa8f3e4fafbe48f8c7483d908a47277627f3eb", "8161457b979a0ff736bd8d4bfe4d43bce14521c2d1a51a6e156b8568facf0806")]
  [TestCase(33, "flat", 16, 8, 3, 16, 1, 3, 3, "6f4a23015b243e829c5befe51e192014e955b7beb60e54ff751318f6b4acac47", "b98c35811b90e44e5c71af79b18bf57e1f40f031bae68a724792f41d2fd9db45")]
  [TestCase(34, "ramp", 17, 13, 3, 16, 1, 3, 3, "8fcb2209c1dbea56a2daa1c2d16d718c5d8bf6b6291bceaeaff56cb10a969d67", "1a2e684e65b780662e65a006021daa0e4cf56e5e700ee9723a98d62e41472b0b")]
  [TestCase(35, "noise", 9, 7, 3, 16, 1, 3, 3, "fbfe855331fec033ae7f79cc133aea2793a154ab879d25f76a1adf1673daa078", "2747cb7c326570f543975bce22f62683eb8e3001c0ee54e5357f9ad953c60876")]
  [TestCase(36, "photo", 33, 21, 3, 16, 8, 3, 3, "b47c08de28e78f1629ff6a21323248db573c333f8315369a33c688983b183da1", "dd31c0837a53dd1ab042fbcde30420e0e13918057383df4c1c73f36a0e5c89b3")]
  [TestCase(37, "photo", 33, 21, 3, 16, 2, 1, 1, "5aabddac6a2f8d4454e6fc46fa281f7dba1410a11d85f189502525f45bbdac6c", "ac55b13ceb947c8d3f5cb185f62d1cadda7a7250be12d94bc3cd9d1d968fa69a")]
  [TestCase(38, "photo", 33, 21, 3, 16, 2, 2, 2, "ee86dfc493118f85b55be070f5c1f1585af3bf1911a5f211e6a92e72be239593", "95704d4e63b8eabc640c287c7be007b428b64c4a3b226c672bedde956a695937")]
  [TestCase(39, "smallnoise", 40, 10, 3, 16, 1, 2, 2, "b773a04bbf5fbaade276905fcb388785bb6ddca56f33235aa21e054e36028a21", "927458145fe8e1baae5a59b46938d63b5d771799e4306952b0b6258e99bf0057")]
  [TestCase(40, "flat", 2, 2, 3, 16, 1, 1, 1, "abab4609509ccd127480ac17c333d1104d1a9d1ef22afbf63357e40ec4f77130", "ee8010d972a4cfa9be30d838b8364ef8bf57597bd4277f6d1924619be08a54c2")]
  [TestCase(41, "noise", 1, 1, 3, 16, 1, 3, 3, "6b286f5696cd50a344836bcfe44fe8e57f8eae4aad4ed8a06ccb5dc5fab175b1", "598483b450cceb7981c6a7aa0850b4882e8180a24ec14c775b42244051a8083d")]
  [TestCase(42, "noise", 1, 5, 3, 16, 1, 3, 3, "9af9efb5c0d0759c5a96d3af61d6bb49bd07f0a9097132db1da807fae162634d", "a10ba0fb213eedcabfd329696696acd0f111532b254f442792137fa62ee728b5")]
  [TestCase(43, "ramp", 7, 1, 3, 16, 1, 3, 3, "91e29665bcdf6d89fe87be11141d6e5a161049d83dd84ae97d8fd01bde52567b", "646faed46e6c48994e9725b940811266975a70ca3af9349724857bc64b121ba2")]
  [TestCase(44, "flat", 16, 8, 4, 8, 1, 3, 3, "464f87fbbbd535cfc46e23463757c09612dcb2860dabe0e28680cc617ab3e3fd", "346510a8d04abfb4d4a24768e3ca11a3088b5a8d65745916c7bdf25feb3207a6")]
  [TestCase(45, "ramp", 17, 13, 4, 8, 1, 3, 3, "6ca6ee86355c62e89c2e64c6d8f8417b4a3186ab3d5f51a2ddb90a61f4393f6a", "77ed48f5a921b98683eab05708dccc918699265cb12d2d955383bf1aedfac041")]
  [TestCase(46, "noise", 9, 7, 4, 8, 1, 3, 3, "1799b1ecb6573925c52fa5cc4a6d820356dff7dc0dd0d7acb433b1305ee9d365", "a8d0c3399ec3d3b08ecd6274ac5d0600b52301861652594caf2f9a59b3251696")]
  [TestCase(47, "photo", 33, 21, 4, 8, 8, 3, 3, "7b57ad19bcc0b805f2267a9ad78124764b8fb1d52593c88ae351635efb6b8dc4", "ab96714bf30e8adf85e3ff298228c7bc58de25d6b8de9e1c52487c5b88aaed6a")]
  [TestCase(48, "photo", 33, 21, 4, 8, 2, 1, 1, "f8e29a405adbaf9156c98a1322d4cf6a386054a3cc8d6e386e8ffc523dadfc54", "ebb40dd258b7da6b667cd58804cb188db31a3212f5fb5ba996fd46acd4fc1f22")]
  [TestCase(49, "photo", 33, 21, 4, 8, 2, 2, 2, "55170bde7378b984c62228e29dfa57803da3f04b79d5cc274b0d272e1e718c17", "25c035fb984123dea894169a34319f756040c707d7e73c3e6a8694ef7f4d2bbd")]
  [TestCase(50, "smallnoise", 40, 10, 4, 8, 1, 2, 2, "0a3bf301cbf5d55e213ef9aef8d6f96e9eae6452ae0216029864ed4e3bca55f9", "804f264e01caa0ebef87aa3abceb1582b3f62ac826cb14f3f0845aa5a951dcf9")]
  [TestCase(51, "flat", 2, 2, 4, 8, 1, 1, 1, "63123167d55f6289b0f625771cf444847ce42c3f741b82cdee12a52d9e914c0c", "0e719e623bc077a4e51769fd870701bbd2a4263286d82a2c138df606b23a00de")]
  [TestCase(52, "noise", 1, 1, 4, 8, 1, 3, 3, "742cfce4844fcd1f58582a9a736a0919a71749e8ddf980c71b1e1d95c110f973", "b3d8e45b3a27709d03275f2f12315d23a3983ab1efbd247e8bedf76ec77306d4")]
  [TestCase(53, "noise", 1, 5, 4, 8, 1, 3, 3, "f72c615a72c233e18eb48a919641a4c298e4d94af960ceaef1f9893aa1e8199f", "053300bb1f5ec4d0ce982834b9bc687a8cf14a8e9805704bc64a6ce0a2692576")]
  [TestCase(54, "ramp", 7, 1, 4, 8, 1, 3, 3, "b7f6865a09fae91ea0a4fffef86026d0cb9ed587a86cd44f949b53b1237ade74", "4d2da753c583d866a0ff208289eae55878a10b85d6813399ad43a9f6d66f4ff0")]
  [TestCase(55, "flat", 16, 8, 4, 16, 1, 3, 3, "cf6ef46dce3e46e59eb26079798bac2c0a52d903255b42a5104f7bd532f64252", "06e1c15a931c2c379f17cac5b6b96f5ba1b8396d34d9f60dbd6b240318bfc525")]
  [TestCase(56, "ramp", 17, 13, 4, 16, 1, 3, 3, "ed009b0ed3d222df4b7b7a6be944a4047ca8b4040b1f91926a98304afcfa7d05", "5303a450cb05f09d5464ebcd01313028172a09440c548aa54d653c27215a5cff")]
  [TestCase(57, "noise", 9, 7, 4, 16, 1, 3, 3, "93a0b06a7e13303b84ff3371ce3304ffca30d8d0b0d4289d1062893ca77beb82", "e32e2c79447ba156326cd8c8a9a7c8e95d314a24f1ce78fcba0c26b2dc595a28")]
  [TestCase(58, "photo", 33, 21, 4, 16, 8, 3, 3, "f51f80e92932a240f25c469d7e73ce7d257704144c250ef5f36e08081e46ac48", "abf02a67121a731d4ac73555dcda70257ea9dab39f4719064d672722274894ea")]
  [TestCase(59, "photo", 33, 21, 4, 16, 2, 1, 1, "97e007b553ffa5f6f1afa8edec261209581c503cb3b9fec315554f837881e033", "1efc7b66f1e025a39482f03da4db666a365d3d0b08d1af9088fd2439443acb8c")]
  [TestCase(60, "photo", 33, 21, 4, 16, 2, 2, 2, "9173153a02d6a3a5d214897a655ebcfc6782ebe95c7780fac64a0f6376943da3", "628a6484b0ad2a16a09420292de5b4e19623ff5425a7bc7cd9f7a08492e58f09")]
  [TestCase(61, "smallnoise", 40, 10, 4, 16, 1, 2, 2, "84b3740457481c732a7f624ed813416cd7850924da4bbaf3c5217a152516468c", "5bdabec1efb63c8a8038eead75e7cd5d1a74012b070e9e04c1d677d1afc7defa")]
  [TestCase(62, "flat", 2, 2, 4, 16, 1, 1, 1, "358684dce66d537ff3df31bb550c03f9609797c62097614eb3ec421cc52d4e14", "d7f9eac04fff0e07cf29ec403bd2b113388dcf2afa4e9e2d74e43dc6ef8094e9")]
  [TestCase(63, "noise", 1, 1, 4, 16, 1, 3, 3, "7ebbfe5c1613e7907330a78cb707cc74dca9b940ef2e0a2f556db9e2ffb1b15a", "54c6ce32fceee1ab592e58783b424ca3dddc634ae0a7cf85bc66aef56ffe28ab")]
  [TestCase(64, "noise", 1, 5, 4, 16, 1, 3, 3, "6af5b0281635a2cc03a9325cdc698ee80fbddf6d689ee98fc4b45a396b17182c", "952ce75693db6f7d404417b47b9dd3ad3270e62eacdacac9225908c86d78bf91")]
  [TestCase(65, "ramp", 7, 1, 4, 16, 1, 3, 3, "55d50ec3067960b214bab2b9aa96e5b7f7e19a241324d1a581a18a3c43e98d67", "39da790ffc1da23999b2c27dc308ee0d251792673beee6682b0e4835fd551e1d")]
  [TestCase(66, "photo", 96, 64, 4, 8, 3, 3, 3, "b76d3721e04b1870c01cc39c6d429ca7533c3a4c41fa040a202414db0466aab5", "74c7bf1d90f082b5713c30bf6d6084c5992fdf510456082bbd3220e3e10eb3b7")]
  [TestCase(67, "photo", 64, 48, 4, 16, 2, 3, 3, "5a781449eef09f650ba033dcc11c39b340824b29c1ca02cfea02913aca042681", "c61f19edf3e2a8d609be774d3c02506a8665edd5dd3ac8ac87936a2d5e053f2c")]
  [Category("Unit")]
  public void EncoderWritesTheReferenceModelsPackets(int seed, string kind, int width, int height, int channels, int bits,
    int frames, int transform, int prediction, string sampleLayoutSha256, string versionOneThreeSha256) {
    foreach (var (versionOneThree, expected) in new[] { (false, sampleLayoutSha256), (true, versionOneThreeSha256) }) {
      var encoder = new MicrocosmFrameEncoder(width, height, channels, bits, "test",
        (MicrocosmTrial)transform, (MicrocosmTrial)prediction, versionOneThree);
      var decoder = MicrocosmFrameDecoder.For(width, height, "test");
      using var sequence = new MemoryStream();
      for (var frame = 0; frame < frames; ++frame) {
        var picture = _Picture(kind, width, height, channels, bits, seed, frame);
        var packet = encoder.Encode(_Words(picture, bits));
        sequence.Write(BitConverter.GetBytes(packet.Length));
        sequence.Write(packet);

        var decoded = decoder.Decode(packet);
        Assert.Multiple(() => {
          Assert.That(decoded.Format, Is.EqualTo(_Format(channels, bits)));
          Assert.That(decoded.PixelData, Is.EqualTo(picture), $"frame {frame}, 1.3 layout {versionOneThree}");
          Assert.That(packet[11] & 9, Is.EqualTo(versionOneThree ? 9 : 0));
        });
      }

      Assert.That(Convert.ToHexStringLower(SHA256.HashData(sequence.ToArray())), Is.EqualTo(expected), $"1.3 layout {versionOneThree}");
    }
  }

  // ============================================================================================
  // Decoder-only plane versions
  // ============================================================================================

  /// <summary>
  /// Frames of version 0x00010000 with 16-byte plane headers of version 0x00010000 (fixed median-edge
  /// table) or 0x00010001 (adaptive predictor), which no known encoder writes; built by the reference
  /// model from <see cref="_Picture"/> and carrying the SHA-256 of that picture.
  /// </summary>
  [TestCase("photo", 9, 7, 4, 8, 70, 0x10001, 0x0000, 1,
    "AAEAAAAAAXgAAAAEAAAABAAEAAgAAQAAAAEAAQAAAFcAAAAAAAAAATUeHyAkHxwjIRcAADYVFRkUFxITARUVEhYWExYZFxoUFhQYFBMTEw8TGRcTGBcWFxkZFRQTABoWFhMUExMYFgAAAAAAAAAAAAABAAEAAABXAAAAAAAAAAGc/Af/+Ar++gL7CAID/gj9BAAI9gUIAQD6Bfn8CAX8CP4JA/cA/P8B/AQD9gEDA/8A/f4AAwL+AP74/v0E/AAAAAAAAAAAAAAAAQABAAAAVwAAAAAAAAABB/oB//sEAQMA9gYABPwH9/kBAwABAPwD/QQBBPgAAwMAA/wH/Ab6BQIB/gT+AfwC/wP8/wb+AQACAwD+BwD9AAAAAAAAAAAAAAEAAQAAAFcAAAAAAAAAAZYfIh4kIRwkIBn+/Qf2AQL+AhIWGBEaGhUEGBsaFQH//wb4EhUSFBkUFRUTExIUGBATExgVFhoUGBYAGhIWGQAAAAAAAAAAAA==",
    "e05ade430079038f65a3ca2b6426f4a47bde91fe076fefaffc6709ffa66aafcc")]
  [TestCase("noise", 6, 5, 1, 16, 71, 0x10001, 0x0000, 0,
    "AAEAAAAAAGwAAAAEAAAAAQABABAAAAAAAAEAAQAAAFQAAAAAAAAAAUvGU3e0W7TRvHdoyaCG1N9QFaSyYwny1k3wLFDoyur3fHvyPEKX0+g9usHRHZadAHTn7DFRd2D/VaA2MAAAAAAAAAAA",
    "2791ead96375d860cf50d3e5552327d14e335a722093b9923224574a9b348297")]
  [TestCase("ramp", 16, 8, 3, 16, 72, 0x10001, 0x0001, 1,
    "AAEAAAAAAcQAAAAEAAAAAwADABAAAQAAAAEAAQAAAKsAAAAAAAEAAQAoKAUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQMDAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAwMAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAADAwAAAAAAAAAAAAAAAAAAAAAGsRmewAAAAp5WPAAAAAEGGyxgAAAAZnEmjAAAAAEAAAAAAAAAAAAAAAABAAEAAACAAAAAAAABAAEAr7AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAEAAAAAAAAAAAAAAAEAAQAAAH0AAAAAAAEAAQAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAQAAAAAAAAAAAAAAAAA=",
    "990d85226d15b0dec221f17085ba17d8bc73b3d9e80f955836483e715fc1d050")]
  [TestCase("ramp", 15, 9, 3, 8, 73, 0x10000, 0x8001, 0,
    "AAEAAAAAAKgAAAAGAAAAAwADAAgAAAAAAAEAAAAAACIAAAAAgAEAAQAAAIsF9QMBAAAAAAAAAAAAAAAAAAEAAAAAACgAAAAAgAEAAQAAKIsF5QMAAIsDAAUBAAAAAAAAAAAAAAABAAAAAABCAAAAAIABAAEAAFCLBYcDAAWKAwAAiwMABYoDAACLAwAFigMABYoDAACLAwAFhQMBAAAAAAAAAAAAAAAA",
    "17a65149c485cb9c92f5168bea68209eefb675b2c90aaf46e9a43a4af3fc3ca9")]
  [TestCase("noise", 5, 4, 4, 16, 74, 0x10000, 0x0000, 1,
    "AAEAAAAAARgAAAAEAAAABAAEABAAAQAAAAEAAAAAAEAAAAAAAAAAAT4WPpg4nItgL+wWTLpDKebPb4dqLOTztLZ8yM6GMjhbgAoK/ToxV1oAAAAAAAAAAAABAAAAAABAAAAAAAAAAAHW0iWKVRcG/3uA7/uFxuUf4VRGoHTvrIBpMu9d1tj0ViDwtF1TrT9DAAAAAAAAAAAAAQAAAAAAQAAAAAAAAAABO/aldHe3Yubr/3oVzvkzIJR1S9g4QuKPCP2GRQypICmfm8W7Is9C8QAAAAAAAAAAAAEAAAAAAEAAAAAAAAAAAZJF63jzR/Ny5Uf8CSYlwzVZqE2/GQLDjrpfbHiVywg5URZmXvqfrOwAAAAAAAAAAA==",
    "429de7647f2020338b336d2512cf629cbb7f978800e1bf81709df6074a250ebe")]
  [TestCase("ramp", 14, 8, 1, 8, 75, 0x10001, 0x8001, 0,
    "AAEAAAAAAFQAAAAGAAAAAQABAAgAAAAAAAEAAQAAADwAAAAAgAEAAQAAAIoFAAOKAAADigAAA4oAAAOKAAADigAAA4oAAAOKAAEAAAAAAAAAAAAA",
    "10abaf69d7e801fd2ebd467c189b6ae840ef482410566c99ff19bc4715cac50c")]
  [Category("Unit")]
  public void OldPlaneVersionsDecode(string kind, int width, int height, int channels, int bits, int seed,
    int planeVersion, int method, int transform, string packet, string pictureSha256) {
    var data = Convert.FromBase64String(packet);
    var picture = _Picture(kind, width, height, channels, bits, seed, 0);
    var frame = MicrocosmVideoDecoder.Create(_Stream(width, height, 32)).TryDecode(new(0, data), out var decoded) ? decoded : null;

    Assert.Multiple(() => {
      Assert.That(BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(24)), Is.EqualTo((uint)planeVersion));
      Assert.That(BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(36)), Is.EqualTo(method));
      Assert.That(BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(20)), Is.EqualTo(transform));
      Assert.That(Convert.ToHexStringLower(SHA256.HashData(picture)), Is.EqualTo(pictureSha256));
      Assert.That(frame!.Format, Is.EqualTo(_Format(channels, bits)));
      Assert.That(frame.PixelData, Is.EqualTo(picture));
    });
  }

  // ============================================================================================
  // The public codec
  // ============================================================================================

  [TestCase(1, 1)]
  [TestCase(7, 3)]
  [TestCase(33, 21)]
  [TestCase(1920, 1080)]
  [Category("Unit")]
  public void RgbaRoundTripsExactly(int width, int height) {
    var picture = _Image(PixelFormat.Rgba32, width, height, _Picture("photo", width, height, 4, 8, width + height, 0));
    var encoder = MicrocosmVideoEncoder.Create(_Stream(width, height, 32));
    var decoder = MicrocosmVideoDecoder.Create(encoder.DescribeStream());

    Assert.That(encoder.TryEncode(picture, 0, out var packet), Is.True);
    Assert.That(packet.IsKeyFrame, Is.True);
    Assert.That(decoder.TryDecode(packet, out var frame), Is.True);
    Assert.Multiple(() => {
      Assert.That(frame.Format, Is.EqualTo(PixelFormat.Rgba32));
      Assert.That(frame.PixelData, Is.EqualTo(picture.PixelData));
      Assert.That(packet.Data.Span[11], Is.EqualTo(packet.Data.Span[11] & 6), "sample layout: flag bits 0 and 3 clear");
    });
  }

  [Test]
  [Category("Unit")]
  public void EightBitColourOfAnyLosslessLayoutIsCodedAsRgba() {
    var rgb = _Image(PixelFormat.Rgb24, 9, 4, _Picture("noise", 9, 4, 3, 8, 5, 0));
    var encoder = MicrocosmVideoEncoder.Create(_Stream(9, 4, 24));
    Assert.That(encoder.TryEncode(rgb, 0, out var packet), Is.True);
    Assert.That(MicrocosmVideoDecoder.Create(encoder.DescribeStream()).TryDecode(packet, out var frame), Is.True);

    var expected = FastRawImageConverter.Convert(rgb, PixelFormat.Rgba32);
    Assert.Multiple(() => {
      Assert.That(encoder.DescribeStream().BitsPerPixel, Is.EqualTo(32));
      Assert.That(frame.Format, Is.EqualTo(PixelFormat.Rgba32));
      Assert.That(frame.PixelData, Is.EqualTo(expected.PixelData));
    });
  }

  [TestCase(MicrocosmLayout.Rgba8, 4, 8, 32, 0x20u)]
  [TestCase(MicrocosmLayout.Rgb8, 3, 8, 24, 0x18u)]
  [TestCase(MicrocosmLayout.Grey8, 1, 8, 40, 0x28u)]
  [TestCase(MicrocosmLayout.Rgba16, 4, 16, 64, 0x62363461u)]
  [TestCase(MicrocosmLayout.Rgb16, 3, 16, 48, 0x62343872u)]
  [TestCase(MicrocosmLayout.Grey16, 1, 16, 40, 0x62313667u)]
  [Category("Unit")]
  public void EveryLayoutCodesWhatTheFrameEncoderCodesAndRoundTrips(MicrocosmLayout layout, int channels, int bits, int depth, uint sourceFormat) {
    const int width = 21, height = 9;
    var format = _Format(channels, bits);
    var reference = new MicrocosmFrameEncoder(width, height, channels, bits, "test");
    var encoder = MicrocosmVideoEncoder.Create(_Stream(width, height, 32), layout);
    var description = encoder.DescribeStream();
    for (var frame = 0; frame < 3; ++frame) {
      var picture = _Picture("photo", width, height, channels, bits, 11, frame);
      Assert.That(encoder.TryEncode(_Image(format, width, height, picture), frame, out var packet), Is.True);
      Assert.That(packet.Data.ToArray(), Is.EqualTo(reference.Encode(_Words(picture, bits))), $"frame {frame}");
      Assert.That(MicrocosmVideoDecoder.Create(description).TryDecode(packet, out var decoded), Is.True);
      Assert.Multiple(() => {
        Assert.That(decoded.Format, Is.EqualTo(format));
        Assert.That(decoded.PixelData, Is.EqualTo(picture));
      });
    }
    var entry = description.CodecPrivateData.ToArray();
    Assert.Multiple(() => {
      Assert.That(description.BitsPerPixel, Is.EqualTo(depth));
      Assert.That(BinaryPrimitives.ReadUInt16BigEndian(entry.AsSpan(82)), Is.EqualTo(depth));
      Assert.That(BinaryPrimitives.ReadUInt32BigEndian(entry.AsSpan(98)), Is.EqualTo(sourceFormat));
    });

    // Re-encoding a Microcosm stream keeps the layout its extension atom names.
    var again = MicrocosmVideoEncoder.Create(description);
    Assert.That(BinaryPrimitives.ReadUInt32BigEndian(again.DescribeStream().CodecPrivateData.Span[98..]), Is.EqualTo(sourceFormat));
  }

  [Test]
  [Category("Unit")]
  public void GreyLayoutsRefuseColourAndAStreamOf40BitsCodesGrey() {
    var grey = MicrocosmVideoEncoder.Create(_Stream(8, 4, 40));
    Assert.That(grey.DescribeStream().BitsPerPixel, Is.EqualTo(40));
    var colour = _Image(PixelFormat.Rgb24, 8, 4, new byte[8 * 4 * 3]);
    Assert.Throws<NotSupportedException>(() => grey.TryEncode(colour, 0, out _));
    var deep = MicrocosmVideoEncoder.Create(_Stream(8, 4, 32), MicrocosmLayout.Grey16);
    Assert.Throws<NotSupportedException>(() => deep.TryEncode(_Image(PixelFormat.Gray8, 8, 4, new byte[32]), 0, out _));
  }

  [TestCase(64, PixelFormat.Rgba64, 4)]
  [TestCase(48, PixelFormat.Rgb48, 3)]
  [Category("Unit")]
  public void SixteenBitStreamsRoundTripExactly(int bitsPerPixel, PixelFormat format, int channels) {
    var picture = _Image(format, 23, 11, _Picture("photo", 23, 11, channels, 16, 9, 0));
    var encoder = MicrocosmVideoEncoder.Create(_Stream(23, 11, bitsPerPixel));
    Assert.That(encoder.TryEncode(picture, 0, out var packet), Is.True);
    Assert.That(MicrocosmVideoDecoder.Create(encoder.DescribeStream()).TryDecode(packet, out var frame), Is.True);
    Assert.Multiple(() => {
      Assert.That(BinaryPrimitives.ReadUInt16BigEndian(packet.Data.Span[18..]), Is.EqualTo(16));
      Assert.That(frame.Format, Is.EqualTo(format));
      Assert.That(frame.PixelData, Is.EqualTo(picture.PixelData));
      Assert.That(encoder.DescribeStream().BitsPerPixel, Is.EqualTo(bitsPerPixel));
    });
  }

  [Test]
  [Category("Unit")]
  public void StreamDescriptionIsTheSamplesSampleEntry() {
    var stream = MicrocosmVideoEncoder.Create(_Stream(320, 136, 32)).DescribeStream();
    Assert.Multiple(() => {
      Assert.That(stream.Codec, Is.EqualTo(_Tag));
      Assert.That(Convert.ToHexStringLower(stream.CodecPrivateData.Span), Is.EqualTo(_SAMPLE_ENTRY));
    });

    var deep = MicrocosmVideoEncoder.Create(_Stream(5, 3, 64)).DescribeStream().CodecPrivateData.ToArray();
    Assert.Multiple(() => {
      Assert.That(BinaryPrimitives.ReadUInt16BigEndian(deep.AsSpan(82)), Is.EqualTo(64));
      Assert.That(deep.AsSpan(98, 4).ToArray(), Is.EqualTo("b64a"u8.ToArray()));
    });
  }

  [Test]
  [Category("Unit")]
  public void QuickTimeAndMatroskaRoundTripThroughTheRegistry() {
    var encoder = MicrocosmVideoEncoder.Create(_Stream(13, 6, 32));
    var pictures = Enumerable.Range(0, 3).Select(i => _Image(PixelFormat.Rgba32, 13, 6, _Picture("photo", 13, 6, 4, 8, 21, i))).ToArray();
    var packets = pictures.Select((p, i) => encoder.TryEncode(p, i, out var packet) ? packet : default).ToArray();

    var movie = VideoIO.Mux<Mp4Writer>([encoder.DescribeStream()], packets);
    var mkv = VideoIO.Mux<MatroskaWriter>([encoder.DescribeStream()], packets);
    foreach (var file in new[] { movie, mkv }) {
      var stream = VideoFormatRegistry.ReadStreams(file).Single();
      var decoder = VideoFormatRegistry.CreateDecoder(stream);
      var read = VideoFormatRegistry.ReadPackets(file).ToArray();
      Assert.Multiple(() => {
        Assert.That(stream.Codec, Is.EqualTo(_Tag));
        Assert.That(stream.BitsPerPixel, Is.EqualTo(32));
        Assert.That(stream.CodecPrivateData.ToArray(), Is.EqualTo(encoder.DescribeStream().CodecPrivateData.ToArray()));
        Assert.That(VideoFormatRegistry.CanEncode(stream), Is.True);
        Assert.That(read, Has.Length.EqualTo(3));
        for (var i = 0; i < read.Length; ++i) {
          Assert.That(decoder.TryDecode(read[i], out var frame), Is.True);
          Assert.That(frame.PixelData, Is.EqualTo(pictures[i].PixelData), $"picture {i}");
        }
      });
    }

    Assert.That(VideoFormatRegistry.ReadStreams(mkv).Single().CodecId, Is.EqualTo("V_QUICKTIME"));
  }

  [Test]
  [Category("Unit")]
  public void OnlyTheCaseExactTagIsTaken() {
    Assert.Multiple(() => {
      Assert.That(MicrocosmVideoDecoder.Accepts(_Stream(4, 4, 32)), Is.True);
      Assert.That(MicrocosmVideoEncoder.Accepts(_Stream(4, 4, 32)), Is.True);
      foreach (var other in new[] { "MCZM", "mczm", "CA2 " }) {
        var stream = _Stream(4, 4, 32, CodecTag.FromCharacters(other));
        Assert.That(MicrocosmVideoDecoder.Accepts(stream), Is.False, other);
        Assert.That(MicrocosmVideoEncoder.Accepts(stream), Is.False, other);
      }
    });
  }

  // ============================================================================================
  // Refusals
  // ============================================================================================

  [Test]
  [Category("Unit")]
  public void EmptyGeometryIsRefused() {
    Assert.Throws<InvalidDataException>(() => MicrocosmVideoDecoder.Create(_Stream(0, 4, 32)));
    Assert.Throws<InvalidDataException>(() => MicrocosmVideoEncoder.Create(_Stream(4, 0, 32)));
  }

  [TestCase(100000, 100000)]
  [TestCase(8192, 4096)]
  [Category("Unit")]
  public void AbsurdGeometryIsRefusedBeforeAllocating(int width, int height) {
    Assert.Throws<NotSupportedException>(() => MicrocosmVideoDecoder.Create(_Stream(width, height, 32)));
    Assert.Throws<NotSupportedException>(() => MicrocosmVideoEncoder.Create(_Stream(width, height, 32)));
  }

  [Test]
  [Category("Unit")]
  public void PicturesThatWouldLoseSamplesAreRefused() {
    var eight = MicrocosmVideoEncoder.Create(_Stream(2, 2, 32));
    var sixteen = MicrocosmVideoEncoder.Create(_Stream(2, 2, 48));
    Assert.Multiple(() => {
      Assert.Throws<NotSupportedException>(() => eight.TryEncode(_Image(PixelFormat.Rgba64, 2, 2, new byte[32]), 0, out _));
      Assert.Throws<NotSupportedException>(() => sixteen.TryEncode(_Image(PixelFormat.Rgba64, 2, 2, new byte[32]), 0, out _));
      Assert.Throws<NotSupportedException>(() => sixteen.TryEncode(_Image(PixelFormat.Rgb24, 2, 2, new byte[12]), 0, out _));
      Assert.Throws<InvalidDataException>(() => eight.TryEncode(_Image(PixelFormat.Rgba32, 3, 2, new byte[24]), 0, out _));
    });
  }

  [Test]
  [Category("Unit")]
  public void MalformedHeadersAreRefused() {
    var good = _GoodPacket();
    var decoder = MicrocosmVideoDecoder.Create(_Stream(9, 7, 32));
    Assert.That(decoder.TryDecode(new(0, good), out _), Is.True);

    var cases = new (string Name, Action<byte[]> Damage)[] {
      ("frame version", d => d[3] = 2),
      ("total below header", d => BinaryPrimitives.WriteUInt32BigEndian(d.AsSpan(4), 23)),
      ("total past packet", d => BinaryPrimitives.WriteUInt32BigEndian(d.AsSpan(4), (uint)d.Length + 1)),
      ("reserved flag bits", d => d[11] |= 0x10),
      ("reserved byte", d => d[9] = 1),
      ("plane count", d => d[15] = 3),
      ("channel count", d => { d[15] = 2; d[17] = 2; }),
      ("sample width", d => d[19] = 12),
      ("transform", d => d[21] = 2),
      ("plane version", d => d[27] = 3),
      ("plane size", d => BinaryPrimitives.WriteUInt32BigEndian(d.AsSpan(28), 23)),
      ("plane reserved", d => d[35] = 1),
      ("method", d => d[37] = 2),
      ("prediction flag", d => d[39] = 2),
      ("predictor choice", d => d[40] = 4),
      ("table reserved", d => d[47] = 1),
    };
    foreach (var (name, damage) in cases) {
      var copy = (byte[])good.Clone();
      damage(copy);
      Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, copy), out _), name);
    }

    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, good[..23]), out _), "short header");
    var gray = (byte[])good.Clone();
    gray[15] = gray[17] = 1;
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, gray), out _), "transform with one channel");
  }

  [Test]
  [Category("Unit")]
  public void TruncatedOrDamagedPacketsNeverFailOutsideTheContract() {
    var random = new Random(7);
    foreach (var good in new[] { _GoodPacket(), _GoodRawPacket() }) {
      var decoder = MicrocosmVideoDecoder.Create(_Stream(9, 7, 32));
      for (var trial = 0; trial < 400; ++trial) {
        var damaged = (byte[])good.Clone();
        if (trial % 3 == 0)
          damaged = damaged[..random.Next(0, damaged.Length)];
        else
          for (var flips = random.Next(1, 4); flips > 0; --flips)
            damaged[random.Next(damaged.Length)] ^= (byte)(1 << random.Next(8));

        try {
          decoder.TryDecode(new(0, damaged), out var frame);
          Assert.That(frame.PixelData.Length, Is.EqualTo(9 * 7 * RawImage.BytesPerPixel(frame.Format)));
        } catch (InvalidDataException) {
          // The documented refusal.
        }
      }
    }
  }

  // ============================================================================================
  // Helpers
  // ============================================================================================

  /// <summary>A range-coded, predicted, transformed 9x7 RGBA frame.</summary>
  private static byte[] _GoodPacket() {
    var encoder = MicrocosmVideoEncoder.Create(_Stream(9, 7, 32));
    encoder.TryEncode(_Image(PixelFormat.Rgba32, 9, 7, _Picture("photo", 9, 7, 4, 8, 3, 0)), 0, out var packet);
    return packet.Data.ToArray();
  }

  /// <summary>A 9x7 RGBA frame of raw and run-length planes.</summary>
  private static byte[] _GoodRawPacket() {
    var encoder = new MicrocosmFrameEncoder(9, 7, 4, 8, "test", MicrocosmTrial.Off, MicrocosmTrial.Off);
    return encoder.Encode(_Words(_Picture("flat", 9, 7, 4, 8, 1, 0), 8));
  }

  private static MediaStreamInfo _Stream(int width, int height, int bitsPerPixel, CodecTag? tag = null) => new() {
    Index = 0,
    Kind = MediaStreamKind.Video,
    Codec = tag ?? _Tag,
    Handler = tag ?? _Tag,
    Width = width,
    Height = height,
    BitsPerPixel = bitsPerPixel,
    TimeBase = new Rational(1, 25),
    FrameRate = new Rational(25, 1),
  };

  private static PixelFormat _Format(int channels, int bits) => (channels, bits) switch {
    (4, 8) => PixelFormat.Rgba32,
    (3, 8) => PixelFormat.Rgb24,
    (1, 8) => PixelFormat.Gray8,
    (4, _) => PixelFormat.Rgba64,
    (3, _) => PixelFormat.Rgb48,
    _ => PixelFormat.Gray16,
  };

  private static RawImage _Image(PixelFormat format, int width, int height, byte[] pixels)
    => new() { Width = width, Height = height, Format = format, PixelData = pixels };

  private static ushort[] _Words(byte[] picture, int bits) {
    if (bits == 8)
      return picture.Select(static b => (ushort)b).ToArray();
    var words = new ushort[picture.Length / 2];
    for (var i = 0; i < words.Length; ++i)
      words[i] = BinaryPrimitives.ReadUInt16BigEndian(picture.AsSpan(i * 2));
    return words;
  }

  /// <summary>
  /// The synthetic pictures of the reference model's vector generator, interleaved R, G, B[, A] or Y,
  /// 16-bit samples big-endian. A 32-bit linear congruential generator (x = x * 1103515245 + 12345, byte =
  /// bits 16-23) seeded with seed * 7919 + frame supplies the noise. "flat" is constant per channel,
  /// "ramp" a diagonal ramp, "noise" generator bytes, "smallnoise" values 0-7 (scaled at 16 bits)
  /// avoiding three equal first-channel values in a row, "photo" a gradient with mild noise.
  /// </summary>
  private static byte[] _Picture(string kind, int width, int height, int channels, int bits, int seed, int frame) {
    var state = unchecked((uint)(seed * 7919 + frame));
    int Next() {
      state = unchecked(state * 1103515245u + 12345u);
      return (int)((state >> 16) & 0xFF);
    }

    var max = (1 << bits) - 1;
    var bytesPerSample = bits / 8;
    var picture = new byte[width * height * channels * bytesPerSample];
    var firstChannel = new List<int>();
    var at = 0;
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x)
        for (var c = 0; c < channels; ++c) {
          int value;
          switch (kind) {
            case "flat":
              value = 37 * (c + 1) * 257 & max;
              break;
            case "ramp":
              value = (x * 5 + y * 3 + c * 40 + frame * 7) * (bits == 16 ? 257 : 1) & max;
              break;
            case "noise":
              value = bits == 8 ? Next() : Next() << 8 | Next();
              break;
            case "smallnoise":
              while (true) {
                value = Next() & 7;
                if (bits == 16)
                  value = value * 4099 & max;
                if (firstChannel.Count < 2 || !(firstChannel[^1] == firstChannel[^2] && firstChannel[^1] == value))
                  break;
              }

              break;
            default: {
              var gradient = x * 255 / Math.Max(1, width - 1) + y * 128 / Math.Max(1, height - 1) + c * 50 + frame * 3;
              value = gradient + (Next() & 7) & 255;
              if (bits == 16)
                value = value * 257 + (Next() & 63) & max;
              break;
            }
          }

          if (kind == "smallnoise" && c == 0)
            firstChannel.Add(value);
          if (bits == 8)
            picture[at++] = (byte)value;
          else {
            BinaryPrimitives.WriteUInt16BigEndian(picture.AsSpan(at), (ushort)value);
            at += 2;
          }
        }

    return picture;
  }
}
