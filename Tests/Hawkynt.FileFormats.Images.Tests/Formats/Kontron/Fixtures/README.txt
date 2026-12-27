No KONTRON or PV image with a licence that allows committing it, and no runnable reader, was
found. make_fixtures.py lays the files out by hand after the layout of GrafX2's IMG saver and the
PV documentation (see SPEC.md beside KontronFile.cs) and writes spec-expected.tsv, what each holds
by construction. grafx2.img has the header GrafX2 writes; kontron*.img are the colour-table-less
layout PV describes for Kontron files, which is a hypothesis.
