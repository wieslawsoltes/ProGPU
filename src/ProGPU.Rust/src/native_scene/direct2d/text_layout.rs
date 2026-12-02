//! Portable native DrawText, layout callbacks and inline object replay.
use super::*;

const MAXIMUM_TEXT_LENGTH: usize = 1 << 24;

/// Original code units are carried to the selected provider without transcoding.
#[derive(Clone, Copy, Debug)]
pub enum Direct2dWideText<'a> {
    /// Original 16-bit code units.
    Utf16(&'a [u16]),
    /// Original 32-bit code units.
    Utf32(&'a [u32]),
}

impl Direct2dWideText<'_> {
    fn len(self) -> usize {
        match self {
            Self::Utf16(value) => value.len(),
            Self::Utf32(value) => value.len(),
        }
    }
}

/// Original DrawText option bits, validated at target recording.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct Direct2dDrawTextOptions(pub u32);

impl Direct2dDrawTextOptions {
    /// Use the default text options.
    pub const NONE: Self = Self(0);
    /// Request that the layout provider disable pixel snapping.
    pub const NO_SNAP: Self = Self(1);
    /// Clip the replay to the layout's reported maximum dimensions.
    pub const CLIP: Self = Self(2);
    /// Request color-font drawing, which returns `NotImplemented` on the portable target.
    pub const ENABLE_COLOR_FONT: Self = Self(4);
    /// Supply the original disable-color-bitmap-snapping option bit.
    pub const DISABLE_COLOR_BITMAP_SNAPPING: Self = Self(8);

    fn contains(self, option: Self) -> bool {
        self.0 & option.0 != 0
    }
}

/// The additive portable layout factory selected by the original text format.
pub trait Direct2dTextFormat: Send + Sync {
    /// Query the original portable factory that can build layouts for this format.
    fn query_layout_factory(&self) -> Direct2dSourceInterface<dyn Direct2dTextLayoutFactory>;
}

/// Provider that creates an original text layout from an admitted source format.
pub trait Direct2dTextLayoutFactory: Send + Sync {
    /// Create a layout from the original code units, measuring selection, and requested size.
    fn create_text_layout(
        &self,
        text: Direct2dWideText<'_>,
        maximum_width: f32,
        maximum_height: f32,
        measuring: Direct2dMeasuringMode,
    ) -> Direct2dSourceInterface<dyn Direct2dTextLayout>;
}

/// An actual selected layout producer. Draw synchronously emits the driver's
/// ordered glyphs, decorations and inline objects.
pub trait Direct2dTextLayout: Send + Sync {
    /// Return the original maximum layout width if the provider exposes it.
    fn maximum_width(&self) -> Option<f32>;
    /// Return the original maximum layout height if the provider exposes it.
    fn maximum_height(&self) -> Option<f32>;

    /// Emit the original sequence of drawing callbacks at the supplied origin.
    fn draw(&self, renderer: &Direct2dTextRenderer<'_>, origin: [f32; 2]) -> Direct2dResult<()>;
}

/// Brush selected for glyphs and decorations during a layout callback.
#[derive(Clone, Debug)]
pub enum Direct2dTextBrush {
    /// Use a solid or gradient material brush.
    Brush(Direct2dBrush),
    /// Use a sampled bitmap brush.
    Bitmap(Direct2dBitmapBrush),
}

/// Provider drawing effect that may supply a brush for part of a layout.
pub trait Direct2dTextDrawingEffect: Send + Sync {
    /// Query the effect's original brush interface.
    fn query_brush(&self) -> Direct2dSourceInterface<Direct2dTextBrush>;
}

/// Provider of an inline object's drawing callback.
pub trait Direct2dTextInlineObject: Send + Sync {
    /// Draw the inline object synchronously through the current layout renderer.
    fn draw(
        &self,
        renderer: &Direct2dTextRenderer<'_>,
        origin: [f32; 2],
        sideways: bool,
        right_to_left: bool,
        effect: Option<&dyn Direct2dTextDrawingEffect>,
    ) -> Direct2dResult<()>;
}

/// Geometry of a source underline or strikethrough relative to its baseline.
#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct Direct2dTextDecoration {
    /// Length of the decoration along the baseline.
    pub width: f32,
    /// Thickness of the decoration.
    pub thickness: f32,
    /// Signed perpendicular offset from the baseline.
    pub offset: f32,
}

