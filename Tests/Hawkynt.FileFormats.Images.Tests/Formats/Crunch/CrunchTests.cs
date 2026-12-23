using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.Crunch.Tests;

/// <summary>Crunch files transcode to the blocks and pixels the reference crunch tools produce.</summary>
/// <remarks>
/// The samples were made by the crunch command-line tools from a synthetic picture; the expected
/// hashes are what the same tools wrote when told to decode them (to DDS for the blocks, to PNG for
/// the pixels). The tools are not run here; see SPEC.md for how to regenerate the values.
/// </remarks>
[TestFixture]
public sealed class CrunchTests {

  /// <summary>Names a folder of .crn files with the tool's .dds and .png decodes beside them.</summary>
  private const string _CORPUS_VARIABLE = "CRUNCH_SAMPLES";

  /// <summary>Files the reference crunch tools made from one synthetic 26x14 picture with a vertical alpha ramp; b_ by Binomial's crunch 1.04, u_ by Unity's fork.</summary>
  private static readonly Dictionary<string, string> _Samples = new() {
    ["b_3DC"] = "SHgAWicSAAABOFt3ABoADgUBCAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAWgAALAARAACGAABQAA4AJwAA1gAAAP0AAAEgAAABKwAAATAAAAE0A/nuAIAAEUVHo/Shsph/RwFiwMXcHKUvppV1E9vlpioGzTIFu0H4wZybjKQChi2AAgwwxBCsy1mBDMCPmAucqnZ6MCEsCkAADvuqmQ49R8/cXFxcXFxGo1Go07du3bp06dPrn/9fvkEs5xhJJJKZDOQSSAJnGADz42bNgAEmbQDAAAACDDsO8swAOiABAAAQgxPFi12AB0QAGGGGEGGxE5zMVGj/g7BPZB2CLIOweVnFb4poN8VfiovnYNwaKHQbgxYdBuCAtvhuDcG3h1n1/j7IrGxkEF9qCQRbqgAA",
    ["b_DXN"] = "SHgAWogdAAABOCroABoADgUBBwAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAWgAALAARAACGAABQAA4AJwAA1gAAAP0AAAEgAAABKwAAATAAAAE0A/nuAIAAEUVHo/Shsph/RwFiwMXcHKUvppV1E9vlpioGzTIFu0H4wZybjKQChi2AAgwwxBCsy1mBDMCPmAucqnZ6MCEsCkAADvuqmQ49R8/cXFxcXFxGo1Go07du3bp06dPrn/9fvkEs5xhJJJKZDOQSSAJnGADz42bNgAEmbQDAAAACDDsO8swAOiABAAAQgxPFi12AB0QAGGGGEGGxE5zMVBrP6TU8TEmoiYk1PR2Ue2gGvbR66PkWcktKEU5JaYRTkloAuG3mpLTC3ffH6/jViLUkQHblJBA7qgAA",
    ["b_DXT1"] = "SHgAWmgnAAABwJCsABoADgUBAAAAAAAAAAAAAAAAAAAAAABaAACzACoAAQ0AAGEAGAAAAAAAAAAAAAAAAAAAAAAALwABbgAAAZ0AAAGyAAABtwAAAboAAAG+AIHgAQQIEQTVdp8Yr1KITgECLACACCEAE79KYYPJycoRoIj5HBIKFR/KG4UBVc2XMw37KQwouoRNCMLAsCkDid1F1BrRH/kdlKkSuP7B/bKwG8RxcadLrxSy18UliHGUrQkRSCVnc93RIHE/so2h6mLFPZe0663N5onGHYvtogCL9KWc5vA8XyOvkfnmHibT12mrSrTW0XWj60w0/x+bFvJCyBQDuWPA8GaC1AEZ1fNQVAAAwmwAmhRAwABSlxpXGdyDPT4rI4LmrSlKXl5eXmYREQRAUpSl5eSkUAvAMwCXANR3wkCxu5rVavpyqbnQGtJ9z9Z33ve971ACUpT18KUrfqeJ4nj//I7POegF/L5uUfv8B+owgQAAAAIO68xZn9/bYhwBVNMBgAABhAB68dmCCAAxEABgBghiCdYbVLsikHh5AAFBAdPuG/2iq2gsryBzvtAxVvA8QSBYkNA5DrWny4CZgA==",
    ["b_DXT5A"] = "SHgAWpQPAAAA1981ABoADgUBCQAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAWgAAHwAHAAB5AAAlAAgAIwAAngAAAMEAAADNAAAA0QAAANMAAADVBAHxAMAAAESJJEgCBoeyBoSgTZntHOhXGp3xjRbpygLGYIAAADECAERcCYE4EgSBIE8AJLdiS3YktAkkO4O73v/NrZABJmkAAAAAAAgirs0AHmAAgAAAggw3EXACJgAMAAAEIAPksGxWitFeijkSopUSoLmsT2B/IF4AXgA=",
    ["b_DXT5_AGBR"] = "SHgAWg1RAAACU78zABoADgUBBgAAAAAAAAAAAAAAAAAAAABaAACGABsAAOAAAKwAJQABjAAAKAAMAAG0AAAhAAYARgAB1QAAAhsAAAI7AAACRgAAAksAAAJPAIHgAQIMIITxuQLNNubblB3AAgNggQAQQeJLnC6W4wQYvAqFRdkeSI//Osc4AAAE+nLSAAAGbxGe2H1S1v3HfH9oV8rXvHc46Fyb6SXf759kz0aE7JdYNEM4dYdgSQrTzeitrU0yaFzuVyzOQK9NOlhWVGWISe1hLDGtqJLxYhhPTnQ5WFgAujAA0wxQgBYuYyY4KBpqeLpQHg79ZHZmZmZkF5eXkkkkgBmZiqqgAAqh4IIIC2tbXoZeZOFJOyNtWq7PVPqPJvprUAg7X1NgY6sQAND3TvUXOEhbTSTsjars9U+qfKd6oVlDPh3qqqqkAAnZGRkaqfT6fU7+Uqtvz3j6IDpQ0c+NfoSdySo3xPb74RuBo58BzzzyqydyQN/6VLm/V75c3K9I7oyMv+vzwnCAA+3pgQAAIIRs1MiYtPMFcBcUYlXAgmSMqO4sImvl5t8qVfsWYBkMZAMuIQDAAACCDlLLnfxQihDQAAIxjGMYxffff44441111AE2LQCAAAACDw9skYIhgBubYDAAAABADIycLQCWMACACCDFF8stiIJC5zCo7fADJsAIAAMMMMNQwa8MAGmAAAAAgggw2x78P/NV08JjybwukSYcwyK/KE5XaUP8p3iLC2iY8JzzLN937uKi1aD0r1WqnrFBZAA1xjGAE4444A==",
    ["b_DXT5_CCxY"] = "SHgAWpM6AAADItczABoADgUBAwAAAAAAAAAAAAAAAAAAAABaAACAACMAANoAAKUAJgABfwAAPQAaAAG8AADAACMAUgACfAAAAs4AAAL/AAADDgAAAxYAAAMdAIJsMMIQMMAATngLBIoKSP4wD57FEABCGG4lfrwsmFmaLrhQlx9X3R81dUGU9rXEO0VJMXvtqWwVBy5+zbMvW5bV/JqzZjzxX63Ncmips3f+UISTwzMEko7DuEgICWLS0O2dJpnpamOnWtHrOkhAUlSmxbwkk4tkiJVtUMTkkAAAxnAA0gxQwABeDwVAk132B/1wjby2GRJG7u7u7uwCUpTDVq1DP9HkpJSQPnOjJy7RNX9cflrWsta1xF3EREuqQ2e+rOqQ+qzu2qM/M0uptvGM6V24hCEFKUqe2MYxjAf2fMZOTT77Vynxyxz3rbhsApJSZu+i1Rn407sssuvvzznFbdNfH5jjfdIFJKSF9en38Zzz09uO8oj1/6xkd2U/vrz1jwAD/e2AwAghBFfUJD/4J8KGpkbnC3WHDnGSwgWAUnu0B3lXU5CExhnqIPV571ja/lS6HDVGEwTm/ynNPo6AAs4uANMMQQUXmgoDUtBsLBLcyQsJM9g7YPfuXSGtIuYjgAUzTQACSSSTR89c9c9ZSVPbld1st9m3ZJKQXxMxD0ej1YYYo0EECSWmgcCSSROnTrX0fjD1i6cnnKszV5Z8msZ9a7vDnTyrGf5nk4zhWqbxirF8QYkEC+tl+T5zIEAystElKuXK5fNix5/1sbQQYkHfPR/fZ0c7tsbY2wmTJkxgYGBhb9isVivrDDDH3/zz4U4Uv40tv7b+19L2va9gBwotAQAAAAERzFyVL/kv9c8Ajm2AwAAAAQA0YNHEUAmfAAgAgwhOSwxqEIws4o29PADTwAEAAEEFrVnRmYYVwBG+ABABBBid1Wms0j4REwg5wPgIApZ3CJqmCeV4Fe/qBYswp3JUjiE99J0TJSdoMlCE5Tax5F6xjpmrRn2S36L8emDEOeP+W8KrMQ6A51GPlyCXwrh3cpe+6HuKziT5xJxVAAAAAA==",
    ["b_DXT5"] = "SHgAWrk3AAAB/av3ABoADgUBAgAAAAAAAAAAAAAAAAAAAABaAACIAB0AAOIAAF0AFgABPwAAJQAKAAFkAAAiAAYAQgABhgAAAcgAAAHlAAAB7wAAAfUAAAH6AIHgAMQIIITjLhyWfSnQsN8AIEWAEAEEIAJ1Z/EVY/l4QQjWCEo4Lgos+1nrdCEBUKoVM5PrgO2LuOOynwPLD3Y3xHN/KbeMiRYXpq/tQ6CVhbtXvMFJMBbw5RthAIQzSZv6HqE6vlV8GaMk7UdvDPTFtY7ftyRyDIKfEgEB9IPIDQsY+0DQAAC+bADaDDEFAFwMSKYVuVW976RI+M4YkREavV0pdgGMBERGr1dKEAasAuw1fGAj/Ad999+a/PFb1u2zznnPPvMxMTCrWsiInqwOOOq6rqoaaa2/tpn3Pn3X63x48gQBsQEAADB86E6M7t/QBByFOQNCUCQAjaBPjWrPfVJuBRz4XQACxmCAAAAAgwA0WBIEwJwTgkCQASW9xJb3Elof8kn/mboAATYtAMAAAAIIzy5lTAQAdmmAwAAAwgA9eBzBBAAWiBAwAAQgBOewlZbIAFTYAQAAAQYYcvCJgAaYAAAACCCDDyXgHdwTAyiYGUTBoPeKl+hdTQ/osDO9tEwyLaJxuOj8njaHQMgfQdAAvpB7I7ZAmVdSqkA2nAA=",
    ["b_DXT5_xGBR"] = "SHgAWomDAAACJVQlABoADgUBBQAAAAAAAAAAAAAAAAAAAABaAABrABsAAMUAAJkAIQABXgAAKAAMAAGGAAAhAAYARgABpwAAAe0AAAIMAAACFgAAAhsAAAIgAIJwAMAEIUAAX37aUnNmomIA+ewAgAghBOkLOH69LCsWSiBIvZ7OQXXSXIAE08gAGPpbLcITd2b3f3O3SOYRo4wnJPZXsYJo8NFfzxA5fSaTZVGBwjhtC8jhKNfg0wqaDeFFPcqSQMxpqTAAxiwA2wgxBRcZhGFSObVG/c5Tn+4DCJWJUAAEkkkkgAHHHHCQww1urLY2EkgAASDccccJ4mpr4NNmswAJ+/FKREREOAAAHhef2RUJkgAPvFsl8zhsWpm1846LgGaGH87y1Cx6LATb5/zbV+Cdu/XEU1r4sTrLMReuB9Cv5HOl+NKaUv7GMLpzcccJe3fmStXTNKX2bvn6/mAD7emBAAAghGzUyJi08wVwFxRiVcCCZIyo7iwia+Xm3ypV+xZgGQxkAy4hAMAAAIIOUsud/FCKENAAAjGMYxjF999/jjjjXXXUATYtAIAAAAIPD2yRgiGAG5tgMAAAAEAMjJwtAIXsAIAIMMOUKa3iCoxcGMGIAGTYAQAAYYYYahg14YANMAAAABBBBhtjwPw/waFYQXZe4QKIuYZnfohaO8OH7VdO7CRSVCwu+EDfd9JpZrQedSYgnrGAtgA10YYYABOjhw4A",
    ["b_DXT5_xGxR"] = "SHgAWgCZAAABQ2+kABoADgUBBAAAAAAAAAAAAAAAAAAAAABaAAAnAAgAAIEAABYABgAAlwAAIwAKAAC6AAAlAAcAOgAA3wAAARkAAAEwAAABNwAAATwAAAE/AAZgAAAAAAAAEAeRcAQAAAIorgAp6mX8XAlNiRgAoBwMIEI804sAAIZpAAAAAAAILCtCiAf//5Vf4B4UeAPZ7YDAAEBEr/N/wFciRgTG1TBXWKWQIsdmgTI/5HgyrWtQAkohAMAAAIIOFsNZm48CIK+SSSREREREOOOOrWtb9+/fzc3NzQEqLQDAAAAABZ2mgAImAAgAAAggw3BFwAaYAAAAACBACngAVMABAAAgBiCd8SYAHmAAAAAgQAwy3QD4zqQyQhkhDyc19oPtfmpOxQpLFCSxQLrnUqSOKgB9fvfHwD8kIDWTGMA=",
    ["u_DXN"] = "SHgAWh7hAAABNFBIABoADgUBBwAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAWgAALAARAACGAABFAA4AJwAAywAAAPIAAAEXAAABJAAAASsAAAEwA/nuAIAAEUVHo/Shsph/RwFiwMXcHKUvppV1E9vlpioGzTIFu0H4wZybjKQBAigBQAAQxBf5E6gi80dBXV1QAAXLly5BBBA1ms1mssrKys8rlcrlY62+42wO9VMgk7pB7wAk7gAf/rQTNU7hjrb7jbACJmkAAAAAAgw6LkCPJAALiAAAAAwQg8/pAAOiAAAAgwggxqHz3ACKdy6DuXMdy5FWrZBkGQoQrXs1B7NMezSK1bTeTIPJjHkxFYsAf8+Tjj7i5NfZ3j7q6On7/xX/qpDXngjwQNuAAAA=",
    ["u_DXT1"] = "SHgAWiT4AAABtS6SABoADgUBAAAAAAAAAAAAAAAAAAAAAABaAACzACoAAQ0AAE0AGAAAAAAAAAAAAAAAAAAAAAAALwABWgAAAYkAAAGlAAABqgAAAa4AAAGyAIGgAMMIII6gsDNp9OmQkAQIsAIAIIQUX3MFjU4UVi5oRYSIjjDUP6+ulpisk3p7+0x4VXVt1WlHV1FV6SsdrEOQEW8H+ko5m/ZAEHMgYEjEiM4HOGUGQEyBiyGkcz4GcbS5hLMrD2A8An1+QBANUDNABv3V9YAwBtox4MN+xdUsmjsIgEOfn9O+SBIWpmoTS8WdT1+PaBNEj7iMOPmV5tXCq6tuy0o+HV9XeZlmfQVo77gAQmAAAggwwwA5T3PEQSIiOugIiIMwMwA0A79AzAI4Bc3hAKPO5LLeP0lnYDXiNScc3m83QDewEREmsuXLry7u7vn/78fc7AW4e+9fwAImbQAAAAABAD00QRwlAAqmgAgAgwABBDkGDFBYY0tPGPAGIgBgAEMMQQQpyXB+vwNFFPE5qIKM8W+edo6kPsP9lfesM+0V7mw56HgABjGMfwQWcPi5XQDZSSA=",
    ["u_DXT5A"] = "SHgAWrnxAAAA0Ie9ABoADgUBCQAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAWgAAHAAHAAB2AAAgAAcAIQAAlgAAALcAAADFAAAAyQAAAMwAAADOA5HxAMAAAET4mbMQJGGbIZ0DQDpF3TkBnIW3XgECZAAAACADADy9evWWWWJLdjb3u9JLQJJDnA/8Da2QAVppAAAAAAAILisEAB4gAIAAAAIG3AAPEAAAAABAhL0A9IkSJNtttqAAAVtttoCQBd3c//qAxVDFUA==",
    ["u_DXT5"] = "SHgAWiS6AAAB6pYxABoADgUBAgAAAAAAAAAAAAAAAAAAAABaAACGAB0AAOAAAEwAFgABLAAAIwAKAAFPAAAbAAUAQgABagAAAawAAAHPAAAB2QAAAeAAAAHlAIHgQQQIIITWxQ4HKm6n0aUBAmgAwAggAAA+LRUi0MsCJBcYzFguDjnnjLmh1AvjF4QOSHJleqejZGCeklv8W9adNdBUDo5QUM2DWAg7u+bBYIbZLPFWanyv5LJT0+Ld6LIdT2depN3e9Ytxi9HlCZ/xKbHH8oK0jZAEPhjRz/lrARm7yIAAQmAAwgwgAwA7kNydQSIiM3NiAtt70tttAMAN9ALQzdUI+C3vQiIh+000TjjhERNaAtssswZZZzrk5OTufHvd/c/9+Y9839nm8e49A8WtgMAAMG3K2y8AiOBSNGDgHAORfWjc6/JK8IQeNvndNcgA3iQAAAAAwg8uWWWXrwWS0Lf/uBZADZV2kUACJikAAAAAwwiaeCCOgkmAHZsAIAAIIQAQ6grCLZFPAFogMAAIIQISD6estpAAqYACAAABDADxI4AFiAAAAAAAQaCdNNRNNYmm5X4ApSlKVU0MxkAGwAwAOmpsO9cJy9u3z4nDuitAAA4Btcrlcrg79uW6+kyQ3sujbrT/41rWgA==",
    ["u_ETC1"] = "SHgAWjO+AAABwB2MABoADgUBCgAAAAAAAAAAAAAAAAAAAABaAAB8ADkAANYAAGIAJgAAAAAAAAAAAAAAAAAAAAAANwABOAAAAW8AAAGdAAABrgAAAbcAAAG8AIIwQNMMAMQTNfkLUchFSkCR64X5T2IsCzt3CPTpWbsUMNafdHoCI1xSyozKyJmMlIHl7PmTFoXG/2oyOVB3XJrwl6/NzrhUIkRKBzGdgsEtS3bye/8RoHIfWt62WIknYGrYKUV5Dv3wtrH88a66FH7Z8SgX3DNS6TPegABCbAEACDCDAE8oGC9Fp76DM3P8/ZSZMDjg3Q3QAN2QKfT8UwG7QDFQBYAMAygKbp3owTdqhAC2AGgNCWAgiIS0lhwFqWCwgH1sLvjaJO998WvSzs2TslktNmu/q2lczfnoAqYpAAAAAIMPIB4gmHQSDwTwwAOXsQMAIIMR6mNycWD5WQI42wxRGQoAEzwAgAEEGGwnBgMQwAag2BmDEG4NCB9rkc+yMDERR58yfhp8VJggolOnD/JLPrMN/Q0Pk9SllGFebgCaOVcNVRqqjeSUe87+zNMOwJ/a01uTbl6WAPZ87D5gqwsAAA==",
    ["u_ETC1S"] = "SHgAWlx9AAABbMG2ABoADgUBDQAAAAAAAAAAAAAAAAAAAABaAABJABwAAKMAAGYAKAAAAAAAAAAAAAAAAAAAAAAALQABCQAAATYAAAFUAAABXwAAAWUAAAFpAIHwAIMIQMOSxrsCGfORTq2wTzJraON7sTjWyCSyoqMhhqc8zE5J4VD8HGdqgyY9TBLj6AsuB/sP0g6s1m5v42Jx66UecnNXZABCYADaACEDAE6pfI6BkC5mBgLlBAZgEREB/t+Ie+oOigKPABQLAIgC4ARmBOgzugxoAZgaAC5BpVAYd0KBZUFVOge6D5VU/VUxUTKus1ms7tETWbbbfrycnJOSyyw1375Je/3PgAImaQAAAADCADJp4JkdBJAAcfBAgAAgg7RpKC4pGJ8AKHgJgAIIANjNgyDRxQmhFPE3/rIVscz6xYffIW+qrQk7eWlNlqmiTgFwgJg+euWs7P3Rm5MAlcPuo8uAxf0PAP0AAA==",
    ["u_ETC2A"] = "SHgAWr40AAACMYkNABoADgUBDAAAAAAAAAAAAAAAAAAAAABaAAB8ADkAANYAAGIAJgABOAAAIAAJAAFYAAAoAAYATQABgAAAAc0AAAIHAAACGwAAAiYAAAIsAIIwQNMMAMQTNfkLUchFSkCR64X5T2IsCzt3CPTpWbsUMNafdHoCI1xSyozKyJmMlIHl7PmTFoXG/2oyOVB3XJrwl6/NzrhUIkRKBzGdgsEtS3bye/8RoHIfWt62WIknYGrYKUV5Dv3wtrH88a66FH7Z8SgX3DNS6TPegABCbAEACDCDAE8oGC9Fp76DM3P8/ZSZMDjg3Q3QAN2QKfT8UwG7QDFQBYAMAygKbp3owTdqhAC2AGgNCWAgiIS0lhwFqWCwgH1sLvjaJO998WvSzs2TslktNmu/q2lczfnoA4XtAAAAAEPRFEEJePkHRFw5RBAEIf7E0S1lYeuHDyABAi4AgAAgwxOCghNaPgkcJjAcnW5iSSQSAAJXYe/zu70MYxlSpUqAAqYpAAAAAIMPIB4gmHQSDwTwwAOXsQMAIIMR6mNycWD5WQI42wxRGQoAEzwAgAEEGGwnBgMQwAPMABgAAAgBB+YAA0wAAAAEEEGGmrgHagNgGYDEBuA0EB21ZDndiGAYQhIuXjI7g0vhURgQJEUdHB+yRY+sYN73wZDvifdSS7JHYK95uHDgmmOKuDSqKpVFeJKn3unr+p40Ybuf7bmmq7Jt/M9FkPY+nYn0xKsFYhCA",
    ["u_ETC2AS"] = "SHgAWqNKAAAByAStABoADgUBDgAAAAAAAAAAAAAAAAAAAABaAABCABkAAJwAAGgAJwABBAAAHgAIAAEiAAAeAAYAQAABQAAAAYAAAAGqAAABtwAAAb8AAAHEAIHwAMIIMQO287LEYnsgTbrRjnBNHgNpSH2hVU9LSaglYfbdQgzLH4sfxF6vO2063rHgGxCVuoCY+rQu1k3OPvyAAEJgANMMAMMANwsvQLXHBu6FgLICjt3dHRERUR/80GQBYAoAYGmMWw7CQwo+lGCjjdOAYBwg42msA3sAnBu+/dmwwqvyqp+2WWfdRFAaG7ukBnRsH9m5PjviIjuvXrPJZZZ5757574AD2amAwAAAWSUbLOlcy49lXVqOCVSUvxk8e2guxAAA3mQAAAAxAgBOWWWXL67a2Q97YkO4CS0Nv/7trZACJmkAAAAAwww8xIDgqk4Ay8AAgABBh2ykTJ3bvwCd4CgACCDEY58bIwIGLACJgIAAAAIIAIuQAaIAAAAAABB6hLfp4qPX6VPq8V/u7IuOhzqHGw4WZmApuEE1NhbIxHc6qhGwoC/0E1NA2vILkNwELvtZG87yMNleZvd/ZPVi/Z7AL0LuAhCE",
    ["u_ETC2"] = "SHgAWhE+AAABwB2MABoADgUBCwAAAAAAAAAAAAAAAAAAAABaAAB8ADkAANYAAGIAJgAAAAAAAAAAAAAAAAAAAAAANwABOAAAAW8AAAGdAAABrgAAAbcAAAG8AIIwQNMMAMQTNfkLUchFSkCR64X5T2IsCzt3CPTpWbsUMNafdHoCI1xSyozKyJmMlIHl7PmTFoXG/2oyOVB3XJrwl6/NzrhUIkRKBzGdgsEtS3bye/8RoHIfWt62WIknYGrYKUV5Dv3wtrH88a66FH7Z8SgX3DNS6TPegABCbAEACDCDAE8oGC9Fp76DM3P8/ZSZMDjg3Q3QAN2QKfT8UwG7QDFQBYAMAygKbp3owTdqhAC2AGgNCWAgiIS0lhwFqWCwgH1sLvjaJO998WvSzs2TslktNmu/q2lczfnoAqYpAAAAAIMPIB4gmHQSDwTwwAOXsQMAIIMR6mNycWD5WQI42wxRGQoAEzwAgAEEGGwnBgMQwAag2BmDEG4NCB9rkc+yMDERR58yfhp8VJggolOnD/JLPrMN/Q0Pk9SllGFebgCaOVcNVRqqjeSUe87+zNMOwJ/a01uTbl6WAPZ87D5gqwsAAA==",
  };

