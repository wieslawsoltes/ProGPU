//! Original static guideline sets and transactionally owned dynamic state.
use super::*;
use crate::native_scene::execution::wpf_guideline_offset;

const TIME_MASK: u32 = (1 << 29) - 1;
const CRITICAL_TIME: u32 = 200;
const ALLOWED_STEP: f32 = 0.05;
const BIG_JUMP: f32 = 3.0;

/// Original guideline coordinates and static or dynamic placement policy.
#[derive(Clone, Debug)]
pub struct MilGuidelineSet {
    axes: [Vec<f64>; 2],
    dynamic: bool,
}

impl MilGuidelineSet {
    /// Indicate whether the set uses the original dynamic guideline form.
    pub fn is_dynamic(&self) -> bool {
        self.dynamic
    }

    /// The original ordered axes. Dynamic values are leading/shift pairs.
    pub fn axes(&self) -> [&[f64]; 2] {
        [&self.axes[0], &self.axes[1]]
    }

    fn from_packet(view: MilCommandView<'_>, valid_handle: bool) -> Result<Self> {
        let start = MilCommand::GuidelineSet.fixed_header_size();
        if view.kind != MilCommand::GuidelineSet || view.packet.len() < start {
            return Err(MilStatus::MalformedBatch);
        }
        let bytes = [view.word(8)? as usize, view.word(12)? as usize];
        let dynamic = view.word(16)?;
        if dynamic > 1
            || bytes
                .into_iter()
                .any(|length| length % 8 != 0 || length / 8 > u16::MAX as usize)
            || bytes[0].checked_add(bytes[1]) != view.packet.len().checked_sub(start)
            || (dynamic != 0 && bytes.into_iter().any(|length| length % 16 != 0))
        {
            return Err(MilStatus::MalformedBatch);
        }
        if !valid_handle {
            return Err(MilStatus::InvalidHandle);
        }
        let mut offset = start;
        let mut axes = [Vec::new(), Vec::new()];
        for (axis, length) in axes.iter_mut().zip(bytes) {
            axis.try_reserve_exact(length / 8)
                .map_err(|_| MilStatus::CapacityExceeded)?;
            for _ in 0..length / 8 {
                let value = view.double(offset)?;
                if !fits_f32(value) {
                    return Err(MilStatus::MalformedBatch);
                }
                axis.push(value);
                offset += 8;
            }
            if dynamic == 0 {
                axis.sort_unstable_by(|a, b| a.partial_cmp(b).expect("finite guideline values"));
            }
        }
        Ok(Self {
            axes,
            dynamic: dynamic != 0,
        })
    }
}

impl ResourceGraph {
    pub(super) fn apply_guideline_set(&mut self, view: MilCommandView<'_>) -> Result<()> {
        let handle = view.word(4)?;
        let value =
            MilGuidelineSet::from_packet(view, self.require(handle, TYPE_GUIDELINE_SET).is_ok())?;
        self.update(handle, Body::GuidelineSet(Arc::new(value)))
    }

    pub(super) fn guideline_set(&self, handle: u32) -> Result<&Arc<MilGuidelineSet>> {
        match &self.require(handle, TYPE_GUIDELINE_SET)?.body {
            Body::GuidelineSet(state) => Ok(state),
            _ => Err(MilStatus::InvalidHandle),
        }
    }

    pub(super) fn render_data_owner(&self, handle: u32) -> Result<Option<&Arc<[u8]>>> {
        match &self.require(handle, TYPE_RENDER_DATA)?.body {
            Body::RenderData(data) => Ok(Some(data)),
            Body::Empty => Ok(None),
            _ => Err(MilStatus::InvalidGraph),
        }
    }
}

impl MilChannel {
    /// Borrow the exact guideline set retained under the typed source handle.
    pub fn guideline_set(&self, handle: u32) -> Result<&Arc<MilGuidelineSet>> {
        self.graph.guideline_set(handle)
    }
}

#[derive(Clone, Copy, PartialEq, Eq, Hash)]
enum Key {
    Resource(u32),
    Compact { handle: u32, offset: u32 },
}

#[derive(Clone)]
enum Owner {
    Resource(Arc<MilGuidelineSet>),
    RenderData(Arc<[u8]>),
}

impl Owner {
    fn same(&self, other: &Self) -> bool {
        match (self, other) {
            (Self::Resource(a), Self::Resource(b)) => Arc::ptr_eq(a, b),
            (Self::RenderData(a), Self::RenderData(b)) => Arc::ptr_eq(a, b),
            _ => false,
        }
    }
}

struct State {
    owner: Owner,
    axes: [Vec<AxisState>; 2],
}

