# `progpu-core`

Foundational analytic geometry, 56-byte canonical GPU vertex ABI (`VectorVertex`), affine transforms, quad mesh recorder, and core error types for [ProGPU](https://github.com/wieslawsoltes/ProGPU).

This leaf crate has zero GPU, font, image, or XML dependencies so downstream tools, serializers, and rendering backends can share ProGPU's exact binary vertex layout and analytic quad expansion directly.
