//! Typed borrowed views of the complete immutable admitted stream generation.
use super::*;
use std::marker::PhantomData;

/// Original fixed-record inventory without pointer alignment or object casts.
/// `is_exact` distinguishes a complete inventory from deferred malformed engine
/// input that the original scene admission itself intentionally does not reject.
#[derive(Clone, Copy, Debug)]
pub struct NativeWireRecords<'a, T> {
    bytes: &'a [u8],
    marker: PhantomData<T>,
}
impl<'a, T: wire::WireRecord> NativeWireRecords<'a, T> {
    fn new(bytes: &'a [u8]) -> Self {
        Self {
            bytes,
            marker: PhantomData,
        }
    }
    /// Borrow the complete original bytes, including any incomplete trailing record.
    pub fn bytes(self) -> &'a [u8] {
        self.bytes
    }
    /// Count complete fixed-size records.
    pub fn len(self) -> usize {
        self.bytes.len() / T::WIRE_SIZE
    }
    /// Report whether this original byte inventory is empty.
    pub fn is_empty(self) -> bool {
        self.bytes.is_empty()
    }
    /// Report whether complete fixed-size records exactly cover the inventory.
    pub fn is_exact(self) -> bool {
        self.bytes.len().is_multiple_of(T::WIRE_SIZE)
    }
    /// Decode the original record at the selected zero-based index.
    pub fn get(self, index: usize) -> Option<T> {
        let start = index.checked_mul(T::WIRE_SIZE)?;
        T::read(self.bytes.get(start..start.checked_add(T::WIRE_SIZE)?)?)
    }
    /// Iterate complete original records in source order.
    pub fn iter(self) -> impl ExactSizeIterator<Item = T> + 'a
    where
        T: 'a,
    {
        self.bytes
            .chunks_exact(T::WIRE_SIZE)
            .map(|bytes| T::read(bytes).expect("complete original fixed record"))
    }
}
/// Original typed layer and per-draw mask declaration.
#[derive(Clone, Copy, Debug)]
pub enum NativeSceneMask {
    /// Analytic rounded rectangle or admitted explicit axis-area coverage.
    Analytic(wire::LayerMask),
    /// Sampled coverage bitmap.
    Coverage(wire::LayerCoverageMask),
    /// Original ordered chain of analytic masks.
    Chain(wire::LayerMaskChain),
    /// Original retained vector clip coverage.
    Vector(wire::LayerVectorMask),
    /// Spatial brush mask and its typed source inventory.
    Brush(wire::LayerBrushMask),
    /// Combination of original coverage and sampled mask sources.
    Composite(wire::LayerCompositeMask),
    /// Geometry coverage mask.
    Geometry(wire::LayerGeometryMask),
    /// Mask rendered from an actual retained source picture.
    Picture(wire::LayerPictureMask),
}
/// Original native ShaderEffect packet and its versioned source frame.
#[derive(Clone, Copy, Debug)]
pub enum NativeSceneShader {
    /// Bytecode and constants of a basic ShaderEffect program.
    Program(wire::ShaderEffect),
    /// Program with an original explicit sampler picture.
    Picture(wire::ShaderEffectPicture),
    /// Program with an original derivative register declaration.
    Derivatives(wire::ShaderEffectDerivatives),
    /// Program with original captured source extents.
    Capture(wire::ShaderEffectCapture),
    /// Program with an original final-device sample frame.
    Samples(wire::ShaderEffectSamples),
    /// Program with the original full affine sample frame.
    Affine(wire::ShaderEffectAffine),
}
/// Actual original resource payload family. Auxiliary arenas remain available
/// through the same ResourceView, including complete nested pictures and all
/// inactive source fields. Classification does not skip engine admission.
#[derive(Clone, Copy, Debug)]
#[expect(
    clippy::large_enum_variant,
    reason = "Typed original-wire inspection returns every record by value through this public Copy enum"
)]
pub enum NativeScenePayload<'a> {
    /// Original analytic primitive records.
    Analytic(NativeWireRecords<'a, wire::AnalyticPrimitive>),
    /// Original path fill descriptors.
    Paths(NativeWireRecords<'a, wire::PathFill>),
    /// Original inline glyph-outline descriptors.
    Glyphs(NativeWireRecords<'a, wire::GlyphOutline>),
    /// Original registered glyph-outline references.
    GlyphKeys(NativeWireRecords<'a, wire::GlyphKey>),
    /// Original color bitmap glyph descriptors.
    ColorGlyphs(NativeWireRecords<'a, wire::ColorGlyphBitmap>),
    /// Exact original inline image pixel bytes.
    ImagePixels(&'a [u8]),
    /// Image supplied by an actual binding for the external resource.
    ExternalImage,
    /// Image captured from a retained source scene.
    PictureImage {
        /// Original owned picture placement and source descriptor.
        picture: wire::PictureImage,
        /// Original selected presentation of the retained source picture.
        presentation: wire::Presentation,
    },
    /// Original resolved draw state declaration.
    State(wire::State),
    /// Original typed layer or draw mask resource.
    Mask(NativeSceneMask),
    /// Original effect chain declaration.
    EffectChain(wire::EffectChain),
    /// Original brush inventory.
    Brushes(NativeWireRecords<'a, wire::Brush>),
    /// Original glyph text style inventory.
    TextStyles(NativeWireRecords<'a, wire::TextStyle>),
    /// Original native geometry primitives.
    Geometry(NativeWireRecords<'a, wire::GeometryPrimitive>),
    /// Original native point batches.
    Points(NativeWireRecords<'a, wire::PointBatch>),
    /// Original native vertex mesh descriptors.
    VertexMeshes(NativeWireRecords<'a, wire::VertexMesh>),
    /// Original ordered native stroke descriptors.
    Strokes(NativeWireRecords<'a, wire::Stroke>),
    /// Original retained native 3D lines.
    Lines3d(NativeWireRecords<'a, wire::Line3d>),
    /// Original retained native 3D mesh descriptors.
    Meshes3d(NativeWireRecords<'a, wire::Mesh3d>),
    /// Original retained hit-test index descriptor.
    HitTest(wire::HitTestIndex),
    /// Original uniform or point guideline declaration.
    Guidelines(wire::GuidelineSet),
    /// Original tile placement and sampling declaration.
    TileComposite(wire::TileComposite),
    /// Original typed native WPF ShaderEffect declaration.
    Shader(NativeSceneShader),
    /// Only original optional unknown kinds can reach this retained view.
    OptionalUnknown {
        /// Original unrecognized optional resource kind.
        kind: u32,
        /// Exact original payload bytes of the optional resource.
        payload: &'a [u8],
    },
}
/// Typed inspection of one resource of an admitted native scene.
#[derive(Clone, Copy, Debug)]
pub struct NativeSceneResource<'a> {
    view: ResourceView<'a>,
}
impl<'a> NativeSceneResource<'a> {
    pub(super) fn new(view: ResourceView<'a>) -> Self {
        Self { view }
    }
    /// Borrow the original framed resource and both typed byte inventories.
    pub fn raw(self) -> ResourceView<'a> {
        self.view
    }
    /// Inspect the auxiliary payload as fixed-size original wire records.
    pub fn auxiliary_records<T: wire::WireRecord>(self) -> NativeWireRecords<'a, T> {
        NativeWireRecords::new(self.view.auxiliary)
    }
    /// Classify the resource's original payload by its admitted family and flags.
    pub fn payload(self) -> TransportResult<NativeScenePayload<'a>> {
        use NativeScenePayload as P;
        let r = self.view.record;
        let bytes = self.view.payload;
        let failure = || error(E::Value, r.payload_offset);
        macro_rules! read {
            ($ty:ty) => {
                <$ty>::read(bytes).ok_or_else(failure)?
            };
        }
        Ok(match r.kind {
            SCENE_RESOURCE_ANALYTIC_BATCH => P::Analytic(NativeWireRecords::new(bytes)),
            SCENE_RESOURCE_PATH_BATCH => P::Paths(NativeWireRecords::new(bytes)),
            SCENE_RESOURCE_GLYPH_RUN if r.flags & COLOR_GLYPH_BITMAPS != 0 => {
                P::ColorGlyphs(NativeWireRecords::new(bytes))
            }
            SCENE_RESOURCE_GLYPH_RUN if r.flags & SCENE_GLYPH_OUTLINE_KEYS != 0 => {
                P::GlyphKeys(NativeWireRecords::new(bytes))
            }
            SCENE_RESOURCE_GLYPH_RUN => P::Glyphs(NativeWireRecords::new(bytes)),
            SCENE_RESOURCE_IMAGE if r.flags & EXTERNAL_IMAGE != 0 => P::ExternalImage,
            SCENE_RESOURCE_IMAGE if r.flags & IMAGE_PICTURE != 0 => {
                let (picture, presentation) =
                    values::read_picture_image(bytes).ok_or_else(failure)?;
                P::PictureImage {
                    picture,
                    presentation,
                }
            }
            SCENE_RESOURCE_IMAGE => P::ImagePixels(bytes),
            SCENE_RESOURCE_STATE => P::State(read!(wire::State)),
            SCENE_RESOURCE_LAYER_MASK => {
                let kind = <u32 as wire::WireRecord>::read(bytes.get(4..).ok_or_else(failure)?)
                    .ok_or_else(failure)?;
                P::Mask(match kind {
                    SCENE_LAYER_MASK_ROUNDED_RECTANGLE => {
                        NativeSceneMask::Analytic(read!(wire::LayerMask))
                    }
                    SCENE_LAYER_MASK_COVERAGE_BITMAP => {
                        NativeSceneMask::Coverage(read!(wire::LayerCoverageMask))
                    }
                    SCENE_LAYER_MASK_ANALYTIC_CHAIN => {
                        NativeSceneMask::Chain(read!(wire::LayerMaskChain))
                    }
                    SCENE_LAYER_MASK_VECTOR_CLIP_CHAIN => {
                        NativeSceneMask::Vector(read!(wire::LayerVectorMask))
                    }
                    SCENE_LAYER_MASK_BRUSH => NativeSceneMask::Brush(read!(wire::LayerBrushMask)),
                    SCENE_LAYER_MASK_COMPOSITE => {
                        NativeSceneMask::Composite(read!(wire::LayerCompositeMask))
                    }
                    SCENE_LAYER_MASK_GEOMETRY => {
                        NativeSceneMask::Geometry(read!(wire::LayerGeometryMask))
                    }
                    SCENE_LAYER_MASK_PICTURE => {
                        NativeSceneMask::Picture(read!(wire::LayerPictureMask))
                    }
                    _ => return Err(failure()),
                })
            }
            SCENE_RESOURCE_EFFECT_CHAIN => P::EffectChain(read!(wire::EffectChain)),
            SCENE_RESOURCE_BRUSH_TABLE => P::Brushes(NativeWireRecords::new(bytes)),
            SCENE_RESOURCE_TEXT_STYLE_TABLE => P::TextStyles(NativeWireRecords::new(bytes)),
            SCENE_RESOURCE_GEOMETRY_BATCH => P::Geometry(NativeWireRecords::new(bytes)),
            SCENE_RESOURCE_POINT_BATCH => P::Points(NativeWireRecords::new(bytes)),
            SCENE_RESOURCE_VERTEX_MESH => P::VertexMeshes(NativeWireRecords::new(bytes)),
            SCENE_RESOURCE_STROKE_BATCH => P::Strokes(NativeWireRecords::new(bytes)),
            SCENE_RESOURCE_LINE_3D_BATCH => P::Lines3d(NativeWireRecords::new(bytes)),
            SCENE_RESOURCE_MESH_3D_BATCH => P::Meshes3d(NativeWireRecords::new(bytes)),
            SCENE_RESOURCE_HIT_TEST_INDEX => P::HitTest(read!(wire::HitTestIndex)),
            SCENE_RESOURCE_GUIDELINE_SET => P::Guidelines(read!(wire::GuidelineSet)),
            SCENE_RESOURCE_TILE_COMPOSITE => P::TileComposite(read!(wire::TileComposite)),
            SCENE_RESOURCE_WPF_SHADER_EFFECT => {
                let version = <u32 as wire::WireRecord>::read(bytes.get(4..).ok_or_else(failure)?)
                    .ok_or_else(failure)?;
                P::Shader(match version {
                    1 => NativeSceneShader::Program(read!(wire::ShaderEffect)),
                    2 => NativeSceneShader::Picture(read!(wire::ShaderEffectPicture)),
                    3 => NativeSceneShader::Derivatives(read!(wire::ShaderEffectDerivatives)),
                    4 => NativeSceneShader::Capture(read!(wire::ShaderEffectCapture)),
                    5 => NativeSceneShader::Samples(read!(wire::ShaderEffectSamples)),
                    6 => NativeSceneShader::Affine(read!(wire::ShaderEffectAffine)),
                    _ => return Err(failure()),
                })
            }
            kind => P::OptionalUnknown {
                kind,
                payload: bytes,
            },
        })
    }
}