#[derive(Default)]
pub(super) struct GuidelineRuntime {
    sets: HashMap<Key, State>,
}

impl GuidelineRuntime {
    /// Build a separate candidate before a new request advances runtime state.
    pub fn candidate(&self) -> Result<Self> {
        let mut sets = HashMap::new();
        sets.try_reserve(self.sets.len())
            .map_err(|_| MilStatus::CapacityExceeded)?;
        for (&key, state) in &self.sets {
            let mut axes = [Vec::new(), Vec::new()];
            for (output, source) in axes.iter_mut().zip(&state.axes) {
                output
                    .try_reserve_exact(source.len())
                    .map_err(|_| MilStatus::CapacityExceeded)?;
                output.extend_from_slice(source);
            }
            sets.insert(
                key,
                State {
                    owner: state.owner.clone(),
                    axes,
                },
            );
        }
        Ok(Self { sets })
    }

    /// Changes to another graph preserve only its actual immutable owners.
    /// A delete and recreate of the same handle starts a fresh runtime.
    pub fn retain_graph(&mut self, graph: &ResourceGraph) {
        self.sets.retain(|key, state| match (key, &state.owner) {
            (Key::Resource(handle), Owner::Resource(owner)) => graph
                .guideline_set(*handle)
                .is_ok_and(|value| Arc::ptr_eq(value, owner)),
            (Key::Compact { handle, .. }, Owner::RenderData(owner)) => graph
                .render_data_owner(*handle)
                .is_ok_and(|value| value.is_some_and(|value| Arc::ptr_eq(value, owner))),
            _ => false,
        });
    }

    fn state(&mut self, key: Key, owner: Owner) -> Result<&mut State> {
        if self
            .sets
            .get(&key)
            .is_none_or(|value| !value.owner.same(&owner))
        {
            self.sets
                .try_reserve(1)
                .map_err(|_| MilStatus::CapacityExceeded)?;
            self.sets.insert(
                key,
                State {
                    owner,
                    axes: [Vec::new(), Vec::new()],
                },
            );
        }
        self.sets.get_mut(&key).ok_or(MilStatus::InvalidGraph)
    }
}

pub(super) struct GuidelineFrame {
    pub runtime: GuidelineRuntime,
    pub dpi: [f64; 2],
    time_ns: u64,
    time_ms: u32,
    visual_brush: bool,
    pub needs_more_cycles: bool,
}

impl GuidelineFrame {
    pub(super) fn set_visual_brush(&mut self, selected: bool) -> bool {
        std::mem::replace(&mut self.visual_brush, selected)
    }

    pub fn new(runtime: GuidelineRuntime, dpi: [f64; 2], time_ns: u64, visual_brush: bool) -> Self {
        Self {
            runtime,
            dpi,
            time_ns,
            time_ms: (time_ns / 1_000_000) as u32,
            visual_brush,
            needs_more_cycles: false,
        }
    }

    pub fn next_due_time_nanoseconds(&self) -> u64 {
        if self.needs_more_cycles {
            self.time_ns.saturating_add(50_000_000)
        } else {
            0
        }
    }

    pub(super) fn resolve_resource(
        &mut self,
        handle: u32,
        set: &Arc<MilGuidelineSet>,
        transform: [f64; 6],
    ) -> Result<Option<DynamicAxes>> {
        self.resolve(
            Key::Resource(handle),
            Owner::Resource(set.clone()),
            set.axes(),
            transform,
        )
    }

    pub(super) fn resolve_compact(
        &mut self,
        handle: u32,
        owner: &Arc<[u8]>,
        view: MilCommandView<'_>,
        transform: [f64; 6],
    ) -> Result<Option<DynamicAxes>> {
        let view = view.exact()?;
        let values = match view.kind {
            MilCommand::PushGuidelineY1 => [view.double(4)?, 0.0],
            MilCommand::PushGuidelineY2 => view.doubles(4)?,
            _ => return Err(MilStatus::MalformedBatch),
        };
        if !values.into_iter().all(fits_f32) {
            return Err(MilStatus::MalformedBatch);
        }
        self.resolve(
            Key::Compact {
                handle,
                offset: view.offset,
            },
            Owner::RenderData(owner.clone()),
            [&[], &values],
            transform,
        )
    }

