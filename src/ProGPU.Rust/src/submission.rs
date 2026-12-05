//! Retains producer leases until the actual queue completes submitted work.

#[cfg(not(target_arch = "wasm32"))]
pub(crate) fn retain_submitted<T: Send + 'static>(queue: &wgpu::Queue, owner: T) {
    queue.on_submitted_work_done(move || drop(owner));
}

#[cfg(not(target_arch = "wasm32"))]
mod local {
    use std::{
        cell::RefCell,
        sync::{
            Arc,
            atomic::{AtomicBool, Ordering},
        },
    };

    struct Completion(Arc<AtomicBool>);

    impl Drop for Completion {
        fn drop(&mut self) {
            self.0.store(true, Ordering::Release);
        }
    }

    struct Pending {
        device: wgpu::Device,
        completed: Arc<AtomicBool>,
        _owner: Box<dyn std::any::Any>,
    }

    struct PendingList(Vec<Pending>);

    impl Drop for PendingList {
        fn drop(&mut self) {
            // This owner thread is ending. The queue callback may run on a
            // different thread, so wait for the real device before retiring
            // its remaining local producer owners.
            let mut waited = Vec::<wgpu::Device>::new();
            for entry in &self.0 {
                if !entry.completed.load(Ordering::Acquire) && !waited.contains(&entry.device) {
                    let _ = entry.device.poll(wgpu::PollType::Wait {
                        submission_index: None,
                        timeout: None,
                    });
                    waited.push(entry.device.clone());
                }
            }
        }
    }

    thread_local! {
        static PENDING: RefCell<PendingList> = const { RefCell::new(PendingList(Vec::new())) };
    }

    pub(super) fn retire() -> usize {
        let completed = PENDING
            .try_with(|list| {
                list.borrow_mut()
                    .0
                    .extract_if(.., |entry| entry.completed.load(Ordering::Acquire))
                    .collect::<Vec<_>>()
            })
            .unwrap_or_default();
        // Producer destructors may call back into the renderer.
        completed.len()
    }

    pub(super) fn retain<T: 'static>(device: &wgpu::Device, queue: &wgpu::Queue, owner: T) {
        retire();
        let completed = Arc::new(AtomicBool::new(false));
        let signal = Completion(completed.clone());
        queue.on_submitted_work_done(move || drop(signal));
        let mut pending = Some(Pending {
            device: device.clone(),
            completed,
            _owner: Box::new(owner),
        });
        if PENDING
            .try_with(|list| {
                list.borrow_mut()
                    .0
                    .push(pending.take().expect("pending local owner"));
            })
            .is_err()
        {
            let _ = device.poll(wgpu::PollType::Wait {
                submission_index: None,
                timeout: None,
            });
        }
    }
}

/// Keep thread-affine scene and callback owners on the thread that submitted
/// their actual GPU work. Thread-safe GPU leases can use the callback directly.
#[cfg(not(target_arch = "wasm32"))]
pub(crate) fn retain_submitted_local<T: 'static>(
    device: &wgpu::Device,
    queue: &wgpu::Queue,
    owner: T,
) {
    local::retain(device, queue, owner);
}

#[cfg(not(target_arch = "wasm32"))]
pub(crate) fn retire_completed_local() -> usize {
    local::retire()
}

#[cfg(target_arch = "wasm32")]
pub(crate) fn retain_submitted_local<T: 'static>(
    _device: &wgpu::Device,
    queue: &wgpu::Queue,
    owner: T,
) {
    retain_submitted(queue, owner);
}

#[cfg(target_arch = "wasm32")]
pub(crate) fn retain_submitted<T: 'static>(queue: &wgpu::Queue, owner: T) {
    use std::{
        future::poll_fn,
        sync::{Arc, Mutex},
        task::{Poll, Waker},
    };

    #[derive(Default)]
    struct Completion {
        done: bool,
        waker: Option<Waker>,
    }

    // The callback owns only a thread-safe signal. Browser GPU handles and
    // custom view producers stay on the local executor that submitted them.
    struct Signal(Arc<Mutex<Completion>>);
    impl Drop for Signal {
        fn drop(&mut self) {
            let waker = {
                let mut state = self.0.lock().unwrap_or_else(|e| e.into_inner());
                state.done = true;
                state.waker.take()
            };
            if let Some(waker) = waker {
                waker.wake();
            }
        }
    }

    let completion = Arc::new(Mutex::new(Completion::default()));
    let signal = Signal(completion.clone());
    queue.on_submitted_work_done(move || drop(signal));
    wasm_bindgen_futures::spawn_local(async move {
        poll_fn(|context| {
            let mut state = completion.lock().unwrap_or_else(|e| e.into_inner());
            if state.done {
                Poll::Ready(())
            } else {
                state.waker = Some(context.waker().clone());
                Poll::Pending
            }
        })
        .await;
        drop(owner);
    });
}
