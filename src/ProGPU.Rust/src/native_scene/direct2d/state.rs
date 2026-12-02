use super::*;

/// Coverage policy for ordinary primitives and clips.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
#[repr(u32)]
pub enum Direct2dAntialiasMode {
    /// Apply primitive antialiasing.
    #[default]
    PerPrimitive = 0,
    /// Use aliased coverage.
    Aliased = 1,
}

/// Original antialiasing selection for text draws.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
#[repr(u32)]
pub enum Direct2dTextAntialiasMode {
    /// Use the target's default text coverage policy.
    #[default]
    Default = 0,
    /// Select the original ClearType mode value.
    ClearType = 1,
    /// Select grayscale text coverage.
    Grayscale = 2,
    /// Select aliased text coverage.
    Aliased = 3,
}

/// Original primitive blend selection saved in version 1 state blocks.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
#[repr(u32)]
pub enum Direct2dPrimitiveBlend {
    /// Blend the source over the destination.
    #[default]
    SourceOver = 0,
    /// Copy source coverage and color into the destination.
    Copy = 1,
    /// Select component-wise minimum blending.
    Minimum = 2,
    /// Select additive blending.
    Add = 3,
    /// Select component-wise maximum blending.
    Maximum = 4,
}

/// Coordinate unit selection saved in version 1 state blocks.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
#[repr(u32)]
pub enum Direct2dUnitMode {
    /// Use device-independent units.
    #[default]
    Dips = 0,
    /// Use physical pixels.
    Pixels = 1,
}

/// Transform, coverage options, and application tags for a drawing target.
#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct Direct2dDrawingState {
    /// Coverage selection for geometry primitives.
    pub antialias: Direct2dAntialiasMode,
    /// Coverage selection for text.
    pub text_antialias: Direct2dTextAntialiasMode,
    /// Application tags reported with drawing errors.
    pub tags: [u64; 2],
    /// Maps source drawing coordinates into the target frame.
    pub transform: Affine,
}

/// Version 1 drawing-state description including blend and unit selections.
#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct Direct2dDrawingState1 {
    /// Original transform, antialiasing, and tag state.
    pub drawing: Direct2dDrawingState,
    /// Original primitive blending selection.
    pub blend: Direct2dPrimitiveBlend,
    /// Original coordinate units.
    pub units: Direct2dUnitMode,
}

/// Selected text metadata is retained by identity through state copies.
#[derive(Clone, Debug, PartialEq)]
pub struct Direct2dTextRenderingParameters {
    /// Original text gamma.
    pub gamma: f32,
    /// Original text contrast enhancement value.
    pub enhanced_contrast: f32,
    /// Original ClearType strength value.
    pub cleartype_level: f32,
    /// Original flat/RGB/BGR value.
    pub pixel_geometry: u32,
    /// Original source rendering mode.
    pub rendering_mode: u32,
}

#[derive(Clone, Debug, Default)]
pub(super) struct State {
    pub description: Direct2dDrawingState,
    pub text: Option<Arc<Direct2dTextRenderingParameters>>,
}

#[derive(Debug, Default)]
struct BlockState {
    drawing: Direct2dDrawingState1,
    text: Option<Arc<Direct2dTextRenderingParameters>>,
}

/// Reusable snapshot of drawing state and selected text parameters.
#[derive(Clone, Debug)]
pub struct Direct2dDrawingStateBlock {
    factory: Direct2dFactory,
    state: Arc<Mutex<BlockState>>,
}

impl Direct2dFactory {
    /// Create a state block from the base drawing-state description.
    pub fn create_drawing_state_block(
        &self,
        description: Option<Direct2dDrawingState>,
        text: Option<Arc<Direct2dTextRenderingParameters>>,
    ) -> Direct2dResult<Direct2dDrawingStateBlock> {
        self.create_drawing_state_block1(
            Some(Direct2dDrawingState1 {
                drawing: description.unwrap_or_default(),
                ..Default::default()
            }),
            text,
        )
    }

    /// Create a state block from the extended drawing-state description.
    pub fn create_drawing_state_block1(
        &self,
        description: Option<Direct2dDrawingState1>,
        text: Option<Arc<Direct2dTextRenderingParameters>>,
    ) -> Direct2dResult<Direct2dDrawingStateBlock> {
        let drawing = description.unwrap_or_default();
        if !finite_transform(drawing.drawing.transform) {
            return Err(D::InvalidArgument);
        }
        Ok(Direct2dDrawingStateBlock {
            factory: self.clone(),
            state: Arc::new(Mutex::new(BlockState { drawing, text })),
        })
    }
}

impl Direct2dDrawingStateBlock {
    /// Borrow the factory that owns the state block.
    pub fn factory(&self) -> &Direct2dFactory {
        &self.factory
    }

