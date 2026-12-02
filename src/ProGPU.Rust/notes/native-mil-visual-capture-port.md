# Native MIL visual capture in Rust

The owned channel uses its original source records to build retained scenes for
WPF drawings and visuals. The scene compiler shares source packet parsing,
resource identity, geometry, text, gradients and image production across root
replay and privately captured pictures.

| Source family | Rust production route |
|---|---|
| Bitmap and media | Copied RGBA rows and same-device external views have separate owners. Images retain their exact source sizes, per-axis DPI, generations and original selected views. |
| Sampled brushes | TileBrush preserves viewbox and viewport mapping, stretch, alignment, opacity and original transforms. Full-source owned bitmaps use the addressed sampler. Other repeated tiles rasterize one retained page with an independent composite frame. |
| DrawingImage and DrawingBrush | The owned drawing dependency remains typed even for explicit empty content. Placement uses original or inferred source bounds, and the transformed destination clip is shared by the retained render and source hit routes. |
| BitmapCache and BitmapCacheBrush | The local cache captures source content under the original resource identity rules. Raw sampler capture consumes source primary scales, live texture caps, the selected cache policy and its independent texture frame. Null, proven empty and zero-scale sources realize a transparent texel after source preflight. |
| Built-in filters and ShaderEffect | Layer preparation retains independent source and final coverage. Before-effect opacity, spatial masks, original shader parameters and explicit sampler pictures remain owned through scene publication. Source affine placement uses the observed per-visual float pushes and distinct physical capture and output frames. |
| Hinted source batches | Resource imports, ordered native packets and existing font checks share an unpublished candidate. The original source and selected occurrences survive batch retirement. |

Each detached picture uses private builder resources and clip prefixes while
retaining active-resource guards and the actual target frame. The parent
recovers its builder and prefixes on both success and failure. Ordinary cache
and tile targets retain their actual local transforms and GPU dependencies
through the existing native scene renderer.

Implementation was authored without builds or runtime checks here. Original
source, fixture, pixel, performance, browser and package gates remain pending.
