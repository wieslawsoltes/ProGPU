//! Persistent grow-only GPU buffers with dirty-range partial uploads.
//!
//! Direct Rust port of `progpu_native_range_upload.hpp`:
//! - For buffers `<= 64 KiB`, keeps an exact CPU mirror and compares in 256-byte blocks.
//! - For buffers `> 64 KiB`, hashes 2 KiB pages (256x lower CPU memory, zero shadow memcpy)
//!   while coalescing dirty runs separated by less than one clean chunk.

const RANGE_UPLOAD_BLOCK: usize = 256;
const EXACT_MIRROR_LIMIT_BYTES: usize = 65_536;
const PAGE_HASH_CHUNK_BYTES: usize = 2_048;

/// Tracks what bytes a persistent GPU buffer currently holds from offset zero.
#[derive(Default)]
pub(crate) struct RangeUploadMirror {
    valid: bool,
    hash_mode: bool,
    hashed_byte_size: usize,
    bytes: Vec<u8>,
    page_hashes: Vec<u64>,
}

impl RangeUploadMirror {
    /// Marks the mirror invalid after buffer replacement or destruction.
    pub fn invalidate(&mut self) {
        self.valid = false;
        self.hash_mode = false;
    }

    /// Releases CPU memory held by the mirror and invalidates it.
    pub fn trim(&mut self) {
        self.valid = false;
        self.hash_mode = false;
        self.hashed_byte_size = 0;
        self.bytes = Vec::new();
        self.page_hashes = Vec::new();
    }

    /// Uploads only the changed runs of `data` via `write(offset, slice)`.
    /// Returns `(bytes_written, write_calls)`.
    pub fn upload<F>(&mut self, data: &[u8], mut write: F) -> (u64, u64)
    where
        F: FnMut(u64, &[u8]),
    {
        if data.is_empty() {
            return (0, 0);
        }
        if data.len() > EXACT_MIRROR_LIMIT_BYTES {
            self.write_page_hashed(data, &mut write)
        } else {
            self.write_exact(data, &mut write)
        }
    }

    fn write_exact<F>(&mut self, data: &[u8], write: &mut F) -> (u64, u64)
    where
        F: FnMut(u64, &[u8]),
    {
        if !self.valid || self.hash_mode {
            write(0, data);
            self.bytes.clear();
            self.bytes.extend_from_slice(data);
            self.page_hashes.clear();
            self.valid = true;
            self.hash_mode = false;
            return (data.len() as u64, 1);
        }

        let prev = self.bytes.as_slice();
        let common = prev.len().min(data.len());
        let mut written = 0u64;
        let mut calls = 0u64;
        let mut open = false;
        let mut run_start = 0usize;
        let mut run_end = 0usize;

        let mut flush = |open: &mut bool, start: usize, end: usize| {
            if *open {
                write(start as u64, &data[start..end]);
                written += (end - start) as u64;
                calls += 1;
                *open = false;
            }
        };

        let mut block = 0usize;
        while block < common {
            let size = RANGE_UPLOAD_BLOCK.min(common - block);
            if prev[block..block + size] != data[block..block + size] {
                if !open {
                    open = true;
                    run_start = block;
                }
                run_end = block + size;
            } else if open && block >= run_end + RANGE_UPLOAD_BLOCK {
                flush(&mut open, run_start, run_end);
            }
            block += RANGE_UPLOAD_BLOCK;
        }
        if data.len() > common {
            if !open || common >= run_end + RANGE_UPLOAD_BLOCK {
                flush(&mut open, run_start, run_end);
                open = true;
                run_start = common;
            }
            run_end = data.len();
        }
        flush(&mut open, run_start, run_end);

        if written > 0 || data.len() != prev.len() {
            self.bytes.clear();
            self.bytes.extend_from_slice(data);
        }
        (written, calls)
    }