  /// <summary>SHA-256 of every level's blocks as the tool's own decoder writes them to DDS, and of the top level as it writes it to PNG.</summary>
  private static readonly Dictionary<string, (string Blocks, string Pixels)> _Expected = new() {
    ["b_3DC"] = ("6006b8af51432783c68df000791bd6ff7a7b25700cc14865199d23f88b8dcd91", "334a3979ae9eb493f9ceae97d93a6cd7508c6f246afd975efe9f9532bac167e9"),
    ["b_DXN"] = ("3b4101460e30c12abe0ebff8b39e733bc28437bfd43f883192ac4265971ebf3f", "334a3979ae9eb493f9ceae97d93a6cd7508c6f246afd975efe9f9532bac167e9"),
    ["b_DXT1"] = ("0068792109cbaea1fa93323288baf4105fbde0761045de4fcd51b561d14cd6fd", "98faa30e0cae866af799b4ac615bf1001641185bd7a7e3ea34c4b1d1b635bb7c"),
    ["b_DXT5A"] = ("f78a553d93f38490c97a0953c1d14f2516c64d9fe5f99d490f9ddc266abb9915", "f7663f763be392aaeb3b5aad38e5b050c6a6f30ecc70df6c1936bcbcc846a611"),
    ["b_DXT5_AGBR"] = ("a33d8bc3e1500042c4526a127c6ddd443f2804417da597d22e85e77e1dd166f6", "8c53b0a9db6ffec08acc62b1077a184e6936c4f34257af45f5854478f932b38d"),
    ["b_DXT5_CCxY"] = ("764eb8ce03308c00648a34b5683fef35c0f0c8948faedb23c732218fa715fc94", "d7d7e855b5158320eb37510e27d9176c584f9da470e746178cee2285be849c4c"),
    ["b_DXT5"] = ("e99ff073034ef1cc7888fce32f6b59dd36ea017cba932fcd32194a4ce2ed95bc", "be30b3277032efbc63911172c72d9dfca0bb5518c777e25c83a97c72da985550"),
    ["b_DXT5_xGBR"] = ("fd03f35ddf4454a44a360448daaf3a36eb7de24dd4aac5f49a7cdd7a17b0795c", "d3cfd4b78e2a30a0644a6260d12098c2f37216ad8ac2a50079b0652f30181d2a"),
    ["b_DXT5_xGxR"] = ("e01c65e95e833fdb4764f8ab3405041061fce6e45253f91982eafbecbe465293", "974ec3952a61eeed4d8aecf886786db790739a76956bd26080e95eb120986ef0"),
    ["u_DXN"] = ("3b4101460e30c12abe0ebff8b39e733bc28437bfd43f883192ac4265971ebf3f", "334a3979ae9eb493f9ceae97d93a6cd7508c6f246afd975efe9f9532bac167e9"),
    ["u_DXT1"] = ("0068792109cbaea1fa93323288baf4105fbde0761045de4fcd51b561d14cd6fd", "98faa30e0cae866af799b4ac615bf1001641185bd7a7e3ea34c4b1d1b635bb7c"),
    ["u_DXT5A"] = ("f78a553d93f38490c97a0953c1d14f2516c64d9fe5f99d490f9ddc266abb9915", "f7663f763be392aaeb3b5aad38e5b050c6a6f30ecc70df6c1936bcbcc846a611"),
    ["u_DXT5"] = ("e99ff073034ef1cc7888fce32f6b59dd36ea017cba932fcd32194a4ce2ed95bc", "be30b3277032efbc63911172c72d9dfca0bb5518c777e25c83a97c72da985550"),
    ["u_ETC1"] = ("c216c600cb904b9e9eab097056c3a72498e228063a168682dd21dc82a8036cb1", "673c151b2ec6fd6108eeb9605eb36a1167a9a53dd9eaa79afd5e7ab7f1f4ba8a"),
    ["u_ETC1S"] = ("86842ffc6ab5d0617b9d9582be01e5a1c5ba4ae49f6b210d107b5eaecc424a9a", "d7121add9ce484bcc87bd8b4832705c1c2e9f746282f51177fc348833d327c7f"),
    ["u_ETC2A"] = ("20371b09b6ecb10e54d7df3949f50eb05af2c2e7b7c840027ccab120e6ac334a", "c6ad49b9b1d8781325693d62ca24d3473d585dfb26628a2f46e93055298d436c"),
    ["u_ETC2AS"] = ("21322d040efc51064e033474c8c86d9c94ca2146e7f53c85abab9d2efa47eb73", "1963a58e92fba9218f99ea0c71d44c425b8d7d0a3b780e3d14bbfc6e91885754"),
    ["u_ETC2"] = ("c216c600cb904b9e9eab097056c3a72498e228063a168682dd21dc82a8036cb1", "673c151b2ec6fd6108eeb9605eb36a1167a9a53dd9eaa79afd5e7ab7f1f4ba8a"),
  };

