# Ascon AN15 header investigation (#1195)

The [field specification](../ascon-animation-spec.md) documents the published header and index layout. The internal header tests construct byte arrays and check individual values and rejection of truncated or invalid fields. These are unit test expectations, not measured oracle results. No registered container, frame decoder or muxer is claimed; complete chunk framing, real sample and independent oracle output are still needed. See [codec-investigations.md](../codec-investigations.md#ascon-animation-an15--issue-1195) for provenance and the unresolved evidence.

The palette parser now also preserves the 768 VGA palette bytes and the remaining opaque lookup bytes as slices of a caller-bounded PALT chunk. Tests cover boundary rejection and backing-buffer identity; neither the outer extent nor the colour conversion is inferred. The source archive was rechecked without success.
