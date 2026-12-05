//! Original Viewport3D focus, navigation and selection gesture state.

use super::{Camera, CameraControlUpdate, CameraNavigation, CameraNavigationKey};

/// Original bounded freehand point inventory.
pub const MAXIMUM_LASSO_POINT_COUNT: usize = 4096;
const CLICK_DRAG_THRESHOLD_SQUARED: f32 = 16.0;
const LASSO_SAMPLE_DISTANCE_SQUARED: f32 = 1.0;

/// Actual currently pressed buttons in the original pointer event.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct Viewport3DPointerButtons {
    /// Primary button, selected before other buttons when pressed together.
    pub left: bool,
    /// Secondary button begins panning.
    pub right: bool,
    /// Middle button begins panning.
    pub middle: bool,
}

/// Original host modifier state at the actual event.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct Viewport3DModifiers {
    /// Actual Control state.
    pub control: bool,
    /// Actual Alt state.
    pub alt: bool,
    /// Actual Shift state.
    pub shift: bool,
}

/// Original navigation and selection keys after platform key translation.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Viewport3DKey {
    /// Left arrow.
    Left,
    /// Right arrow.
    Right,
    /// Up arrow.
    Up,
    /// Down arrow.
    Down,
    /// Left navigation alias.
    A,
    /// Right navigation alias.
    D,
    /// Up navigation alias.
    W,
    /// Down navigation alias.
    S,
    /// Zoom in.
    PageUp,
    /// Zoom out.
    PageDown,
    /// Zoom-in alias.
    Q,
    /// Zoom-out alias.
    E,
    /// Current selection-mode or subobject-cycle key.
    Space,
    /// Another host key, outside this control's handled inventory.
    Other,
}

/// Actual pointer capture operation for the host to apply.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub enum Viewport3DPointerCapture {
    /// Keep the current ownership.
    #[default]
    None,
    /// Capture the viewport's current pointer.
    Capture,
    /// Release the active viewport capture.
    Release,
}

/// Original projected selection semantics.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub enum Viewport3DRegionSelectionMode {
    /// Require containment.
    Window,
    /// Accept intersecting selections.
    #[default]
    Crossing,
    /// Use the open freehand fence.
    Fence,
}

/// One stationary primary click and its original release modifiers.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct Viewport3DClick {
    /// Actual release position.
    pub position: [f32; 2],
    /// Original Control, Alt and Shift state.
    pub modifiers: Viewport3DModifiers,
}

/// Synchronous arbitration of the first proven primary movement.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct Viewport3DSelectionDragStarting {
    /// Original pointer press position.
    pub origin: [f32; 2],
    /// First position beyond the original drag threshold.
    pub position: [f32; 2],
}

/// Original completed region geometry borrowing the actual event buffer.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct Viewport3DRegionSelection<'a> {
    /// Original press position.
    pub origin: [f32; 2],
    /// Original release position.
    pub position: [f32; 2],
    /// Final original selection mode.
    pub mode: Viewport3DRegionSelectionMode,
    /// Whether this was the original freehand route.
    pub is_lasso: bool,
    /// A later point replaced the fixed buffer's last slot.
    pub was_truncated: bool,
    /// Two rectangle corners or ordered lasso samples. A lasso closes
    /// implicitly in Window and Crossing modes.
    pub points: &'a [[f32; 2]],
    /// Original Control state on release.
    pub control: bool,
}

/// Current source region overlay geometry for the host's actual theme pen.
#[derive(Clone, Copy, Debug, PartialEq)]
pub enum Viewport3DSelectionPreview<'a> {
    /// Original x/y/width/height and direction-selected window/crossing mode.
    Rectangle {
        /// Actual preview x/y/width/height in the viewport.
        bounds: [f32; 4],
        /// Original left-to-right or right-to-left meaning.
        mode: Viewport3DRegionSelectionMode,
    },
    /// Actual ordered sampled points. Close the preview only when requested.
    Lasso {
        /// Original ordered samples from the bounded input buffer.
        points: &'a [[f32; 2]],
        /// Original mode, including any Space cycles.
        mode: Viewport3DRegionSelectionMode,
        /// Paint an implicit last-to-first segment when selected.
        close: bool,
    },
}

