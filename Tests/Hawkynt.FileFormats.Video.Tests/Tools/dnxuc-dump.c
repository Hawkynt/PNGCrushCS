/*
 * dnxuc-dump — oracle harness for DNxUncompressed (SMPTE RDD 50).
 *
 * Feeds a file to the librempeg dnxuc decoder and writes the decoded frames
 * out as tightly packed plane data. Two modes:
 *
 *   dnxuc-dump container <file.mxf> <out.raw>
 *       Demux <file> with libavformat, decode its video stream, dump every frame.
 *   dnxuc-dump packet <pack-box.bin> <out.raw>
 *       Treat the whole file as one DNxUncompressed packet (a complete 'pack' box)
 *       and decode it without any demuxer.
 *
 * Per frame one line goes to stderr: "frame <n> <pix_fmt> <w>x<h>". The pixel
 * bytes go to <out.raw> in frame order, each frame's planes back to back
 * (plane 0, plane 1, plane 2), each plane tightly packed row by row.
 *
 * Build it against a librempeg build (https://github.com/librempeg/librempeg,
 * which carries the dnxuc decoder this checks against); the codec notes beside
 * the DNxUncompressed tests carry the configure and compile lines that worked.
 * Every decode decision belongs to the linked librempeg libraries, not to this
 * file — it moves bytes and nothing else.
 */
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#include <libavformat/avformat.h>
#include <libavcodec/avcodec.h>
#include <libavutil/imgutils.h>
#include <libavutil/log.h>

static int dump_frame(AVFrame *frame, FILE *out, int *count) {
  int size = av_image_get_buffer_size(frame->format, frame->width, frame->height, 1);
  if (size <= 0) {
    fprintf(stderr, "frame %d: cannot size %s %dx%d\n", *count,
            av_get_pix_fmt_name(frame->format), frame->width, frame->height);
    return -1;
  }

  uint8_t *buffer = av_malloc(size);
  if (!buffer)
    return -1;

  if (av_image_copy_to_buffer(buffer, size, (const uint8_t *const *)frame->extended_data,
                              frame->linesize, frame->format, frame->width, frame->height, 1) < 0) {
    av_free(buffer);
    return -1;
  }

  fprintf(stderr, "frame %d %s %dx%d\n", *count, av_get_pix_fmt_name(frame->format),
          frame->width, frame->height);
  if (fwrite(buffer, 1, (size_t)size, out) != (size_t)size) {
    av_free(buffer);
    return -1;
  }

  av_free(buffer);
  (*count)++;
  return 0;
}

static int run_container(const char *path, const char *outPath) {
  AVFormatContext *fmt = NULL;
  if (avformat_open_input(&fmt, path, NULL, NULL) < 0) {
    fprintf(stderr, "cannot open %s\n", path);
    return 1;
  }

  if (avformat_find_stream_info(fmt, NULL) < 0) {
    fprintf(stderr, "cannot find stream info in %s\n", path);
    avformat_close_input(&fmt);
    return 1;
  }

  int streamIndex = av_find_best_stream(fmt, AVMEDIA_TYPE_VIDEO, -1, -1, NULL, 0);
  if (streamIndex < 0) {
    fprintf(stderr, "no video stream in %s\n", path);
    avformat_close_input(&fmt);
    return 1;
  }

  AVCodecParameters *parameters = fmt->streams[streamIndex]->codecpar;
  const AVCodec *codec = avcodec_find_decoder(parameters->codec_id);
  if (!codec) {
    fprintf(stderr, "no decoder for codec id %d\n", parameters->codec_id);
    avformat_close_input(&fmt);
    return 1;
  }

  AVCodecContext *context = avcodec_alloc_context3(codec);
  if (!context || avcodec_parameters_to_context(context, parameters) < 0 ||
      avcodec_open2(context, codec, NULL) < 0) {
    fprintf(stderr, "cannot open decoder %s\n", codec->name);
    avcodec_free_context(&context);
    avformat_close_input(&fmt);
    return 1;
  }

  FILE *out = fopen(outPath, "wb");
  if (!out) {
    fprintf(stderr, "cannot write %s\n", outPath);
    avcodec_free_context(&context);
    avformat_close_input(&fmt);
    return 1;
  }

  AVPacket *packet = av_packet_alloc();
  AVFrame *frame = av_frame_alloc();
  int count = 0;
  int result = 0;

  while (av_read_frame(fmt, packet) >= 0) {
    if (packet->stream_index == streamIndex)
      avcodec_send_packet(context, packet);
    av_packet_unref(packet);

    while (avcodec_receive_frame(context, frame) == 0) {
      if (dump_frame(frame, out, &count) < 0)
        result = 1;
      av_frame_unref(frame);
    }
  }

  avcodec_send_packet(context, NULL);
  while (avcodec_receive_frame(context, frame) == 0) {
    if (dump_frame(frame, out, &count) < 0)
      result = 1;
    av_frame_unref(frame);
  }

  fprintf(stderr, "%d frame(s) decoded\n", count);
  av_frame_free(&frame);
  av_packet_free(&packet);
  avcodec_free_context(&context);
  avformat_close_input(&fmt);
  fclose(out);
  return result;
}

