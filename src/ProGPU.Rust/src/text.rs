//! Original ProGPU text contracts and independent native/managed shaping routes.
//! Simple runs retain UTF-16 source positions; their admission remains separate
//! from OpenType shaping, bidi and paragraph layout.

pub mod canvas_font;
mod font_face;
pub mod font_policy;
pub mod glyph;
pub mod hinted_replay;
pub mod hinted_source;
pub mod hinting;
pub mod layout;
pub mod managed_pipeline;
mod managed_shaping;
pub mod native_layout;
pub mod native_paragraph;
pub mod native_pipeline;
pub mod paint;
pub mod text_blob;
pub use font_face::{ManagedShapingFontFace, ShapingFontFace, ShapingGlyphExtents};
mod shaping;
pub use managed_shaping::ManagedShapingGlyph;
pub mod preparation;
pub mod script_actions;
// Both shaping pipelines consume these same category grammars and source facts.
#[path = "text/script_actions/arabic_fallback_data.rs"]
mod arabic_fallback_data;
#[path = "text/script_actions/indic_syllables.rs"]
mod indic_syllables;
#[path = "text/script_actions/khmer_syllables.rs"]
mod khmer_syllables;
#[path = "text/script_actions/myanmar_syllables.rs"]
mod myanmar_syllables;
mod simple;
#[path = "text/script_actions/use_syllables.rs"]
mod use_syllables;
#[path = "text/script_actions/vowel_data.rs"]
mod vowel_data;
pub use shaping::ShapingGlyph;
pub mod unicode;
pub use simple::{
    SimpleAdvanceScale, SimpleGlyphMetrics, SimpleGlyphRun, SimpleGlyphRunRequirements,
    build_simple_glyph_run_into, fill_simple_glyph_advances, is_simple_formatting_control,
    read_simple_code_point, simple_glyph_run_requirements,
};

/// Actual native design-unit outline ownership and explicit vector Scene replay.
pub mod native_design_geometry;

/// Ordinary native atlas placement and explicit original color-bitmap transport.
pub mod native_atlas;

/// Explicit owned/native/browser font catalog and fallback matching.
pub mod font_manager;
/// Immutable original selected typeface and raw style factories.
pub mod typeface;

/// Original native nested block/table, anchor and pagination flow.
pub mod native_document;

/// Original source color-glyph selection over native retained font producers.
pub mod native_color;
/// Original native metadata catalog, selected file owners and source queries.
pub mod native_font_catalog;
/// Original native host/browser provider selection and fallback preferences.
pub mod native_font_provider;
/// Band-accelerated GPU quadratic/cubic curve glyph rendering (Slug architecture).
pub mod slug;
