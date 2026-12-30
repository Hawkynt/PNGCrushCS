# Writes expected.tsv: what TkImg decodes from every fixture, with "-map none" and with its default "-map minmax".
# One line per file and mapping: name, map, width, height, then the RGBA bytes TkImg holds, in hexadecimal
# (taken back out through TkImg's own raw writer with -withalpha true, so alpha is kept).
# usage: TKIMG=<TkImg build folder with base/ and raw/> DISPLAY=<an X display> tclsh capture_oracle.tcl *.raw > expected.tsv
package require Tk
wm withdraw .
load [file join $env(TKIMG) base libtkimg2.1.1.so]
load [file join $env(TKIMG) raw libtkimgraw2.1.1.so]
foreach f $argv {
  foreach map {none minmax} {
    set i [image create photo -file $f -format "raw -map $map"]
    set d [$i data -format "raw -withalpha true"]
    set body [string range $d 140 end]
    binary scan $body H* hex
    puts "[file tail $f]\t$map\t[image width $i]\t[image height $i]\t$hex"
    image delete $i
  }
}
exit
