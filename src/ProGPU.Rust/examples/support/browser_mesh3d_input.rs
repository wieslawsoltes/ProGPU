//! Browser event routing for the shared retained Mesh3D gallery.

use super::mesh3d_sample::{VIEWPORT_COUNT, viewport_bounds, viewport_camera};
use progpu::{
    Error,
    mesh3d::{
        Camera, Viewport3DInput, Viewport3DInputOutcome, Viewport3DKey, Viewport3DModifiers,
        Viewport3DPointerButtons, Viewport3DPointerCapture,
    },
    scene::Scene,
};
use std::{cell::RefCell, rc::Rc};
use wasm_bindgen::prelude::*;

// Synchronous action bits consumed by the browser's real DOM event handler.
const HANDLED: u32 = 1;
const FOCUS: u32 = 2;
const CAPTURE: u32 = 4;
const RELEASE: u32 = 8;

struct Capture {
    pointer: i32,
    viewport: usize,
}

struct State {
    cameras: [Camera; VIEWPORT_COUNT],
    input: [Viewport3DInput; VIEWPORT_COUNT],
    source: Option<Scene>,
    active: Option<usize>,
    captured: Option<Capture>,
    revision: u64,
    prepared_revision: u64,
}

/// DOM input remains synchronous while the renderer awaits WebGPU preparation.
#[wasm_bindgen]
#[derive(Clone)]
pub struct BrowserMeshInput {
    state: Rc<RefCell<State>>,
}

impl BrowserMeshInput {
    pub(super) fn new() -> Self {
        Self {
            state: Rc::new(RefCell::new(State {
                cameras: std::array::from_fn(viewport_camera),
                input: std::array::from_fn(|_| Viewport3DInput::default()),
                source: None,
                active: None,
                captured: None,
                revision: 0,
                prepared_revision: 0,
            })),
        }
    }

    pub(super) fn stage_scene(&self, source: &mut Scene) -> Result<u64, Error> {
        let state = self.state.borrow();
        state.apply_cameras(source)?;
        Ok(state.revision)
    }

    pub(super) fn publish_scene(&self, mut source: Scene, prepared: u64) -> Result<(), Error> {
        let mut state = self.state.borrow_mut();
        if state.revision != prepared {
            // A DOM event arrived while the replacement target was being prepared.
            state.apply_cameras(&mut source)?;
        }
        state.source = Some(source);
        state.prepared_revision = prepared;
        Ok(())
    }

    pub(super) fn redraw_source(&self) -> Option<(Scene, u64)> {
        let state = self.state.borrow();
        if state.prepared_revision == state.revision {
            return None;
        }
        Some((state.source.as_ref()?.clone(), state.revision))
    }

    pub(super) fn prepared(&self, revision: u64) {
        self.state.borrow_mut().prepared_revision = revision;
    }

    pub(super) fn suspend(&self) {
        let mut state = self.state.borrow_mut();
        state.cancel_capture();
        state.source = None;
    }
}

#[wasm_bindgen]
impl BrowserMeshInput {
    /// Route an actual change in the DOM primary, secondary or auxiliary button state.
    pub fn pointer_button(
        &self,
        pointer: i32,
        x: f32,
        y: f32,
        pressed: bool,
        buttons: u32,
        modifiers: u32,
    ) -> u32 {
        let mut state = self.state.borrow_mut();
        if state.source.is_none()
            || !x.is_finite()
            || !y.is_finite()
            || state
                .captured
                .as_ref()
                .is_some_and(|c| c.pointer != pointer)
        {
            return 0;
        }
        let position = [x, y];
        let Some(index) = state.route(position) else {
            if pressed {
                state.active = None;
            }
            return 0;
        };
        let position = local(index, position);
        if pressed {
            let camera = state.cameras[index];
            let modifiers = decode_modifiers(modifiers);
            let buttons = Viewport3DPointerButtons {
                left: buttons & 1 != 0,
                right: buttons & 2 != 0,
                middle: buttons & 4 != 0,
            };
            let outcome = state.input[index].pointer_pressed(
                &camera,
                position,
                buttons,
                modifiers.shift,
                true,
            );
            if outcome.request_focus {
                state.active = Some(index);
            }
            if outcome.capture == Viewport3DPointerCapture::Capture {
                state.captured = Some(Capture {
                    pointer,
                    viewport: index,
                });
            }
            action(outcome)
        } else {
            let outcome = action(state.input[index].pointer_released(
                position,
                decode_modifiers(modifiers),
                true,
            ));
            if outcome & RELEASE != 0 {
                state.captured = None;
            }
            outcome
        }
    }

    /// Apply captured movement in CSS logical coordinates, including outside the canvas.
    pub fn pointer_moved(&self, pointer: i32, x: f32, y: f32) -> Result<bool, JsValue> {
        let mut state = self.state.borrow_mut();
        let Some(capture) = state.captured.as_ref().filter(|c| c.pointer == pointer) else {
            return Ok(false);
        };
        if !x.is_finite() || !y.is_finite() {
            return Ok(false);
        }
        let index = capture.viewport;
        let mut camera = state.cameras[index];
        let outcome = state.input[index].pointer_moved(
            &mut camera,
            local(index, [x, y]),
            true,
            false,
            |_| false,
        );
        state.changed(index, camera, outcome).map_err(js_error)
    }

