/* fields FILM: prints what FFmpeg reads from the Dolby Vision metadata of every picture, one part a line: "rpu" and the
   profile of the metadata, the pivots of a curve, its pieces (polynomial or regression, in units of 2^-23), the residual, the
   matrices and offsets as stored, the mastering display, then each display block as its level and its fields. */
#include <stdio.h>
#include <libavformat/avformat.h>
#include <libavcodec/avcodec.h>
#include <libavutil/dovi_meta.h>

static void n(long long v) { printf(" %lld", v); }
static void xy(AVCIExy c) { n(c.x.num); n(c.y.num); }
static void primaries(AVColorPrimariesDesc d) { xy(d.prim.r); xy(d.prim.g); xy(d.prim.b); xy(d.wp); }

static void block(const AVDOVIDmData *e) {
  printf("L%d", e->level);
  switch (e->level) {
    case 1: n(e->l1.min_pq); n(e->l1.max_pq); n(e->l1.avg_pq); break;
    case 2: n(e->l2.target_max_pq); n(e->l2.trim_slope); n(e->l2.trim_offset); n(e->l2.trim_power); n(e->l2.trim_chroma_weight);
            n(e->l2.trim_saturation_gain); n(e->l2.ms_weight); break;
    case 3: n(e->l3.min_pq_offset); n(e->l3.max_pq_offset); n(e->l3.avg_pq_offset); break;
    case 4: n(e->l4.anchor_pq); n(e->l4.anchor_power); break;
    case 5: n(e->l5.left_offset); n(e->l5.right_offset); n(e->l5.top_offset); n(e->l5.bottom_offset); break;
    case 6: n(e->l6.max_luminance); n(e->l6.min_luminance); n(e->l6.max_cll); n(e->l6.max_fall); break;
    case 8: n(e->l8.target_display_index); n(e->l8.trim_slope); n(e->l8.trim_offset); n(e->l8.trim_power); n(e->l8.trim_chroma_weight);
            n(e->l8.trim_saturation_gain); n(e->l8.ms_weight); n(e->l8.target_mid_contrast); n(e->l8.clip_trim);
            for (int i = 0; i < 6; ++i) n(e->l8.saturation_vector_field[i]);
            for (int i = 0; i < 6; ++i) n(e->l8.hue_vector_field[i]);
            break;
    case 9: n(e->l9.source_primary_index); primaries(e->l9.source_display_primaries); break;
    case 10: n(e->l10.target_display_index); n(e->l10.target_max_pq); n(e->l10.target_min_pq); n(e->l10.target_primary_index);
             primaries(e->l10.target_display_primaries); break;
    /* FFmpeg takes this byte from the other end than dovi_tool does; put together again it is the byte of the file. */
    case 11: n(e->l11.content_type); n(e->l11.whitepoint << 4 | e->l11.reference_mode_flag << 3); break;
    case 254: n(e->l254.dm_mode); n(e->l254.dm_version_index); break;
    case 255: n(e->l255.dm_run_mode); n(e->l255.dm_run_version); for (int i = 0; i < 4; ++i) n(e->l255.dm_debug[i]); break;
  }
  printf("\n");
}

static void metadata(const AVDOVIMetadata *m) {
  const AVDOVIRpuDataHeader *h = av_dovi_get_header(m);
  const AVDOVIDataMapping *map = av_dovi_get_mapping(m);
  const AVDOVIColorMetadata *c = av_dovi_get_color(m);
  for (int i = 0; i < 3; ++i) {
    const AVDOVIReshapingCurve *k = &map->curves[i];
    printf("pivots"); for (int j = 0; j < k->num_pivots; ++j) n(k->pivots[j]);
    printf("\n");
    for (int j = 0; j < k->num_pivots - 1; ++j) {
      if (k->mapping_idc[j] == AV_DOVI_MAPPING_POLYNOMIAL) {
        printf("polynomial"); for (int o = 0; o < 3; ++o) n(o <= k->poly_order[j] ? k->poly_coef[j][o] : 0);
      } else {
        printf("regression"); n(k->mmr_constant[j]);
        for (int o = 0; o < k->mmr_order[j]; ++o) for (int f = 0; f < 7; ++f) n(k->mmr_coef[j][o][f]);
      }
      printf("\n");
    }
  }
  if (!h->disable_residual_flag) for (int i = 0; i < 3; ++i) {
    const AVDOVINLQParams *q = &map->nlq[i];
    printf("residual"); n(q->nlq_offset); n(q->vdr_in_max); n(q->linear_deadzone_slope); n(q->linear_deadzone_threshold); printf("\n");
  }
  printf("nonlinear"); for (int i = 0; i < 9; ++i) n(c->ycc_to_rgb_matrix[i].num);
  printf("\noffsets"); for (int i = 0; i < 3; ++i) n(av_rescale(c->ycc_to_rgb_offset[i].num, 1 << 28, c->ycc_to_rgb_offset[i].den));
  printf("\ncone"); for (int i = 0; i < 9; ++i) n(c->rgb_to_lms_matrix[i].num);
  printf("\nsource"); n(c->source_min_pq); n(c->source_max_pq); printf("\n");
  for (int i = 0; i < m->num_ext_blocks; ++i) block(av_dovi_get_ext(m, i));
}

int main(int argc, char **argv) {
  AVFormatContext *file = NULL;
  const AVCodec *codec;
  if (avformat_open_input(&file, argv[1], NULL, NULL) < 0 || avformat_find_stream_info(file, NULL) < 0) return 1;
  int stream = av_find_best_stream(file, AVMEDIA_TYPE_VIDEO, -1, -1, &codec, 0), r;
  AVCodecContext *x = avcodec_alloc_context3(codec);
  avcodec_parameters_to_context(x, file->streams[stream]->codecpar);
  x->thread_count = 1;
  avcodec_open2(x, codec, NULL);
  AVPacket *packet = av_packet_alloc();
  AVFrame *frame = av_frame_alloc();
  while ((r = avcodec_receive_frame(x, frame)) != AVERROR_EOF) {
    if (r == AVERROR(EAGAIN)) {
      avcodec_send_packet(x, av_read_frame(file, packet) < 0 ? NULL : packet);
      av_packet_unref(packet);
      continue;
    }
    AVFrameSideData *side = av_frame_get_side_data(frame, AV_FRAME_DATA_DOVI_METADATA);
    printf("rpu%s\n", side ? "" : " refused");
    if (side) metadata((const AVDOVIMetadata *)side->data);
  }
  return 0;
}
