//! Zero-copy borrowed `PGS1` stream reader and retained group-tree delta state.

use crate::{
    Error,
    native_scene::wire::{self, constants::*},
};
use std::collections::HashMap;

/// Zero-copy view over a validated `PGS1` binary scene stream.
#[derive(Clone, Copy)]
pub(crate) struct BorrowedStream<'a> {
    bytes: &'a [u8],
    header: wire::Header,
    resources_offset: usize,
    resource_stride: usize,
    commands_offset: usize,
    command_stride: usize,
    arena_offset: usize,
}

impl<'a> BorrowedStream<'a> {
    /// Parses the `PGS1` header and verifies directory & arena table bounds in O(1).
    #[inline]
    pub fn parse(bytes: &'a [u8]) -> Result<Self, Error> {
        if bytes.len() < wire::Header::WIRE_SIZE || bytes.len() > SCENE_MAX_STREAM_BYTES as usize {
            return Err(Error::InvalidInput);
        }
        let header = wire::Header::read(bytes).ok_or(Error::InvalidInput)?;
        if header.magic != SCENE_STREAM_MAGIC
            || header.stream_version != SCENE_STREAM_VERSION
            || header.endian_marker != SCENE_STREAM_ENDIAN_MARKER
            || (header.struct_size as usize) < wire::Header::WIRE_SIZE
            || (header.total_size as usize) != bytes.len()
            || header.resource_count > SCENE_MAX_RESOURCES
            || header.command_count > SCENE_MAX_COMMANDS
        {
            return Err(Error::InvalidInput);
        }
        let resource_stride = (header.resource_stride as usize).max(wire::Resource::WIRE_SIZE);
        let command_stride = (header.command_stride as usize).max(wire::Command::WIRE_SIZE);
        let resources_offset = header.resource_offset as usize;
        let commands_offset = header.command_offset as usize;
        let arena_offset = header.arena_offset as usize;
        let resources_end = (header.resource_count as usize)
            .checked_mul(resource_stride)
            .and_then(|n| resources_offset.checked_add(n))
            .ok_or(Error::InvalidInput)?;
        let commands_end = (header.command_count as usize)
            .checked_mul(command_stride)
            .and_then(|n| commands_offset.checked_add(n))
            .ok_or(Error::InvalidInput)?;
        let arena_end = arena_offset
            .checked_add(header.arena_size as usize)
            .ok_or(Error::InvalidInput)?;
        if resources_end > bytes.len() || commands_end > bytes.len() || arena_end > bytes.len() {
            return Err(Error::InvalidInput);
        }
        Ok(Self {
            bytes,
            header,
            resources_offset,
            resource_stride,
            commands_offset,
            command_stride,
            arena_offset,
        })
    }

    #[inline]
    pub fn header(&self) -> wire::Header {
        self.header
    }

    #[inline]
    pub fn is_group_delta(&self) -> bool {
        (self.header.flags & SCENE_FLAG_GROUP_DELTA) != 0
    }

    #[inline]
    pub fn resource_count(&self) -> u32 {
        self.header.resource_count
    }

    #[inline]
    pub fn command_count(&self) -> u32 {
        self.header.command_count
    }

    #[inline]
    pub fn resource(&self, index: u32) -> Option<wire::Resource> {
        if index >= self.header.resource_count {
            return None;
        }
        let off = self.resources_offset + (index as usize) * self.resource_stride;
        wire::Resource::read(&self.bytes[off..])
    }

