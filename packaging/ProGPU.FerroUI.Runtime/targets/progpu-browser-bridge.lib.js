// Emscripten JS library bridging ProGPU's browser WebGPU/WebGL2 binary packet stream
// (`progpu_native_browser_bridge.cpp` + `ferroui-progpu`) to `globalThis.__ferrouiProGpuBridge`
// with direct zero-copy `HEAPU8` access and zero `wasm-bindgen` dependency.
mergeInto(LibraryManager.library, {
  progpu_browser_submit_packet: function (targetId, data, length) {
    var bridge = globalThis.__ferrouiProGpuBridge;
    if (!bridge || typeof bridge.submitPacket !== 'function') {
      return 0;
    }
    return bridge.submitPacket(targetId >>> 0, data >>> 0, length >>> 0, HEAPU8) ? 1 : 0;
  },
  progpu_browser_write_buffer: function (handle, offsetLo, offsetHi, data, size) {
    var bridge = globalThis.__ferrouiProGpuBridge;
    if (!bridge || typeof bridge.writeBuffer !== 'function') {
      return 0;
    }
    var offset = (offsetLo >>> 0) + (offsetHi >>> 0) * 0x100000000;
    return bridge.writeBuffer(handle >>> 0, offset, data >>> 0, size >>> 0, HEAPU8) ? 1 : 0;
  },
  progpu_browser_js_is_ready: function () {
    var bridge = globalThis.__ferrouiProGpuBridge;
    return (bridge && typeof bridge.isReady === 'function' && bridge.isReady()) ? 1 : 0;
  },
  progpu_browser_js_preferred_format: function () {
    var bridge = globalThis.__ferrouiProGpuBridge;
    if (bridge && typeof bridge.preferredFormat === 'function') {
      return bridge.preferredFormat() >>> 0;
    }
    return 2; // PROGPU_NATIVE_TEXTURE_FORMAT_BGRA8_UNORM
  },
  progpu_browser_js_max_texture_dim_2d: function () {
    var bridge = globalThis.__ferrouiProGpuBridge;
    return (bridge && typeof bridge.maxTextureDimension2D === 'function')
      ? (bridge.maxTextureDimension2D() >>> 0)
      : 8192;
  },
  progpu_browser_js_max_buffer_mb: function () {
    var bridge = globalThis.__ferrouiProGpuBridge;
    return (bridge && typeof bridge.maxBufferSizeMB === 'function')
      ? (bridge.maxBufferSizeMB() >>> 0)
      : 256;
  },
  progpu_browser_js_max_storage_mb: function () {
    var bridge = globalThis.__ferrouiProGpuBridge;
    return (bridge && typeof bridge.maxStorageBindingMB === 'function')
      ? (bridge.maxStorageBindingMB() >>> 0)
      : 128;
  },
  progpu_browser_js_max_bind_groups: function () {
    var bridge = globalThis.__ferrouiProGpuBridge;
    return (bridge && typeof bridge.maxBindGroups === 'function')
      ? (bridge.maxBindGroups() >>> 0)
      : 4;
  },
  progpu_browser_js_supports_compute: function () {
    var bridge = globalThis.__ferrouiProGpuBridge;
    return (bridge && typeof bridge.supportsCompute === 'function' && !bridge.supportsCompute()) ? 0 : 1;
  },
  progpu_browser_js_supports_external_texture: function () {
    var bridge = globalThis.__ferrouiProGpuBridge;
    if (bridge && typeof bridge.supportsExternalTexture === 'function') {
      return bridge.supportsExternalTexture() ? 1 : 0;
    }
    return globalThis.__progpuBrowserSupportsExternalTexture ? 1 : 0;
  },
  progpu_browser_read_texture_rgba8: function (textureHandle, width, height, dstPtr) {
    var bridge = globalThis.__ferrouiProGpuBridge;
    if (!bridge || typeof bridge.readTextureRgba8 !== 'function') {
      return 0;
    }
    return bridge.readTextureRgba8(textureHandle >>> 0, width >>> 0, height >>> 0, dstPtr >>> 0, HEAPU8) ? 1 : 0;
  },
  progpu_browser_js_is_device_lost: function () {
    var bridge = globalThis.__ferrouiProGpuBridge;
    return (bridge && typeof bridge.isDeviceLost === 'function' && bridge.isDeviceLost()) ? 1 : 0;
  },
  progpu_browser_js_is_fallback_adapter: function () {
    var bridge = globalThis.__ferrouiProGpuBridge;
    return (bridge && typeof bridge.isFallbackAdapter === 'function' && bridge.isFallbackAdapter()) ? 1 : 0;
  },
  progpu_browser_js_pending_async_pipeline_count: function () {
    var bridge = globalThis.__ferrouiProGpuBridge;
    return (bridge && typeof bridge.pendingAsyncPipelineCount === 'function')
      ? (bridge.pendingAsyncPipelineCount() >>> 0)
      : 0;
  }
});