    fn write_page_hashed<F>(&mut self, data: &[u8], write: &mut F) -> (u64, u64)
    where
        F: FnMut(u64, &[u8]),
    {
        let page_count = data.len().div_ceil(PAGE_HASH_CHUNK_BYTES);
        if !self.valid || !self.hash_mode {
            write(0, data);
            self.bytes.clear();
            self.page_hashes.clear();
            self.page_hashes.reserve(page_count);
            for chunk in data.chunks(PAGE_HASH_CHUNK_BYTES) {
                self.page_hashes.push(hash_chunk(chunk));
            }
            self.hashed_byte_size = data.len();
            self.valid = true;
            self.hash_mode = true;
            return (data.len() as u64, 1);
        }

        let old_pages = self.page_hashes.len();
        let old_size = self.hashed_byte_size;
        let mut written = 0u64;
        let mut calls = 0u64;
        let mut open = false;
        let mut run_start = 0usize;
        let mut run_end = 0usize;

        let mut flush = |open: &mut bool, start: usize, end: usize| {
            if *open {
                write(start as u64, &data[start..end]);
                written += (end - start) as u64;
                calls += 1;
                *open = false;
            }
        };

        if self.page_hashes.len() < page_count {
            self.page_hashes.resize(page_count, 0);
        }

        for page in 0..page_count {
            let start = page * PAGE_HASH_CHUNK_BYTES;
            let end = (start + PAGE_HASH_CHUNK_BYTES).min(data.len());
            let hash = hash_chunk(&data[start..end]);
            let old_end = (start + PAGE_HASH_CHUNK_BYTES).min(old_size);
            let same = page < old_pages
                && (end - start) == old_end.saturating_sub(start)
                && self.page_hashes[page] == hash;
            self.page_hashes[page] = hash;
            if !same {
                if !open {
                    open = true;
                    run_start = start;
                }
                run_end = end;
            } else if open && start >= run_end + PAGE_HASH_CHUNK_BYTES {
                flush(&mut open, run_start, run_end);
            }
        }
        flush(&mut open, run_start, run_end);
        self.page_hashes.truncate(page_count);
        self.hashed_byte_size = data.len();
        (written, calls)
    }
}

#[inline]
fn hash_chunk(bytes: &[u8]) -> u64 {
    let mut h0 = 0x9E37_79B9_7F4A_7C15u64;
    let mut h1 = 0xBF58_476D_1CE4_E5B9u64;
    let mut chunks = bytes.chunks_exact(16);
    for c in &mut chunks {
        let w0 = u64::from_le_bytes([c[0], c[1], c[2], c[3], c[4], c[5], c[6], c[7]]);
        let w1 = u64::from_le_bytes([c[8], c[9], c[10], c[11], c[12], c[13], c[14], c[15]]);
        h0 = (h0 ^ w0).wrapping_mul(0x94D0_49BB_1331_11EBu64);
        h1 = (h1 ^ w1).wrapping_mul(0xBF58_476D_1CE4_E5B9u64);
    }
    let rem = chunks.remainder();
    let mut tail = 0u64;
    for (i, &b) in rem.iter().enumerate() {
        tail |= u64::from(b) << ((i & 7) * 8);
        if (i & 7) == 7 {
            h0 = (h0 ^ tail).wrapping_mul(0x94D0_49BB_1331_11EBu64);
            tail = 0;
        }
    }
    h0 = (h0 ^ tail ^ (bytes.len() as u64)).wrapping_mul(0x94D0_49BB_1331_11EBu64);
    h0 ^ h1.rotate_left(31)
}

/// Persistent grow-only GPU buffer paired with a `RangeUploadMirror`.
pub(crate) struct GrowBuffer {
    label: &'static str,
    usage: wgpu::BufferUsages,
    initial_size: u64,
    buffer: Option<wgpu::Buffer>,
    capacity: u64,
    generation: u64,
    mirror: RangeUploadMirror,
}

impl GrowBuffer {
    pub fn new(label: &'static str, usage: wgpu::BufferUsages, initial_size: u64) -> Self {
        Self {
            label,
            usage: usage | wgpu::BufferUsages::COPY_DST,
            initial_size: initial_size.max(256),
            buffer: None,
            capacity: 0,
            generation: 0,
            mirror: RangeUploadMirror::default(),
        }
    }

    pub fn buffer(&self) -> Option<&wgpu::Buffer> {
        self.buffer.as_ref()
    }

    #[allow(dead_code)]
    pub fn capacity(&self) -> u64 {
        self.capacity
    }

    pub fn generation(&self) -> u64 {
        self.generation
    }

    /// Ensures the GPU buffer holds at least `required_bytes` (4-byte aligned).
    /// Returns `true` if the buffer was newly created or reallocated.
    pub fn ensure(&mut self, device: &wgpu::Device, required_bytes: u64) -> bool {
        let aligned = align_up_u64(required_bytes.max(16), 4);
        if self.buffer.is_some() && aligned <= self.capacity {
            return false;
        }
        let mut new_cap = if self.capacity == 0 {
            self.initial_size
        } else {
            self.capacity
        };
        while new_cap < aligned {
            new_cap = new_cap.saturating_mul(2);
        }
        new_cap = align_up_u64(new_cap, 256);
        let max_buf = device.limits().max_buffer_size;
        if new_cap > max_buf {
            new_cap = align_up_u64(aligned.min(max_buf), 4);
        }
        self.buffer = Some(device.create_buffer(&wgpu::BufferDescriptor {
            label: Some(self.label),
            size: new_cap,
            usage: self.usage,
            mapped_at_creation: false,
        }));
        self.capacity = new_cap;
        self.generation = self.generation.wrapping_add(1);
        self.mirror.invalidate();
        true
    }

