//! Typed source MIL blur and drop-shadow packets and animated parameter snapshots.
use super::{resources::Record, *};

pub(super) const TYPE_BLUR_EFFECT: u32 = 36;
pub(super) const TYPE_DROP_SHADOW_EFFECT: u32 = 37;

#[derive(Clone, Copy)]
pub(super) enum FilterEffect {
    Blur {
        radius: f64,
        box_kernel: bool,
    },
    DropShadow {
        radius: f64,
        depth: f64,
        direction: f64,
        opacity: f64,
        color: [f32; 4],
    },
}

enum FilterPacket {
    Blur {
        radius: f64,
        animation: u32,
        kernel: u32,
        bias: u32,
    },
    DropShadow {
        radius: f64,
        depth: f64,
        direction: f64,
        opacity: f64,
        color: [f32; 4],
        animations: [u32; 5],
        bias: u32,
    },
}

impl FilterPacket {
    fn read(view: MilCommandView<'_>) -> Result<Self> {
        let view = view.exact()?;
        match view.kind {
            MilCommand::BlurEffect => Ok(Self::Blur {
                radius: view.double(8)?,
                animation: view.word(16)?,
                kernel: view.word(20)?,
                bias: view.word(24)?,
            }),
            MilCommand::DropShadowEffect => Ok(Self::DropShadow {
                depth: view.double(8)?,
                color: view.floats(16)?,
                direction: view.double(32)?,
                opacity: view.double(40)?,
                radius: view.double(48)?,
                animations: [
                    view.word(56)?,
                    view.word(60)?,
                    view.word(64)?,
                    view.word(68)?,
                    view.word(72)?,
                ],
                bias: view.word(76)?,
            }),
            _ => Err(MilStatus::InvalidHandle),
        }
    }

    fn animations(&self) -> [u32; 5] {
        match *self {
            Self::Blur { animation, .. } => [animation, 0, 0, 0, 0],
            Self::DropShadow { animations, .. } => animations,
        }
    }

    fn validate(&self, graph: &ResourceGraph) -> Result<Vec<u32>> {
        if matches!(self, Self::Blur { kernel, .. } if *kernel > 1) {
            return Err(MilStatus::UnsupportedCommand);
        }
        let mut dependencies = Vec::new();
        for (index, handle) in self.animations().into_iter().enumerate() {
            if handle != 0 {
                let kind = if index == 1 { TYPE_COLOR } else { TYPE_DOUBLE };
                graph.require(handle, kind)?;
                dependencies
                    .try_reserve(1)
                    .map_err(|_| MilStatus::CapacityExceeded)?;
                dependencies.push(handle);
            }
        }
        let valid = match *self {
            Self::Blur { radius, bias, .. } => radius.is_finite() && bias <= 1,
            Self::DropShadow {
                depth,
                radius,
                direction,
                opacity,
                color,
                bias,
                ..
            } => {
                finite(&[depth, radius, direction, opacity])
                    && color.into_iter().all(f32::is_finite)
                    && bias <= 1
            }
        };
        if !valid {
            return Err(MilStatus::MalformedBatch);
        }
        Ok(dependencies)
    }

    fn resolve(self, graph: &ResourceGraph) -> Result<FilterEffect> {
        match self {
            Self::Blur {
                radius,
                animation,
                kernel,
                ..
            } => {
                let radius = graph.animated_double(nonnegative(radius), animation)?;
                if !finite_f32(&[radius]) {
                    return Err(MilStatus::InvalidGraph);
                }
                Ok(FilterEffect::Blur {
                    radius: nonnegative(radius),
                    box_kernel: kernel == 1,
                })
            }
            Self::DropShadow {
                radius,
                depth,
                direction,
                opacity,
                mut color,
                animations,
                ..
            } => {
                let depth = graph.animated_double(nonnegative(depth), animations[0])?;
                if animations[1] != 0 {
                    color = graph.record(animations[1], TYPE_COLOR)?.view().floats(8)?;
                }
                let direction = graph.animated_double(direction, animations[2])?;
                let opacity = graph.animated_double(opacity.clamp(0.0, 1.0), animations[3])?;
                let radius = graph.animated_double(nonnegative(radius), animations[4])?;
                if !finite_f32(&[radius, depth, direction, opacity])
                    || !color.into_iter().all(f32::is_finite)
                {
                    return Err(MilStatus::InvalidGraph);
                }
                Ok(FilterEffect::DropShadow {
                    radius: nonnegative(radius),
                    depth: nonnegative(depth),
                    direction,
                    opacity: opacity.clamp(0.0, 1.0),
                    color,
                })
            }
        }
    }
}

impl ResourceGraph {
    pub(super) fn apply_filter_effect(&mut self, view: MilCommandView<'_>) -> Result<bool> {
        let kind = match view.kind {
            MilCommand::BlurEffect => TYPE_BLUR_EFFECT,
            MilCommand::DropShadowEffect => TYPE_DROP_SHADOW_EFFECT,
            _ => return Ok(false),
        };
        let packet = FilterPacket::read(view)?;
        let handle = view.word(4)?;
        self.require(handle, kind)?;
        let dependencies = packet.validate(self)?;
        self.update(
            handle,
            Body::Record(Record {
                kind: view.kind,
                bytes: owned(view.packet)?,
                dependencies: dependencies.into(),
            }),
        )?;
        Ok(true)
    }

    pub(super) fn is_filter_effect(&self, handle: u32) -> bool {
        self.resources
            .get(&handle)
            .is_some_and(|entry| is_filter_type(entry.kind))
    }

    pub(super) fn resolve_filter_effect(&self, handle: u32) -> Result<FilterEffect> {
        FilterPacket::read(self.typed_record(handle, is_filter_type)?.view())?.resolve(self)
    }
}

fn is_filter_type(kind: u32) -> bool {
    matches!(kind, TYPE_BLUR_EFFECT | TYPE_DROP_SHADOW_EFFECT)
}

/// Source max(0, value) retains the source's positive zero at this boundary.
fn nonnegative(value: f64) -> f64 {
    if value > 0.0 { value } else { 0.0 }
}
