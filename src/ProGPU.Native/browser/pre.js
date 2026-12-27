Module.preRun = Module.preRun || [];
Module.preRun.push(function () {
  const dependency = "progpu-native-webgpu-device";
  let dependencyReleased = false;
  const releaseDependency = () => {
    if (!dependencyReleased) {
      dependencyReleased = true;
      removeRunDependency(dependency);
    }
  };
  addRunDependency(dependency);
  const params = new URLSearchParams(window.location.search);
  const requestedBackend = (params.get("progpuBackend") || params.get("backend") || "").toLowerCase();
  const forceWebGL2 = requestedBackend === "webgl2" || requestedBackend === "webgl";
  const acquireDevice = async () => {
    if (!forceWebGL2 && navigator.gpu) {
      try {
        const adapter = await navigator.gpu.requestAdapter({ powerPreference: "high-performance" });
        if (adapter) {
          const device = await adapter.requestDevice();
          if (device) {
            return { device, format: navigator.gpu.getPreferredCanvasFormat(), backend: "webgpu" };
          }
        }
      } catch {
        // Fall through to WebGL2 fallback.
      }
    }
    const { createWebGL2Device } = await import("./progpu-webgl2-backend.js");
    const device = createWebGL2Device({ powerPreference: "high-performance" });
    if (!device) {
      throw new Error("Neither WebGPU nor WebGL2 is available.");
    }
    return { device, format: device.preferredCanvasFormat, backend: "webgl2" };
  };
  acquireDevice()
    .then(({ device, format, backend }) => {
      device.addEventListener("uncapturederror", (event) => {
        console.error(`WebGPU validation error: ${event.error.message}`);
      });
      device.lost.then((info) => {
        if (info.reason !== "destroyed") {
          console.error(
            `WebGPU device lost (${info.reason}): ${info.message}`);
        }
      });
      Module.preinitializedWebGPUDevice = device;
      Module.progpuBrowserCanvasFormat = format;
      document.body.dataset.progpuNativeBackend = backend;
      releaseDependency();
    })
    .catch((error) => {
      document.body.dataset.progpuNative = "failed";
      document.body.dataset.progpuNativeError = String(error);
      releaseDependency();
    });
});
