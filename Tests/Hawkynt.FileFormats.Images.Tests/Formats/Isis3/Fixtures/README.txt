isis3_* and FC21B0037339_* come unchanged from GDAL's test suite (https://github.com/OSGeo/gdal,
autotest/gdrivers/data/isis3), MIT licence; see THIRD-PARTY-NOTICE.GDAL.txt beside the reader.

usgs-* come unchanged from the tests of ISIS (https://github.com/DOI-USGS/ISIS3, isis/tests/data),
public domain (CC0 1.0), and are there
  usgs-camstats.cub        camstats/camstats-default.cub
  usgs-hirise-color.cub    hidtmgen/ortho/ESP_042252_1930_3-BAND_COLOR_2m_o_cropped.cub
  usgs-lrowac-63bands.cub  lrowacphomap/1x1_70NS_7b_wbhs_albflt_grid_geirist_tcorrect.reduced.cub
  usgs-mola-radii.cub      CSMCamera/mola_compressed_prep.cub
  usgs-shadowcam-rows.cub  shadowcam/M013049982SE.crop.cub
  usgs-tmc-words.cub       chandrayaan2/ch2_tmc_ncf_20231101T0125121344_d_img_d18-crop.cub
  usgs-ulcn-tiles.cub      demprep/ulcn2005_lpo_npole.cub

gdal-* are written by GDAL 3.12.2, or by capture_oracle.py for GDAL to read. written-* are what
this package's writer makes of the cubes in the tests. expected.tsv is what GDAL 3.12.2 reads from
all of them, captured with capture_oracle.py. Two of GDAL's cubes have a label and no samples;
GDAL reads nothing from them, and they are not in the table.
