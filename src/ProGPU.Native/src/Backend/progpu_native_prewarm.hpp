#pragma once

#include "progpu_native_pipeline_key.hpp"

#include <vector>

struct progpu_native_engine;

namespace progpu::native::execution {

// Makes the pipelines of the key's family that the key's recipe names, on an
// engine of the prewarm (its own engine on the worker thread), so that they
// are in the device store before a host's first draw needs them. False for a
// family the prewarm cannot make from a key: the host's first draw makes it.
bool prewarm_family(progpu_native_engine& engine, const pipeline_key& key);

// What the prewarm makes for a host with no record: the families the census
// found in the first frames of ordinary content (docs/native/pipelines.md).
std::vector<pipeline_key> common_prewarm_keys();

} // namespace progpu::native::execution
