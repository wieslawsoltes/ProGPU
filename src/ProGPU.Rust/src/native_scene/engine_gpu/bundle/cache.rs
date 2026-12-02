//! Device-local bundle retention keyed by original command content.
use super::{
    Error,
    recording::{GpuSpanCommands, SpanReplayState, SpanResourceTable},
};
use crate::native_scene::engine_gpu::{GpuMemoryOwner, GpuOwner, NativeGpuMemoryInventory};
use crate::native_scene::execution::span_commands::KEPT_BUNDLE_MIN_DRAWS;
use std::{
    collections::{HashMap, HashSet},
    sync::Arc,
};

pub(super) struct KeptSpanBundle {
    format: wgpu::TextureFormat,
    commands: GpuOwner<GpuSpanCommands>,
    pub bundle: wgpu::RenderBundle,
}

#[derive(Default)]
pub(crate) struct SpanBundleCache {
    kept: HashMap<u64, Vec<GpuOwner<KeptSpanBundle>>>,
    // A seen hash alone is evidence to make a new bundle. Exact equality of
    // handle identities and all command words is required to reuse a bundle.
    seen: Arc<HashSet<u64>>,
}

impl SpanBundleCache {
    pub fn compile(&self) -> SpanBundleBatch<'_> {
        SpanBundleBatch::new(self, false)
    }

    pub fn promote(&self) -> SpanBundleBatch<'_> {
        SpanBundleBatch::new(self, true)
    }

    fn find(
        &self,
        hash: u64,
        format: wgpu::TextureFormat,
        commands: &GpuSpanCommands,
    ) -> Option<&GpuOwner<KeptSpanBundle>> {
        self.kept
            .get(&hash)?
            .iter()
            .find(|entry| entry.format == format && entry.commands.content_eq(commands))
    }

    /// Dropping an uncached bundle is an optimization miss, so inability to
    /// allocate a cache entry does not invalidate its current span.
    fn retain(&mut self, hash: u64, entry: GpuOwner<KeptSpanBundle>) {
        if self.kept.try_reserve(1).is_err() {
            return;
        }
        let bucket = self.kept.entry(hash).or_default();
        if bucket.iter().any(|old| GpuOwner::ptr_eq(old, &entry)) {
            return;
        }
        if bucket.try_reserve(1).is_ok() {
            bucket.push(entry);
        }
    }
}

/// A failed prepare or abandoned recording does not evict prior submitted
/// entries or make the abandoned commands eligible for later promotion.
pub(crate) struct SpanBundleBatch<'a> {
    previous: &'a SpanBundleCache,
    next: SpanBundleCache,
    warm_promotion: bool,
    pub resources: SpanResourceTable,
}

impl<'a> SpanBundleBatch<'a> {
    fn new(previous: &'a SpanBundleCache, warm_promotion: bool) -> Self {
        Self {
            previous,
            next: SpanBundleCache::default(),
            warm_promotion,
            resources: SpanResourceTable::default(),
        }
    }

    pub(super) async fn select(
        &mut self,
        device: &wgpu::Device,
        format: wgpu::TextureFormat,
        commands: &GpuOwner<GpuSpanCommands>,
    ) -> Result<Option<GpuOwner<KeptSpanBundle>>, Error> {
        if commands.draw_count() < KEPT_BUNDLE_MIN_DRAWS {
            return Ok(None);
        }
        let hash = commands.content_hash(format);
        if let Some(entry) = self.next.find(hash, format, commands) {
            return Ok(Some(entry.clone()));
        }
        if let Some(entry) = self.previous.find(hash, format, commands) {
            self.next.retain(hash, entry.clone());
            return Ok(Some(entry.clone()));
        }
        if !self.warm_promotion && !self.previous.seen.contains(&hash) {
            let seen = Arc::make_mut(&mut self.next.seen);
            if seen.try_reserve(1).is_ok() {
                seen.insert(hash);
            }
            return Ok(None);
        }
        let bundle = match build_bundle(device, format, commands).await {
            Ok(bundle) => bundle,
            // Promotion on the second unchanged frame is an optimization.
            Err(_) if self.warm_promotion => return Ok(None),
            Err(error) => return Err(error),
        };
        let entry = GpuOwner::new(KeptSpanBundle {
            format,
            commands: commands.clone(),
            bundle,
        });
        self.next.retain(hash, entry.clone());
        Ok(Some(entry))
    }

    pub fn finish(mut self) -> SpanBundleCache {
        if self.warm_promotion {
            // The original unchanged-frame promotion is not a new compile.
            // Keep both the previous observation set and its retained entries.
            self.next.seen = self.previous.seen.clone();
            for (&hash, entries) in &self.previous.kept {
                for entry in entries {
                    self.next.retain(hash, entry.clone());
                }
            }
        }
        self.next
    }
}

async fn build_bundle(
    device: &wgpu::Device,
    format: wgpu::TextureFormat,
    commands: &GpuSpanCommands,
) -> Result<wgpu::RenderBundle, Error> {
    let scope = device.push_error_scope(wgpu::ErrorFilter::Validation);
    let mut encoder = device.create_render_bundle_encoder(&wgpu::RenderBundleEncoderDescriptor {
        label: Some("Native retained 2D clip span"),
        color_formats: &[Some(format)],
        depth_stencil: None,
        sample_count: 1,
        multiview: None,
    });
    commands.encode_bundle(&mut encoder, &mut SpanReplayState::default())?;
    let bundle = encoder.finish(&wgpu::RenderBundleDescriptor {
        label: Some("Native retained 2D span bundle"),
    });
    if let Some(error) = scope.pop().await {
        return Err(error.into());
    }
    Ok(bundle)
}

impl GpuMemoryOwner for KeptSpanBundle {
    fn visit_gpu_memory(&self, inventory: &mut NativeGpuMemoryInventory) -> Result<(), Error> {
        self.commands.visit_gpu_memory(inventory)
    }
}
impl GpuMemoryOwner for SpanBundleCache {
    fn visit_gpu_memory(&self, inventory: &mut NativeGpuMemoryInventory) -> Result<(), Error> {
        for bucket in self.kept.values() {
            bucket.visit_gpu_memory(inventory)?;
        }
        Ok(())
    }
}
