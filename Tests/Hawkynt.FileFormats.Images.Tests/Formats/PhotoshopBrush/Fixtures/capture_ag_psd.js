// Writes down what ag-psd makes of Photoshop brush files, for the forms GIMP does not read or reads wrongly.
//   npx esbuild <ag-psd>/src/abr.ts --bundle --platform=node --outfile=abr.js
//   node capture_ag_psd.js ./abr.js version-7.abr ... > ag-psd.tsv
// One line for each tip: name of the file, nothing, width, height, spacing, SHA-256 of the paint in 8 bits.
const { readFileSync } = require('fs');
const { createHash } = require('crypto');
const { basename, resolve } = require('path');
const { readAbr } = require(resolve(process.argv[2]));

for (const path of process.argv.slice(3))
  for (const { bounds, alpha } of readAbr(readFileSync(path)).samples)
    console.log([basename(path), '', bounds.w, bounds.h, 25, createHash('sha256').update(alpha).digest('hex')].join('\t'));
