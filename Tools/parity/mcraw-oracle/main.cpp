// Oracle harness around the MotionCam reference decoder (Apache-2.0, github.com/mirsadm/motioncam-decoder,
// commit b931ec0e2466c8217c49f13df925531b78f76e33, used unmodified): dumps each frame's packet, frame JSON
// and decoded 16-bit Bayer, the int16 audio chunks and a manifest, as McrawReferenceOracleTests expects.
//
// Build, with the decoder checked out in ./src:
//   g++ -std=c++17 -O2 -Isrc/lib/include -Isrc/thirdparty main.cpp src/lib/Decoder.cpp src/lib/RawData.cpp \
//     src/lib/RawData_Legacy.cpp -o mcraw-oracle
// Run: mcraw-oracle <in.mcraw> <outdir> [maxframes]; point MCRAW_REFERENCE_ORACLE at the executable.
#include <motioncam/Decoder.hpp>
#include <cstdio>
#include <fstream>
#include <filesystem>
#include <iostream>

static void writeFile(const std::filesystem::path& p, const void* d, size_t n) {
  std::ofstream f(p, std::ios::binary); f.write(static_cast<const char*>(d), (std::streamsize)n);
}

int main(int argc, char** argv) {
  if (argc < 3) { std::cerr << "usage: harness in.mcraw outdir [maxframes]\n"; return 2; }
  try {
    std::filesystem::path out(argv[2]);
    std::filesystem::create_directories(out);
    size_t limit = argc > 3 ? std::stoul(argv[3]) : SIZE_MAX;
    motioncam::Decoder decoder(argv[1]);
    nlohmann::json manifest;
    manifest["camera"] = decoder.getContainerMetadata();
    manifest["frames"] = nlohmann::json::array();
    const auto& frames = decoder.getFrames();
    for (size_t i = 0; i < frames.size() && i < limit; ++i) {
      std::vector<uint8_t> pixels; nlohmann::json meta;
      decoder.loadFrame(frames[i], pixels, meta, [&](motioncam::Timestamp, const uint8_t* d, size_t n, const uint8_t* j, size_t jn) {
        writeFile(out / ("frame-" + std::to_string(i) + ".packet"), d, n);
        writeFile(out / ("frame-" + std::to_string(i) + ".json"), j, jn);
        return true;
      });
      writeFile(out / ("frame-" + std::to_string(i) + ".raw"), pixels.data(), pixels.size());
      manifest["frames"].push_back({{"timestamp", frames[i]}, {"width", meta["width"]}, {"height", meta["height"]}});
    }
    manifest["frameCount"] = frames.size();
    manifest["audio"] = nlohmann::json::array();
    manifest["audioSampleRate"] = decoder.audioSampleRateHz();
    manifest["audioChannels"] = decoder.numAudioChannels();
    std::vector<motioncam::AudioChunk> chunks;
    try { decoder.loadAudio(chunks); } catch (const std::exception& e) { manifest["audioError"] = e.what(); }
    for (size_t i = 0; i < chunks.size(); ++i) {
      manifest["audio"].push_back(chunks[i].first);
      writeFile(out / ("audio-" + std::to_string(i) + ".raw"), chunks[i].second.data(), chunks[i].second.size() * 2);
    }
    std::ofstream(out / "manifest.json") << manifest.dump(1);
  } catch (const std::exception& e) { std::cerr << e.what() << "\n"; return 1; }
  return 0;
}
