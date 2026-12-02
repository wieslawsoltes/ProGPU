import init, { create_renderer, decode_simple_glyph, decode_glyph_outline, decode_cff_outline, normalize_font_variation, item_variation_values, decode_cff2_outline, decode_variation_runs, interpolate_gvar_deltas, decode_gvar_metadata, apply_gvar_simple, gvar_component_metrics, horizontal_font_metrics, design_font_advance, vertical_font_metrics, simple_font_run, simple_font_advances, unicode_properties, script_properties, decode_unicode_utf8, decode_unicode_utf16, resolve_bidi_utf16, segment_graphemes_utf16, managed_grapheme_utf16, managed_prepare_text, managed_script_actions, grapheme_starts_utf16, resolve_line_breaks_utf16, normalize_utf16, normalize_utf16_profile, normalization_plan_lookup, layout_table_query, layout_digest_query, select_layout, select_layout_feature, select_managed_layout, managed_context_query, apply_gsub, apply_managed_gsub, managed_feature_query, apply_managed_stage, apply_managed_gpos, apply_managed_positioning, managed_variation_instance, managed_font_names, managed_font_state, managed_font_mapping, gdef_blocklisted } from './pkg/progpu.js';
const canvas = document.querySelector('canvas');
const status = document.querySelector('#status');
const errors = [];
const reportError = error => {
  errors.push(String(error));
  status.textContent = String(error);
};
window.addEventListener('unhandledrejection', e => errors.push(String(e.reason)));

