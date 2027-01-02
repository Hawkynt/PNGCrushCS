esri-usa.tpkx is the sample Usa.tpkx of Esri's Tile Package Specification
(https://github.com/Esri/tile-package-spec), Apache-2.0, with its three coarsest levels only.

osgearth-* is level 0 of data/bluemarble_tilepackage of osgEarth
(https://github.com/gwaldron/osgearth), MIT licence: a cache of storage version 1.

written-* are what this package's writer makes of the pictures in the tests.

expected.tsv is what GDAL 3.12.2 decodes from them, captured with capture_compact_cache_oracle.py,
which puts the tiles of the version 1 cache into a bundle of version 2 for it.
