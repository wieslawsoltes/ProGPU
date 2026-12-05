//! Original compact 2D clip-span command encoding. Resource words name owned
//! typed table entries in Rust. They are never pointers or external wire data.
use crate::Error;

const SET_PIPELINE: u64 = 1;
const SET_BIND_GROUP: u64 = 2;
const SET_VERTEX_BUFFER: u64 = 3;
const SET_INDEX_BUFFER: u64 = 4;
const DRAW: u64 = 5;
const DRAW_INDEXED: u64 = 6;

pub(crate) const BIND_GROUP_COUNT: usize = 4;
pub(crate) const KEPT_BUNDLE_MIN_DRAWS: usize = 8;
pub(crate) const WHOLE_BUFFER: u64 = u64::MAX;

#[derive(Clone, Copy, Debug)]
pub(crate) enum SpanCommand {
    Pipeline(u64),
    BindGroup {
        slot: u32,
        resource: u64,
    },
    Vertex {
        resource: u64,
        size: u64,
    },
    Index {
        resource: u64,
        size: u64,
    },
    Draw {
        vertex_count: u32,
        instance_count: u32,
        first_vertex: u32,
        first_instance: u32,
    },
    Indexed {
        index_count: u32,
        first_index: u32,
        base_vertex: i32,
    },
}

#[derive(Default)]
pub(crate) struct SpanWords(Vec<u64>);

impl SpanWords {
    pub fn as_slice(&self) -> &[u64] {
        &self.0
    }

    pub fn push(&mut self, command: SpanCommand) -> Result<(), Error> {
        let (words, count) = match command {
            SpanCommand::Pipeline(resource) => ([SET_PIPELINE, resource, 0], 2),
            SpanCommand::BindGroup { slot, resource } if slot < BIND_GROUP_COUNT as u32 => {
                ([SET_BIND_GROUP | (u64::from(slot) << 8), resource, 0], 2)
            }
            SpanCommand::BindGroup { .. } => return Err(Error::InvalidInput),
            SpanCommand::Vertex { resource, size } => ([SET_VERTEX_BUFFER, resource, size], 3),
            SpanCommand::Index { resource, size } => ([SET_INDEX_BUFFER, resource, size], 3),
            SpanCommand::Draw {
                vertex_count,
                instance_count,
                first_vertex,
                first_instance,
            } => (
                [
                    DRAW,
                    pair(vertex_count, instance_count),
                    pair(first_vertex, first_instance),
                ],
                3,
            ),
            SpanCommand::Indexed {
                index_count,
                first_index,
                base_vertex,
            } => (
                [
                    DRAW_INDEXED,
                    pair(index_count, first_index),
                    u64::from(base_vertex as u32),
                ],
                3,
            ),
        };
        if self.0.len() > u32::MAX as usize - count {
            return Err(Error::Capacity);
        }
        self.0.try_reserve(count).map_err(|_| Error::Capacity)?;
        self.0.extend_from_slice(&words[..count]);
        Ok(())
    }

    pub fn visit(
        &self,
        mut visitor: impl FnMut(SpanCommand) -> Result<(), Error>,
    ) -> Result<(), Error> {
        let mut words = self.as_slice();
        while let [head, ..] = words {
            let opcode = head & 0xFF;
            let count = if matches!(opcode, SET_PIPELINE | SET_BIND_GROUP) {
                2
            } else {
                3
            };
            let (command, remaining) = words.split_at_checked(count).ok_or(Error::InvalidInput)?;
            let first = command[1];
            let second = command.get(2).copied().unwrap_or_default();
            let decoded = match opcode {
                SET_PIPELINE => SpanCommand::Pipeline(first),
                SET_BIND_GROUP => {
                    let slot = (head >> 8) as u32;
                    if slot >= BIND_GROUP_COUNT as u32 {
                        return Err(Error::InvalidInput);
                    }
                    SpanCommand::BindGroup {
                        slot,
                        resource: first,
                    }
                }
                SET_VERTEX_BUFFER => SpanCommand::Vertex {
                    resource: first,
                    size: second,
                },
                SET_INDEX_BUFFER => SpanCommand::Index {
                    resource: first,
                    size: second,
                },
                DRAW => SpanCommand::Draw {
                    vertex_count: first as u32,
                    instance_count: (first >> 32) as u32,
                    first_vertex: second as u32,
                    first_instance: (second >> 32) as u32,
                },
                DRAW_INDEXED => SpanCommand::Indexed {
                    index_count: first as u32,
                    first_index: (first >> 32) as u32,
                    base_vertex: second as u32 as i32,
                },
                _ => return Err(Error::InvalidInput),
            };
            visitor(decoded)?;
            words = remaining;
        }
        Ok(())
    }
}

fn pair(low: u32, high: u32) -> u64 {
    u64::from(low) | (u64::from(high) << 32)
}

/// Volatile GPU identity is supplied separately from the packed instruction
/// words. The digest selects a cache bucket, with exact comparison on hits.
pub(crate) fn hash_span_words(seed: u64, words: impl IntoIterator<Item = u64>) -> u64 {
    let mut hash = 14695981039346656037u64 ^ seed;
    for word in words {
        hash ^= word;
        hash = hash.wrapping_mul(1099511628211);
        hash ^= hash >> 29;
    }
    hash
}
