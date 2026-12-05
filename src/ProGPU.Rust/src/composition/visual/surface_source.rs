//! Owner-thread texture publication for original invalidating surface sources.

use super::*;
use crate::image::{ImageContext, TextureImage};
use std::{
    cell::Cell,
    sync::atomic::{AtomicBool, Ordering},
};

/// Actual texture producer for a composition surface. Each acquired image
/// carries its real source lease and belongs to the selected device.
pub trait CompositionSurfaceSource {
    /// Acquire the current complete texture generation on the composition
    /// owner thread. None means the source currently has no texture.
    fn acquire(&self, context: &ImageContext) -> Result<Option<TextureImage>, Error>;
}

/// Cloneable producer notification that contains no visual or GPU handles.
/// The first signal requests one owner-thread dispatch; subsequent signals
/// coalesce until that dispatch takes the pending notification.
#[derive(Clone, Debug)]
pub struct CompositionSurfaceInvalidation(Arc<AtomicBool>);

impl CompositionSurfaceInvalidation {
    /// Indicate that the actual source frame changed. True indicates the
    /// transition from idle to pending so a host can schedule one dispatch.
    pub fn signal(&self) -> bool {
        !self.0.swap(true, Ordering::AcqRel)
    }
}

/// Owner-thread adapter from an actual texture producer to the existing weakly
/// subscribed composition surface. Each capture owns the acquired image.
pub struct CompositionSurfaceAdapter {
    source: Rc<dyn CompositionSurfaceSource>,
    context: ImageContext,
    surface: CompositionSurface,
    pending: CompositionSurfaceInvalidation,
    dispatching: Cell<bool>,
}

impl CompositionSurfaceAdapter {
    /// The actual shared surface bound to scene brushes.
    pub fn surface(&self) -> CompositionSurface {
        self.surface.clone()
    }

    /// Obtain the independent invalidation token for a producer callback.
    pub fn invalidation(&self) -> CompositionSurfaceInvalidation {
        self.pending.clone()
    }

    /// Dispatch one coalesced texture notification at the owning preparation
    /// boundary. A failed acquisition or owner check leaves the previous
    /// image published and preserves the pending notification for a retry.
    pub fn dispatch_pending(&self) -> Result<bool, Error> {
        if self.dispatching.replace(true) {
            return Err(Error::ResourceDomain);
        }
        let _dispatch = Dispatch(&self.dispatching);
        if !self.pending.0.swap(false, Ordering::AcqRel) {
            return Ok(false);
        }
        let result = self.publish_current();
        if result.is_err() {
            self.pending.signal();
        }
        result.map(|()| true)
    }

    fn publish_current(&self) -> Result<(), Error> {
        if self.context.is_abandoned() {
            return Err(Error::ResourceDomain);
        }
        let image = self.source.acquire(&self.context)?;
        if self.context.is_abandoned()
            || image
                .as_ref()
                .is_some_and(|image| image.context().device() != self.context.device())
        {
            return Err(Error::ResourceDomain);
        }
        let generation = CompositionSurfaceValue { image };
        brushes::validate_surface(&generation)?;
        if self.surface.value() == generation {
            // A real producer notification invalidates owners even when it
            // reacquires the same underlying completed texture.
            self.surface.invalidate();
        } else {
            self.surface.replace(generation);
        }
        Ok(())
    }
}

struct Dispatch<'a>(&'a Cell<bool>);
impl Drop for Dispatch<'_> {
    fn drop(&mut self) {
        self.0.set(false);
    }
}

impl VisualCompositor {
    /// Bind an explicit actual device/context and acquire the producer's first
    /// complete texture before publishing a surface adapter.
    pub fn create_surface_adapter(
        &self,
        context: &ImageContext,
        source: Rc<dyn CompositionSurfaceSource>,
    ) -> Result<CompositionSurfaceAdapter, Error> {
        let adapter = CompositionSurfaceAdapter {
            source,
            context: context.clone(),
            surface: self.create_surface(CompositionSurfaceValue::default())?,
            pending: CompositionSurfaceInvalidation(Arc::new(AtomicBool::new(true))),
            dispatching: Cell::new(false),
        };
        adapter.dispatch_pending()?;
        Ok(adapter)
    }
}
