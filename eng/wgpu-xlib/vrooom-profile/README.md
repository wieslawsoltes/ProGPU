# Dual-Oracle VROOOM Software Vulkan 1.4.369 Profile

This directory pairs with [`../mesa-profile/`](../mesa-profile/README.md) to form
ProGPU's dual software-Vulkan CI oracle on 64-bit Linux (`linux-x64` and `linux-arm64`):

- **Primary fast/sanitizer software Vulkan ICD**: Google VROOOM (`libvulkan_vrooom.so`,
  Vulkan `1.4.369`, `conformanceVersion = 0.0.0.0`, `VK_PHYSICAL_DEVICE_TYPE_CPU`), built
  hermetically by `eng/build-vrooom-linux.sh` from the exact commit pinned in
  `eng/progpu-native-vrooom.version.json`.
- **Secondary CTS reference oracle**: Mesa Lavapipe (`mesa-vulkan-drivers`), preserved so
  VROOOM (`conformanceVersion = 0.0.0.0`) never becomes the sole software Vulkan witness
  or gets relabeled as hardware GPU qualification (`#364`).

## Profiles

1. **`ci-fast` (`--variant release`)**:
   `PROGPU_WGPU_BACKEND=vulkan`, `PROGPU_AVALONIA_SHARE_WGPU_DEVICE=1`,
   `VROOOM_THREADS=4`, `VROOOM_WAVE_WIDTH=64`, `VROOOM_SUPER_TILE=32`,
   `VROOOM_SCREEN_TILE_CACHE_MB=16`, `VROOOM_SHARED_CACHE_MB=16`,
   `VROOOM_SHARED_CACHE_DISCARD_ON_END=1` (72.25 MiB static/pool budget vs 193.0 MiB default).
2. **`ci-hardened` (`--variant hardened`)**:
   Same bounded 4-worker pool budget plus `--features hardened,perfetto,workload-hist` and
   `VROOOM_VERIFY_IR=1` for runtime BDA/AS/texture bounds checks, loop fuel, pointer-leak
   scrubbing, and Cranelift IR verification.

## Usage

```bash
# Run fail-closed control tests
python3 -m unittest discover -s eng/wgpu-xlib/vrooom-profile -p test_controls.py -v

# Verify staged VROOOM ICD and run suites
python3 eng/wgpu-xlib/vrooom-profile/run.py --rid linux-x64 --variant release --suites vulkaninfo,rust,shaping,skcanvas
```

Also includes `wgpu-vulkan14-promoted-features.patch`, the `wgpu#11465` fix ensuring
`wgpu-hal` detects Vulkan 1.1–1.4 core-promoted features via `device_api_version`
rather than legacy extension name strings alone.
