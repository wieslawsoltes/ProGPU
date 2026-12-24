# `progpu-raytracing`

Multi-tier ray tracing engine extracted from [ProGPU](https://github.com/wieslawsoltes/ProGPU):

- **Hardware Ray Tracing Pipelines** (`wgpu 31`, `EXPERIMENTAL_RAY_TRACING_PIPELINES`, optional shader execution reordering)
- **Hardware Inline Ray Queries** (`EXPERIMENTAL_RAY_QUERY`, optional vertex return)
- **Portable Compute SAH-BVH** (standard WebGPU compute shader path tracer)
- **Deterministic CPU SAH-BVH Reference** (zero GPU dependencies with default features)

Enable the `gpu` feature to compile `wgpu 31` acceleration structures, ray tracing pipelines, and `RayTracingRenderer`.