/// Current live target queries and original ordered drawing operations supplied
/// to the selected layout and its inline objects.
pub struct Direct2dTextRenderer<'a> {
    target: &'a Direct2dRenderTarget,
    default_brush: &'a Direct2dTextBrush,
    disable_pixel_snapping: bool,
}

impl Direct2dTextRenderer<'_> {
    /// Report the layout request's original pixel snapping selection.
    pub fn is_pixel_snapping_disabled(&self) -> bool {
        self.disable_pixel_snapping
    }

    /// Query the live drawing transform of the receiving target.
    pub fn current_transform(&self) -> Direct2dResult<Affine> {
        let transform = self.target.drawing_state()?.transform;
        finite_transform(transform)
            .then_some(transform)
            .ok_or(D::InvalidArgument)
    }

    /// Query the target's horizontal physical scale in pixels per device-independent unit.
    pub fn pixels_per_dip(&self) -> Direct2dResult<f32> {
        let dpi = self.target.dpi()?;
        if !valid_dpi(dpi) {
            return Err(D::InvalidArgument);
        }
        Ok(dpi[0] / 96.0)
    }

    /// Record a glyph run at the supplied baseline using the selected effect brush.
    pub fn draw_glyph_run(
        &self,
        baseline: [f32; 2],
        measuring: Direct2dMeasuringMode,
        run: Direct2dGlyphRun<'_>,
        effect: Option<&dyn Direct2dTextDrawingEffect>,
    ) -> Direct2dResult<()> {
        self.with_brush(effect, |brush| match brush {
            Direct2dTextBrush::Brush(brush) => {
                let _ = self.target.draw_glyph_run(run, baseline, brush, measuring);
            }
            Direct2dTextBrush::Bitmap(brush) => {
                let _ = self
                    .target
                    .draw_glyph_run_with_bitmap_brush(run, baseline, brush, measuring);
            }
        })
    }

    /// Record the supplied underline at the original baseline.
    pub fn draw_underline(
        &self,
        baseline: [f32; 2],
        line: Direct2dTextDecoration,
        effect: Option<&dyn Direct2dTextDrawingEffect>,
    ) -> Direct2dResult<()> {
        self.draw_decoration(baseline, line, effect)
    }

    /// Record the supplied strikethrough at the original baseline.
    pub fn draw_strikethrough(
        &self,
        baseline: [f32; 2],
        line: Direct2dTextDecoration,
        effect: Option<&dyn Direct2dTextDrawingEffect>,
    ) -> Direct2dResult<()> {
        self.draw_decoration(baseline, line, effect)
    }

    /// Execute an inline object's draw callback with its original placement and direction.
    pub fn draw_inline_object(
        &self,
        origin: [f32; 2],
        object: &dyn Direct2dTextInlineObject,
        sideways: i32,
        right_to_left: i32,
        effect: Option<&dyn Direct2dTextDrawingEffect>,
    ) -> Direct2dResult<()> {
        if !origin.into_iter().all(f32::is_finite)
            || !(0..=1).contains(&sideways)
            || !(0..=1).contains(&right_to_left)
        {
            return Err(D::InvalidArgument);
        }
        object.draw(self, origin, sideways != 0, right_to_left != 0, effect)
    }

    fn draw_decoration(
        &self,
        [x, y]: [f32; 2],
        line: Direct2dTextDecoration,
        effect: Option<&dyn Direct2dTextDrawingEffect>,
    ) -> Direct2dResult<()> {
        let Direct2dTextDecoration {
            width,
            thickness,
            offset,
        } = line;
        if ![x, y, width, thickness, offset]
            .into_iter()
            .all(f32::is_finite)
            || width < 0.0
            || thickness < 0.0
        {
            return Err(D::InvalidArgument);
        }
        if width == 0.0 || thickness == 0.0 {
            return Ok(());
        }
        self.with_brush(effect, |brush| {
            let rectangle = Direct2dRect::new(x, y + offset, x + width, y + offset + thickness);
            if !rectangle.valid() {
                return Err(D::InvalidArgument);
            }
            match brush {
                Direct2dTextBrush::Brush(brush) => {
                    let _ = self.target.fill_rectangle(rectangle, brush);
                }
                Direct2dTextBrush::Bitmap(brush) => {
                    let _ = self
                        .target
                        .fill_bitmap_brush(brush, Direct2dBitmapBrushShape::Rectangle(rectangle));
                }
            }
            Ok(())
        })?
    }

    fn with_brush<T>(
        &self,
        effect: Option<&dyn Direct2dTextDrawingEffect>,
        draw: impl FnOnce(&Direct2dTextBrush) -> T,
    ) -> Direct2dResult<T> {
        if let Some(effect) = effect {
            let query = effect.query_brush();
            let brush = query
                .value
                .filter(|_| query.status >= 0)
                .ok_or(D::NoInterface)?;
            Ok(draw(&brush))
        } else {
            Ok(draw(self.default_brush))
        }
    }
}