function installMesh3DInput(canvas, input) {
  // Match the synchronous action returned by BrowserMeshInput.
  const HANDLED = 1, FOCUS = 2, CAPTURE = 4, RELEASE = 8;
  const buttonMask = [1, 4, 2]; // DOM button indices: primary, auxiliary, secondary.
  const listeners = new AbortController();
  let capturedPointer = null;
  canvas.tabIndex = 0;
  canvas.style.touchAction = 'none';
  canvas.setAttribute('aria-label', 'ProGPU Mesh3D camera viewports');

  function position(event) {
    const bounds = canvas.getBoundingClientRect();
    if (!bounds.width || !bounds.height) return null;
    return [
      (event.clientX - bounds.left) * canvas.clientWidth / bounds.width,
      (event.clientY - bounds.top) * canvas.clientHeight / bounds.height,
    ];
  }
  function modifiers(event) {
    return (event.shiftKey ? 1 : 0) | (event.ctrlKey ? 2 : 0) | (event.altKey ? 4 : 0);
  }
  function release(pointer) {
    if (capturedPointer !== pointer) return;
    capturedPointer = null;
    if (canvas.hasPointerCapture(pointer)) canvas.releasePointerCapture(pointer);
  }
  function blur() {
    input.blur();
    if (capturedPointer !== null) release(capturedPointer);
  }
  function listen(target, type, handle, options) {
    target.addEventListener(type, event => {
      try {
        handle(event);
      } catch (error) {
        blur();
        reportError(error);
      }
    }, { signal: listeners.signal, ...options });
  }
  function button(event, pressed) {
    const point = position(event);
    if (!point) return;
    const pointer = event.pointerId;
    const action = input.pointer_button(pointer, ...point, pressed, event.buttons & 7, modifiers(event));
    if (action & FOCUS) canvas.focus({ preventScroll: true });
    if (action & CAPTURE) {
      try {
        // The browser must acquire capture during this actual pointer event.
        if (!canvas.hasPointerCapture(pointer)) canvas.setPointerCapture(pointer);
        if (canvas.hasPointerCapture(pointer)) {
          capturedPointer = pointer;
        } else {
          input.cancel_pointer(pointer);
          release(pointer);
        }
      } catch (error) {
        input.cancel_pointer(pointer);
        release(pointer);
        if (error.name !== 'NotFoundError' && error.name !== 'InvalidStateError') throw error;
      }
    }
    if (action & RELEASE) release(pointer);
    if (action & HANDLED) event.preventDefault();
  }

  const otherPointer = event => capturedPointer !== null && capturedPointer !== event.pointerId;
  listen(canvas, 'pointerdown', event => {
    if (buttonMask[event.button] && !otherPointer(event)) button(event, true);
  });
  listen(canvas, 'pointermove', event => {
    if (otherPointer(event)) return;
    const changed = buttonMask[event.button];
    // Chorded buttons arrive as pointermove between the first press and last release.
    if (changed) {
      button(event, (event.buttons & changed) !== 0);
      return;
    }
    if (capturedPointer !== event.pointerId) return;
    const point = position(event);
    if (point && input.pointer_moved(event.pointerId, ...point)) event.preventDefault();
  });
  listen(canvas, 'pointerup', event => {
    if (buttonMask[event.button] && !otherPointer(event)) button(event, false);
  });
  function cancel(event) {
    input.cancel_pointer(event.pointerId);
    release(event.pointerId);
  }
  listen(canvas, 'pointercancel', cancel);
  listen(canvas, 'lostpointercapture', cancel);
  listen(canvas, 'blur', blur);
  listen(window, 'blur', blur);
  listen(window, 'wheel', event => {
    if (capturedPointer === null && event.target !== canvas) return;
    const point = position(event);
    if (point && input.pointer_wheel(...point, -event.deltaY)) event.preventDefault();
  }, { passive: false });
  listen(canvas, 'keydown', event => {
    const focused = document.hasFocus() && document.activeElement === canvas;
    if (input.key_down(event.code, modifiers(event), focused)) event.preventDefault();
  });
  listen(canvas, 'contextmenu', event => {
    const point = position(event);
    if (point && input.contains(...point)) event.preventDefault();
  });
  return {
    blur,
    dispose() {
      listeners.abort();
      blur();
      input.free();
    },
  };
}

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
  const nativeMil = new URLSearchParams(location.search).get('scene') === 'native-mil';
  if (nativeMil) {
    renderer.select_native_mil(true);
    await renderer.resize(size.width, size.height, size.dpi);
  }
  const mesh3d = new URLSearchParams(location.search).get('scene') === 'mesh3d';
  let mesh3dInput;
  if (mesh3d) {
    renderer.select_mesh3d_scene(true);
    await renderer.resize(size.width, size.height, size.dpi);
    mesh3dInput = installMesh3DInput(canvas, renderer.mesh3d_input());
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
    tail = next.catch(reportError);
    return next;
  };
  document.querySelector('#text-font').addEventListener('change', event => {
    const file = event.target.files[0];
    if (!file) return;
    exclusive(async () => {
      const bytes = new Uint8Array(await file.arrayBuffer());
      mesh3dInput?.blur();
      renderer.load_text_scene(bytes, 0);
      const selectedScene = new URLSearchParams(location.search).get('scene');
      if (selectedScene === 'static-dxf') renderer.select_static_dxf_scene(true);
      if (selectedScene === 'archives') renderer.select_archive_scene(true);
      if (selectedScene === 'native-scene') renderer.select_native_scene(true);
      if (selectedScene === 'native-direct') renderer.select_native_direct(true);
      if (selectedScene === 'native-mil') renderer.select_native_mil(true);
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
        if (!next.width || !next.height) mesh3dInput?.blur();
        await renderer.resize(next.width, next.height, next.dpi);
        size = next;
      }
      await renderer.render_native_scene();
      await renderer.render_native_direct();
      if (nativeMil) await renderer.render_native_mil();
      if (mesh3d) await renderer.render_mesh3d_scene();
      renderer.draw();
      const m = renderer.metrics();
      status.textContent = m.nativeMil
        ? `${m.width} × ${m.height} · MIL: ${m.milVisuals} visuals · ${m.milDraws} draws · ${m.milSubmissions} submissions`
        : m.nativeDirect
        ? `${m.width} × ${m.height} · six direct families · ${m.directDraws} content draws · ${m.directSubmissions} submissions · ${m.directCacheHits} cache hits`
        : m.nativeScene
        ? `${m.width} × ${m.height} · native: ${m.nativeDraws} draws · ${m.nativeComputePasses} compute passes · ${m.nativeSubmissions} submissions · ${m.nativeCacheHits} cache hits`
        : `${m.width} × ${m.height} · ${m.draws} draws · ${m.glyphInstances} glyphs · ${m.pathRasters} paths · ${m.materialBrushes} materials`;
    });
    requestAnimationFrame(frame);
  }
  requestAnimationFrame(frame);
  window.addEventListener('pagehide', () => {
    stopped = true;
    mesh3dInput?.dispose();
  }, { once: true });
  // Drain entered JavaScript work, then submit a final frame with an explicit
  // queue-completion signal. The host awaits that signal before compositor capture.
  const pause = () => {
    stopped = true;
    return exclusive(async () => {
      await renderer.render_native_scene();
      await renderer.render_native_direct();
      if (nativeMil) await renderer.render_native_mil();
      if (mesh3d) await renderer.render_mesh3d_scene();
      return renderer.begin_capture();
    });
  };
  return { renderer, exclusive, errors, dimensions, pause, decode_simple_glyph, decode_glyph_outline, decode_cff_outline, normalize_font_variation, item_variation_values, decode_cff2_outline, decode_variation_runs, interpolate_gvar_deltas, decode_gvar_metadata, apply_gvar_simple, gvar_component_metrics, horizontal_font_metrics, design_font_advance, vertical_font_metrics, simple_font_run, simple_font_advances, unicode_properties, script_properties, decode_unicode_utf8, decode_unicode_utf16, resolve_bidi_utf16, segment_graphemes_utf16, managed_grapheme_utf16, managed_prepare_text, managed_script_actions, grapheme_starts_utf16, resolve_line_breaks_utf16, normalize_utf16, normalize_utf16_profile, normalization_plan_lookup, layout_table_query, layout_digest_query, select_layout, select_layout_feature, select_managed_layout, managed_context_query, apply_gsub, apply_managed_gsub, managed_feature_query, apply_managed_stage, apply_managed_gpos, apply_managed_positioning, managed_variation_instance, managed_font_names, managed_font_state, managed_font_mapping, gdef_blocklisted };
})();
window.progpuReady.catch(e => { status.textContent = String(e); });
