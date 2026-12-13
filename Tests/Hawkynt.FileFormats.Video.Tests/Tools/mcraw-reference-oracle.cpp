// Test-only adapter for the pinned Apache-2.0 MotionCam decoder. No codec logic lives here.
#include <motioncam/Decoder.hpp>
#include <filesystem>
#include <fstream>
#include <iostream>
#include <stdexcept>
#include <vector>

namespace fs = std::filesystem;

static void save(const fs::path& path, const void* data, size_t size) {
    std::ofstream out(path, std::ios::binary);
    out.write(static_cast<const char*>(data), static_cast<std::streamsize>(size));
    if (!out)
        throw std::runtime_error("Cannot write " + path.string());
}

int main(int argc, char** argv) {
    if (argc != 3) {
        std::cerr << "usage: mcraw-reference-oracle <recording.mcraw> <output-directory>\n";
        return 2;
    }
    try {
        motioncam::Decoder decoder(argv[1]);
        const fs::path output(argv[2]);
        fs::create_directories(output);
        nlohmann::json manifest = {
            {"camera", decoder.getContainerMetadata()},
            {"frames", nlohmann::json::array()},
            {"audio", nlohmann::json::array()}
        };
        size_t ordinal = 0;
        for (auto timestamp : decoder.getFrames()) {
            const auto prefix = "frame-" + std::to_string(ordinal++);
            std::vector<uint8_t> pixels;
            nlohmann::json metadata;
            decoder.loadFrame(timestamp, pixels, metadata,
                [&](motioncam::Timestamp, const uint8_t* payload, size_t payloadSize,
                    const uint8_t* json, size_t jsonSize) {
                    save(output / (prefix + ".packet"), payload, payloadSize);
                    save(output / (prefix + ".json"), json, jsonSize);
                    return true;
                });
            save(output / (prefix + ".raw"), pixels.data(), pixels.size());
            manifest["frames"].push_back({
                {"timestamp", timestamp},
                {"width", metadata.at("width")},
                {"height", metadata.at("height")},
                {"compression", metadata.at("compressionType")}
            });
        }
        ordinal = 0;
        auto& audio = decoder.loadAudio();
        motioncam::AudioChunk chunk;
        while (audio.next(chunk)) {
            const auto name = "audio-" + std::to_string(ordinal++) + ".raw";
            save(output / name, chunk.second.data(), chunk.second.size() * sizeof(int16_t));
            manifest["audio"].push_back(chunk.first);
        }
        if (ordinal != 0) {
            manifest["audioSampleRate"] = decoder.audioSampleRateHz();
            manifest["audioChannels"] = decoder.numAudioChannels();
        }
        const auto text = manifest.dump();
        save(output / "manifest.json", text.data(), text.size());
        return 0;
    } catch (const std::exception& error) {
        std::cerr << error.what() << '\n';
        return 1;
    }
}
