namespace FileFormat.Bclim.Tests;

/// <summary>BCLIM files dnasdw's bclimtool 1.1.1 created, and the hash of what it decodes each to.</summary>
/// <remarks>
/// Made with <c>bclimtool -cfp FORMAT x.bclim src.png -t FORMAT</c> from a synthetic 12x10 RGBA
/// gradient (red = 21x, green = 25y, blue = 7xy + 40, alpha = 255 - 9(x + y), all mod 256), so the
/// texels were encoded by PVRTexTool, not by this package. Each hash is the SHA-256 of the RGBA
/// bytes of the 12x10 PNG that <c>bclimtool -dfp</c> wrote back from the same file.
/// </remarks>
internal static class BclimToolFixtures {

  internal static readonly (string Format, string Base64, string DecodedSha256)[] Files = [
    ("L8",
      "AwcVGgwQHyQnLDk/MjdEShUZKS4eIjM4PUJQVkhNXGJKUVxjV15qcW52gIh9hZCYZGt4f3F4hnuMlKCWiZCepicrPUEwNEZLUlho" +
      "bl1jdGg0NEtLNDRLS2NjaGhjY2hobHKCiXl/kJeYn662p66rs39/l5d/f5eXrq6zs66us7OSmqSto6u2v6StpK22v7a/oaq1vrK7" +
      "x9C1vrW+x9DH0KStpK22v7a/pK2krba/tr+1vrW+x9DH0LW+tb7H0MfQxLrH0MLL2eLH0MfQ2eLZ4svL4uLLy+Li4uLi4uLi4uLH" +
      "0MfQ2eLZ4sfQx9DZ4tni4uLi4uLi4uLi4uLi4uLi4kNMSU3//hQAAAACAigBAAABAAAAaW1hZxAAAAAMAAoAAAAAAAABAAA=",
      "b0c20b810a3de14685ea95bc087b677b70e91e238f4fd0298d92115bd38d08f8"),
    ("A8",
      "//b27e3k5Nvt5OTb29LSydvS0snJwMC3ycDAt7eurqXb0tLJycDAt8nAwLe3rq6lt66upaWcnJOlnJyTk4qKgbeurqWlnJyTpZyc" +
      "k5OKioGcnJOTnJyTk4qKgYGKioGBk4qKgYF4eG+BeHhvb2ZmXXh4b294eG9vZmZdXWZmXV23rq6lpZyck66lrqWck5yTk4qKgYF4" +
      "eG+KgYqBeG94b66lrqWck5yTrqWupZyTnJOKgYqBeG94b4qBioF4b3hvb2ZmXV1UVEtmXWZdVEtUS1RUS0tUVEtLS0tLS0tLS0tm" +
      "XWZdVEtUS2ZdZl1US1RLS0tLS0tLS0tLS0tLS0tLS0NMSU3//hQAAAACAigBAAABAAAAaW1hZxAAAAAMAAoAAQAAAAABAAA=",
      "fc1f082c9d3917837dd2ea808c38d4a417b08e0d532f0947c3afd5779483d914"),
    ("La4",
      "Dw4eLh4dLS0uPT1NPTxMTB0cLDwsKzs7TEtbW0taWmpNXFxsXGtre2x7i4t7ioqaa2p6enp5iXmKmZmZiYiYqCs6Sko6OUlJWllp" +
      "aVloeGg5OUlJOTlJSWhoaGhoaGhoaXiIiHh3h5eYl6e3p6amtXd3l5d3d5eXpqa1taamtbWbmqqqqqm5uaqqqqq5ubm5mai4uKi3" +
      "x8e4uLi4x8fHx6qqqqq5ubm5qqqqqrm5ubm4uLi4x8fHx7i4uLjHx8fHx7bGxbXF1dTGxcbF1dTV1MXF1NTFxdTU1NTU1NTU1NTG" +
      "xcbF1dTV1MbFxsXV1NXU1NTU1NTU1NTU1NTU1NTU1ENMSU3//hQAAAACAigBAAABAAAAaW1hZxAAAAAMAAoAAgAAAAABAAA=",
      "2626abe2da3c924134f66dfa3cde8bf5b28427f471b4fb2006fd28fb63b74eb6"),
    ("La8",
      "/wP2B/YV7RrtDOQQ5B/bJO0n5CzkOds/2zLSN9JEyUrbFdIZ0inJLskewCLAM7c4yT3AQsBQt1a3SK5NrlylYttK0lHSXMljyVfA" +
      "XsBqt3HJbsB2wIC3iLd9roWukKWYt2Sua654pX+lcZx4nIaTe6WMnJScoJOWk4mKkIqegaa3J64rrj2lQaUwnDScRpNLpVKcWJxo" +
      "k26TXYpjinSBaJw0nDSTS5NLnDScNJNLk0uKY4pjgWiBaIpjimOBaIFok2yKcoqCgYmBeXh/eJBvl4GYeJ94rm+2b6dmrmarXbN4" +
      "f3h/b5dvl3h/eH9vl2+XZq5mrl2zXbNmrmauXbNds7eSrpqupKWtpaOcq5y2k7+upKWtrqSlrZy2k7+ctpO/k6GKqoq1gb6Bsni7" +
      "eMdv0Iq1gb6KtYG+eMdv0HjHb9CupKWtrqSlrZy2k7+ctpO/rqSlra6kpa2ctpO/nLaTv4q1gb6KtYG+eMdv0HjHb9CKtYG+irWB" +
      "vnjHb9B4x2/Qb8RmumbHXdBdwlTLVNlL4mbHXdBmx13QVNlL4lTZS+JUy1TLS+JL4lTLVMtL4kviS+JL4kviS+JL4kviS+JL4mbH" +
      "XdBmx13QVNlL4lTZS+Jmx13QZsdd0FTZS+JU2UviS+JL4kviS+JL4kviS+JL4kviS+JL4kviS+JL4kviS+JDTElN//4UAAAAAgIo" +
      "AgAAAQAAAGltYWcQAAAADAAKAAMAAAAAAgAA",
      "6f232b14575a40c279894ef324cd2ea01f1024c10bba66ceeb68c3f1c4150c79"),
    ("HiLo8",
      "AAAAFRkAGRUAKgA/GSoZPzIAMhVLAEsVMioyP0sqSz8AVABpGVQZaQB+AJMZfhmTMlQyaUtUS2kyfjKTS35Lk2QAZBV9AH0VZCpk" +
      "P30qfT+WAJYVrwCvFZYqlj+vKq8/ZFRkaX1UfWlkfmSTfX59k5ZUlmmvVK9pln6Wk69+r5MAqAC9GagZvQDSAOcZ0hnnMqgyvUuo" +
      "S70y0jLnS9JL5wDnAOcZ5xnnAOcA5xnnGecy5zLnS+dL5zLnMudL50vnZKhkvX2ofb1k0mTnfdJ955aolr2vqK+9ltKW56/Sr+dk" +
      "52Tnfed952TnZOd9533nlueW56/nr+eW55bnr+ev58gAyBXhAOEVyCrIP+Eq4T/hAOEV4QDhFeEq4T/hKuE/yFTIaeFU4WnIfsiT" +
      "4X7hk+FU4WnhVOFp4X7hk+F+4ZPhAOEV4QDhFeEq4T/hKuE/4QDhFeEA4RXhKuE/4SrhP+FU4WnhVOFp4X7hk+F+4ZPhVOFp4VTh" +
      "aeF+4ZPhfuGTyKjIveGo4b3I0sjn4dLh5+Go4b3hqOG94dLh5+HS4efI58jn4efh58jnyOfh5+Hn4efh5+Hn4efh5+Hn4efh5+Go" +
      "4b3hqOG94dLh5+HS4efhqOG94ajhveHS4efh0uHn4efh5+Hn4efh5+Hn4efh5+Hn4efh5+Hn4efh5+Hn4edDTElN//4UAAAAAgIo" +
      "AgAAAQAAAGltYWcQAAAADAAKAAQAAAAAAgAA",
      "1616d913ee1f4fc68296b7fa49d3cee51a2aeb04b01b8ef187189712df5d960a"),
    ("Rgb565",
      "BQAFGMUAxhgFKAVAxyjHQIUBhxllAmcaiCmKQWoqbUIFUAVoyFDJaAV4BZDKeMuQjFGNaW9ScmqPeZGRdHp3kiUDKBvlA+kbLCsv" +
      "Q+0r8kOlBKocZQVrHa8stERxLXdFMlM2a/ZT+ms5ez2T/nvkk7lUvmx9VWRtpHyplGl9b5UFoAW4zKDNuAXQBeDN0M7gkqGUuXmi" +
      "fLqW0ZjhftJi4gXgBeDO4M7gBeAF4M7gzuCY4ZjhYuJi4pjhmOFi4mLiIaMku+ij7Lso0yvj8NP146+ktLx1pXu9udS+5GLVaOUr" +
      "4yvj9eP14yvjK+P14/XjvuS+5GjlaOW+5L7kaOVo5SUGLB4FBw0fMi45RhQvHEcFBw0fBQcNHxQvHEcULxxHIVYobgRXDG8vfjWW" +
      "FH8blwRXDG8EVwxvFH8blxR/G5cFBw0fBQcNHxQvHEcULxxHBQcNHwUHDR8ULxxHFC8cRwRXDG8EVwxvFH8blxR/G5cEVwxvBFcM" +
      "bxR/G5cUfxuXPKYkvgSnDL8r1jLmE9cb5wSnDL8Epwy/E9cb5xPXG+cy5jLmG+cb5zLmMuYb5xvnG+cb5xvnG+cb5xvnG+cb5wSn" +
      "DL8Epwy/E9cb5xPXG+cEpwy/BKcMvxPXG+cT1xvnG+cb5xvnG+cb5xvnG+cb5xvnG+cb5xvnG+cb5xvnG+dDTElN//4UAAAAAgIo" +
      "AgAAAQAAAGltYWcQAAAADAAKAAUAAAAAAgAA",
      "afd6fa940d4e2cbd49ff16f52a9b4687e19d45b815d1376497134e1b165b7b05"),
    ("Rgb8",
      "KAAAKAAVKBkALxkVKAAqKAA/NhkqPRk/KDIANjIVKEsAPUsVRDIqUjI/UksqZ0s/KABUKABpRBlUSxlpKAB+KACTUhl+WRmTYDJU" +
      "bjJpfEtUkUtpfDJ+ijKTpkt+u0uTKGQARGQVKH0AS30VYGQqfGQ/bn0qkX0/KJYAUpYVKK8AWa8VfJYqppY/iq8qu68/mGRUtGRp" +
      "tH1U131p0GR+7GST+n1+HX2T0JZU+pZp7K9UHa9pJJZ+TpaTTq9+f6+TKACoKAC9YBmoZxm9KADSKADnbhnSdRnnmDKopjK90Euo" +
      "5Uu9tDLSwjLn+kvSD0vnKADnKADndRnndRnnKADnKADndRnndRnnwjLnwjLnD0vnD0vnwjLnwjLnD0vnD0vnCGSoJGS9QH2oY329" +
      "QGTSXGTnhn3SqX3neJaoopa9sK+o4a+9zJbS9pbnEq/SQ6/nXGTnXGTnqX3nqX3nXGTnXGTnqX3nqX3n9pbn9pbnQ6/nQ6/n9pbn" +
      "9pbnQ6/nQ6/nKMgAYMgVKOEAZ+EVmMgq0Mg/puEq5eE/KOEAZ+EVKOEAZ+EVpuEq5eE/puEq5eE/CMhUQMhpJOFUY+FpeMh+sMiT" +
      "ouF+4eGTJOFUY+FpJOFUY+FpouF+4eGTouF+4eGTKOEAZ+EVKOEAZ+EVpuEq5eE/puEq5eE/KOEAZ+EVKOEAZ+EVpuEq5eE/puEq" +
      "5eE/JOFUY+FpJOFUY+FpouF+4eGTouF+4eGTJOFUY+FpJOFUY+FpouF+4eGTouF+4eGT6MioIMi9IOGoX+G9WMjSkMjnnuHS3eHn" +
      "IOGoX+G9IOGoX+G9nuHS3eHnnuHS3eHnkMjnkMjn3eHn3eHnkMjnkMjn3eHn3eHn3eHn3eHn3eHn3eHn3eHn3eHn3eHn3eHnIOGo" +
      "X+G9IOGoX+G9nuHS3eHnnuHS3eHnIOGoX+G9IOGoX+G9nuHS3eHnnuHS3eHn3eHn3eHn3eHn3eHn3eHn3eHn3eHn3eHn3eHn3eHn" +
      "3eHn3eHn3eHn3eHn3eHn3eHnQ0xJTf/+FAAAAAICKAMAAAEAAABpbWFnEAAAAAwACgAGAAAAAAMAAA==",
      "e5de994569cb9fbb9b20706147d6ddf987975bf03f13e7e1b4d4b5c62731fa39"),
    ("Rgba5551",
      "CwALGMsAzRgLKAtAzyjPQIsBjxlLAk8akSmVQVUqW0ILUAto0VDTaAt4C5DVeNeQmVGbaV9SZWqfeaORaXpvkgsDERvLA9MbGSsf" +
      "Q9sr5UOLBJUcSwVXHZ8sqURjLW9FJVMta+1T9WszezuT/XvJk7NUvWx7VUltiXyTlFN9X5ULoAu42aDbuAvQC+Db0N3gpaGpuXOi" +
      "ebqt0bHhfdJF4gvgC+Dd4N3gC+AL4N3g3eCx4bHhReJF4rHhseFF4kXiA6MJu9Gj2bsR0xbj4NPq45+kqLxqpXa9stS85ETVUOUW" +
      "4xbj6uPq4xbjFuPq4+rjvOS85FDlUOW85LzkUOVQ5QsGGR7LBtseJS4zRuku+UbLBtseywbbHuku+UbpLvlGA1YRbslW2W4ffiqW" +
      "6H72lslW2W7JVtlu6H72luh+9pbLBtseywbbHuku+UbpLvlGywbbHssG2x7pLvlG6S75RslW2W7JVtlu6H72luh+9pbJVtluyVbZ" +
      "buh+9pbofvaWOKYIvsim2L4W1iTm5tb25sim2L7Ipti+5tb25ubW9uYk5iTm9ub25iTmJOb25vbm9ub25vbm9ub25vbm9ub25sim" +
      "2L7Ipti+5tb25ubW9ubIpti+yKbYvubW9ubm1vbm9ub25vbm9ub25vbm9ub25vbm9ub25vbm9ub25vbm9uZDTElN//4UAAAAAgIo" +
      "AgAAAQAAAGltYWcQAAAADAAKAAcAAAAAAgAA",
      "945676482dbf719994f6e6754ebea290d95642e8d4caec86f3db41b3d04db6cb"),
    ("Rgba4",
      "LwAuEC4BPhEuIC1APSFNQS4DPRMtBE0UTSNcQ1wkbEQtUCxgTFFMYSxwK5BbcVuRbFNrY3tUm2R7c4qTqnS6lC0GTBYsB0wXbCZ7" +
      "Rmsnm0csCVsZKwpbGnspqkmKKrpKm1a6ZrpX2mfKdumW+Xcpl8pZ+WnpWilqKXlYmVh6eJoroCqwaqFqsSrAKeBpwXnhmqOps8mk" +
      "2bS5w7jj+MQY5CngKeB54XnhKeAp4HnheeG447jjGOQY5LjjuOMY5BjkCaYotkinaLdIxlfmh8en53ipp7mnqte6x8nm6RbKRepX" +
      "5lfmp+en51fmV+an56fn5unm6UXqRerm6ebpRepF6isMahwqDWodmizJTKkt2U0qDWodKg1qHakt2U2pLdlNCVxIbChdaG14fKec" +
      "p33XnShdaG0oXWhtp33Xnad9150qDWodKg1qHakt2U2pLdlNKg1qHSoNah2pLdlNqS3ZTShdaG0oXWhtp33Xnad9150oXWhtKF1o" +
      "bad9152nfded56wmvCatZb1VzIXslc3U7SatZb0mrWW9lc3U7ZXN1O2F7IXs1O3U7YXshezU7dTt1O3U7dTt1O3U7dTt1O3U7Sat" +
      "Zb0mrWW9lc3U7ZXN1O0mrWW9Jq1lvZXN1O2VzdTt1O3U7dTt1O3U7dTt1O3U7dTt1O3U7dTt1O3U7dTt1O1DTElN//4UAAAAAgIo" +
      "AgAAAQAAAGltYWcQAAAADAAKAAgAAAAAAgAA",
      "36b3a114e1c943507b356e91fd6c2f366dc7abe3c62c0f0185026a3052a40c06"),
    ("Rgba8",
      "/ygAAPYoABX2KBkA7S8ZFe0oACrkKAA/5DYZKts9GT/tKDIA5DYyFeQoSwDbPUsV20QyKtJSMj/SUksqyWdLP9soAFTSKABp0kQZ" +
      "VMlLGWnJKAB+wCgAk8BSGX63WRmTyWAyVMBuMmnAfEtUt5FLabd8Mn6uijKTrqZLfqW7S5PbKGQA0kRkFdIofQDJS30VyWBkKsB8" +
      "ZD/Abn0qt5F9P8kolgDAUpYVwCivALdZrxW3fJYqrqaWP66Kryqlu68/t5hkVK60ZGmutH1Updd9aaXQZH6c7GSTnPp9fpMdfZOl" +
      "0JZUnPqWaZzsr1STHa9pkySWfopOlpOKTq9+gX+vk7coAKiuKAC9rmAZqKVnGb2lKADSnCgA55xuGdKTdRnnpZgyqJymMr2c0Euo" +
      "k+VLvZO0MtKKwjLnivpL0oEPS+ecKADnnCgA55N1GeeTdRnnnCgA55woAOeTdRnnk3UZ54rCMueKwjLngQ9L54EPS+eKwjLnisIy" +
      "54EPS+eBD0vnkwhkqIokZL2KQH2ogWN9vYFAZNJ4XGTneIZ90m+pfeeBeJaoeKKWvXiwr6hv4a+9b8yW0mb2ludmEq/SXUOv53hc" +
      "ZOd4XGTnb6l952+pfed4XGTneFxk52+pfedvqX3nZvaW52b2luddQ6/nXUOv52b2ludm9pbnXUOv511Dr+e3KMgArmDIFa4o4QCl" +
      "Z+EVpZjIKpzQyD+cpuEqk+XhP64o4QClZ+EVrijhAKVn4RWcpuEqk+XhP5ym4SqT5eE/kwjIVIpAyGmKJOFUgWPhaYF4yH54sMiT" +
      "eKLhfm/h4ZOKJOFUgWPhaYok4VSBY+FpeKLhfm/h4ZN4ouF+b+Hhk64o4QClZ+EVrijhAKVn4RWcpuEqk+XhP5ym4SqT5eE/rijh" +
      "AKVn4RWuKOEApWfhFZym4SqT5eE/nKbhKpPl4T+KJOFUgWPhaYok4VSBY+FpeKLhfm/h4ZN4ouF+b+Hhk4ok4VSBY+FpiiThVIFj" +
      "4Wl4ouF+b+Hhk3ii4X5v4eGTb+jIqGYgyL1mIOGoXV/hvV1YyNJUkMjnVJ7h0kvd4edmIOGoXV/hvWYg4ahdX+G9VJ7h0kvd4edU" +
      "nuHSS93h51SQyOdUkMjnS93h50vd4edUkMjnVJDI50vd4edL3eHnS93h50vd4edL3eHnS93h50vd4edL3eHnS93h50vd4edmIOGo" +
      "XV/hvWYg4ahdX+G9VJ7h0kvd4edUnuHSS93h52Yg4ahdX+G9ZiDhqF1f4b1UnuHSS93h51Se4dJL3eHnS93h50vd4edL3eHnS93h" +
      "50vd4edL3eHnS93h50vd4edL3eHnS93h50vd4edL3eHnS93h50vd4edL3eHnS93h50NMSU3//hQAAAACAigEAAABAAAAaW1hZxAA" +
      "AAAMAAoACQAAAAAEAAA=",
      "b7ab76ba01d7f26a141854ad6b5d32295284c2e0e15c4273ce177fb277ab837a"),
    ("Etc1",
      "VaDfVSU0FCJVoV9VJUgUd5mJMzNIOIgDlQbXbSW4endlKl2ERUoEvLu73d1BVgT+VSBfHUVZeszd3RERMYZ26gEBHx8kTN0TAeAf" +
      "AUhK3GcP8P8PIFvtEw/w/w8gW+1oEOAfAShZ3LwAABERc7PX5g/w/w8gS+29//8AAP8oKDBDTElN//4UAAAAAgKoAAAAAQAAAGlt" +
      "YWcQAAAADAAKAAoAAACAAAAA",
      "0edd6151179f88036011423a5cf2245e00bbadcd1f79c857c1135e8058b437ab"),
    ("Etc1A4",
      "793ezd3MzbxVoN9VJTQUIsy7vKu7qquaVaFfVSVIFHfMu7yru6qrmpmJMzNIOIgDqpmaiZmIiXiVBtdtJbh6d6qZmomZiIl4ZSpd" +
      "hEVKBLyJeIl4iXiJeLu73d1BVgT+iHd4Z3dmZ1ZVIF8dRVl6zGdWZ1ZnVmdW3d0RETGGduqqqpqZmZmJiAEBHx8kTN0TiIh4d3d3" +
      "Z2YB4B8BSErcZ6qqmZmZmYiID/D/DyBb7ROIiHd3d3dmZg/w/w8gW+1oZmZWVUVEREQQ4B8BKFncvEREREREREREAAAREXOz1+Zm" +
      "ZlVVRERERA/w/w8gS+29RERERERERET//wAA/ygoMENMSU3//hQAAAACAigBAAABAAAAaW1hZxAAAAAMAAoACwAAAAABAAA=",
      "c173cf480a23bf94498130aab93027e4a0d0c4acc8af0e240254b5c5fb95de57"),
    ("L4",
      "ABEAISIzMkQRIiEzM1REVURVVWZmh3eIZXd2d4iJiJkiMzJEVGZVZjNEM0RVZlVmZod3iJiqqap3iHeIqqqqqpipqbqpqbq6qbq6" +
      "y7q6y8upqbq6qam6urq6y8u6usvLq8u73MvL3Ny73bvd3d3d3cvL3NzLy9zc3d3d3d3d3d1DTElN//4UAAAAAgKoAAAAAQAAAGlt" +
      "YWcQAAAADAAKAAwAAACAAAAA",
      "c2eaf97cb71139cba24fdc46d3eba868aea99effc9e48a4e9734b25d0cfb48cb"),
    ("A4",
      "797dzd3NzLzMvLuru6uqmsy8u6u7q6qaqpqZiZmJiHiqmpmJmYmIeJmImYiId4h3iHh3Z3dnZlZ3ZndmZlVmVaqamYmamomJiHh3" +
      "Z3h4Z2eamomJmpqJiXh4Z2d4eGdnZlZFRFZWRERERERERERERFZWRERWVkRERERERERERERDTElN//4UAAAAAgKoAAAAAQAAAGlt" +
      "YWcQAAAADAAKAA0AAACAAAAA",
      "4066d7de22772af256cb4bbed8c0de909b6a481654c32d0129012f578e2883b6"),
  ];
}
