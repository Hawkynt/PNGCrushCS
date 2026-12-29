# Canon Cinema RAW Light container (CRM)

Initial demuxing uses the existing MP4 sample-table walk. Rung 1 references: MIT/Apache-2.0 crm-container and LGPL MOV demuxer; no upstream implementation copied. C200 structural values are captured in [CRM-SPEC.md](../CRM-SPEC.md), including the CNCV discriminator, co64 and PCM stsz=1 correction. Synthetic tests only; real-file ffprobe comparison, RMF, large-file registry access and Canon SDK validation remain open. No writer is advertised.
The typed CRM file reader now seeks with absolute co64 offsets rather than loading mdat; the synthetic sparse-file test covers a sample beyond 2 GiB. Registry/viewer byte-array access is still limited.
CMP1 and CDI1/IAD1 fields are read at their documented offsets; the raw CMT child payloads remain available verbatim. The opt-in CRM_SAMPLES ffprobe test compares packet SHA-256 and timestamps, including PCM regrouping, but no original corpus has been supplied yet.

Typed CRM random access resolves the requested chunk and timing runs, reading only the requested payload. The sparse-file and damaged-earlier-chunk tests distinguish actual indexed access from skipping packets in an enumeration.
