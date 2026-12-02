#include "progpu_native_browser_c.h"

#include "progpu_native.h"
#include "progpu_native_browser_bridge.h"

#include <cstdlib>
#include <new>

struct progpu_native_browser_canvas {
    uint32_t target_id = 0U;
    uint32_t native_format = PROGPU_NATIVE_TEXTURE_FORMAT_BGRA8_UNORM;
    uintptr_t texture = 0U;
    uintptr_t view = 0U;
};

uintptr_t progpu_native_browser_imported_device(void) {
    return progpu_native_browser_bridge_device();
}

uintptr_t progpu_native_browser_device_queue(uintptr_t /*device*/) {
    return progpu_native_browser_bridge_queue();
}

int progpu_native_browser_canvas_create(
    uintptr_t device,
    const char* selector,
    uint32_t native_format,
    progpu_native_browser_canvas** canvas) {
    if (canvas == nullptr) {
        return 0;
    }
    *canvas = nullptr;
    if (device == 0U || selector == nullptr || selector[0] == '\0') {
        return 0;
    }
    if (native_format != PROGPU_NATIVE_TEXTURE_FORMAT_RGBA8_UNORM &&
        native_format != PROGPU_NATIVE_TEXTURE_FORMAT_BGRA8_UNORM) {
        return 0;
    }
    auto* created = new (std::nothrow) progpu_native_browser_canvas{};
    if (created == nullptr) {
        return 0;
    }
    // Parse numeric target id when selector is "#<id>" or "<id>", else default to 1.
    const char* p = selector;
    if (*p == '#') {
        ++p;
    }
    char* end = nullptr;
    const unsigned long parsed = std::strtoul(p, &end, 10);
    created->target_id = (end != p && parsed != 0UL) ? static_cast<uint32_t>(parsed) : 1U;
    created->native_format = native_format;
    *canvas = created;
    return 1;
}

void progpu_native_browser_canvas_destroy(progpu_native_browser_canvas* canvas) {
    if (canvas == nullptr) {
        return;
    }
    if (canvas->texture != 0U || canvas->view != 0U) {
        progpu_native_browser_bridge_end_frame(canvas->target_id, canvas->texture, canvas->view);
    }
    delete canvas;
}

int progpu_native_browser_canvas_begin_frame(
    progpu_native_browser_canvas* canvas,
    uint32_t width,
    uint32_t height,
    uintptr_t* view) {
    if (view != nullptr) {
        *view = 0U;
    }
    if (canvas == nullptr || view == nullptr || width == 0U || height == 0U ||
        canvas->texture != 0U) {
        return 0;
    }
    if (!progpu_native_browser_bridge_begin_frame(
            canvas->target_id,
            width,
            height,
            canvas->native_format,
            &canvas->texture,
            &canvas->view)) {
        return 0;
    }
    *view = canvas->view;
    return 1;
}

void progpu_native_browser_canvas_end_frame(progpu_native_browser_canvas* canvas) {
    if (canvas != nullptr && (canvas->texture != 0U || canvas->view != 0U)) {
        progpu_native_browser_bridge_end_frame(canvas->target_id, canvas->texture, canvas->view);
        canvas->texture = 0U;
        canvas->view = 0U;
    }
}