    /// Ensures capacity and uploads changed byte ranges via `queue.write_buffer`.
    /// Returns `(reallocated, bytes_uploaded, write_calls)`.
    pub fn upload(
        &mut self,
        device: &wgpu::Device,
        queue: &wgpu::Queue,
        data: &[u8],
    ) -> (bool, u64, u64) {
        let reallocated = self.ensure(device, data.len() as u64);
        if data.is_empty() {
            return (reallocated, 0, 0);
        }
        let buffer = self.buffer.as_ref().expect("ensured buffer");
        // WebGPU write_buffer requires 4-byte aligned length.
        let aligned_len = data.len() & !3;
        let (mut bytes, mut calls) = if aligned_len == data.len() {
            self.mirror.upload(data, |offset, slice| {
                queue.write_buffer(buffer, offset, slice);
            })
        } else {
            // Pad tail to 4 bytes on stack/temp if ever unaligned.
            let mut padded = Vec::with_capacity(align_up_usize(data.len(), 4));
            padded.extend_from_slice(data);
            padded.resize(align_up_usize(data.len(), 4), 0);
            self.mirror.upload(&padded, |offset, slice| {
                queue.write_buffer(buffer, offset, slice);
            })
        };
        if bytes == 0 && reallocated {
            // Ensure freshly allocated buffer has initial bytes.
            queue.write_buffer(buffer, 0, &data[..aligned_len]);
            bytes = aligned_len as u64;
            calls = 1;
        }
        (reallocated, bytes, calls)
    }

    /// Writes `data` unconditionally from offset 0 (used for small uniform/staging buffers).
    pub fn write_all(
        &mut self,
        device: &wgpu::Device,
        queue: &wgpu::Queue,
        data: &[u8],
    ) -> (bool, u64) {
        let reallocated = self.ensure(device, data.len() as u64);
        if !data.is_empty() {
            let buffer = self.buffer.as_ref().expect("ensured buffer");
            queue.write_buffer(buffer, 0, data);
            self.mirror.invalidate();
            (reallocated, data.len() as u64)
        } else {
            (reallocated, 0)
        }
    }

    /// Releases GPU and CPU memory held by this buffer.
    pub fn trim(&mut self) {
        self.buffer = None;
        self.capacity = 0;
        self.generation = self.generation.wrapping_add(1);
        self.mirror.trim();
    }
}

#[inline]
pub(crate) const fn align_up_u64(value: u64, alignment: u64) -> u64 {
    if alignment == 0 {
        return value;
    }
    value.div_ceil(alignment).saturating_mul(alignment)
}

#[inline]
pub(crate) const fn align_up_usize(value: usize, alignment: usize) -> usize {
    if alignment == 0 {
        return value;
    }
    value.div_ceil(alignment).saturating_mul(alignment)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn exact_mirror_uploads_only_changed_blocks() {
        let mut mirror = RangeUploadMirror::default();
        let mut data = vec![1u8; 4096];
        let mut ranges = Vec::new();
        let (bytes, calls) = mirror.upload(&data, |off, s| ranges.push((off, s.len())));
        assert_eq!((bytes, calls), (4096, 1));

        ranges.clear();
        let (bytes, calls) = mirror.upload(&data, |off, s| ranges.push((off, s.len())));
        assert_eq!((bytes, calls), (0, 0));

        data[1024] = 9;
        ranges.clear();
        let (bytes, calls) = mirror.upload(&data, |off, s| ranges.push((off, s.len())));
        assert_eq!((bytes, calls), (256, 1));
        assert_eq!(ranges, vec![(1024, 256)]);
    }

    #[test]
    fn page_hashed_mirror_elides_unchanged_pages() {
        let mut mirror = RangeUploadMirror::default();
        let mut data = vec![3u8; 128 * 1024];
        let (bytes, calls) = mirror.upload(&data, |_, _| {});
        assert_eq!((bytes, calls), (128 * 1024, 1));

        let (bytes, calls) = mirror.upload(&data, |_, _| {});
        assert_eq!((bytes, calls), (0, 0));

        data[64 * 1024 + 17] = 42;
        let mut ranges = Vec::new();
        let (bytes, calls) = mirror.upload(&data, |off, s| ranges.push((off, s.len())));
        assert_eq!((bytes, calls), (2048, 1));
        assert_eq!(ranges, vec![(64 * 1024, 2048)]);
    }
}