  private static byte[] _Sample(string name) => Convert.FromBase64String(_Samples[name]);

  private static string _Sha256(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));

  private static byte[] _AllBlocks(CrunchFile file)
    => Enumerable.Range(0, file.FaceCount).SelectMany(f => file.Levels.SelectMany(l => l.Faces[f])).ToArray();

  /// <summary>Recomputes both checksums after a test changed header fields.</summary>
  private static void _Reseal(byte[] data) {
    var headerSize = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(2));
    var dataSize = (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(6));
    BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(10), CrunchHeader.Crc16(data.AsSpan(headerSize, dataSize - headerSize)));
    BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(4), CrunchHeader.Crc16(data.AsSpan(6, headerSize - 6)));
  }

  [Test]
  public void Header_IsParsed() {
    var file = CrunchReader.FromBytes(_Sample("b_DXT5"));
    Assert.Multiple(() => {
      Assert.That(file.Width, Is.EqualTo(26));
      Assert.That(file.Height, Is.EqualTo(14));
      Assert.That(file.Format, Is.EqualTo(CrunchFormat.Dxt5));
      Assert.That(file.Variant, Is.EqualTo(CrunchVariant.Binomial));
      Assert.That(file.FaceCount, Is.EqualTo(1));
      Assert.That(file.Levels.Select(static l => (l.Width, l.Height)), Is.EqualTo(new[] { (26, 14), (13, 7), (6, 3), (3, 1), (1, 1) }));
      Assert.That(CrunchFile.ImageCount(file), Is.EqualTo(5));
    });
  }

  [Test]
  public void Crc16_MatchesTheFiles() {
    var data = _Sample("u_ETC1");
    var headerSize = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(2));
    Assert.That(CrunchHeader.Crc16(data.AsSpan(6, headerSize - 6)), Is.EqualTo(BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(4))));
  }

  [TestCaseSource(nameof(_SampleNames))]
  public void Sample_TranscodesLikeCrunch(string name) {
    var file = CrunchReader.FromBytes(_Sample(name));
    var raw = CrunchFile.ToRawImage(file);
    Assert.Multiple(() => {
      Assert.That(file.Variant, Is.EqualTo(name.StartsWith("u_") ? CrunchVariant.Unity : CrunchVariant.Binomial));
      Assert.That(_Sha256(_AllBlocks(file)), Is.EqualTo(_Expected[name].Blocks), "blocks");
      Assert.That(_Sha256(raw.PixelData), Is.EqualTo(_Expected[name].Pixels), "pixels");
    });
  }

  private static IEnumerable<string> _SampleNames() => _Samples.Keys;

  [TestCaseSource(nameof(_SampleNames))]
  public void ReadThenWrite_IsByteIdentical(string name) {
    var data = _Sample(name);
    Assert.That(CrunchWriter.ToBytes(CrunchReader.FromBytes(data)), Is.EqualTo(data));
  }

  /// <summary>Re-packing keeps every block: the packer only drops precision past 8192 palette entries.</summary>
  [TestCase("b_DXT1")]
  [TestCase("b_DXT5")]
  [TestCase("u_DXT5")]
  [TestCase("b_DXN")]
  [TestCase("u_DXT5A")]
  [TestCase("b_DXT5_CCxY")]
  public void Repack_KeepsTheBlocks(string name) {
    var file = CrunchReader.FromBytes(_Sample(name));
    var packed = CrunchWriter.ToBytes(file with { Stream = [] });
    var again = CrunchReader.FromBytes(packed);
    Assert.Multiple(() => {
      Assert.That(again.Variant, Is.EqualTo(CrunchVariant.Binomial));
      Assert.That(again.Format, Is.EqualTo(file.Format));
      Assert.That(_AllBlocks(again), Is.EqualTo(_AllBlocks(file)));
    });
  }

  [Test]
  public void Repack_Cubemap_KeepsEveryFace() {
    var source = CrunchReader.FromBytes(_Sample("b_DXT1"));
    var faces = Enumerable.Range(0, 6).Select(f => source.Levels[0].Faces[0].Select((b, i) => (byte)(i % 8 < 4 ? b : b ^ f)).ToArray()).ToArray();
    var cube = new CrunchFile {
      Width = 26, Height = 14, Format = CrunchFormat.Dxt1, FaceCount = 6,
      Levels = [new CrunchLevel { Width = 26, Height = 14, Faces = faces }],
    };
    var again = CrunchReader.FromBytes(CrunchWriter.ToBytes(cube));
    Assert.Multiple(() => {
      Assert.That(again.FaceCount, Is.EqualTo(6));
      Assert.That(CrunchFile.ImageCount(again), Is.EqualTo(6));
      for (var f = 0; f < 6; ++f)
        Assert.That(again.Levels[0].Faces[f], Is.EqualTo(faces[f]), $"face {f}");
    });
  }

  [Test]
  public void RawImage_RoundTrip_IsClose([Values] bool transparent) {
    const int width = 37, height = 21;
    var rgba = new byte[width * height * 4];
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x) {
        var i = (y * width + x) * 4;
        rgba[i] = (byte)(x * 7);
        rgba[i + 1] = (byte)(y * 12);
        rgba[i + 2] = (byte)(255 - x * 5);
        rgba[i + 3] = transparent ? (byte)(y * 12) : (byte)255;
      }

    var image = new RawImage { Width = width, Height = height, Format = PixelFormat.Rgba32, PixelData = rgba };
    var file = CrunchFile.FromRawImage(image);
    var back = CrunchFile.ToRawImage(CrunchReader.FromBytes(CrunchWriter.ToBytes(file)));
    var worst = rgba.Zip(back.PixelData, static (a, b) => Math.Abs(a - b)).Max();
    Assert.Multiple(() => {
      Assert.That(file.Format, Is.EqualTo(transparent ? CrunchFormat.Dxt5 : CrunchFormat.Dxt1));
      Assert.That((back.Width, back.Height), Is.EqualTo((width, height)));
      Assert.That(worst, Is.LessThanOrEqualTo(24));
    });
  }

  /// <summary>Noise has more distinct endpoints and selectors than a palette may hold; the packer must coarsen, not fail.</summary>
  [Test]
  public void Pack_Noise_StaysWithinThePaletteLimit() {
    const int side = 512;
    var rgba = new byte[side * side * 4];
    var state = 0x9E3779B9u;
    for (var i = 0; i < rgba.Length; ++i) {
      state ^= state << 13;
      state ^= state >> 17;
      state ^= state << 5;
      rgba[i] = (byte)state;
    }

    var image = new RawImage { Width = side, Height = side, Format = PixelFormat.Rgba32, PixelData = rgba };
    var file = CrunchReader.FromBytes(CrunchWriter.ToBytes(CrunchFile.FromRawImage(image)));
    Assert.That(CrunchFile.ToRawImage(file).PixelData, Has.Length.EqualTo(rgba.Length));
  }

  [Test]
  public void Truncated_IsRefused([Values(0, 3, 40, 100, 300)] int length) {
    var data = _Sample("b_DXT1")[..length];
    Assert.That(() => CrunchReader.FromBytes(data), Throws.InstanceOf<InvalidDataException>());
  }

  [Test]
  public void DamagedData_IsRefused([Values(0x80, 0x100, 0x1B0)] int offset) {
    var data = _Sample("b_DXT1");
    data[offset] ^= 0x10;
    Assert.That(() => CrunchReader.FromBytes(data), Throws.InstanceOf<InvalidDataException>());
  }

  [Test]
  public void Dxt3_IsRefusedByName() {
    var data = _Sample("b_DXT5");
    data[18] = (byte)CrunchFormat.Dxt3;
    _Reseal(data);
    Assert.That(() => CrunchReader.FromBytes(data), Throws.InstanceOf<NotSupportedException>().With.Message.Contains("DXT3"));
  }

  /// <summary>A header claiming 4096x4096 over a few hundred bytes is refused before any block buffer is made.</summary>
  [Test]
  public void AbsurdSize_IsRefusedBeforeAllocating() {
    var data = _Sample("b_DXT1");
    BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(12), 4096);
    BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(14), 4096);
    data[17] = 6;
    _Reseal(data);
    var before = GC.GetAllocatedBytesForCurrentThread();
    Assert.That(() => CrunchReader.FromBytes(data), Throws.InstanceOf<InvalidDataException>());
    Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.LessThan(16 << 20));
  }

  [Test]
  public void Foreign_IsRefused() {
    var data = new byte[200];
    data[0] = 0x48;
    data[1] = 0x79;
    Assert.That(() => CrunchReader.FromBytes(data), Throws.InstanceOf<InvalidDataException>());
  }

  [Test]
  public void Registry_DetectsCrunch() {
    var data = _Sample("u_ETC2A");
    Assert.Multiple(() => {
      Assert.That(FormatRegistry.DetectFromBytes(data), Is.EqualTo(ImageFormat.Crunch));
      Assert.That(FormatRegistry.DetectFromExtension(".crn"), Is.EqualTo(ImageFormat.Crunch));
      Assert.That(CrunchFile.ReadImageInfo(data), Is.EqualTo(new ImageInfo(26, 14, 32, "RGBA", "Etc2A", 5)));
    });
  }

  /// <summary>Compares every file of the corpus with the tool's own decodes lying beside it (name.dds, name.png).</summary>
  [Test]
  [Category("Regression")]
  public void Corpus_MatchesTheReferenceDecodes() {
    var folder = Environment.GetEnvironmentVariable(_CORPUS_VARIABLE);
    if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
      Assert.Ignore($"Set {_CORPUS_VARIABLE} to a folder of .crn files with their crunch .dds decodes.");
    var files = Directory.GetFiles(folder, "*.crn", SearchOption.AllDirectories);
    Assert.That(files, Is.Not.Empty);
    foreach (var path in files) {
      var file = CrunchReader.FromFile(new FileInfo(path));
      var dds = Path.ChangeExtension(path, ".dds");
      if (File.Exists(dds))
        Assert.That(_AllBlocks(file), Is.EqualTo(File.ReadAllBytes(dds)[128..]), path);
    }
  }

}