/// Routed-event result and actual visual work requested by this event.
#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct Viewport3DInputOutcome<'a> {
    /// Original wrapper should mark this event handled.
    pub handled: bool,
    /// Focus the actual viewport before applying its capture request.
    pub request_focus: bool,
    /// Original capture or release action for this viewport.
    pub capture: Viewport3DPointerCapture,
    /// Actual property-change and visual-invalidation counts.
    pub update: CameraControlUpdate,
    /// Stationary primary release selection.
    pub click: Option<Viewport3DClick>,
    /// Original Ctrl+Space request uses the last selected drag position.
    pub subobject_cycle: Option<[f32; 2]>,
    /// Completed region valid while handling this synchronous outcome.
    pub region: Option<Viewport3DRegionSelection<'a>>,
}

#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
enum Drag {
    #[default]
    Idle,
    PendingPrimary,
    Orbit,
    Pan,
    Selection,
}

struct Region {
    current: [f32; 2],
    points: Box<[[f32; 2]]>,
    count: usize,
    truncated: bool,
    lasso: bool,
    mode: Viewport3DRegionSelectionMode,
}

impl Default for Region {
    fn default() -> Self {
        Self {
            current: [0.0; 2],
            points: vec![[0.0; 2]; MAXIMUM_LASSO_POINT_COUNT].into_boxed_slice(),
            count: 0,
            truncated: false,
            lasso: false,
            mode: Default::default(),
        }
    }
}

impl Region {
    fn add(&mut self, point: [f32; 2], force: bool) {
        if self.count > 0 {
            let previous = self.points[self.count - 1];
            if previous == point
                || (!force && distance_squared(previous, point) < LASSO_SAMPLE_DISTANCE_SQUARED)
            {
                return;
            }
        }
        if self.count == self.points.len() {
            self.truncated = true;
            self.points[self.count - 1] = point;
        } else {
            self.points[self.count] = point;
            self.count += 1;
        }
    }
}

/// Original Viewport3D input state. Device hosts supply their actual event
/// coordinates, enablement and focus, and apply the returned capture commands.
#[derive(Default)]
pub struct Viewport3DInput {
    navigation: CameraNavigation,
    drag: Drag,
    origin: [f32; 2],
    last_pointer: [f32; 2],
    click_candidate: bool,
    region: Region,
}

impl Viewport3DInput {
    /// Read the current original navigation state.
    pub fn navigation(&self) -> &CameraNavigation {
        &self.navigation
    }

    /// Invalidate navigation after an actual external camera or owner change.
    pub fn camera_changed(&mut self) -> CameraControlUpdate {
        self.navigation.camera_changed();
        CameraControlUpdate {
            camera_changes: 0,
            viewport_invalidations: 1,
        }
    }

