using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.PvrLegacy.Tests;

/// <summary>Real legacy PVR textures from cocos2d-x's test resources (MIT licence).</summary>
/// <remarks>
/// The two PVRTC files are kept here; their expected hashes are of the RGBA that Imagination's
/// reference decompressor (<c>PVRTDecompress.cpp</c>, PowerVR Native SDK, MIT) produced from them,
/// built and run locally. The other files are compared when <c>PVR_LEGACY_SAMPLES</c> names a
/// folder holding cocos2d-x's <c>tests/cpp-tests/Resources/Images</c>; their hashes are of an
/// independent decode written from the SDK's format table, which agrees exactly with the v3 twin
/// of each 8-bit-channel file and within the quantisation of the 16-bit ones.
/// </remarks>
[TestFixture]
public sealed class PvrLegacySampleTests {

  /// <summary>cocos2d-x <c>test_image_pvrtc4bpp.pvr</c>: version 2, 128x128, OpenGL PVRTC 4bpp, twiddle and alpha flags.</summary>
  private const string _PVRTC4 = """
    NAAAAIAAAACAAAAAAAAAABmCAAAAIAAABAAAAAAAAAAAAAAAAAAAAAEAAABQVlIhAQAAAP//+qlEvQn/AKlVVQLiafqvr4uZSOrK/vTy8eGq0fL6//+vr076
    S//vr+/vxtks/5v/yv/O9s/2C///7+S4bfJRpvpbQuWN9guvr6+iuKn5rq6vmSjNVP5Qq6qqTq0W//6vSF8o8mr2/f//74K8rvb/8/PyhM1r+qP7+/uIvdDu
    AKuvm8jR8uYGq6//Tsp61wVfr68GpZb7rvoHWxLXle9VAP/6QIQwvvpa/1qEnAe1WfT09Mic9tqgEPX0xJSQzgSZ/qpEobHa+utGRpDS/Pug8vPywJju2uPn
    wcGO0lDjBk9PT7TS//uegOv76L1uzpXy8fLosZTjogavrsKgU/fi4pLiGK/fs/Hy8uJoiTq7/69arpLr/euv//+vBoX+1wuvr69ovZb/Hq9vb0ixk/4Abm6+
    ppyd9/hWlpaC0Azqv34qLgzj+P8uPz++LtJY+8LBwYHsnL/egdHBgQqpWPfwoeLiAISN3afml0ZCyGTgD76vqmzOj94ObWy8ptkQ8x5vb28IrdP+v++PTuzd
    su7g4eLiQKQnyff34+JCpOfYDm9vb+zJNfteSF5aZsFO4lHi95JCrCbJAq6pqSbBUeILb2tvpMDM+b+/bx/G1CjxUFW+aYbAStEvfn08SslS6gVH/+qixAjd
    kQZ/fwCQac04uL6u6Mwv7q5A/54AjMWkqv5AUMbRc/+Qpb+/YqCl2KELnl6CnFDqrv2goELJrP5rur9qZsDI2ACV+qWI7RD38KDw8AChJOrwEVuuwrQz4rYA
    9rFikAzSof9KT4TmrP+q8OOSxKTw4kP/nZ1O5/X/D24bb0jmh/K/UOHiRL1N2pjaQJYK98v/lkFbr6TNKvKlVer6jOIr//6pELmC1Wnqrkn//4zdSfaf7vTy
    xs3u+lVV//8k9ur+r19LS+z+zf/x4Vv/LObS+quuBa4I3u7+kkGSpgrmMP/7Ww+v4sCq6ZpFrq7o4ZP+r5lQqyrBt/5fDphKCPoL/kpKqP8I5q3+pqr74qy9
    Ef/i4qP7ZMmu+goPX15qzXP6bS9/fwCIk+5Rpb6+xqjOzb4A5fYAiEqtfy8uLga1Gv9u/ZGSFJ5/6+FAkFAAiCnFUf+urhDC//cqvl0uzsla8z7w05vmmPDB
    AAr+qkitE8pVD18KUsp0zpuVolEiiC3KAf9qKq7e/P+G9tLCKqUZ54G39ekrrZoZoqL2+nKZXMP29uHyDoq/s66uj0/W6/vbj5+f/1Tb/Nvi4g//SJX02r+v
    Hm8otfP+//8Eb4SMO9dvbpABzOn+/x8/P7+3S3P7n58Pr7kNuP/q6tLQZwZ7CKCg8PBmBokIr+/w4WOEiCuxkYPAhbwiOdJa39+JCIcK2woKroUKtw3v74+a
    WMo/vsrPz8twsTrK/74pOjjn//8rOjp62OZ9+8nb29qmkBffAN3d3SmtlNqqb6+v8qF/20DPz99ssbfev38lINLe/P9kZGC5Eu/a/5+eTUhmxe3hjk5OH2a9
    btr/6uqudL5f0wGvr0tWsl7ff28fG4buevOAr2q6uNqc90mZ2tlotUnaAGr+qaKgy8XKysvLhIzYzkVK389kjO7FFT6+fhDO9+4pJbt6BKlW944J/9/kqIq5
    2dCamkCMDs6fr5+vWPe/8wBBn6/olBnf+q//r6rRkPYVKr+/6MUy61oF75/ElC3GSy8WFhDSef9lAPu6SK3z3vXVhUWEpNPm///7q8jN6/4Pr19Z4uGM9v//
    r5Uq1gn/QGppKYLJrvrw9fTwps0L+//u/f1I5qzyv/8///DyDve/////oqSs9gZavb6C9Wryf69fX2r10fr+//+lpqxP/gC1pPRE0VDmmq+v/4j+jfLV///+
    gKyN9v45NSmE2Wv+P39/vka1z+4P////BLkt5qDw+fpmwbTSUPr69kzeVPPRq3+/rsJ452QA/lqEkC/OXw8KCki9mv+lQF9eIITuwR0EWESEmKu5QJTqpYit
    FOeqvxARNOP39wApPyqAmK/SP35kaAzCmPNB/9/v9tre99UAf38lpdHWaH0+Poil0s4+efrqZL3x5mQAfzpIsXDWuuVBQciY3P+JwMGBQJDKuUf/VYV5R7/3
    QR+jqnkXHOeqqr+/fxeeCIgCAADPDP2AAIKqqL0L3x1V249KxqiT4gXfqKqZeu1vSu9LSmrFFvcFr6qqDdq6D6qooKCpC5ocmGpVX7sN3g6qqvuqZRmGCip3
    fXWVCpcLL19fX40HrwprWluregevC1Bp1dXPC+0Nnq6qWroO3gxnZab3ZgeqCfcAUPl3B4kJSkpLX7wK3wtfAVVriQe8Cq+ur16qCtwOSVmqlbgO2wx6erq2
    dAmGCmGmp1Z0CYYLVFXl1csN7wvqVaqqmge9ClZvb2+ECrgNH0Var6gNzAta7w8PyM2v8g+qqqrnuA3WGX/l6SS90fb90qqCQwhI1aqqqws1CnQcAenV1ZUM
    pw2CipZAMwZTCAFvr/9kCocMagBpFUKMDd4X/1Kqk21s/6oAPzqClG7WOv/k6Iba0P+qqoqlhQyyHgQBqv9SCGUJ0iqqgrcNJOcAKp+fcwyWG5WZqeqWDbUO
    7m+rqnILlg2qqqq/hAy2D7+l6tpyC5UMaaX5+XILpQ70+br/kg22DpWqr++UDbcO72taqpYNxg+/qqqqog52C6tvb29iDKcPJZVV/YUMqA/6VeXpYgmHC29r
    a2+ED5cNb1Gl+oQMpw/p+amZcgyXDllaqv9yCqcOn68Bm8bRDverWgWrDM563+7vBQ8GsZHybw8NqlDj1ff//1UAg4j2zv/6+0VklIu1S0sF8JDKWOvw8KAQ
    xpyS0v//BJnkqE3erkTQ1/Deeev7+6Dy4qgS5/Ly8+vAmOzWRkYFn3DK//efn56ATMaa7+bRQPHO1tbv8vKiBiSlEuNFAUX/qsUQ+5WgoGACyczV9PThC0CM
    bs5eT179aM2P+ma6f7VkvIXUqmVUpYTUzunw8PCgAKEl7vDw8BLgoEnmq/v7AKKcycGxYaH/Aq1O+6+uquCinJP/klJC/8jB1fufnw+uZOZJ/2uvvwCE0Unq
    7p6I7o7z8P+WmppAJt4J+29vHi8osZP+Ly+vn07m0vZBVuDhQLiJ1eHR8/NCpAfRT04Ob+zR0/a/bx4Iys3z7vPikeJCpMXM44ICvuTAqtGBAgsvgtBUfCsL
    Cxtq7az9/vr4rENnVAmwgAQca9WIbBsfFluEyAjt//ulAyCY5sg5ODi5Ksly9r+/r0BCmGrRDgoKH4jN7emuXl0fxqyW+v24AKVKve/Vv76+ACCMrMEvf38v
    xqS28i4ubv2MuV7/oOHRQAKIjL1QUFX/AIw59y8rFb4GwdTuri4uoKy5OeeZmYRfQIwoqf+pAArwwbragpvvQWKIaq1RQQH/SLE181oGRuXOvVrrwcGB6wql
    mfP/pVRUKN7R/+Tk9GDk4ev6W66uSSrN7+3//4vZKubJ9gCkZFDC2Yn6//+v/+j+Lfvw8vHhytHy+pv////s/s/2keLioobFkOb7+/pbJM2L9kbf34rI0enx
    /6+vWSbht/4Lr6+vorjK+f6vXm8G7mr2UKvqqtCpkvr/4/KihtHN/v////9kxcr2Bq+vr8jRseoL///vxLSN8gVfr59Grbf3W7///6ahF9tmAf+lJIQuzq77
    C1sS17brWfT08Oak9d79///voryO8gSp/qoCnbHWU/f398vF8O6g8vPywJju2vrrRkaQztz/Bk9PT9LW//fj18HBrtJx45Hx8fHqtXPvoePzopSZ/L739vLy
    9p6cu/6vTk663//fDw5er9Tn++vx8/PiSIk6swuvr6+IwZb/r///r+aE/9sAbm6+xqCd978rGhru6vr/ej0+Pk7nlPvWwcHB6py82sHRwcHKnBrOPj8/vgzO
    ePvw4eLiAIRM2cHVwYEKqTfzD76fmmzKsOYer29vSLGT/h5vb28IsdP++FaWlmLQLOrg4eLiQKQnxb/vn07M1ZLuDi9vHw7WFfP39+OSQqjn3EFRUQBCtHTf
    5+aXRkLIY9wLb2tvpMDM+Q5tbHym2RDzEFW9aabEStG/v28aptAI8QUFVQCEzK72Lz59PErNUu44eH0UStEP5v9bW6plB5gK+qrqrGVmUgdXpqFidwesGmNS
    CqpVBIgGsAAAPe3Jtea+biklar15+6qqh30jI6Sc/56Z0GKUUNZJCQlfzQvvDv9FAKqJCLwL7u6ZWqgOuw2rVhludAq4DaqqqqhjNIZWn0oKL8q1FfN/ngqq
    dRi4CqlV0MDtwTXn/r+6FWCUTtJ/OrXlSq0U59vf38BAjAWlgUFG78Sg//+BQULv6pwc68fHx8/LmHzOmloF/3jKP+O/fz+/+s5f6ysWRsvO0dfqRUVF/+eo
    VvNFRUrvhqT17ppKSq+IxTb/mppFD8zJ2OJuaRBqlOZc/5+fTgmoyWziTp5NHobFDNb/b2u6dAuWDbpUVPl0CagM/1VpuoQKlw11UAGfuQzbDP3aAKplFogI
    qgUPD0mx1Oq/vwCqdxapCQ8OHQRkkGux/1BQkWUIlguRgdSKyQvaDP+VVZVjB4YKFa+fqoUHqBqKACjWywz/////1QDrvVnnanp0fQ2289I+Pj55qK3z3g8O
    Su+ozdLuDw8PD2bFr/JEAAV/Jq3x7uXl5MBo1W/qDw8PCqjYsPJPTw9Z6Ngr8gAJCQmAoGTYCQUFGqKwL+a/v74AQIzrwSUUGv8kua3+/v//AIKUK846Jir/
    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
    /bRQJmKwR83WwYCVxsyM7f//+QAAkOfImkYL/0zi8vbZxMT/DNIV/+XlIGHmuKzN/vr6AQCMrsnq1cHVUPP7/8DAwMDM7hj/E3d3EwCICr0DAhb/yKQd8/um
    QNWszfX21trqAMaktNqmp1K/AIzOxfunA//uvZbWKb6+FACIi7UUFBX/hKA38/itvaQooe+9FSUQ/0qxN+vr60GBis1t3pXVQZPmvMvJ/v1kqcSQ1eK+vmSl
    QogKzpdDQ9eMxTj369aFQEq91Pr69eGnBqnvxb+7pwOEmJLSuKio/BTGn/P8/FRUZIzbzpVAAata45z/q69BlHDOd//8/KgApJgu0qWUlPyovfXu6fqVAOaU
    Ntu5uWRnRqVOypSUQAAGpdTivqZAERDGUs5/u6sBQIwLyhcXa/5ikLn7FhUp/+qgnfd9vLz+qJjZ3qikVP6QqR/n/Pz8/WqM3tqoqKi85qTuzVRUVP8nrZnz
    a2eq/ois+PKopKT+CLV4/6mVAe+W1j7n24tHm9ja3f/5+PSkhr1Q3vv75+vszVPiFD4+PU6ZT94/Pz8qcraV4urp6uX+ov/X5eXg5f6729MqPz8vKomV3r/q
    6uoI2pP//v7+6VCG/8cA6urqYqT////qxsa63/r/18fH67Tn1P9/Ozc3SK2P2isrJydIqVXz6v///gahnOcAJjs7AIQxzidnFxtqqfX+/+npmAjRL+aB29vr
    jvb0/tbv7+oErlP/kap7uoSw7eECJzs7QqSLzerp2Nju1jL71f/b7xDjdPt/PzopZKzv4RUmJhZisDfrfyYqFULM6/1p6enoBr2K6dTEwMTE2GzuQKrrp0C4
    SuH9/aiU6NjF7AAUVQBCxFPz69aBgCjZU/6AgOmUhMir6f38/PzSnL/S/Pz8uNCcHcrqqkVFXMa/0opGRYXc1v/zvLy8eG6x+uJg//+/iK2PzpioqKiUtT/z
    qPz8/C6dXN/vm4eHfO///4OTk0NU59v//6tHV3DWWfenp+eXSL306kOHQ5f27rr//6a66rayXs+nq5erLM6Y+//++uqQ1n/fAevX68jFsOKGxtvWCM2KxQD9
    /f3qoLfapKq+vuKUj9YCp6dDCK0u3kPXhoEO5tjqVLr/+iKIib2lV6tWpKBb7wT8/P3wvfre/Pz8/CaAXt8A/vrqNrJd3////+8Oyjj7VBT8/AihU9JUAKVQ
    5Kjy4oCAgIAV29stgIC9dDNyb8b7+/qlKP608rr+AVckwerh+v5AqmTFi+6qWgWrDM577///mwWEnIzSm0fa/G7Wmfv//2oAgoyUxv709EBklGu57+8GDwax
    svJfDwiqUOf27///BJnkqCzerkTQ1/Deee8HSwXgkMq69+DwoBDmnJPSRkYFn3DKv/Ofn56ATMaa76TkpP4EsfTu9OTg+kzi8/pAAEX+qskR+6SkoGCCsAze
    5eXkkGjZUvfk9PSgJMUq4mS0tKBkwIbQZVVVmoTEMvr09OALYoxuzl5PXv1o0Y/6q/v7AKKcycGxYaH/Aq1O+/Dw8LAAoQXq8PDwEeCkSeKfnw+uROZJ/2uv
    vwCk0Unq+/ug8uKkEufy8vPrwJjt1m9vHi8osZL+Ly+fj27q0/rm0UDyzta17/LyogYkpTLjT04Ob+zR1PK/bx4Iys3z7kFW4OFAtGnV4dHz80Kk59BWVgtv
    QsRo6SsbGxsI7e358+KR4kKkxNDjkgK+xLyKzRsPBUfm1Erh//uVB0Cc5tCvrqrgopyT/5JCQv/qxdX/TgoKH4jN7emuXV0f5qy2+u6eiN6O8/D/RUVVAIfu
    6vYvf38vxqS28i4ubv2KuX7//b1QpQi18NW/vr4AIIyswS8rKr5iqNPuri4u4M65Geeg4eFAIohKtVBQVf8AjDn3gtvbgGKMzrlRQQH/SrEY8+qpYGBG1szu
    tLT09CbNLer/mgEGzu6v/+vv/2sG1gv7+PT0pCS5jepbq1YGpM2kfwG/f6qC1SXun6cJCrcP9P9brq1FKs0P7v//i8Rq7qj64eLi4mbFcOL7+/9vQkhr8gDA
    pLux7pccqqpYWrkNlQ8DCgqqdQwR7qqqqlpzDJYevY+nq7kdNf+pqppqdQyXHaqq+lCDC6YOQFraWYcLqAya+v+qUwaGCQoKCqp3CAzu1f//qmUFugoAAACq
    ZwYo/5r1/wV1C6cOAluvr4YIuAz+//9VYgmXDRBlqqp0B7gL/99XirkK2gyAgACqiQmVf///qqqZGssMrv76qnP/uwpG7+/vSLHp7f//X6h3C3T+oePz8/aZ
    vLr//4qouxfdVaqqqvp3Cpgd2ujUQYUMpg+o6NACmQXMBwebr1qWDLoN/q9PBdrb/98Av/qu9/f8DL8vGgXQ5vb/AKqqqtP//A7///8AqAbuCgEfv71nB5kK
    r6+/qnVbug2ggICAVQjr/lbV1UCXC7gOkOTl5WIHtwtbr69bdAiYDV9vb69kCJgN1dlRgqcKyAsKCgqqyQzr9V9fVwp3CqgOAgAAqqkM2qa9tbWQMwlUC5CQ
    kLUzB1QJgICAgEMKaeqCoqCAZw3I1bW1EAAjCUQKAAAAqkMH9duAgICAVQwxvoCAgKpDCa/a
    """;

