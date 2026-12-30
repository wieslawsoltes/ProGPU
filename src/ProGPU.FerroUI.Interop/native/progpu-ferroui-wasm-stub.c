#include <stdint.h>
#include <stddef.h>

/* Link-safety fallback stub for browser-wasm when ProGPU.FerroUI.Interop is referenced
 * without a statically linked libferroui_host_capi.a native runtime package.
 * Suppressed automatically whenever ProGpuFerroUiWasmNativeSupplied=true. */

const void* ferro_host_get_api(uint32_t abi_version) {
    (void)abi_version;
    return NULL;
}

uint64_t ferro_host_capabilities(void) {
    return 0ULL;
}

void ferro_host_release_any(uint64_t handle) {
    (void)handle;
}

uint32_t ferro_host_last_error_utf8(uint8_t* out_buf, uint32_t capacity) {
    (void)out_buf;
    (void)capacity;
    return 0u;
}