static int run_packet(const char *path, const char *outPath) {
  FILE *in = fopen(path, "rb");
  if (!in) {
    fprintf(stderr, "cannot open %s\n", path);
    return 1;
  }

  fseek(in, 0, SEEK_END);
  long length = ftell(in);
  fseek(in, 0, SEEK_SET);
  if (length <= 0 || length > 1 << 30) {
    fprintf(stderr, "%s has an implausible length %ld\n", path, length);
    fclose(in);
    return 1;
  }

  uint8_t *data = av_malloc(length + AV_INPUT_BUFFER_PADDING_SIZE);
  if (!data || fread(data, 1, (size_t)length, in) != (size_t)length) {
    fprintf(stderr, "cannot read %s\n", path);
    av_free(data);
    fclose(in);
    return 1;
  }
  memset(data + length, 0, AV_INPUT_BUFFER_PADDING_SIZE);
  fclose(in);

  AVCodec const *codec = avcodec_find_decoder(AV_CODEC_ID_DNXUC);
  if (!codec) {
    fprintf(stderr, "this build has no dnxuc decoder\n");
    av_free(data);
    return 1;
  }

  AVCodecContext *context = avcodec_alloc_context3(codec);
  if (!context || avcodec_open2(context, codec, NULL) < 0) {
    fprintf(stderr, "cannot open dnxuc decoder\n");
    av_free(data);
    return 1;
  }

  FILE *out = fopen(outPath, "wb");
  if (!out) {
    fprintf(stderr, "cannot write %s\n", outPath);
    avcodec_free_context(&context);
    av_free(data);
    return 1;
  }

  AVPacket *packet = av_packet_alloc();
  AVFrame *frame = av_frame_alloc();
  packet->data = data;
  packet->size = (int)length;

  int result = 0;
  if (avcodec_send_packet(context, packet) < 0) {
    fprintf(stderr, "decoder refused the packet\n");
    result = 1;
  }

  int count = 0;
  while (avcodec_receive_frame(context, frame) == 0) {
    if (dump_frame(frame, out, &count) < 0)
      result = 1;
    av_frame_unref(frame);
  }

  if (count == 0 && result == 0) {
    fprintf(stderr, "decoder produced no frame\n");
    result = 1;
  }

  av_frame_free(&frame);
  av_packet_free(&packet);
  avcodec_free_context(&context);
  av_free(data);
  fclose(out);
  return result;
}

int main(int argc, char **argv) {
  av_log_set_level(AV_LOG_ERROR);

  if (argc == 4 && strcmp(argv[1], "container") == 0)
    return run_container(argv[2], argv[3]);
  if (argc == 4 && strcmp(argv[1], "packet") == 0)
    return run_packet(argv[2], argv[3]);

  fprintf(stderr,
          "usage:\n"
          "  dnxuc-dump container <file.mxf> <out.raw>\n"
          "  dnxuc-dump packet <pack-box.bin> <out.raw>\n");
  return 2;
}