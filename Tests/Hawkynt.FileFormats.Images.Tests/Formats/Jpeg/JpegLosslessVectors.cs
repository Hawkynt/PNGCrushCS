using System;

namespace FileFormat.Jpeg.Tests;

/// <summary>Lossless JPEG files (SOF3) other encoders wrote from synthetic pictures, with the SHA-256 of djpeg's decode of each.</summary>
/// <remarks>
/// cjpeg and djpeg are libjpeg-turbo 3.2.1; the fifth file is FFmpeg's ljpeg encoder's, whose three
/// components carry no colour marker, so libjpeg — and this reader — take them as RGB. The hash is
/// over the samples of djpeg's PNM: one byte each up to a maximum of 255, two big-endian above.
/// </remarks>
internal static class JpegLosslessVectors {

  public static readonly (string Name, byte[] Jpeg, string DjpegSha256)[] Files = [
    ("13x7 grey, 16 bits, predictor 7 (cjpeg)", Convert.FromBase64String(
      "/9j/4AAQSkZJRgABAQAAAQABAAD/wwALEAAHAA0BAREA/8QAGAABAQEBAQAAAAAAAAAAAAAADQwOCw//2gAIAQEABwAA8CJXEpnJ" +
      "UnFLiofYZ0yNthZlEFpWyYNGUFpdrmrr1ZIRYdCuNTyHYmGr/wCxyLJt6W0SKm6qO1suFVbesjOTlfk8KWjVpMrUX/7fqtV1sLu+" +
      "0L306tqk/N8qOW6qKuLqxe7tuaxSysXWi5VeTrol0G142z2hC0mF8esPXlbtgr7TX223qEjuUlooBlhE0esSC1QrypgyMizHWsTk" +
      "akrM/wCwQ//Z"),
      "e233552e7e50e7b441c71a14d34114a7b0e04e1bb50a2fc64692aa838064f5c3"),
    ("21x9 RGB, 12 bits, predictor 4, point transform 2, restart every row (cjpeg)", Convert.FromBase64String(
      "/9j/7gAOQWRvYmUAZAAAAAAA/8MAEQwACQAVA1IRAEcRAEIRAP/EAB0AAQEAAwADAQEAAAAAAAAAAAcGBQgKAwQJAQL/3QAEABX/" +
      "2gAMA1IARwBCAAQAAvh58Nvh3WZDP/0sbCXK4qKaZa5i1UErPtlwmJliqNtwxMVMlVtqhrVjmuHLKtWdSKvY+x4X7K6RHa5yqDnU" +
      "lAqkFb4O0Fh//9D4v/FX4v3qigJC0zU9M0UTGwoVEm1CHdJjK+ZHMKqOpo1kkKNNb8JVG3qyFVNSNwcpdylsloi2eeVXmyRLjguQ" +
      "EZQr3z//0flX8tPkTfJLl7t20IFPXKTG4VdkmZ9EW7pKRaBNSb62X1BQZrDO8L9eqqP5w0Ld/c1FXdPNlYqN+vNHC9QJuaRlyjS1" +
      "P//S+Znz7+e9TRqy6s572atqu71qqrqxbkNQ8DfsdZVtXdMOwNrf8EiWgpVVwerCavMXtIaRVZzY/haVkm7pLjMriLYoTsopzF//" +
      "09AdOND2GkfKpYqKpUWc3ZOaCn2FDV7AtLLV52t2Aq77hDr65sXOFCu8yrsHeo+YRr7ZLgOTM3dZtbrk1TRmJetlfYVARcz/AP/U" +
      "1+1O1NoVFLy1a72LOxLCIoZetVLdGS0myvfKu8Mt3ZriuhInucIiPcNzHXUSRwmsTjX1q1fpKDbMzwi5dTqVNCoarhf/AP/VJAI3" +
      "qHy+vso35RjTUyypLVq2PzVdY3yTw+LlhVeDhjbkzJ2Fal7CcKDEq/2m3ttVsKckXSamOH5n0CwXFZuWkfyo/Df/AP/Wi4bB3ysv" +
      "XNosViovUt5SWdy6sSor5Zs4OUb3kmu4Z3K+zrNwWsNznWJgprpQu7BfWURiuVRbyKigp1ok5eo4S7lbXP/Xos3WXiqx+7epLEiV" +
      "vktltRt32rdOCVMyOxlzw0rXBahZjzrLMiZVwRW5Uz1RaX90pZxV2NZl9HyPu3V0ncNtmiWSXfNH/9k="),
      "ae768d8472d3c1cfdf7e757781587822b513b3a054716a9479590acc0bb226a1"),
    ("19x11 RGB, 8 bits, predictor 1 (cjpeg)", Convert.FromBase64String(
      "/9j/7gAOQWRvYmUAZAAAAAAA/8MAEQgACwATA1IRAEcRAEIRAP/EABwAAQEAAwEBAQEAAAAAAAAAAAUEAwYIAgcAAf/aAAwDUgBH" +
      "AEIAAQAA+BfCPg9tzqqql1q2XYHFaU60mkmGr0kEGVM97DC/DlCCCXCbGZPYLK27nGErVOFWnb7kFrUa2W6lUFal/wAg8kq0i2wr" +
      "WnS4xfVwzcoxS2orwlsGRK5dB/OozwggympWlZktVdoqQrW2NdOylhhBViilxpV73aos9wdWlsF3B7q96Pu9StRXhZpahFxVFa32" +
      "vQvfW5sCVaKqq9bDd919q79NrKrCKNfDWRdVPg9RJTYM9qvCLjmepdZhWph/OtXaonUiixU5Q61ck0hYnWs+i2pbVw0hewrwipY8" +
      "jQgxwmuznsWVUfvuvtXcRQyVo7DTQgu4qik5ktdsQTQYcYb4T9ppo8IbCnQtcurnUS4TZ2Gq5BRJapZqlhjL7qTc2VC5C1lynKwl" +
      "sDKSKdCCrF3D394cURzN2pV8Mv7HQreonsea6qhHYr7lUlGq0lVKnUVL86z6iy6ViOZZNN7iPPntZ4U2NBqzgxVWm/YVL7rUW8zD" +
      "qSF9qWyK3cMWo57s6t7LDS7FKD1dq1azC6nDVHCKVqbVl7XBjjSqlyNK1TGwpsL1It0JcMq1XrZ1r0EblGfaCaymwXoM2K8IVcOp" +
      "NVOXLP8ABl1tDS6qew3LK21te2E1kE0VOIfaN+ZLPXckvZsKbF9trd2wKek+FmODNkvQT4GbQqS2Ba9mqxVZN2tJKvYGa0776OIL" +
      "2F//2Q=="),
      "e2c89a88534f0bd8d73feec9f3a5c66a7d252d73fc9eeaef25cb7cccaae2ff6b"),
    ("9x9 grey, 4 bits, predictor 5 (cjpeg)", Convert.FromBase64String(
      "/9j/4AAQSkZJRgABAQAAAQABAAD/wwALBAAJAAkBAREA/8QAGAABAQEBAQAAAAAAAAAAAAAAAQQCAwD/2gAIAQEABQAAnda1rWte" +
      "VVVVVYFVV4KqsFKqrwVVYKVVXgqqwUr/AP/Z"),
      "d062ad06e1acfb78238add520535053a90da216aa2640035e14af3488d6ab8a7"),
    ("24x16, 8 bits, 2x2 luma beside 1x1 chroma, predictor 3, no colour marker (FFmpeg ljpeg)", Convert.FromBase64String(
      "/9j//gAQTGF2YzYzLjI0LjEwMAD/xAGiAAABBQEBAQEBAQAAAAAAAAAAAQIDBAUGBwgJCgsBAAMBAQEBAQEBAQEAAAAAAAABAgME" +
      "BQYHCAkKCxAAAgEDAwIEAwUFBAQAAAF9AQIDAAQRBRIhMUEGE1FhByJxFDKBkaEII0KxwRVS0fAkM2JyggkKFhcYGRolJicoKSo0" +
      "NTY3ODk6Q0RFRkdISUpTVFVWV1hZWmNkZWZnaGlqc3R1dnd4eXqDhIWGh4iJipKTlJWWl5iZmqKjpKWmp6ipqrKztLW2t7i5usLD" +
      "xMXGx8jJytLT1NXW19jZ2uHi4+Tl5ufo6erx8vP09fb3+Pn6EQACAQIEBAMEBwUEBAABAncAAQIDEQQFITEGEkFRB2FxEyIygQgU" +
      "QpGhscEJIzNS8BVictEKFiQ04SXxFxgZGiYnKCkqNTY3ODk6Q0RFRkdISUpTVFVWV1hZWmNkZWZnaGlqc3R1dnd4eXqCg4SFhoeI" +
      "iYqSk5SVlpeYmZqio6Slpqeoqaqys7S1tre4ubrCw8TFxsfIycrS09TV1tfY2dri4+Tl5ufo6ery8/T19vf4+fr/wwARCAAQABgD" +
      "ASIAAhEAAxEA/9oADAMBAAIQAxADAADwXRk1NFoXNDQed65q6+mVzQ0dvaLt/Y1tee9c1NLWdeXco+MUNOHc/HuqfQ0PA/ovd+eb" +
      "vge5+gfpV3V2Nvfnn4fhuQ+k/G7+s/VitXc29+sdjZ1drXPQ3NHa2jV1NHX1x2Nnc1t1t19Vn53ts7ev8/8A5p9F8/fP/wA+6369" +
      "+06urt7n6D+mXuI2eP8Ad/N+N0de/wDYfz1b3bmoTsa+lpbY62vpaOi1d7S1NMdzf0dPbm1tLSh8RV2VNj8G7dX588A8C7/1vZ19" +
      "PR/R/wBX2dzW4Xt+d4fjeG1frv531dTT1fY/PJ9WbYFtbupra5a+zf2dc9zZ3tjbHf19O50Z6jNmH886drc0fnn84+k8B0/A7/6v" +
      "+2X+g1+R+k8zX4niOF+o/EdXV29v6f8AFtjW2dvfO5t3NANTZ0tLoz1tjR2NY2NTV1NcdbY1dVYlWHV/BezW8G8A8B7/ANa2NS/p" +
      "/ov6nx3EcVufX/zxf1NrV+m/Hd3T09Xv+d09PX2acmlPrwbe3qaNzu7t++8dba29vTHar6kXxbpbG54F+OfUfP2n8+6n61+67Gxu" +
      "8b9L53G6fF6f2X876+ts6GuW1vbO5rGvDfr/ABnRb07OpotXa19naNvc0tfbDc0NTS6o2Io6P5B1aPz58+eBz+va2xq8V+q/V8Pw" +
      "/H6/13853NfV3fpfx7av7Gtee/pdDU8OtB0Nb8i75NWbaK1tnQ3LjT29TR3y2tTVreLozVh+fvxL67wXZ+fL36D+48VxvHaP6D+K" +
      "aurqbn0X5Bta2xsXjs62vpVGxW1qnwXRq6mzr/kHZ//Z"),
      "db91c9ecd3a3cea7a762e41af0119faceb8824af19537404f8b4b02b132c3ed8"),
  ];