  /// <summary>cocos2d-x <c>test_image_pvrtc2bpp.pvr</c>: version 2, 128x128, OpenGL PVRTC 2bpp, twiddle and alpha flags.</summary>
  private const string _PVRTC2 = """
    NAAAAIAAAACAAAAAAAAAABiCAAAAEAAAAgAAAAAAAAAAAAAAAAAAAAEAAABQVlIhAQAAAP7/v+rJwab+wMrVxeXprP6qur6mCd1P/kKmpqbDtLb+vv+//9H9
    6/o+////A8Wr9vrGksYp6or+vO//6yWt0Pb6+Ob4v5P71/j8+vivhf/LLosvi+ucdf8u2y+bg4wW/wJ7+7thkJv7xlcfR0nZUe58+Pb4A5gM3qa00bBB0Ivy
    EHu/u2m1VO/m+7+/T8J424DK6sqBmLXvvt9n2m/Cc+uU0N/eAYTV0ppJ2toBjO29ltuby8ut//9qGbu6h7EQ5wqHb4tDmA3qfo8rS0W8T+6CV55nKckG6a52
    1THn2PD1GksvC8W0ruYqduqmB8Xu2cCg5rin0KzpUAAbUkGQL+rq+ur5P6F/5+L647n3xf3mbmsfFo3FdP8uKy4vab2V/+K+s75vnXzXAP86/wed19q+P3sr
    a9pf10D766aftn7v/v7+6mXJ6f4CZlZR4+Hx9qrr/pvj4Ev+Dpubm8XIkP7o+Oj4Rf5P9/r7+voD2qr+6i+fHyf2Sv70v/+/haiu7iTqOu4jgNPWEBYqpaWQ
    sd6qa29vB/K/9xAk97vPrfTiGBdva+esGOMcwi5axZwU65BA5arDnHTrltcuVuesdOJC6unppbyX/5To/f6jxTffAC3+PuGYr9L+f45WsdK261RAOiZFiJPW
    FgMDAwmxVu9Kb58vL77d76hw//tnoW3Smh9lecGoE/+o+crKo7CF7erAuYhDjPDmaP/n+0fi7//Kit/KYZQE4cQKPnopya/21vuXpgfy6/+qVHi8Q8Er4gZD
    a2dLuXH2WgNbhwGImO4KK76nKbWW0q589annmDHGHgMPQ4OYN/Je/+r4E6H/56bkZdQBcdXeZL8/S0UFNvMYBa7qcfbE+mjlwMWl2Qz/eKj+/knJTvr+pkPr
    o7zx8cDBe/9r/u3+/v9//8fkyvaiovSGyeWv/qaHfe/FzW3+5vTm9H+fmePm+Pn832Lcyx5HD0NnB7P/CgMHg4cJ/H/6+AN7xYS95+p3gQet1bv/Hpt8/BMh
    mA30/PL4I8B0CxiBH0ZBjNHiLv1iJEdkv/so/nKl6bD17mIbAQDJDZr3Uv/zvUcEzxzi6cLRjwjvDQATL2t1CboNGidva6ULzg4Wf+fnRbFt7uqQAAEzCa7p
    qAD5ISGMb9r6//n0owtJ9xAWKhshBGUPFir9/iMGtw6AgAEBtw/zXwYAUWJjCYwLgJHApZ8I/w/UpOGpXQX/Dx4bLidlCNsOHhYuK2UI2Q/iqeK+ZwfOC/b/
    Ev8TAcsJLi+/f3MJ3Qx+P0b/iQi+CqgZ7f2pDbQP/NYDZnMKtg1kEXlrUw+nDfhbD58xCZcPRBHo6IMN2A/o+Pfnsw+2Do6LxhuFDnYPmhvkv1MItw/69eXx
    l9Lft+Ty6uJLif/Pvi+/L6WctP++b39vgZx58w7u7u7lqJj/Gl9vH6vN0vbg4ZuiI4xS9p7RRNFD2Aj27P/s+pOlf8rI64ymcbEf776ff1ptvfn/uq67/m/B
    mPuE+sr6a6l54wb+6/5BjNPe/v7u/tHOP8tE/+3vMZU/3xofvy9DmNHyvj+tL8m0r+4Irrmug7gI5fjqlNlD2BH+bi//b4Ok8eqq2Jqa5bQT91Tq/voBnObc
    lAZ/TiGcVXmaruu+IYBO1pqu/34RMIm9/P98G5kanu8AkNzuVQXKDD4PH0+ZC7XmGAS0aDNDyg5EANSpMwPJC5hfuFkTA6oM+Pn4qGN76/oMrGiU482M8qqv
    +28D5Wj+PG1ubaPg0v7y9fL1peUs//7///+jpK32qm9vb+X9rvbW//+/gayt9ur21uVnf12f1M6+jq+F1tr+v/9/dUrX9/5//7vDnP/jPrz6uIfJMv9Wfr9+
    y73S+oBHb0sBhDjzPEUVBUXUa/Zu/5AAhQ5O6gAQt7qFCMsMAqe/v2NlEt/09NDQ/Q4U2xIB/5sRAYcJXg8MCUUHyw5A/Lz8ZxbdDPTQ/OwzE5cJqHz+vEGY
    Eu/6/ru+JZnx6iR49niDsCjltmhSJEXcru26vf68R6F075YQAxct2rhdUFi3lIO4CN0CC706pbSs2VoPrl7HtLL2ag8vHwGIefskXVBMM9L36iRQRFEpqb73
    bg89DTNl9/509NDgiQl/00RQlBAliPDyRL+/H4fFmvdgBGUZEUL8D7Tw0fHPuZsJpPqIlSME3Q+I/9/qUwbMDcj/zffpnM9szPut72+M39aKT19GqQzNDAIL
    f/+rC333wMAAwM0I/9cA0JHyqwf/Fb4fvy9ldZP3vh9/X3VnuP/q4g/vQxH9Df7//z+R9ocLfm/w4QGE1e6aoU3QZcSP8qz//P/RnH/G/PrY+8+cn9q+r7+f
    Tb24/35bu69vubf/3OqF+k2tG+Pe+0b+Q4zz2nqq7/4v+5/j7v8E/zW2/8ZY/02OcwioDkxPHg4jCJYOpALnhxEChwua/mjkYwnlHxwIWAgjB7cfAACQ/4UN
    jd6U0ND0dQpi7viZq9shVS3uKjy7eOWo0fKqP79/I2V1+6C01nZLxbXe6NBk6CGIFML+P/8/M3Yw++r15ubh5ZrGYIBQQIWIldkQ//8/z+H87/75+Pknycry
    +KgcqMXJzvqqRhsPa+6M9qYfPG3j5K76WFTy9GXRLP+goJ2fx/ZR/ywdW18H/rHyLi+C/+flq/rQ4NDgc/67ksDQgMXxwf+fvj/rO0vX+vvqO+t/a87975iK
    PriLrVX/uLgCfS3iFP/+v4CHAYRa425LPFUDqNL2/v8me6Ooz/K6tpH6b9K47/7rgMrDpBLn6sq/70WZUue+v6rQQ4xX087JRQTnoHXOZoYCyxPb/f+ay2oZ
    RZ36/xoHCkfluJh/Hkt/j0OwLurw8NHhp9RSCcCC77ZnfSnpKkcWR6W08PouSyp25cQu1tSxwOQjejLy5rlQAEOgrPHE1ZovQYzP5nh5pPQnzS3uqrrqwKWc
    zuJoiGn/o5zR/8bKy4qDoCLpysrFCqOwy/Hm+8P3yfLs/5ammkAn3kr76qcHk2vBzOWqZ1oDQZD7/hpTCm+DnFLW/rddfI+5M8YKhx8DQ5BY6g5DXv9jmB33
    8Kmi5Cmhcc5UxBXvpZx483r/JusTAbsMOu8gZhEAhwj6u6trpw/fDG5vVSVDB/8PHp8+f0UFq72+qx7CxaD35vq/4UBDBJcJ+v/q6yFTbs7m+kLlYwmoD9TV
    QKiHC9wN/r9AKSEDpwyqFZUTuQv6DPy6VQBDA8sbKiYXAxNzF+8A0OC/7Q3zzq4vqWQlkdv7PqstgSGMLM4eRi79g5CZ8y5WKv7prNjyImUiv2nBd/eiuKP/
    y5T/4vL98/6PkD/jZqYSF8vZV+cuax4r683W8gYDFn+JwfDqktOTkwfBcP7u+/4AQYzqwfgh5v+joC3zFhcXFmOgp/0mFxYpg7Qu9u7unu6Fzan/6v//UGO5
    Reo+allakdEr//7///9BR2fyZLy5rAXBDO7+vr9mqdSQ/tbu9Orh/Gvu/v///wEP7PZCpqam47jX/vrL28sr4kj+6Pjm9F+e/Nvm9Oa0/5v4526LL4cJoXf7
    Losvi+ucVfuk/Pq40YX/0wJ7/7shjJr3Ltcfm8WYWP94+Pb4A5wM4r7///8RRIvyKn//v0NY8ea+7//rJbHQ8oDK6sqBmNXv+v+/v2VHVtum0MrJh5Cz2q7f
    Z9pvxpXrVsuby22+2/fGVx9HSdVR8gqHb4tDmO3pprTRsEHQi+6CV55nKckG6X6PK0tlvE7uGksvB4O48uauetUhx9Dw/cBQgVDn3PT25ubW5p+pX+Pq+ub5
    n7Ff524bDxeP1rz/HhcfFo3Fk//i+uO5t7n95uK+s75vnXzXLisuL2m9lf++P3sra9pf1/zplGhJ6hHz+P3+6oXVyfbQ8ZShbckp/v77/pvl3Gz+AmqWUePd
    0Pro+Oj4Rf5P9w6bm5ujzJD+6h+fH0f2Sv4A/zr/B53X2iTqOu4jgNPWQPvrp5+2Xeuub29v5fGf9xAWKqWlkLHeFBMdFom9POtUJPe7r60U45BA5aWjmJfz
    +vv6+gPaqv5C6unppbyW//S//7+FpK7uAC3/PuGYr9KU6P3+o8U421RAOiZHhG/a/n+OVtPStutKb58vDbrc834vPw8HragNbi/9PyFTsO5E0QhdY8yo7WiZ
    +eqn4Gvxri9vLyN18fK+L6rY5bgT66TJAJWlzGv1qPWUAmOkx9Tq/kZpB6mS3uq5RlljmC3O7O/s/4+pf+v8/6SlI4A566qVV17FqBnvvq55CMeg1Ors/pgA
    x5SQ0tipWF9HrdPeWooPD6vRj+6unmoPAZA4/25OKK3HqFLe+J118G21ltIuH38PI4wW9z4Pf/6FqPbuxLbdoKWQi7WUEVW/hZh4+7httAUhjG7Wfhq69YOQ
    GOe4WaT6p6DX7oiViP8nsdr/ipJK/w2hf+/M98z765wf35qaik8Nyvzerq5rn2/aO/Oq7w+qx9GO/qqqUqVFwTT3/r8Cp6Ok0Oaqp+rvbca35/r7ZwFjlPPS
    qppeD0WYNu96qmW8T76c77i8pIBJpXrrvn6ofAeZ0vb+fPv+w5jP5iZZNHhDwGbhYBRSVKXgFP66fWW9q7F09/68qmEDqVTrUiRRVEPIi922lBILY7RJ2QxN
    WP+JxdLuTE1MTkfJsf687PkCQYwryqaHmv6DoE7/DE0MSKfQzPZYWViog7Rw/rj8vPiBoKX2/Pz8QOGwJuqqa348acFu5rZ4Zj+DnHb/viqgtQm9MeLqdtXA
    paT62r5//z8FlHP7/jvq9aPJE/dk6HWAY4hPuVBEVf8DjFz3+Pbp8Ue9P7/69eXxd8rdw74fbx+pwfn7vi+/Lwmhkvvk8uria4n/yw7u7u7lqJj/vm9/b4Gc
    efPg4ZuiI4xS8qzvrO/VnJ/K/P/8+s+cf8q+bz9fdda9/35ff1uvvdb/2OuMpnGxH++E+sr6SaV657quu/5NuZr//r7ubpHKX8saX28frc3S+hofvy9BmNHy
    ntFE0UPUCPYIrrmuhbwp5f4/rS+FsLDqbi+/H8WoEu/86pTFx9hL9QBBVFBDzBX7Bv7r/kGQ1N6aruq6IYRO2gT/7O+Ndh7b/P/8v2U4fetGWauVY5iz3lZN
    dlmLxRrvlJHc7guZuWtEAJSUBaHbXPSloKRF3lP39Pj46EXV6/aWx5aGjcFK/v7//78xLGryDPz8ACfahHxC0NDwifbYDz4LAwCFD5ddAl8/f6UPlg7m5dHh
    5fl+mv5vGwDNB5L+/n+/f6VZ++//AAAA/A+T4wCJqYpFA+4MPrj6uEMIyQ8AK/97uQbuDIBHb0cBAdwu9EMDQLcOyE8CQEBQlw3JP9L//r8xB5YOAKarqyED
    +w4AoPf6cwi7C1IBq1oTAbgd6u83VrkK2wwkfHg4dwbtHmZ9vz53B7kPaHz+fBEDuA0oAQEAMwy2bwAAAQBlC1Rq+r12KHUIyA0AAAAA2QzY9gAAAQAzDNPN
    AAAAACII1tc=
    """;