    #[inline]
    pub fn resource_payload(&self, res: wire::Resource) -> Option<&'a [u8]> {
        if res.payload_size == 0 {
            return Some(&[]);
        }
        let start = res.payload_offset as usize;
        let end = start.checked_add(res.payload_size as usize)?;
        let arena_end = self
            .arena_offset
            .checked_add(self.header.arena_size as usize)?;
        if start < self.arena_offset || end > arena_end {
            return None;
        }
        self.bytes.get(start..end)
    }

    #[inline]
    pub fn resource_auxiliary(&self, res: wire::Resource) -> Option<&'a [u8]> {
        if res.auxiliary_size == 0 {
            return Some(&[]);
        }
        let start = res.auxiliary_offset as usize;
        let end = start.checked_add(res.auxiliary_size as usize)?;
        let arena_end = self
            .arena_offset
            .checked_add(self.header.arena_size as usize)?;
        if start < self.arena_offset || end > arena_end {
            return None;
        }
        self.bytes.get(start..end)
    }

    #[inline]
    pub fn command(&self, index: u32) -> Option<wire::Command> {
        if index >= self.header.command_count {
            return None;
        }
        let off = self.commands_offset + (index as usize) * self.command_stride;
        wire::Command::read(&self.bytes[off..])
    }

    #[inline]
    pub fn command_payload(&self, cmd: wire::Command) -> Option<&'a [u8]> {
        if cmd.payload_size == 0 {
            return Some(&[]);
        }
        let start = cmd.payload_offset as usize;
        let end = start.checked_add(cmd.payload_size as usize)?;
        let arena_end = self
            .arena_offset
            .checked_add(self.header.arena_size as usize)?;
        if start < self.arena_offset || end > arena_end {
            return None;
        }
        self.bytes.get(start..end)
    }

    #[inline]
    pub fn bytes(&self) -> &'a [u8] {
        self.bytes
    }
}

/// Metrics returned by `NativeEngine::apply_group_delta`.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct NativeGroupDeltaMetrics {
    /// Number of delta records applied.
    pub record_count: u32,
    /// Total live groups in the scene tree (excluding root 0).
    pub group_count: u64,
    /// Total bytes of fragment streams stored across all groups.
    pub content_bytes: u64,
    /// Number of group contents replaced in this delta.
    pub contents_replaced: u64,
    /// Number of group contents skipped because content hash matched.
    pub contents_unchanged: u64,
}

/// Metadata queried for a single retained group.
#[derive(Clone, Copy, Debug, Default)]
pub struct NativeGroupInfo {
    /// Child index within the parent group.
    pub index: u32,
    /// Parent group ID (`0` for root).
    pub parent_id: u64,
    /// Number of direct children.
    pub child_count: u64,
    /// Size of the stored scene fragment in bytes.
    pub content_size: u64,
    /// 64-bit content hash of the stored scene fragment.
    pub content_hash: u64,
    /// Group properties (transform, clip, opacity).
    pub properties: wire::GroupProperties,
}

#[derive(Clone)]
pub(crate) struct GroupNode {
    pub parent_id: u64,
    pub children: Vec<u64>,
    pub properties: wire::GroupProperties,
    pub content: Vec<u8>,
    pub content_hash: u64,
}

impl Default for GroupNode {
    fn default() -> Self {
        Self {
            parent_id: 0,
            children: Vec::new(),
            properties: default_group_properties(),
            content: Vec::new(),
            content_hash: 0,
        }
    }
}

#[inline]
fn default_group_properties() -> wire::GroupProperties {
    wire::GroupProperties {
        mask: 0,
        clip_kind: GROUP_CLIP_NONE,
        transform: wire::Affine2d {
            m11: 1.0,
            m12: 0.0,
            m21: 0.0,
            m22: 1.0,
            m31: 0.0,
            m32: 0.0,
        },
        clip_rect: wire::ImageRect::default(),
        clip_radius_x: 0.0,
        clip_radius_y: 0.0,
        opacity: 1.0,
        reserved: 0,
    }
}

/// Retained scene group tree supporting atomic delta updates.
#[derive(Clone, Default)]
pub(crate) struct GroupTree {
    pub generation: u64,
    pub root_children: Vec<u64>,
    pub nodes: HashMap<u64, GroupNode>,
    pub total_content_bytes: u64,
}

impl GroupTree {
    fn is_ancestor(&self, ancestor_id: u64, mut node_id: u64) -> bool {
        let mut guard = 0usize;
        while node_id != 0 && guard <= self.nodes.len() {
            if node_id == ancestor_id {
                return true;
            }
            let Some(node) = self.nodes.get(&node_id) else {
                break;
            };
            node_id = node.parent_id;
            guard += 1;
        }
        false
    }

