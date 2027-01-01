/* compose FILM ENHANCEMENT|- OUT.rgb: writes every picture of a Dolby Vision film as libplacebo composes it, interleaved RGB
   of 16 bits, the lower byte first. The enhancement layer is an H.265 stream of its own. */
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <libavformat/avformat.h>
#include <libavcodec/avcodec.h>
#include <libplacebo/vulkan.h>
#include <libplacebo/renderer.h>
#define PL_LIBAV_IMPLEMENTATION 1
#include <libplacebo/utils/libav.h>

typedef struct { AVFormatContext *file; AVCodecContext *codec; int stream; AVPacket *packet; } Film;

static void check(int ok, const char *what) { if (!ok) { fprintf(stderr, "compose: %s\n", what); exit(1); } }
static void print(void *p, enum pl_log_level level, const char *text) { fprintf(stderr, "libplacebo: %s\n", text); }

static Film film_open(const char *name) {
  Film f = {0};
  const AVCodec *codec;
  check(avformat_open_input(&f.file, name, NULL, NULL) >= 0 && avformat_find_stream_info(f.file, NULL) >= 0, name);
  check((f.stream = av_find_best_stream(f.file, AVMEDIA_TYPE_VIDEO, -1, -1, &codec, 0)) >= 0, "no film");
  f.codec = avcodec_alloc_context3(codec);
  avcodec_parameters_to_context(f.codec, f.file->streams[f.stream]->codecpar);
  f.codec->thread_count = 1;
  check(avcodec_open2(f.codec, codec, NULL) >= 0, "no decoder");
  f.packet = av_packet_alloc();
  return f;
}

static AVFrame *film_next(Film *f) {
  AVFrame *frame = av_frame_alloc();
  for (;;) {
    int r = avcodec_receive_frame(f->codec, frame);
    if (r == 0) return frame;
    if (r != AVERROR(EAGAIN)) { av_frame_free(&frame); return NULL; }
    do { av_packet_unref(f->packet); r = av_read_frame(f->file, f->packet); } while (r >= 0 && f->packet->stream_index != f->stream);
    avcodec_send_packet(f->codec, r < 0 ? NULL : f->packet);
  }
}

int main(int argc, char **argv) {
  check(argc == 4, "three arguments");
  int layered = strcmp(argv[2], "-") != 0;
  Film base = film_open(argv[1]), upper = {0};
  if (layered) upper = film_open(argv[2]);
  pl_log log = pl_log_create(PL_API_VER, pl_log_params(.log_cb = print, .log_level = PL_LOG_ERR));
  pl_vulkan vk = pl_vulkan_create(log, pl_vulkan_params(.allow_software = true));
  check(vk != NULL, "no Vulkan device");
  pl_gpu gpu = vk->gpu;
  pl_renderer renderer = pl_renderer_create(log, gpu);
  pl_fmt format = pl_find_fmt(gpu, PL_FMT_UNORM, 4, 16, 16, PL_FMT_CAP_RENDERABLE | PL_FMT_CAP_HOST_READABLE);
  struct pl_render_params params = { .upscaler = &pl_filter_bilinear, .plane_upscaler = &pl_filter_bilinear, .disable_linear_scaling = true };
  pl_tex textures[4] = {0}, upper_textures[4] = {0}, target = NULL;
  FILE *out = fopen(argv[3], "wb");
  for (AVFrame *b; (b = film_next(&base)); av_frame_free(&b)) {
    AVFrame *e = layered ? film_next(&upper) : NULL;
    struct pl_frame image = {0}, layer = {0};
    check(av_frame_get_side_data(b, AV_FRAME_DATA_DOVI_METADATA) != NULL, "a picture without metadata");
    check(pl_map_avframe_ex(gpu, &image, pl_avframe_params(.frame = b, .tex = textures, .map_dovi = true)), "map");
    if (e) {
      check(pl_map_avframe_ex(gpu, &layer, pl_avframe_params(.frame = e, .tex = upper_textures)), "map the upper layer");
      image.enhancement_layer = &layer;
    }
    check(pl_tex_recreate(gpu, &target, pl_tex_params(.w = b->width, .h = b->height, .format = format, .renderable = true, .host_readable = true)), "texture");
    struct pl_frame result = {
      .num_planes = 1, .planes = {{ .texture = target, .components = 3, .component_mapping = {0, 1, 2} }}, .color = image.color,
      .repr = { .sys = PL_COLOR_SYSTEM_RGB, .levels = PL_COLOR_LEVELS_FULL, .bits = {16, 16, 0} },
    };
    check(pl_render_image(renderer, &image, &result, &params) && !pl_renderer_get_errors(renderer).errors, "render");
    size_t count = (size_t)b->width * b->height;
    unsigned short *pixels = malloc(count * 8);
    check(pl_tex_download(gpu, pl_tex_transfer_params(.tex = target, .ptr = pixels, .row_pitch = (size_t)b->width * 8)), "download");
    for (size_t i = 0; i < count; ++i) fwrite(pixels + 4 * i, 2, 3, out);
    free(pixels);
    pl_unmap_avframe(gpu, &image);
    if (e) { pl_unmap_avframe(gpu, &layer); av_frame_free(&e); }
  }
  return fclose(out);
}
