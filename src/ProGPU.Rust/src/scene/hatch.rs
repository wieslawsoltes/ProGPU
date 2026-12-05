//! Original separate hatch extension scheduling and source ownership.
use super::*;
impl Scene {
    /// Record an actual hatch generation without PathAtlas substitution.
    #[cfg_attr(
        target_arch = "wasm32",
        expect(
            clippy::arc_with_non_send_sync,
            reason = "The recorded hatch draw retains its actual material source in the shared scene representation"
        )
    )]
    pub fn draw_archive_hatch(
        &mut self,
        draw: crate::picture_archive::ArchiveHatchDraw,
    ) -> Result<(), Error> {
        draw.validate()?;
        if draw.is_active() {
            draw.brush()?;
        }
        self.commands.try_reserve(1).map_err(|_| Error::Capacity)?;
        self.commands.push(Command::ArchiveHatch(Arc::new(draw)));
        Ok(())
    }
}
impl CompiledScene {
    /// Original ordered records, retaining local bounds and exact weight bits.
    pub fn hatch_records(&self) -> &[crate::picture_archive::GpuHatchRecord] {
        &self.hatches.records
    }
    /// Borrow the retained source segment inventory for compiled hatch records.
    pub fn hatch_segments(&self) -> &[crate::picture_archive::GpuHatchSegment] {
        &self.hatches.segments
    }
}
