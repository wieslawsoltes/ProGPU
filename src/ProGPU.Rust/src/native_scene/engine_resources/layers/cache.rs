//! Original O(1) retained output key. Recording a key never manufactures pixels.
/// Exact source identity and physical texture generation of a retained layer output.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct NativeLayerOutputKey {
    /// Original scene or source content hash.
    pub scene_hash: u64,
    /// Original source operation or stable cache identity.
    pub operation_id: u64,
    /// Generation of the actual retained output texture.
    pub texture_generation: u32,
    /// Physical width of the exact output allocation.
    pub width: u32,
    /// Physical height of the exact output allocation.
    pub height: u32,
}
/// Latest submitted output identity retained for one actual layer slot.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct NativeLayerOutputCache {
    key: NativeLayerOutputKey,
    valid: bool,
}
impl NativeLayerOutputCache {
    /// Test whether this exact output generation is currently retained.
    pub fn hit(&self, key: NativeLayerOutputKey) -> bool {
        self.valid && key.scene_hash != 0 && key.operation_id != 0 && self.key == key
    }
    /// Return the last submitted output identity, when available.
    pub fn key(&self) -> Option<NativeLayerOutputKey> {
        self.valid.then_some(self.key)
    }
    /// Called only for actual successfully encoded output by the parent executor;
    /// GPU cache publication is deferred until the corresponding submit succeeds.
    pub fn record_output(&mut self, key: NativeLayerOutputKey) {
        self.key = key;
        self.valid = key.scene_hash != 0 && key.operation_id != 0;
    }
    /// Remove the previous output's eligibility for retained replay.
    pub fn invalidate(&mut self) {
        *self = Self::default();
    }
}
