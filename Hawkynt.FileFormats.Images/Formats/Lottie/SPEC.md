# Lottie animation (`.lottie`, `.json`)

Issue #888. Read and write.

## Sources

- **Rung 1:** [lottie-web](https://github.com/airbnb/lottie-web) 5.13.0 (MIT) and
  [ThorVG](https://github.com/thorvg/thorvg) (MIT, commit `75f0860b`); which gave what is in the two
  `THIRD-PARTY-NOTICE` files.
- **Rung 3:** the [Lottie specification](https://lottie.github.io/lottie-spec/) and the
  [dotLottie specification](https://dotlottie.io/spec/2.0/).
- **Repository code:** faces of `Formats/Emf`, TrueType programs of `Formats/Pdf`, picture readers of `OpenDocumentDrawing`.

## File

```mermaid
flowchart LR
  zip["package, version 2 or 1"] --> manifest[manifest.json: names and order]
  zip --> json["a/ or animations/ : JSON"]
  zip --> pictures["i/ or images/ : pictures"]
  zip --> fonts["f/ : fonts"]
  json --> layers[layers, topmost first] --> assets[assets: compositions, pictures]
  assets --> pictures
```

| Key | Meaning |
|---|---|
| `w`, `h` | canvas |
| `ip`, `op`, `fr` | first frame, frame after the last one, frames a second |
| `layers` | what is seen |
| `assets` | compositions (`layers`) and pictures (`u` folder, `p` name or `data:` address) |
| `fonts`, `chars` | names of fonts, outlines of letters |
| `slots` | values that properties refer to by `sid` |
| `nm`, `meta` | title; author, description, program |

An animation has `ceil(op - ip - 0.01)` frames, at least one. The frames of a package are those of all its animations, one after
the other. Themes (`t/`), state machines (`s/`) and sounds (`u/`) are for players and are not used.

## What is drawn

| Kind | Drawn |
|---|---|
| Layers | compositions (0), solids (1), pictures (2), null (3), shapes (4), texts (5) |
| Shapes | groups, free shapes, rectangles, ellipses, stars, fills, strokes, gradients of both, dashes, repeaters |
| Modifiers | trimming, round corners, pucker and bloat, zigzag, offset paths, merge modes 1 and 2 |
| Layers together | parents, mattes 1 to 4 (above or by number), masks a, s, i, l, d, f, time stretch and remapping |
| Blend modes | 0 to 16, for layers, groups and styles |
| Effects | tint, fill, tritone, drop shadow, matte, blur, transform |
| Texts | outlines of the file, else its TrueType fonts, else a bundled face; boxes, tracking, animators, paths |

`NotDrawn` tells what a frame has beyond that: expressions (the values stored beside them are used), other merge modes and twists,
layer styles, cameras, other effects, blend mode 17, pictures outside of the file, fonts for which a bundled face stands in.

Where programs disagree:

- **Shapes and texts** follow lottie-web.
- **Masks** l, d, f and their widening follow ThorVG; lottie-web draws those modes as additions.
- **Blend mode 16** adds, as in ThorVG and After Effects; lottie-web leaves it out.
- **A blended figure in a composition** mixes with what is in there and not with what lies below, as in lottie-web.
- **Coverage** is exact in a row and has 16 slices in height, so edges differ a little from any browser.
- **Colour profiles** of pictures are not applied. A frame that is one whole picture keeps its own.

## Reader

- A frame that is nothing but one picture filling the canvas gives that picture as it is stored.
- An address in a file is never followed.
- `InvalidDataException`: no `layers`, no canvas between 1 and 65535, more than 2^20 frames, compositions in themselves, and
  frames that take over 20 times the work of the most demanding real one.
- `NotSupportedException`: drawing a canvas of more than 2^25 dots (7680 by 4320 is below).

## Writer

One picture layer for a frame, 10 frames a second if nothing else is said. Pictures are PNG and equal ones are stored once; smaller
ones stand in the upper left corner. `.lottie` is a package of version 2 with `a/animation.json` and `i/image_<n>.png`, `.json` holds the
pictures as `data:` addresses. The same pictures always make the same file. A file that was read is written as it was.
