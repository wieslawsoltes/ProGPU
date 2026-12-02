use super::*;

#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
#[repr(u32)]
pub enum Direct2dAntialiasMode {
    #[default]
    PerPrimitive = 0,
    Aliased = 1,
}

#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
#[repr(u32)]
pub enum Direct2dTextAntialiasMode {
    #[default]
    Default = 0,
    ClearType = 1,
    Grayscale = 2,
    Aliased = 3,
}

#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
#[repr(u32)]
pub enum Direct2dPrimitiveBlend {
    #[default]
    SourceOver = 0,
    Copy = 1,
    Minimum = 2,
    Add = 3,
    Maximum = 4,
}

#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
#[repr(u32)]
pub enum Direct2dUnitMode {
    #[default]
    Dips = 0,
    Pixels = 1,
}

#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct Direct2dDrawingState {
    pub antialias: Direct2dAntialiasMode,
    pub text_antialias: Direct2dTextAntialiasMode,
    pub tags: [u64; 2],
    pub transform: Affine,
}

#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct Direct2dDrawingState1 {
    pub drawing: Direct2dDrawingState,
    pub blend: Direct2dPrimitiveBlend,
    pub units: Direct2dUnitMode,
}

/// Selected text metadata is retained by identity through state copies.
#[derive(Clone, Debug, PartialEq)]
pub struct Direct2dTextRenderingParameters {
    pub gamma: f32,
    pub enhanced_contrast: f32,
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

#[derive(Clone, Debug)]
pub struct Direct2dDrawingStateBlock {
    factory: Direct2dFactory,
    state: Arc<Mutex<BlockState>>,
}

impl Direct2dFactory {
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
    pub fn factory(&self) -> &Direct2dFactory {
        &self.factory
    }

    pub fn description(&self) -> Direct2dResult<Direct2dDrawingState> {
        Ok(locked(&self.state)?.drawing.drawing)
    }

    pub fn description1(&self) -> Direct2dResult<Direct2dDrawingState1> {
        Ok(locked(&self.state)?.drawing)
    }

    pub fn set_description(&self, description: Direct2dDrawingState) -> Direct2dResult<()> {
        if !finite_transform(description.transform) {
            return Err(D::InvalidArgument);
        }
        locked(&self.state)?.drawing.drawing = description;
        Ok(())
    }

    pub fn set_description1(&self, description: Direct2dDrawingState1) -> Direct2dResult<()> {
        if !finite_transform(description.drawing.transform) {
            return Err(D::InvalidArgument);
        }
        locked(&self.state)?.drawing = description;
        Ok(())
    }

    pub fn text_rendering_parameters(
        &self,
    ) -> Direct2dResult<Option<Arc<Direct2dTextRenderingParameters>>> {
        Ok(locked(&self.state)?.text.clone())
    }

    pub fn set_text_rendering_parameters(
        &self,
        parameters: Option<Arc<Direct2dTextRenderingParameters>>,
    ) -> Direct2dResult<()> {
        locked(&self.state)?.text = parameters;
        Ok(())
    }
}

impl Direct2dRenderTarget {
    pub fn drawing_state(&self) -> Direct2dResult<Direct2dDrawingState> {
        Ok(locked(&self.recorder)?.state.description)
    }

    pub fn set_transform(&self, transform: Affine) -> Direct2dResult<()> {
        let mut recorder = locked(&self.recorder)?;
        recorder.reject_glyph_mutation()?;
        if !finite_transform(transform) {
            return recorder.latch(D::InvalidArgument);
        }
        recorder.state.description.transform = transform;
        Ok(())
    }

    pub fn set_antialias_mode(&self, antialias: Direct2dAntialiasMode) -> Direct2dResult<()> {
        locked(&self.recorder)?.state.description.antialias = antialias;
        Ok(())
    }

    pub fn set_text_antialias_mode(
        &self,
        antialias: Direct2dTextAntialiasMode,
    ) -> Direct2dResult<()> {
        locked(&self.recorder)?.state.description.text_antialias = antialias;
        Ok(())
    }

    pub fn set_tags(&self, tags: [u64; 2]) -> Direct2dResult<()> {
        let mut recorder = locked(&self.recorder)?;
        recorder.reject_glyph_mutation()?;
        recorder.state.description.tags = tags;
        Ok(())
    }

    pub fn text_rendering_parameters(
        &self,
    ) -> Direct2dResult<Option<Arc<Direct2dTextRenderingParameters>>> {
        Ok(locked(&self.recorder)?.state.text.clone())
    }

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

    pub fn save_drawing_state(&self, block: &Direct2dDrawingStateBlock) -> Direct2dResult<()> {
        let current = locked(&self.recorder)?.state.clone();
        let mut state = locked(&block.state)?;
        state.drawing.drawing = current.description;
        state.text = current.text;
        Ok(())
    }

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
