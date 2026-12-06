// Algorithm: Single-draw instanced path raster coverage scatter from packed staging u32 words into an R8 atlas.
// Time complexity: O(1) per vertex and per atlas texel fragment.
// Space complexity: O(1) per invocation.
// Each instance is one raster: a quad over its texels of the atlas, whose
// fragments read their byte of the staging buffer, as a buffer-to-texture copy
// of the raster's rows reads it. A texel center lies in exactly one quad, and an
// R8 unorm target stores b / 255 as b.
struct ScatterRaster {
    atlas_x: u32,
    atlas_y: u32,
    width: u32,
    height: u32,
    offset: u32,
    row_bytes: u32,
    atlas_size: u32,
    reserved: u32,
};

@group(0) @binding(0) var<storage, read> coverage: array<u32>;
@group(0) @binding(1) var<storage, read> rasters: array<ScatterRaster>;

struct ScatterVertex {
    @builtin(position) position: vec4<f32>,
    @location(0) @interpolate(flat) raster: u32,
};

@vertex
fn vs_scatter(@builtin(vertex_index) vertex: u32, @builtin(instance_index) instance: u32) -> ScatterVertex {
    var corners = array<vec2<f32>, 6>(vec2<f32>(0.0, 0.0), vec2<f32>(1.0, 0.0), vec2<f32>(0.0, 1.0),
        vec2<f32>(0.0, 1.0), vec2<f32>(1.0, 0.0), vec2<f32>(1.0, 1.0));
    let raster = rasters[instance];
    let texel = vec2<f32>(f32(raster.atlas_x), f32(raster.atlas_y)) +
        corners[vertex] * vec2<f32>(f32(raster.width), f32(raster.height));
    let size = f32(raster.atlas_size);
    var output: ScatterVertex;
    output.position = vec4<f32>(texel.x / size * 2.0 - 1.0, 1.0 - texel.y / size * 2.0, 0.0, 1.0);
    output.raster = instance;
    return output;
}

@fragment
fn fs_scatter(input: ScatterVertex) -> @location(0) vec4<f32> {
    let raster = rasters[input.raster];
    let x = u32(input.position.x) - raster.atlas_x;
    let y = u32(input.position.y) - raster.atlas_y;
    let at = raster.offset + y * raster.row_bytes + x;
    let value = (coverage[at >> 2u] >> ((at & 3u) * 8u)) & 255u;
    return vec4<f32>(f32(value) / 255.0, 0.0, 0.0, 1.0);
}
