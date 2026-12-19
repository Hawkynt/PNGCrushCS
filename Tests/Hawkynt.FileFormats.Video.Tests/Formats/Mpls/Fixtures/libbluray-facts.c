/*
 * Prints what libbluray's own parsers read out of a movie playlist (default) or a clip information
 * file ("clpi <file>"), one line per structure, in the text the Mpls tests print for this package's
 * reading. The *.libbluray.txt files beside it are its output.
 *
 * Built against libbluray (revision c0aaaab2150192aa329dd11c5531db545e5d902b), configured with
 *   meson setup build -Dbdj_jar=disabled -Dfontconfig=disabled -Dfreetype=disabled -Ddefault_library=static
 * and compiled with
 *   gcc -o libbluray-facts libbluray-facts.c -I<src>/src/libbluray -I<src>/src -I<build> -I<build>/src \
 *       <build>/src/libbluray.a <build>/contrib/libudfread/src/libudfread.a -ldl -lpthread
 */
#include <stdio.h>
#include <string.h>
#include "bdnav/mpls_parse.h"
#include "bdnav/mpls_data.h"
#include "bdnav/clpi_parse.h"
#include "bdnav/clpi_data.h"

static void st(const char *cat, const MPLS_STREAM *s, int n) {
  for (int i = 0; i < n; i++)
    printf("  %s type=%d coding=0x%02x pid=0x%04x subpath=%d subclip=%d format=%d rate=%d char=%d lang=%s\n",
      cat, s[i].stream_type, s[i].coding_type, s[i].pid, s[i].subpath_id, s[i].subclip_id, s[i].format, s[i].rate, s[i].char_code, s[i].lang);
}

int main(int argc, char **argv) {
  if (argc > 2 && !strcmp(argv[1], "clpi")) {
    CLPI_CL *cl = clpi_parse(argv[2]);
    if (!cl) { printf("parse failed\n"); return 1; }
    printf("clpi stream_type=%d app=%d rate=%u spn=%u atc=%d\n", cl->clip.clip_stream_type, cl->clip.application_type, cl->clip.ts_recording_rate, cl->clip.num_source_packets, cl->sequence.num_atc_seq);
    for (int p = 0; p < cl->program.num_prog; p++)
      for (int s = 0; s < cl->program.progs[p].num_streams; s++) {
        CLPI_PROG_STREAM *ps = &cl->program.progs[p].streams[s];
        printf("  prog%d pid=0x%04x coding=0x%02x format=%d rate=%d lang=%s\n", p, ps->pid, ps->coding_type, ps->format, ps->rate, ps->lang);
      }
    for (int e = 0; e < cl->cpi.num_stream_pid; e++) {
      CLPI_EP_MAP_ENTRY *en = &cl->cpi.entry[e];
      printf("  ep pid=0x%04x type=%d coarse=%d fine=%d\n", en->pid, en->ep_stream_type, en->num_ep_coarse, en->num_ep_fine);
      for (int c = 0; c < en->num_ep_coarse; c++) {
        int end = c + 1 < en->num_ep_coarse ? en->coarse[c + 1].ref_ep_fine_id : en->num_ep_fine;
        for (int f = en->coarse[c].ref_ep_fine_id; f < end; f++) {
          unsigned pts = ((unsigned)(en->coarse[c].pts_ep & ~1) << 18) + ((unsigned)en->fine[f].pts_ep << 8);
          unsigned spn = (en->coarse[c].spn_ep & ~0x1FFFF) + en->fine[f].spn_ep;
          printf("    entry pts45=%u spn=%u\n", pts, spn);
        }
      }
    }
    clpi_free(&cl);
    return 0;
  }
  MPLS_PL *pl = mpls_parse(argv[1]);
  if (!pl) { printf("parse failed\n"); return 1; }
  printf("list_pos=%u mark_pos=%u ext_pos=%u playback_type=%d count=%d items=%d subs=%d marks=%d\n",
    pl->list_pos, pl->mark_pos, pl->ext_pos, pl->app_info.playback_type, pl->app_info.playback_count, pl->list_count, pl->sub_count, pl->mark_count);
  printf("ext extsubs=%d pip=%d sm=%d\n", pl->ext_sub_count, pl->ext_pip_data_count, pl->ext_static_metadata_count);
  for (int i = 0; i < pl->list_count; i++) {
    MPLS_PI *pi = &pl->play_item[i];
    printf("item %d clip=%s codec=%s stc=%d multi=%d angles=%d cc=%d in=%u out=%u still=%d/%d ra=%d v=%d a=%d pg=%d pippg=%d ig=%d sa=%d sv=%d dv=%d\n",
      i, pi->clip[0].clip_id, pi->clip[0].codec_id, pi->clip[0].stc_id, pi->is_multi_angle, pi->angle_count, pi->connection_condition, pi->in_time, pi->out_time,
      pi->still_mode, pi->still_time, pi->random_access_flag, pi->stn.num_video, pi->stn.num_audio, pi->stn.num_pg, pi->stn.num_pip_pg, pi->stn.num_ig,
      pi->stn.num_secondary_audio, pi->stn.num_secondary_video, pi->stn.num_dv);
    for (int a = 1; a < pi->angle_count; a++) printf("  angle %d clip=%s codec=%s stc=%d\n", a, pi->clip[a].clip_id, pi->clip[a].codec_id, pi->clip[a].stc_id);
    st("video", pi->stn.video, pi->stn.num_video);
    st("audio", pi->stn.audio, pi->stn.num_audio);
    st("pg", pi->stn.pg, pi->stn.num_pg + pi->stn.num_pip_pg);
    st("ig", pi->stn.ig, pi->stn.num_ig);
    st("sa", pi->stn.secondary_audio, pi->stn.num_secondary_audio);
    st("sv", pi->stn.secondary_video, pi->stn.num_secondary_video);
    st("dv", pi->stn.dv, pi->stn.num_dv);
  }
  for (int i = 0; i < pl->sub_count; i++) {
    MPLS_SUB *sp = &pl->sub_path[i];
    printf("sub %d type=%d repeat=%d items=%d\n", i, sp->type, sp->is_repeat, sp->sub_playitem_count);
    for (int j = 0; j < sp->sub_playitem_count; j++) {
      MPLS_SUB_PI *s = &sp->sub_play_item[j];
      printf("  subitem clip=%s codec=%s cc=%d multi=%d in=%u out=%u syncpi=%d syncpts=%u clips=%d\n", s->clip[0].clip_id, s->clip[0].codec_id, s->connection_condition, s->is_multi_clip, s->in_time, s->out_time, s->sync_play_item_id, s->sync_pts, s->clip_count);
    }
  }
  for (int i = 0; i < pl->mark_count; i++) {
    MPLS_PLM *m = &pl->play_mark[i];
    printf("mark %d type=%d item=%d time=%u pid=0x%04x dur=%u\n", i, m->mark_type, m->play_item_ref, m->time, m->entry_es_pid, m->duration);
  }
  mpls_free(&pl);
  return 0;
}