    fn resolve(
        &mut self,
        key: Key,
        owner: Owner,
        values: [&[f64]; 2],
        [a, b, c, d, x, y]: [f64; 6],
    ) -> Result<Option<DynamicAxes>> {
        if (b != 0.0 || c != 0.0) && self.visual_brush {
            return Ok(None);
        }
        let state = self.runtime.state(key, owner)?;
        for (runtime, axis) in state.axes.iter_mut().zip(values) {
            let count = axis.len() / 2;
            runtime
                .try_reserve_exact(count.saturating_sub(runtime.len()))
                .map_err(|_| MilStatus::CapacityExceeded)?;
            runtime.resize(count, AxisState::default());
        }
        if b != 0.0 || c != 0.0 {
            for axis in state.axes.iter_mut().flatten() {
                axis.phase = Phase::Flight;
                axis.bump_time = self.time_ms;
            }
            return Ok(None);
        }
        let mut result = DynamicAxes::default();
        for (index, ((value, runtime), (scale, translation))) in values
            .into_iter()
            .zip(&mut state.axes)
            .zip([(a, x), (d, y)])
            .enumerate()
        {
            let coordinates = &mut result.coordinates[index];
            let offsets = &mut result.offsets[index];
            coordinates
                .try_reserve_exact(runtime.len())
                .map_err(|_| MilStatus::CapacityExceeded)?;
            offsets
                .try_reserve_exact(runtime.len())
                .map_err(|_| MilStatus::CapacityExceeded)?;
            let dpi = self.dpi[index] as f32;
            let physical_scale = scale as f32 * dpi;
            let physical_translation = translation as f32 * dpi;
            for (pair, runtime) in value.chunks_exact(2).zip(runtime) {
                let given = pair[0] as f32 * physical_scale + physical_translation;
                let leading_offset = if self.visual_brush {
                    wpf_guideline_offset(given)
                } else {
                    self.needs_more_cycles |= runtime.advance(given, self.time_ms);
                    runtime.last_offset
                };
                let shift = pair[1] as f32 * physical_scale;
                coordinates.push(f64::from((given + shift) / dpi));
                offsets.push(f64::from(leading_offset + wpf_guideline_offset(shift)));
            }
            if scale < 0.0 {
                coordinates.reverse();
                offsets.reverse();
            }
        }
        Ok(Some(result))
    }
}

#[derive(Default)]
pub(super) struct DynamicAxes {
    pub coordinates: [Vec<f64>; 2],
    pub offsets: [Vec<f64>; 2],
}

#[derive(Clone, Copy, Default)]
enum Phase {
    #[default]
    Start,
    Quiet,
    Animation,
    Landing,
    Flight,
}

#[derive(Clone, Copy, Default)]
struct AxisState {
    phase: Phase,
    bump_time: u32,
    last_coordinate: f32,
    last_offset: f32,
}

impl AxisState {
    fn advance(&mut self, coordinate: f32, now: u32) -> bool {
        let recent = now.wrapping_sub(self.bump_time) & TIME_MASK < CRITICAL_TIME;
        let bumped = self.last_coordinate != coordinate;
        match self.phase {
            Phase::Start | Phase::Flight => {
                self.last_coordinate = coordinate;
                self.last_offset = wpf_guideline_offset(coordinate);
                self.bump_time = now & TIME_MASK;
                self.phase = Phase::Quiet;
                false
            }
            Phase::Quiet => {
                let mut animation = false;
                if bumped {
                    if (coordinate - self.last_coordinate).abs() >= BIG_JUMP {
                        self.bump_time = now.wrapping_sub(CRITICAL_TIME) & TIME_MASK;
                    } else {
                        self.bump_time = now & TIME_MASK;
                        animation = recent;
                    }
                    self.last_coordinate = coordinate;
                }
                if animation {
                    self.phase = Phase::Animation;
                    self.last_offset = 0.0;
                } else {
                    self.last_offset = wpf_guideline_offset(coordinate);
                }
                animation
            }
            Phase::Animation => {
                if bumped {
                    self.bump_time = now & TIME_MASK;
                    self.last_coordinate = coordinate;
                } else if !recent {
                    self.phase = Phase::Landing;
                }
                self.last_offset = 0.0;
                true
            }
            Phase::Landing => {
                if bumped {
                    self.bump_time = now & TIME_MASK;
                    self.last_coordinate = coordinate;
                    self.phase = Phase::Animation;
                    self.last_offset = 0.0;
                    return true;
                }
                let final_offset = wpf_guideline_offset(coordinate);
                let distance = final_offset - self.last_offset;
                if distance.abs() > ALLOWED_STEP {
                    self.last_offset += ALLOWED_STEP.copysign(distance);
                    true
                } else {
                    self.last_offset = final_offset;
                    self.phase = Phase::Quiet;
                    false
                }
            }
        }
    }
}

fn fits_f32(value: f64) -> bool {
    (-f64::from(f32::MAX)..=f64::from(f32::MAX)).contains(&value)
}