    /// Read the base drawing-state description in this block.
    pub fn description(&self) -> Direct2dResult<Direct2dDrawingState> {
        Ok(locked(&self.state)?.drawing.drawing)
    }

    /// Read the extended drawing-state description in this block.
    pub fn description1(&self) -> Direct2dResult<Direct2dDrawingState1> {
        Ok(locked(&self.state)?.drawing)
    }

    /// Replace the base description while preserving the extended selections.
    pub fn set_description(&self, description: Direct2dDrawingState) -> Direct2dResult<()> {
        if !finite_transform(description.transform) {
            return Err(D::InvalidArgument);
        }
        locked(&self.state)?.drawing.drawing = description;
        Ok(())
    }

    /// Replace the extended drawing-state description.
    pub fn set_description1(&self, description: Direct2dDrawingState1) -> Direct2dResult<()> {
        if !finite_transform(description.drawing.transform) {
            return Err(D::InvalidArgument);
        }
        locked(&self.state)?.drawing = description;
        Ok(())
    }

    /// Clone the selected text parameters retained by the block.
    pub fn text_rendering_parameters(
        &self,
    ) -> Direct2dResult<Option<Arc<Direct2dTextRenderingParameters>>> {
        Ok(locked(&self.state)?.text.clone())
    }

    /// Replace the selected text parameters retained by the block.
    pub fn set_text_rendering_parameters(
        &self,
        parameters: Option<Arc<Direct2dTextRenderingParameters>>,
    ) -> Direct2dResult<()> {
        locked(&self.state)?.text = parameters;
        Ok(())
    }
}

impl Direct2dRenderTarget {
    /// Read the target's current base drawing state.
    pub fn drawing_state(&self) -> Direct2dResult<Direct2dDrawingState> {
        Ok(locked(&self.recorder)?.state.description)
    }

    /// Set the transform for subsequent drawing operations.
    pub fn set_transform(&self, transform: Affine) -> Direct2dResult<()> {
        let mut recorder = locked(&self.recorder)?;
        recorder.reject_glyph_mutation()?;
        if !finite_transform(transform) {
            return recorder.latch(D::InvalidArgument);
        }
        recorder.state.description.transform = transform;
        Ok(())
    }

    /// Set the ordinary primitive and clip coverage selection.
    pub fn set_antialias_mode(&self, antialias: Direct2dAntialiasMode) -> Direct2dResult<()> {
        locked(&self.recorder)?.state.description.antialias = antialias;
        Ok(())
    }

    /// Set the text coverage selection for subsequent draws.
    pub fn set_text_antialias_mode(
        &self,
        antialias: Direct2dTextAntialiasMode,
    ) -> Direct2dResult<()> {
        locked(&self.recorder)?.state.description.text_antialias = antialias;
        Ok(())
    }

    /// Set the application tags attached to later drawing errors.
    pub fn set_tags(&self, tags: [u64; 2]) -> Direct2dResult<()> {
        let mut recorder = locked(&self.recorder)?;
        recorder.reject_glyph_mutation()?;
        recorder.state.description.tags = tags;
        Ok(())
    }

    /// Clone the text rendering parameters currently selected on the target.
    pub fn text_rendering_parameters(
        &self,
    ) -> Direct2dResult<Option<Arc<Direct2dTextRenderingParameters>>> {
        Ok(locked(&self.recorder)?.state.text.clone())
    }

    /// Select text rendering parameters for later glyph draws.
    pub fn set_text_rendering_parameters(
        &self,
        parameters: Option<Arc<Direct2dTextRenderingParameters>>,
    ) -> Direct2dResult<()> {
        let mut recorder = locked(&self.recorder)?;
        if recorder.glyph_prepared {
            return recorder.latch(D::WrongState);
        }
        recorder.state.text = parameters;
        Ok(())
    }

    /// Copy the target's base drawing state and text parameters into the block.
    pub fn save_drawing_state(&self, block: &Direct2dDrawingStateBlock) -> Direct2dResult<()> {
        let current = locked(&self.recorder)?.state.clone();
        let mut state = locked(&block.state)?;
        state.drawing.drawing = current.description;
        state.text = current.text;
        Ok(())
    }

    /// Restore the target's base drawing state and text parameters from the block.
    pub fn restore_drawing_state(&self, block: &Direct2dDrawingStateBlock) -> Direct2dResult<()> {
        let (description, text) = {
            let state = locked(&block.state)?;
            (state.drawing.drawing, state.text.clone())
        };
        let mut recorder = locked(&self.recorder)?;
        recorder.reject_glyph_mutation()?;
        recorder.state = State { description, text };
        Ok(())
    }
}
