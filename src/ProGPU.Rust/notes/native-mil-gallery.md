# Native MIL gallery

The winit and browser examples share one authored MIL scene. The sample writes the original pointer-free command frames from `eng/mil/wpf-mil-protocol.json` and `src/ProGPU.Native/include/progpu_native_mil_commands.generated.hpp`. The Rust channel admits the resources, owns copied bitmap pixels and optional SFNT glyph runs, and publishes the retained scene consumed by the native wgpu renderer.

A gradient-filled path retains its cubic shoreline, arc-shaped hole and smooth stroke joins. The image panel shows a copied bitmap and a repeated tile brush using the same source. The lower panel applies a drop shadow to an isolated local bitmap cache, then clips its output. The renderer exposes cold and warm work metrics and a point query over the original visual owners.

Native drawing uses the authored 960 × 640 logical frame at the current host DPI. The browser canvas and winit surface present the completed attachment at their actual sizes. Sample assets are authored in source. Native and browser execution and performance validation remain for the post-port phase.
