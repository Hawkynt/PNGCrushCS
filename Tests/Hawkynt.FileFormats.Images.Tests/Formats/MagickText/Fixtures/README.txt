netscape16.txt    ImageMagick Examples, docs/files/txt_netscape_16.txt (https://github.com/ImageMagick/Usage), written by ImageMagick 6:
                  a header of four fields where rgb stands for sRGB
spaces.txt        ImageMagick 7.1.2-39 Q16-HDRI: 16 colours in each of 38 colour spaces, 16 bits
                    magick colours.txt -colorspace <space> -depth 16 txt:   for each, then all of them once more through magick
spaces-srgb.txt   what ImageMagick makes of it
                    magick spaces.txt -colorspace sRGB -depth 16 txt:   and once more through magick
modes.txt         ImageMagick 7.1.2-39: sRGB, grey and CMYK with 8 and 16 bits, with and without alpha, and with a meta channel
