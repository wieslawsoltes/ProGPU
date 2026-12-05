//! ShaderToy quads retain painter order and the actual source coverage scope.

use super::*;
use crate::{shader_effect::ManagedShaderVertex, shader_toy::ShaderToyDraw};

#[derive(Clone, Debug)]
pub(crate) struct CompiledShaderToy {
    pub draw: ShaderToyDraw,
    pub indices: std::ops::Range<u32>,
    pub state: usize,
}

impl Scene {
    /// Record a ShaderToy draw with the active blend, clip and opacity masks.
    pub fn draw_shader_toy(&mut self, draw: ShaderToyDraw) -> Result<(), Error> {
        draw.quad.validate()?;
        self.commands.try_reserve(1).map_err(|_| Error::Capacity)?;
        self.commands.push(Command::ShaderToy(Box::new(draw)));
        Ok(())
    }

    pub(crate) fn shader_toys(&self) -> impl Iterator<Item = (usize, &ShaderToyDraw)> {
        self.commands
            .iter()
            .enumerate()
            .filter_map(|(index, command)| {
                if let Command::ShaderToy(draw) = command {
                    Some((index, draw.as_ref()))
                } else {
                    None
                }
            })
    }
}

pub(crate) fn vertices(
    draw: &ShaderToyDraw,
    logical_clip: Option<[f32; 4]>,
) -> Result<Option<[ManagedShaderVertex; 4]>, Error> {
    let mut quad = draw.quad;
    if let Some(clip) = logical_clip {
        // The source only clips axis-aligned quads while compiling; the
        // physical scissor independently applies to every rendered quad.
        quad.clip = intersect_clip(quad.clip, clip);
    }
    quad.vertices()
}

pub(super) fn intersect_clip(
    existing: Option<[f32; 4]>,
    [l, t, r, b]: [f32; 4],
) -> Option<[f32; 4]> {
    let [l, t, r, b] = if let Some([x, y, w, h]) = existing {
        [l.max(x), t.max(y), r.min(x + w), b.min(y + h)]
    } else {
        [l, t, r, b]
    };
    Some([l, t, (r - l).max(0.0), (b - t).max(0.0)])
}