  private static string _Sha256(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));

  [Test]
  [Category("Unit")]
  public void Pvrtc4_HeaderIsParsed() {
    var file = PvrLegacyReader.FromBytes(Convert.FromBase64String(_PVRTC4));
    Assert.Multiple(() => {
      Assert.That(file.Version, Is.EqualTo(2));
      Assert.That(file.Width, Is.EqualTo(128));
      Assert.That(file.Height, Is.EqualTo(128));
      Assert.That(file.MipMapCount, Is.EqualTo(0));
      Assert.That(file.PixelType, Is.EqualTo(PvrLegacyPixelType.GlPvrtc4));
      Assert.That(file.Flags, Is.EqualTo(PvrLegacyFile.FlagTwiddle | PvrLegacyFile.FlagAlpha));
      Assert.That(file.BitCount, Is.EqualTo(4));
      Assert.That(file.NumSurfaces, Is.EqualTo(1));
      Assert.That(file.Data, Has.Length.EqualTo(8192));
    });
  }

  [TestCase(4, "2e33a2c08cb4961c9eec4f4f99e1c5d9ed3096230e74a1cd84dd2f77df39380b")]
  [TestCase(2, "cdf04ee48bda239f3d63ecdd7c443ada06feba1f35e5c92fd46bdfca2f736d75")]
  [Category("Unit")]
  public void Pvrtc_MatchesTheReferenceDecompressor(int bits, string sha256) {
    var bytes = Convert.FromBase64String(bits == 4 ? _PVRTC4 : _PVRTC2);
    var image = PvrLegacyFile.ToRawImage(PvrLegacyReader.FromBytes(bytes));
    Assert.That(_Sha256(image.PixelData), Is.EqualTo(sha256));
  }

  [Test]
  [Category("Unit")]
  public void Pvrtc_IsDetectedAndWrittenBackUnchanged() {
    var bytes = Convert.FromBase64String(_PVRTC2);
    Assert.Multiple(() => {
      Assert.That(FormatRegistry.DetectFromBytes(bytes), Is.EqualTo(ImageFormat.PvrLegacy));
      Assert.That(PvrLegacyWriter.ToBytes(PvrLegacyReader.FromBytes(bytes)), Is.EqualTo(bytes));
      Assert.That(PvrLegacyFile.ReadImageInfo(bytes.AsSpan(0, 52)), Is.EqualTo(new ImageInfo(128, 128, 2, "GlPvrtc2", "PVRTC 2bpp")));
    });
  }

  /// <summary>Hashes of the top level's RGBA; see the class remarks for what produced them.</summary>
  private static readonly Dictionary<string, (int Width, int Height, string Sha256)> _Expected = new() {
    ["test_image_rgba4444.pvr"] = (128, 128, "04448aa4191a53f558f792c5408b80075a68ced971838d5f183aa5412b5c6ef4"),
    ["test_image_rgba5551.pvr"] = (128, 128, "487d94bd8431ed70aba00e0c6348a50f1b4c83a0e6fba797c4a063cd76b4cae6"),
    ["test_image_rgba8888.pvr"] = (128, 128, "370fb4e86d48f4b28c08e8ed6f13fae56388a4871c1691a93e2d036032e52d47"),
    ["test_image_bgra8888.pvr"] = (128, 128, "370fb4e86d48f4b28c08e8ed6f13fae56388a4871c1691a93e2d036032e52d47"),
    ["test_image_rgb565.pvr"] = (128, 128, "4e2aaa87dc041a7ad90a711eb175fd65ce946643ca6be5c169d2a13d1f8ab359"),
    ["test_image_rgb888.pvr"] = (128, 128, "4e63969f8ef60ea817dcf0030cb0b916e39e9efabf01033641359470a639d18f"),
    ["test_image_a8.pvr"] = (128, 128, "73a5fd9e0affdfe3293b6b425744dad7b4ac73be194cc3a378dd59c025021b40"),
    ["test_image_i8.pvr"] = (128, 128, "5096c1b80d9d03ecd4ec2e6d9bbb618ee140e5afeba6d04f9133861529e51459"),
    ["test_image_ai88.pvr"] = (128, 128, "165ed213ad383792a846ad275a2e9af0c6c9e3bc858d2e6b68eb3ee1aa29b991"),
    ["test_image_rgba4444_mipmap.pvr"] = (128, 128, "989ccda95594532744bf292dbcae0b4bcf195589a71837647f6da6d50a500ac4"),
    ["grossini_128x256_mipmap.pvr"] = (128, 256, "8d7595fe090017a7c0aace566b3aac04baa3658f632e3782e2b22b7b5a1f020b"),
    ["logo-mipmap.pvr"] = (256, 256, "6f2ddf3e0f6df8e0bc7fb36f738f56d7be1b2c612c4ecbd0c4aaa8891d75581c"),
  };

  [Test]
  [Category("Unit")]
  public void CocosSamples_MatchTheirReferenceDecodes() {
    var root = Environment.GetEnvironmentVariable("PVR_LEGACY_SAMPLES");
    if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
      Assert.Ignore("Set PVR_LEGACY_SAMPLES to cocos2d-x's tests/cpp-tests/Resources/Images to compare its legacy PVR files.");

    var found = 0;
    foreach (var (name, expected) in _Expected) {
      var path = Path.Combine(root, name);
      if (!File.Exists(path))
        continue;

      ++found;
      var bytes = File.ReadAllBytes(path);
      Assert.That(FormatRegistry.DetectFromBytes(bytes), Is.EqualTo(ImageFormat.PvrLegacy), name);
      var image = PvrLegacyFile.ToRawImage(PvrLegacyReader.FromBytes(bytes));
      Assert.That((image.Width, image.Height), Is.EqualTo((expected.Width, expected.Height)), name);
      Assert.That(_Sha256(image.PixelData), Is.EqualTo(expected.Sha256), name);
    }

    Assert.That(found, Is.GreaterThan(0), $"None of the cocos2d-x files is in {root}.");
  }

  [Test]
  [Category("Unit")]
  public void CocosBadEncoding_IsRefusedByName() {
    var root = Environment.GetEnvironmentVariable("PVR_LEGACY_SAMPLES");
    var path = string.IsNullOrWhiteSpace(root) ? "" : Path.Combine(root, "test_image-bad_encoding.pvr");
    if (!File.Exists(path))
      Assert.Ignore("Set PVR_LEGACY_SAMPLES to cocos2d-x's tests/cpp-tests/Resources/Images to check its bad-encoding file.");

    var file = PvrLegacyReader.FromBytes(File.ReadAllBytes(path));
    Assert.That(() => PvrLegacyFile.ToRawImage(file), Throws.TypeOf<NotSupportedException>().With.Message.Contains("0x61"));
  }
}
