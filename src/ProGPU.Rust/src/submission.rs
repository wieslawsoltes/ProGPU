//! Retains producer leases until the actual queue completes submitted work.

#[cfg(not(target_arch = "wasm32"))]
pub(crate) fn retain_submitted<T: Send + 'static>(queue: &wgpu::Queue, owner: T) {
    queue.on_submitted_work_done(move || drop(owner));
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
