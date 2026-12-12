//! Actual encode completion admission for mutable render-thread recycling.
use std::sync::{
    Arc,
    atomic::{AtomicBool, AtomicU64, Ordering},
};

/// Original producer content and view generations, captured with its actual
/// texture owner. A caller must advance content after a write and view after a
/// view replacement; these values never assert portable/provider qualification.
#[derive(Clone, Copy, Debug, PartialEq, Eq, Hash)]
pub struct ImageEffectTextureGeneration {
    /// Producer content revision advanced after a texture write.
    pub content: u32,
    /// Producer view revision advanced after replacement of the actual view.
    pub view: u32,
}

#[derive(Debug, Default)]
pub(crate) struct ResourceUse {
    encoded: AtomicU64,
    submitted: AtomicU64,
    completed: AtomicU64,
    ambiguous: AtomicBool,
}
impl ResourceUse {
    pub fn encode(&self) {
        // More than one unsubmitted recording cannot be assigned to a queue
        // submission without a command-buffer ticket. Retain those resources
        // permanently outside mutable reuse; never guess which buffer submitted.
        let mut current = self.encoded.load(Ordering::Acquire);
        let prior = loop {
            let Some(next) = current.checked_add(1) else {
                break Err(current);
            };
            match self.encoded.compare_exchange_weak(
                current,
                next,
                Ordering::AcqRel,
                Ordering::Acquire,
            ) {
                Ok(prev) => break Ok(prev),
                Err(actual) => current = actual,
            }
        };
        if prior.is_err()
            || prior.is_ok_and(|value| value != self.submitted.load(Ordering::Acquire))
        {
            self.ambiguous.store(true, Ordering::Release);
        }
    }
    pub fn reusable(&self) -> bool {
        !self.ambiguous.load(Ordering::Acquire)
            && self.encoded.load(Ordering::Acquire) == self.completed.load(Ordering::Acquire)
    }
    pub fn submitted(owner: Arc<Self>, queue: &wgpu::Queue) {
        let encoded = owner.encoded.load(Ordering::Acquire);
        let prior = owner.submitted.swap(encoded, Ordering::AcqRel);
        if encoded == prior {
            return;
        }
        if prior.checked_add(1) != Some(encoded) {
            owner.ambiguous.store(true, Ordering::Release);
            return;
        }
        if !owner.ambiguous.load(Ordering::Acquire) {
            queue.on_submitted_work_done(move || {
                owner.completed.fetch_max(encoded, Ordering::AcqRel);
            });
        }
    }
}
