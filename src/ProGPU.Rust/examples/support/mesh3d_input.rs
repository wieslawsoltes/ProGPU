//! Native event routing for the retained Mesh3D gallery.

use super::mesh3d_sample::{VIEWPORT_COUNT, viewport_bounds, viewport_camera};
use progpu::{
    Error,
    mesh3d::{
        Camera, Viewport3DInput, Viewport3DKey, Viewport3DModifiers, Viewport3DPointerButtons,
        Viewport3DPointerCapture,
    },
    scene::Scene,
};
use winit::{
    event::{ElementState, MouseButton, MouseScrollDelta, WindowEvent},
    keyboard::{KeyCode, PhysicalKey},
    window::Window,
};

pub(super) struct MeshInput {
    cameras: [Camera; VIEWPORT_COUNT],
    input: [Viewport3DInput; VIEWPORT_COUNT],
    scene: Option<Scene>,
    dirty: bool,
    cursor: Option<[f32; 2]>,
    modifiers: Viewport3DModifiers,
    buttons: Viewport3DPointerButtons,
    focused: bool,
    active: Option<usize>,
    captured: Option<usize>,
}

impl Default for MeshInput {
    fn default() -> Self {
        Self {
            cameras: std::array::from_fn(viewport_camera),
            input: std::array::from_fn(|_| Viewport3DInput::default()),
            scene: None,
            dirty: false,
            cursor: None,
            modifiers: Default::default(),
            buttons: Default::default(),
            focused: false,
            active: None,
            captured: None,
        }
    }
}

impl MeshInput {
    pub fn own_scene(&mut self, scene: &mut Scene) -> Result<(), Error> {
        for (index, camera) in self.cameras.iter().enumerate() {
            scene.set_mesh3d_camera(index, camera)?;
        }
        self.scene = Some(scene.clone());
        self.dirty = false;
        Ok(())
    }

    pub fn take_redraw(&mut self) -> Option<&Scene> {
        let dirty = std::mem::take(&mut self.dirty);
        self.scene.as_ref().filter(|_| dirty)
    }

    pub fn event(&mut self, event: &WindowEvent, window: &Window) -> Result<(), Error> {
        match event {
            WindowEvent::Focused(focused) => {
                self.focused = *focused;
                if !*focused {
                    if let Some(index) = self.captured.take() {
                        self.input[index].pointer_cancelled();
                    }
                    self.buttons = Default::default();
                    self.modifiers = Default::default();
                }
            }
            WindowEvent::CursorMoved { position, .. } => {
                let position = position.to_logical::<f64>(window.scale_factor());
                let position = [position.x as f32, position.y as f32];
                self.cursor = Some(position);
                if let Some(index) = self.captured {
                    let result = self.input[index].pointer_moved(
                        &mut self.cameras[index],
                        local(index, position),
                        true,
                        false,
                        |_| false,
                    );
                    self.changed(index, result.update.viewport_invalidations, window)?;
                }
            }
            WindowEvent::CursorLeft { .. } if self.captured.is_none() => self.cursor = None,
            WindowEvent::ModifiersChanged(modifiers) => {
                let state = modifiers.state();
                self.modifiers = Viewport3DModifiers {
                    control: state.control_key(),
                    alt: state.alt_key(),
                    shift: state.shift_key(),
                };
            }
            WindowEvent::MouseInput { state, button, .. } => {
                let pressed = *state == ElementState::Pressed;
                match button {
                    MouseButton::Left => self.buttons.left = pressed,
                    MouseButton::Right => self.buttons.right = pressed,
                    MouseButton::Middle => self.buttons.middle = pressed,
                    _ => return Ok(()),
                }
                let Some(position) = self.cursor else {
                    return Ok(());
                };
                let index = self.captured.or_else(|| viewport_at(position));
                let Some(index) = index else {
                    if pressed {
                        self.active = None;
                    }
                    return Ok(());
                };
                if pressed {
                    let result = self.input[index].pointer_pressed(
                        &self.cameras[index],
                        local(index, position),
                        self.buttons,
                        self.modifiers.shift,
                        true,
                    );
                    if result.request_focus {
                        self.active = Some(index);
                        window.focus_window();
                    }
                    if result.capture == Viewport3DPointerCapture::Capture {
                        // Route the actual winit drag stream to its press owner.
                        self.captured = Some(index);
                    }
                } else {
                    let result = self.input[index].pointer_released(
                        local(index, position),
                        self.modifiers,
                        true,
                    );
                    if result.capture == Viewport3DPointerCapture::Release {
                        self.captured = None;
                    }
                }
            }
            WindowEvent::MouseWheel { delta, .. } => {
                let index = self.captured.or_else(|| self.cursor.and_then(viewport_at));
                if let Some(index) = index {
                    let delta = match delta {
                        MouseScrollDelta::LineDelta(_, y) => *y,
                        MouseScrollDelta::PixelDelta(position) => position.y as f32,
                    };
                    let result =
                        self.input[index].pointer_wheel(&mut self.cameras[index], delta, true);
                    self.changed(index, result.update.viewport_invalidations, window)?;
                }
            }
            WindowEvent::KeyboardInput { event, .. } if event.state == ElementState::Pressed => {
                if let Some(index) = self.active {
                    let result = self.input[index].key_down(
                        &mut self.cameras[index],
                        key(event.physical_key),
                        self.modifiers,
                        true,
                        self.focused,
                    );
                    self.changed(index, result.update.viewport_invalidations, window)?;
                }
            }
            _ => {}
        }
        Ok(())
    }

    fn changed(&mut self, index: usize, invalidations: u32, window: &Window) -> Result<(), Error> {
        if invalidations > 0
            && let Some(scene) = &mut self.scene
        {
            scene.set_mesh3d_camera(index, &self.cameras[index])?;
            self.dirty = true;
            window.request_redraw();
        }
        Ok(())
    }
}

fn viewport_at([x, y]: [f32; 2]) -> Option<usize> {
    (0..VIEWPORT_COUNT).find(|&index| {
        let [left, top, width, height] = viewport_bounds(index);
        x >= left && y >= top && x < left + width && y < top + height
    })
}

fn local(index: usize, [x, y]: [f32; 2]) -> [f32; 2] {
    let [left, top, _, _] = viewport_bounds(index);
    [x - left, y - top]
}

fn key(key: PhysicalKey) -> Viewport3DKey {
    match key {
        PhysicalKey::Code(KeyCode::ArrowLeft) => Viewport3DKey::Left,
        PhysicalKey::Code(KeyCode::ArrowRight) => Viewport3DKey::Right,
        PhysicalKey::Code(KeyCode::ArrowUp) => Viewport3DKey::Up,
        PhysicalKey::Code(KeyCode::ArrowDown) => Viewport3DKey::Down,
        PhysicalKey::Code(KeyCode::KeyA) => Viewport3DKey::A,
        PhysicalKey::Code(KeyCode::KeyD) => Viewport3DKey::D,
        PhysicalKey::Code(KeyCode::KeyW) => Viewport3DKey::W,
        PhysicalKey::Code(KeyCode::KeyS) => Viewport3DKey::S,
        PhysicalKey::Code(KeyCode::PageUp) => Viewport3DKey::PageUp,
        PhysicalKey::Code(KeyCode::PageDown) => Viewport3DKey::PageDown,
        PhysicalKey::Code(KeyCode::KeyQ) => Viewport3DKey::Q,
        PhysicalKey::Code(KeyCode::KeyE) => Viewport3DKey::E,
        PhysicalKey::Code(KeyCode::Space) => Viewport3DKey::Space,
        _ => Viewport3DKey::Other,
    }
}