    /// Zoom in the captured or hovered viewport with the platform's signed zoom delta.
    pub fn pointer_wheel(&self, x: f32, y: f32, delta: f32) -> Result<bool, JsValue> {
        let mut state = self.state.borrow_mut();
        if state.source.is_none() || !x.is_finite() || !y.is_finite() || !delta.is_finite() {
            return Ok(false);
        }
        let Some(index) = state.route([x, y]) else {
            return Ok(false);
        };
        let mut camera = state.cameras[index];
        let outcome = state.input[index].pointer_wheel(&mut camera, delta, true);
        state.changed(index, camera, outcome).map_err(js_error)
    }

    /// Route a DOM physical key to the active viewport while the canvas has focus.
    pub fn key_down(&self, code: &str, modifiers: u32, focused: bool) -> Result<bool, JsValue> {
        let mut state = self.state.borrow_mut();
        let Some(index) = state.active.filter(|_| state.source.is_some()) else {
            return Ok(false);
        };
        let mut camera = state.cameras[index];
        let outcome = state.input[index].key_down(
            &mut camera,
            key(code),
            decode_modifiers(modifiers),
            true,
            focused,
        );
        state.changed(index, camera, outcome).map_err(js_error)
    }

    /// Cancel only the owner of the actual lost or cancelled DOM pointer.
    pub fn cancel_pointer(&self, pointer: i32) {
        let mut state = self.state.borrow_mut();
        if state
            .captured
            .as_ref()
            .is_some_and(|c| c.pointer == pointer)
        {
            state.cancel_capture();
        }
    }

    /// Focus loss cancels the gesture while leaving the active viewport selected.
    pub fn blur(&self) {
        self.state.borrow_mut().cancel_capture();
    }

    /// Return whether the gallery owns a pointer event at this logical position.
    pub fn contains(&self, x: f32, y: f32) -> bool {
        let state = self.state.borrow();
        state.source.is_some() && state.route([x, y]).is_some()
    }
}

impl State {
    fn route(&self, [x, y]: [f32; 2]) -> Option<usize> {
        self.captured.as_ref().map(|c| c.viewport).or_else(|| {
            (0..VIEWPORT_COUNT).find(|&index| {
                let [left, top, width, height] = viewport_bounds(index);
                x >= left && y >= top && x < left + width && y < top + height
            })
        })
    }

    fn cancel_capture(&mut self) {
        if let Some(capture) = self.captured.take() {
            self.input[capture.viewport].pointer_cancelled();
        }
    }

    fn apply_cameras(&self, source: &mut Scene) -> Result<(), Error> {
        for (index, camera) in self.cameras.iter().enumerate() {
            source.set_mesh3d_camera(index, camera)?;
        }
        Ok(())
    }

    fn changed(
        &mut self,
        index: usize,
        camera: Camera,
        outcome: Viewport3DInputOutcome<'_>,
    ) -> Result<bool, Error> {
        if outcome.update.viewport_invalidations > 0
            && let Some(source) = &mut self.source
        {
            let revision = self.revision.checked_add(1).ok_or(Error::Capacity)?;
            source.set_mesh3d_camera(index, &camera)?;
            self.revision = revision;
            self.cameras[index] = camera;
        }
        Ok(outcome.handled)
    }
}

fn action(outcome: Viewport3DInputOutcome<'_>) -> u32 {
    let capture = match outcome.capture {
        Viewport3DPointerCapture::None => 0,
        Viewport3DPointerCapture::Capture => CAPTURE,
        Viewport3DPointerCapture::Release => RELEASE,
    };
    (u32::from(outcome.handled) * HANDLED) | (u32::from(outcome.request_focus) * FOCUS) | capture
}

fn local(index: usize, [x, y]: [f32; 2]) -> [f32; 2] {
    let [left, top, _, _] = viewport_bounds(index);
    [x - left, y - top]
}

fn decode_modifiers(bits: u32) -> Viewport3DModifiers {
    Viewport3DModifiers {
        shift: bits & 1 != 0,
        control: bits & 2 != 0,
        alt: bits & 4 != 0,
    }
}

fn key(code: &str) -> Viewport3DKey {
    match code {
        "ArrowLeft" => Viewport3DKey::Left,
        "ArrowRight" => Viewport3DKey::Right,
        "ArrowUp" => Viewport3DKey::Up,
        "ArrowDown" => Viewport3DKey::Down,
        "KeyA" => Viewport3DKey::A,
        "KeyD" => Viewport3DKey::D,
        "KeyW" => Viewport3DKey::W,
        "KeyS" => Viewport3DKey::S,
        "PageUp" => Viewport3DKey::PageUp,
        "PageDown" => Viewport3DKey::PageDown,
        "KeyQ" => Viewport3DKey::Q,
        "KeyE" => Viewport3DKey::E,
        "Space" => Viewport3DKey::Space,
        _ => Viewport3DKey::Other,
    }
}

fn js_error(error: Error) -> JsValue {
    JsValue::from_str(&error.to_string())
}
