import init, { create_renderer, decode_simple_glyph, decode_glyph_outline, decode_cff_outline, normalize_font_variation, item_variation_values, decode_cff2_outline, decode_variation_runs, interpolate_gvar_deltas, decode_gvar_metadata, apply_gvar_simple, gvar_component_metrics, horizontal_font_metrics, design_font_advance, vertical_font_metrics, simple_font_run, simple_font_advances, unicode_properties, script_properties, decode_unicode_utf8, decode_unicode_utf16, resolve_bidi_utf16, segment_graphemes_utf16, managed_grapheme_utf16, managed_prepare_text, managed_script_actions, grapheme_starts_utf16, resolve_line_breaks_utf16, normalize_utf16, normalize_utf16_profile, normalization_plan_lookup, layout_table_query, layout_digest_query, select_layout, select_layout_feature, select_managed_layout, managed_context_query, apply_gsub, apply_managed_gsub, managed_feature_query, apply_managed_stage, apply_managed_gpos, apply_managed_positioning, managed_variation_instance, managed_font_names, managed_font_state, managed_font_mapping, gdef_blocklisted } from './pkg/progpu.js';
const canvas = document.querySelector('canvas');
const status = document.querySelector('#status');
const errors = [];
window.addEventListener('unhandledrejection', e => errors.push(String(e.reason)));
window.progpuReady = (async () => {
  await init();
  if (!navigator.gpu) throw new Error('WebGPU is required');
  const dimensions = () => ({ width: Math.round(canvas.clientWidth * devicePixelRatio),
    height: Math.round(canvas.clientHeight * devicePixelRatio), dpi: devicePixelRatio });
  let size = dimensions();
  const renderer = await create_renderer(canvas, size.width, size.height, size.dpi);
  if (new URLSearchParams(location.search).get('scene') === 'materials') {
    renderer.select_material_scene(true);
    await renderer.resize(size.width, size.height, size.dpi);
  }
  if (new URLSearchParams(location.search).get('scene') === 'images') {
    renderer.select_image_scene(true);
    await renderer.resize(size.width, size.height, size.dpi);
  }
  if (new URLSearchParams(location.search).get('scene') === 'masks') {
    renderer.select_mask_scene(true);
    await renderer.resize(size.width, size.height, size.dpi);
  }
  if (new URLSearchParams(location.search).get('scene') === 'effects') {
    renderer.select_effect_scene(true);
    await renderer.resize(size.width, size.height, size.dpi);
  }
  if (new URLSearchParams(location.search).get('scene') === 'layers') {
    renderer.select_layer_scene(true);
    await renderer.resize(size.width, size.height, size.dpi);
  }
  if (new URLSearchParams(location.search).get('scene') === 'clears') {
    renderer.select_clear_scene(true);
    await renderer.resize(size.width, size.height, size.dpi);
  }
  if (new URLSearchParams(location.search).get('scene') === 'axis-clips') {
    renderer.select_axis_clip_scene(true);
    await renderer.resize(size.width, size.height, size.dpi);
  }
  if (new URLSearchParams(location.search).get('scene') === 'retained-aa') {
    renderer.select_retained_aa_scene(true);
    await renderer.resize(size.width, size.height, size.dpi);
  }
  if (new URLSearchParams(location.search).get('scene') === 'image-effects') {
    renderer.select_image_effect_scene(true);
    await renderer.resize(size.width, size.height, size.dpi);
  }
  if (new URLSearchParams(location.search).get('scene') === 'materialized-masks') {
    renderer.select_materialized_mask_scene(true);
    await renderer.resize(size.width, size.height, size.dpi);
  }
  if (new URLSearchParams(location.search).get('scene') === 'path-programs') {
    renderer.select_path_program_scene(true);
    await renderer.resize(size.width, size.height, size.dpi);
  }
  if (new URLSearchParams(location.search).get('scene') === 'compositor') {
    renderer.select_compositor_scene(true);
    await renderer.resize(size.width, size.height, size.dpi);
  }
  if (new URLSearchParams(location.search).get('scene') === 'shader-effects') {
    renderer.select_shader_effect_scene(true);
    await renderer.resize(size.width, size.height, size.dpi);
  }
  if (new URLSearchParams(location.search).get('scene') === 'managed-shaders') {
    renderer.select_managed_shader_scene(true);
    await renderer.resize(size.width, size.height, size.dpi);
  }
  if (new URLSearchParams(location.search).get('scene') === 'color-filters') {
    renderer.select_color_filter_scene(true);
    await renderer.resize(size.width, size.height, size.dpi);
  }
  if (new URLSearchParams(location.search).get('scene') === 'image-filters') {
    renderer.select_image_filter_scene(true);
    await renderer.resize(size.width, size.height, size.dpi);
  }
  if (new URLSearchParams(location.search).get('scene') === 'series') {
    renderer.select_series_scene(true);
    await renderer.resize(size.width, size.height, size.dpi);
  }
  if (new URLSearchParams(location.search).get('scene') === 'static-dxf') {
    renderer.select_static_dxf_scene(true);
    await renderer.resize(size.width, size.height, size.dpi);
  }
  if (new URLSearchParams(location.search).get('scene') === 'archives') {
    renderer.select_archive_scene(true);
    await renderer.resize(size.width, size.height, size.dpi);
  }
  if (new URLSearchParams(location.search).get('scene') === 'backdrop-blends') {
    renderer.select_backdrop_blend_scene(true);
    await renderer.resize(size.width, size.height, size.dpi);
  }
  if (new URLSearchParams(location.search).get('scene') === 'visuals') {
    renderer.select_visual_scene(true);
    await renderer.resize(size.width, size.height, size.dpi);
  }
  if (new URLSearchParams(location.search).get('scene') === 'native-direct') {
    renderer.select_native_direct(true);
    await renderer.resize(size.width, size.height, size.dpi);
  }
  if (new URLSearchParams(location.search).get('scene') === 'native-scene') {
    renderer.select_native_scene(true);
    await renderer.resize(size.width, size.height, size.dpi);
  }
  if (new URLSearchParams(location.search).get('scene') === 'mesh3d') {
    renderer.select_mesh3d_scene(true);
    await renderer.resize(size.width, size.height, size.dpi);
  }
  if (new URLSearchParams(location.search).get('scene') === 'meshes') {
    renderer.select_mesh_scene(true);
    await renderer.resize(size.width, size.height, size.dpi);
  }
  if (new URLSearchParams(location.search).get('scene') === 'path-effects') {
    renderer.select_path_effect_scene(true);
    await renderer.resize(size.width, size.height, size.dpi);
  }
  if (new URLSearchParams(location.search).get('scene') === 'cached-pictures') {
    renderer.select_cached_picture_scene(true);
    await renderer.resize(size.width, size.height, size.dpi);
  }
  if (new URLSearchParams(location.search).get('scene') === 'owned-shaders') {
    renderer.select_owned_shader_scene(true);
    await renderer.resize(size.width, size.height, size.dpi);
  }
  // Serialize mutable WASM borrows across asynchronous preparation and tests.
  let tail = Promise.resolve();
  const exclusive = action => {
    const next = tail.then(action);
    tail = next.catch(e => { errors.push(String(e)); status.textContent = String(e); });
    return next;
  };
  document.querySelector('#text-font').addEventListener('change', event => {
    const file = event.target.files[0];
    if (!file) return;
    exclusive(async () => {
      renderer.load_text_scene(new Uint8Array(await file.arrayBuffer()), 0);
      const selectedScene = new URLSearchParams(location.search).get('scene');
      if (selectedScene === 'static-dxf') renderer.select_static_dxf_scene(true);
      if (selectedScene === 'archives') renderer.select_archive_scene(true);
      if (selectedScene === 'native-scene') renderer.select_native_scene(true);
      if (selectedScene === 'native-direct') renderer.select_native_direct(true);
      const next = dimensions();
      await renderer.resize(next.width, next.height, next.dpi);
      size = next;
    }).catch(() => {}); // The serialized queue reports errors in the status line.
  });
  let stopped = false;
  async function frame() {
    if (stopped) return;
    await exclusive(async () => {
      const next = dimensions();
      if (next.width !== size.width || next.height !== size.height || next.dpi !== size.dpi) {
        await renderer.resize(next.width, next.height, next.dpi);
        size = next;
      }
      await renderer.render_native_scene();
      await renderer.render_native_direct();
      renderer.draw();
      const m = renderer.metrics();
      status.textContent = m.nativeDirect
        ? `${m.width} × ${m.height} · six direct families · ${m.directDraws} content draws · ${m.directSubmissions} submissions · ${m.directCacheHits} cache hits`
        : m.nativeScene
        ? `${m.width} × ${m.height} · native: ${m.nativeDraws} draws · ${m.nativeComputePasses} compute passes · ${m.nativeSubmissions} submissions · ${m.nativeCacheHits} cache hits`
        : `${m.width} × ${m.height} · ${m.draws} draws · ${m.glyphInstances} glyphs · ${m.pathRasters} paths · ${m.materialBrushes} materials`;
    });
    requestAnimationFrame(frame);
  }
  requestAnimationFrame(frame);
  window.addEventListener('pagehide', () => { stopped = true; });
  // Drain entered JavaScript work, then submit a final frame with an explicit
  // queue-completion signal. The host awaits that signal before compositor capture.
  const pause = () => { stopped = true; return exclusive(async () => { await renderer.render_native_scene(); await renderer.render_native_direct(); return renderer.begin_capture(); }); };
  return { renderer, exclusive, errors, dimensions, pause, decode_simple_glyph, decode_glyph_outline, decode_cff_outline, normalize_font_variation, item_variation_values, decode_cff2_outline, decode_variation_runs, interpolate_gvar_deltas, decode_gvar_metadata, apply_gvar_simple, gvar_component_metrics, horizontal_font_metrics, design_font_advance, vertical_font_metrics, simple_font_run, simple_font_advances, unicode_properties, script_properties, decode_unicode_utf8, decode_unicode_utf16, resolve_bidi_utf16, segment_graphemes_utf16, managed_grapheme_utf16, managed_prepare_text, managed_script_actions, grapheme_starts_utf16, resolve_line_breaks_utf16, normalize_utf16, normalize_utf16_profile, normalization_plan_lookup, layout_table_query, layout_digest_query, select_layout, select_layout_feature, select_managed_layout, managed_context_query, apply_gsub, apply_managed_gsub, managed_feature_query, apply_managed_stage, apply_managed_gpos, apply_managed_positioning, managed_variation_instance, managed_font_names, managed_font_state, managed_font_mapping, gdef_blocklisted };
})();
window.progpuReady.catch(e => { status.textContent = String(e); });