impl Direct2dRenderTarget {
    /// Select the format's actual portable layout factory and draw its result.
    pub fn draw_text(
        &self,
        text: Direct2dWideText<'_>,
        format: &dyn Direct2dTextFormat,
        rectangle: Direct2dRect,
        brush: &Direct2dTextBrush,
        options: Direct2dDrawTextOptions,
        measuring: Direct2dMeasuringMode,
    ) -> Direct2dResult<()> {
        {
            let mut recorder = locked(&self.recorder)?;
            recorder.can_draw()?;
            if !rectangle.valid() || text.len() > MAXIMUM_TEXT_LENGTH {
                return recorder.latch(D::InvalidArgument);
            }
            if text.len() == 0 {
                return Ok(());
            }
        }
        let query = format.query_layout_factory();
        let factory = match source_result(query, D::NoInterface) {
            Ok(value) => value,
            Err(error) => return self.latch_layout_failure(error),
        };
        let layout = factory.create_text_layout(
            text,
            rectangle.right - rectangle.left,
            rectangle.bottom - rectangle.top,
            measuring,
        );
        let layout = match source_result(layout, D::Failure) {
            Ok(value) => value,
            Err(error) => return self.latch_layout_failure(error),
        };
        self.draw_text_layout(
            [rectangle.left, rectangle.top],
            layout.as_ref(),
            brush,
            options,
        )
    }

    /// Replay the layout's original callback sequence into the live target.
    pub fn draw_text_layout(
        &self,
        origin: [f32; 2],
        layout: &dyn Direct2dTextLayout,
        brush: &Direct2dTextBrush,
        options: Direct2dDrawTextOptions,
    ) -> Direct2dResult<()> {
        {
            let mut recorder = locked(&self.recorder)?;
            recorder.can_draw()?;
            if !origin.into_iter().all(f32::is_finite) || options.0 & !0xf != 0 {
                return recorder.latch(D::InvalidArgument);
            }
            if options.contains(Direct2dDrawTextOptions::ENABLE_COLOR_FONT) {
                return recorder.latch(D::NotImplemented);
            }
        }
        let renderer = Direct2dTextRenderer {
            target: self,
            default_brush: brush,
            disable_pixel_snapping: options.contains(Direct2dDrawTextOptions::NO_SNAP),
        };
        let clipped = options.contains(Direct2dDrawTextOptions::CLIP);
        if clipped {
            let [x, y] = origin;
            let (Some(width), Some(height)) = (layout.maximum_width(), layout.maximum_height())
            else {
                return self.latch_layout_failure(D::InvalidArgument);
            };
            if !width.is_finite()
                || !height.is_finite()
                || width < 0.0
                || height < 0.0
                || x > f32::MAX - width
                || y > f32::MAX - height
            {
                return self.latch_layout_failure(D::InvalidArgument);
            }
            let rectangle = Direct2dRect::new(x, y, x + width, y + height);
            let _ = self.push_axis_aligned_clip(rectangle, Direct2dAntialiasMode::Aliased);
        }
        let result = layout.draw(&renderer, origin);
        if clipped {
            let _ = self.pop_axis_aligned_clip();
        }
        if let Err(error) = result {
            return self.latch_layout_failure(error);
        }
        locked(&self.recorder)?.failure.map_or(Ok(()), Err)
    }

    fn latch_layout_failure(&self, error: D) -> Direct2dResult<()> {
        let mut recorder = locked(&self.recorder)?;
        recorder.can_draw()?;
        recorder.latch(error)
    }
}

fn source_result<T: ?Sized>(
    result: Direct2dSourceInterface<T>,
    missing: D,
) -> Direct2dResult<Arc<T>> {
    if result.status < 0 {
        return Err(D::Provider(result.status));
    }
    result.value.ok_or(missing)
}