    pub fn apply_delta(
        &mut self,
        stream: BorrowedStream<'_>,
    ) -> Result<NativeGroupDeltaMetrics, Error> {
        if !stream.is_group_delta() || stream.resource_count() != 0 {
            return Err(Error::InvalidInput);
        }
        let cmd_count = stream.command_count();
        let mut metrics = NativeGroupDeltaMetrics {
            record_count: cmd_count,
            ..Default::default()
        };

        // Pre-validate all records before mutating so failures leave tree unchanged.
        for i in 0..cmd_count {
            let cmd = stream.command(i).ok_or(Error::InvalidInput)?;
            let payload = stream.command_payload(cmd).ok_or(Error::InvalidInput)?;
            let rec = wire::GroupRecord::read(payload).ok_or(Error::InvalidInput)?;
            if (rec.struct_size as usize) < wire::GroupRecord::WIRE_SIZE || rec.group_id == 0 {
                return Err(Error::InvalidInput);
            }
            match cmd.kind {
                SCENE_COMMAND_GROUP_ADD
                | SCENE_COMMAND_GROUP_REMOVE
                | SCENE_COMMAND_GROUP_PROPERTIES
                | SCENE_COMMAND_GROUP_MOVE => {}
                SCENE_COMMAND_GROUP_CONTENT => {
                    if rec.fragment_size > 0 {
                        let start = rec.fragment_offset as usize;
                        let end = start
                            .checked_add(rec.fragment_size as usize)
                            .ok_or(Error::InvalidInput)?;
                        let frag = stream.bytes().get(start..end).ok_or(Error::InvalidInput)?;
                        let _ = BorrowedStream::parse(frag)?;
                    }
                }
                _ => return Err(Error::InvalidInput),
            }
        }

        // Apply on a working copy so any mid-delta error leaves `self` untouched (atomic!).
        let mut next = self.clone();
        for i in 0..cmd_count {
            let cmd = stream.command(i).ok_or(Error::InvalidInput)?;
            let payload = stream.command_payload(cmd).ok_or(Error::InvalidInput)?;
            let rec = wire::GroupRecord::read(payload).ok_or(Error::InvalidInput)?;
            match cmd.kind {
                SCENE_COMMAND_GROUP_ADD => {
                    if next.nodes.contains_key(&rec.group_id) {
                        return Err(Error::InvalidInput);
                    }
                    let mut node = GroupNode {
                        parent_id: rec.parent_id,
                        ..Default::default()
                    };
                    apply_props(&mut node.properties, &rec.properties);
                    next.insert_child(rec.parent_id, rec.index, rec.group_id)?;
                    next.nodes.insert(rec.group_id, node);
                }
                SCENE_COMMAND_GROUP_REMOVE => {
                    next.remove_subtree(rec.group_id);
                }
                SCENE_COMMAND_GROUP_CONTENT => {
                    let frag = if rec.fragment_size == 0 {
                        &[][..]
                    } else {
                        let start = rec.fragment_offset as usize;
                        let end = start + rec.fragment_size as usize;
                        &stream.bytes()[start..end]
                    };
                    let hash = hash_bytes(frag);
                    let node = next
                        .nodes
                        .get_mut(&rec.group_id)
                        .ok_or(Error::InvalidInput)?;
                    if node.content_hash == hash && node.content.as_slice() == frag {
                        metrics.contents_unchanged += 1;
                    } else {
                        next.total_content_bytes = next
                            .total_content_bytes
                            .saturating_sub(node.content.len() as u64);
                        node.content.clear();
                        node.content.extend_from_slice(frag);
                        node.content_hash = hash;
                        next.total_content_bytes += node.content.len() as u64;
                        metrics.contents_replaced += 1;
                    }
                }
                SCENE_COMMAND_GROUP_PROPERTIES => {
                    let node = next
                        .nodes
                        .get_mut(&rec.group_id)
                        .ok_or(Error::InvalidInput)?;
                    apply_props(&mut node.properties, &rec.properties);
                }
                SCENE_COMMAND_GROUP_MOVE => {
                    let old_parent = next
                        .nodes
                        .get(&rec.group_id)
                        .ok_or(Error::InvalidInput)?
                        .parent_id;
                    if rec.parent_id != 0 && next.is_ancestor(rec.group_id, rec.parent_id) {
                        return Err(Error::InvalidInput);
                    }
                    if rec.parent_id != 0 && !next.nodes.contains_key(&rec.parent_id) {
                        return Err(Error::InvalidInput);
                    }
                    next.detach_child(old_parent, rec.group_id);
                    next.insert_child(rec.parent_id, rec.index, rec.group_id)?;
                    if let Some(node) = next.nodes.get_mut(&rec.group_id) {
                        node.parent_id = rec.parent_id;
                    }
                }
                _ => return Err(Error::InvalidInput),
            }
        }
        next.generation = stream.header().generation;
        metrics.group_count = next.nodes.len() as u64;
        metrics.content_bytes = next.total_content_bytes;
        *self = next;
        Ok(metrics)
    }

