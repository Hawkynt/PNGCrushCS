test.mgz is FreeSurfer's, from nibabel's tests (https://github.com/nipy/nibabel,
nibabel/tests/data), MIT licence; see THIRD-PARTY-NOTICE.nibabel.txt beside the reader.
tiny.mgh is from the R package freesurferformats
(https://github.com/dfsp-spirit/freesurferformats, inst/extdata), MIT licence,
copyright 2019-2022 Tim Schäfer. make_fixtures.py makes the others with nibabel 5.5.0.

expected.tsv is what nibabel 5.5.0 reads from them, from the volumes
FreeSurferMghTests.cs writes and from whole volumes that are not committed, captured
with capture_oracle.py:

  brain.mgz, curv.mgz (lh.curv.fwhm10.fsaverage.mgz)
    https://github.com/dfsp-spirit/freesurferformats, inst/extdata
  brain.mgh, thickness.mgh (lh.thickness.mgh)
    https://github.com/dfsp-spirit/libfs, examples/read_mgh
  aparc-aseg.mgz (aparc+aseg.mgz), aseg.mgz, orig.mgz, rawavg.mgz, area.mgz (lh.area.fsaverage.mgz)
    https://github.com/dfsp-spirit/brainload, tests/test_data/subject1
  a2009s.mgz (aparc.a2009s+aseg.mgz), norm.mgz, wm.mgz (fs/wm.mgz), yeo.mgz (lh.Yeo2011.mgz)
    https://github.com/niivue/niivue, packages/niivue/demos/images

Point MGH_CORPUS at a folder with those to run them.
To capture anew after a change to the writer, point UPDATE_MGH_VOLUMES at an empty
folder, run TheWriter_StillWritesWhatNibabelRead, and give the script all folders.