  /// <summary>A cjpeg file whose Adobe segment was swapped for a JFIF one: lossless YCbCr, which libjpeg-turbo refuses to convert.</summary>
  public static readonly byte[] YCbCr = Convert.FromBase64String(
      "/9j/4AAQSkZJRgABAQAAAQABAAD/wwARCAALABMDUhEARxEAQhEA/8QAHQAAAgIDAQEBAAAAAAAAAAAAAwQCBQABCAcJBv/aAAwD" +
      "UgBHAEIABgAA8C8I8HdevbW1tHnbYv6C8tWbNuyurK4un7KwsLm0O/cXFvw4xYWFlwncGs/0Djd29eXFk7acK3V6+9YWJhybZnY5" +
      "arRXZbaYMVojm2JMNO74J1voQrrbB7EhhWDjBNn4FYb6E2tZOEx56QoEJbGc29YbO5LQTsu2GAM1aQIw218/bBroAbGmhkhwixro" +
      "E02Juuzt5Eie1tXdiOw+0dxjJPWTIZztbKRwWEmNNlFNp9ozHBz7/vYnLFounbE9s2yw0XQHJtjcZLIxZtymy3Yk0Pg+R+iLT5/s" +
      "k6RNE2cH2THv0Msn2yZtom7GwIctgeLBrSVhh97Zkdhk5XjcC4/78bgxsnQTJ8cKchTvsMFMXW3nsbKWbTbrLzp8O9AZ37Urzp5k" +
      "w4ni8FtG98njYuDnn/CWy9FFYMxsZ7A+iu6absrU60zmNvGX7M7KuoFm9Y8Irz95uI2LdsHgt9z3uJX8LLcDOWlgZdlqwdlwO7Yn" +
      "2YcnGbZuGyMYwyww41HGeDWh9DRiOxxl9xoE5NycdsGCSZs9s8BTL79bHtnHTtzaT0V0zLR22S8BD4O99tOgnHGXODDj6HLjRbQ9" +
      "m03qYTTeLCxOyF0prI+jlaxy2cIXe2LXWmz2QrbGSfP1sPv7to9jo441p4h5OuORbLuBnmnv/9k=");
}