    pub fn info(&self, group_id: u64) -> Option<NativeGroupInfo> {
        let node = self.nodes.get(&group_id)?;
        let siblings = if node.parent_id == 0 {
            &self.root_children
        } else {
            &self.nodes.get(&node.parent_id)?.children
        };
        let index = siblings.iter().position(|&id| id == group_id).unwrap_or(0) as u32;
        Some(NativeGroupInfo {
            index,
            parent_id: node.parent_id,
            child_count: node.children.len() as u64,
            content_size: node.content.len() as u64,
            content_hash: node.content_hash,
            properties: node.properties,
        })
    }

    fn insert_child(&mut self, parent_id: u64, index: u32, child_id: u64) -> Result<(), Error> {
        let list = if parent_id == 0 {
            &mut self.root_children
        } else {
            &mut self
                .nodes
                .get_mut(&parent_id)
                .ok_or(Error::InvalidInput)?
                .children
        };
        if index == GROUP_APPEND || (index as usize) >= list.len() {
            list.push(child_id);
        } else {
            list.insert(index as usize, child_id);
        }
        Ok(())
    }

    fn detach_child(&mut self, parent_id: u64, child_id: u64) {
        let list = if parent_id == 0 {
            &mut self.root_children
        } else if let Some(parent) = self.nodes.get_mut(&parent_id) {
            &mut parent.children
        } else {
            return;
        };
        if let Some(pos) = list.iter().position(|&id| id == child_id) {
            list.remove(pos);
        }
    }

    fn remove_subtree(&mut self, group_id: u64) {
        if let Some(node) = self.nodes.remove(&group_id) {
            self.detach_child(node.parent_id, group_id);
            self.total_content_bytes = self
                .total_content_bytes
                .saturating_sub(node.content.len() as u64);
            let mut stack = node.children;
            while let Some(child) = stack.pop() {
                if let Some(sub) = self.nodes.remove(&child) {
                    self.total_content_bytes = self
                        .total_content_bytes
                        .saturating_sub(sub.content.len() as u64);
                    stack.extend(sub.children);
                }
            }
        }
    }
}

fn apply_props(dst: &mut wire::GroupProperties, src: &wire::GroupProperties) {
    if (src.mask & GROUP_PROPERTY_TRANSFORM) != 0 {
        dst.transform = src.transform;
    }
    if (src.mask & GROUP_PROPERTY_CLIP) != 0 {
        dst.clip_kind = src.clip_kind;
        dst.clip_rect = src.clip_rect;
        dst.clip_radius_x = src.clip_radius_x;
        dst.clip_radius_y = src.clip_radius_y;
    }
    if (src.mask & GROUP_PROPERTY_OPACITY) != 0 {
        dst.opacity = src.opacity;
    }
}

fn hash_bytes(bytes: &[u8]) -> u64 {
    let mut h = 0xCBF2_9CE4_8422_2325u64;
    for chunk in bytes.chunks_exact(8) {
        let w = u64::from_le_bytes([
            chunk[0], chunk[1], chunk[2], chunk[3], chunk[4], chunk[5], chunk[6], chunk[7],
        ]);
        h = (h ^ w).wrapping_mul(0x100_0000_01B3u64);
    }
    for &b in bytes.chunks_exact(8).remainder() {
        h = (h ^ u64::from(b)).wrapping_mul(0x100_0000_01B3u64);
    }
    h ^ (bytes.len() as u64)
}