    /// Select primary orbit/selection, shifted/orthographic pan, or secondary
    /// pan from the original actual button state.
    pub fn pointer_pressed(
        &mut self,
        camera: &Camera,
        position: [f32; 2],
        buttons: Viewport3DPointerButtons,
        shift: bool,
        enabled: bool,
    ) -> Viewport3DInputOutcome<'static> {
        if !enabled {
            return Default::default();
        }
        let mut outcome = Viewport3DInputOutcome {
            handled: true,
            request_focus: true,
            ..Default::default()
        };
        self.region.count = 0;
        if buttons.left {
            self.initialize(camera);
            self.origin = position;
            self.region.current = position;
            self.region.truncated = false;
            self.click_candidate = true;
            self.drag = if shift || matches!(camera, Camera::Orthographic(_)) {
                Drag::Pan
            } else {
                Drag::PendingPrimary
            };
        } else if buttons.right || buttons.middle {
            self.initialize(camera);
            self.click_candidate = false;
            self.drag = Drag::Pan;
        } else {
            self.click_candidate = false;
            if matches!(self.drag, Drag::PendingPrimary | Drag::Selection) {
                self.drag = Drag::Idle;
            }
            return outcome;
        }
        self.last_pointer = position;
        outcome.capture = Viewport3DPointerCapture::Capture;
        outcome
    }

    /// Apply ordered pointer movement. The host can claim the first threshold
    /// crossing synchronously for rectangular or freehand selection.
    pub fn pointer_moved(
        &mut self,
        camera: &mut Camera,
        position: [f32; 2],
        enabled: bool,
        use_lasso_selection: bool,
        select_region: impl FnOnce(Viewport3DSelectionDragStarting) -> bool,
    ) -> Viewport3DInputOutcome<'static> {
        if !enabled {
            return Default::default();
        }
        let mut outcome = Viewport3DInputOutcome::default();
        let exceeds_threshold =
            distance_squared(position, self.origin) > CLICK_DRAG_THRESHOLD_SQUARED;
        if self.drag == Drag::PendingPrimary && exceeds_threshold {
            self.click_candidate = false;
            if select_region(Viewport3DSelectionDragStarting {
                origin: self.origin,
                position,
            }) {
                self.drag = Drag::Selection;
                self.region.current = position;
                self.region.lasso = use_lasso_selection;
                self.region.mode = directional_mode(self.origin, position);
                self.region.count = 0;
                self.region.truncated = false;
                if self.region.lasso {
                    self.region.add(self.origin, true);
                    self.region.add(position, true);
                }
                outcome.update.viewport_invalidations = 1;
            } else {
                self.drag = Drag::Orbit;
                self.last_pointer = self.origin;
            }
        } else if exceeds_threshold {
            self.click_candidate = false;
        }
        match self.drag {
            Drag::Selection => {
                self.region.current = position;
                if self.region.lasso {
                    self.region.add(position, false);
                }
                outcome.update.viewport_invalidations += 1;
            }
            Drag::Orbit | Drag::Pan => {
                let delta = difference(position, self.last_pointer);
                self.last_pointer = position;
                outcome.update = if self.drag == Drag::Orbit {
                    self.navigation.orbit(camera, delta)
                } else {
                    self.navigation.pan(camera, delta)
                };
            }
            Drag::Idle | Drag::PendingPrimary => return outcome,
        }
        outcome.handled = true;
        outcome
    }

    /// Finish an enabled gesture. The region's points borrow the original
    /// bounded storage for the returned outcome's synchronous lifetime.
    pub fn pointer_released(
        &mut self,
        position: [f32; 2],
        modifiers: Viewport3DModifiers,
        enabled: bool,
    ) -> Viewport3DInputOutcome<'_> {
        if !enabled {
            return Default::default();
        }
        let click = self.click_candidate
            && distance_squared(position, self.origin) <= CLICK_DRAG_THRESHOLD_SQUARED;
        let drag = std::mem::take(&mut self.drag);
        self.click_candidate = false;
        let mut outcome = Viewport3DInputOutcome {
            handled: true,
            click: click.then_some(Viewport3DClick {
                position,
                modifiers,
            }),
            ..Default::default()
        };
        if drag != Drag::Idle {
            outcome.capture = Viewport3DPointerCapture::Release;
        }
        if drag == Drag::Selection {
            if self.region.lasso {
                self.region.add(position, true);
            } else {
                self.region.points[..2].copy_from_slice(&[self.origin, position]);
                self.region.count = 2;
                self.region.mode = directional_mode(self.origin, position);
            }
            outcome.update.viewport_invalidations = 1;
            outcome.region = Some(Viewport3DRegionSelection {
                origin: self.origin,
                position,
                mode: self.region.mode,
                is_lasso: self.region.lasso,
                was_truncated: self.region.truncated,
                points: &self.region.points[..self.region.count],
                control: modifiers.control,
            });
        }
        outcome
    }

    /// Original pointer cancellation or lost capture. The actual host already
    /// owns cancellation, and the remaining gesture preview is invalidated.
    pub fn pointer_cancelled(&mut self) -> CameraControlUpdate {
        self.drag = Drag::Idle;
        self.click_candidate = false;
        self.region.count = 0;
        self.region.truncated = false;
        CameraControlUpdate {
            camera_changes: 0,
            viewport_invalidations: 1,
        }
    }

    /// Original sign-only wheel route when the viewport is enabled.
    pub fn pointer_wheel(
        &mut self,
        camera: &mut Camera,
        delta: f32,
        enabled: bool,
    ) -> Viewport3DInputOutcome<'static> {
        if !enabled {
            return Default::default();
        }
        Viewport3DInputOutcome {
            handled: true,
            update: self.navigation.wheel(camera, delta),
            ..Default::default()
        }
    }

    /// Apply the original navigation keys and the lasso/subobject Space rules.
    pub fn key_down(
        &mut self,
        camera: &mut Camera,
        key: Viewport3DKey,
        modifiers: Viewport3DModifiers,
        enabled: bool,
        focused: bool,
    ) -> Viewport3DInputOutcome<'static> {
        if !enabled || !focused {
            return Default::default();
        }
        let mut result = Viewport3DInputOutcome {
            handled: true,
            ..Default::default()
        };
        if key == Viewport3DKey::Space {
            if self.drag == Drag::Selection && self.region.lasso {
                self.region.mode = match self.region.mode {
                    Viewport3DRegionSelectionMode::Crossing => {
                        Viewport3DRegionSelectionMode::Window
                    }
                    Viewport3DRegionSelectionMode::Window => Viewport3DRegionSelectionMode::Fence,
                    Viewport3DRegionSelectionMode::Fence => Viewport3DRegionSelectionMode::Crossing,
                };
                result.update.viewport_invalidations = 1;
                return result;
            }
            if self.drag != Drag::Selection && modifiers.control {
                result.subobject_cycle = Some(self.last_pointer);
                return result;
            }
        }
        self.initialize(camera);
        let key = match key {
            Viewport3DKey::Left | Viewport3DKey::A => CameraNavigationKey::Left,
            Viewport3DKey::Right | Viewport3DKey::D => CameraNavigationKey::Right,
            Viewport3DKey::Up | Viewport3DKey::W => CameraNavigationKey::Up,
            Viewport3DKey::Down | Viewport3DKey::S => CameraNavigationKey::Down,
            Viewport3DKey::PageUp | Viewport3DKey::Q => CameraNavigationKey::ZoomIn,
            Viewport3DKey::PageDown | Viewport3DKey::E => CameraNavigationKey::ZoomOut,
            Viewport3DKey::Space | Viewport3DKey::Other => return Default::default(),
        };
        result.update = self.navigation.key(camera, key, modifiers.shift);
        result
    }

    /// Current actual preview geometry, with original lasso closure policy.
    pub fn selection_preview(&self) -> Option<Viewport3DSelectionPreview<'_>> {
        if self.drag != Drag::Selection {
            return None;
        }
        if self.region.lasso {
            Some(Viewport3DSelectionPreview::Lasso {
                points: &self.region.points[..self.region.count],
                mode: self.region.mode,
                close: self.region.mode != Viewport3DRegionSelectionMode::Fence
                    && self.region.count > 2,
            })
        } else {
            let current = self.region.current;
            let [width, height] = difference(current, self.origin).map(f32::abs);
            Some(Viewport3DSelectionPreview::Rectangle {
                bounds: [
                    self.origin[0].min(current[0]),
                    self.origin[1].min(current[1]),
                    width,
                    height,
                ],
                mode: directional_mode(self.origin, current),
            })
        }
    }

    fn initialize(&mut self, camera: &Camera) {
        if !self.navigation.is_initialized() {
            self.navigation.initialize(camera.projection());
        }
    }
}

fn difference(left: [f32; 2], right: [f32; 2]) -> [f32; 2] {
    [left[0] - right[0], left[1] - right[1]]
}

fn distance_squared(left: [f32; 2], right: [f32; 2]) -> f32 {
    let [x, y] = difference(left, right);
    x * x + y * y
}

fn directional_mode(origin: [f32; 2], current: [f32; 2]) -> Viewport3DRegionSelectionMode {
    if current[0] >= origin[0] {
        Viewport3DRegionSelectionMode::Window
    } else {
        Viewport3DRegionSelectionMode::Crossing
    }
}
