use std::cmp::Reverse;

const BORDER: u32 = 2;
const INITIAL_SIZE: u32 = 512;
const SHRINK_STEP: u32 = 256;
const EXACT_PATH_LIMIT: usize = 10;
const EXACT_NODE_LIMIT: usize = 25_000;
const EXACT_CANDIDATE_LIMIT: usize = 250_000;

#[derive(Clone)]
pub(super) struct Allocator {
    size: [u32; 2],
    maximum: u32,
    free: FreeSpace,
}

#[derive(Clone)]
enum FreeSpace {
    Shelf {
        cursor: [u32; 2],
        row_height: u32,
        left: u32,
    },
    Rectangles(Vec<Rectangle>),
}

impl Allocator {
    pub fn new(maximum: u32) -> Self {
        Self {
            size: [maximum.min(INITIAL_SIZE); 2],
            maximum,
            free: FreeSpace::Shelf {
                cursor: [BORDER; 2],
                row_height: 0,
                left: BORDER,
            },
        }
    }

    pub fn size(&self) -> [u32; 2] {
        self.size
    }

    pub fn can_shrink(&self) -> bool {
        self.size.into_iter().any(|side| side > INITIAL_SIZE)
    }

    pub fn allocate(&mut self, size: [u32; 2]) -> Option<[u32; 2]> {
        let packed = size.map(|side| side + BORDER);
        let required = packed.map(|side| side + BORDER);
        if required.into_iter().any(|side| side > self.maximum) {
            return None;
        }
        loop {
            if let Some(origin) = self.try_place(packed) {
                return Some(origin);
            }
            let old = self.size;
            let mut size =
                std::array::from_fn(|axis| grow(old[axis], required[axis], self.maximum));
            let right_strip = size == old && old[0] < old[1];
            if size == old {
                size = next_extent(old, self.maximum)?;
            }
            self.size = size;
            match &mut self.free {
                FreeSpace::Rectangles(free) => {
                    if size[0] > old[0] {
                        free.push(Rectangle {
                            origin: [old[0], BORDER],
                            size: [size[0] - old[0], old[1] - BORDER],
                        });
                    }
                    if size[1] > old[1] {
                        free.push(Rectangle {
                            origin: [BORDER, old[1]],
                            size: [size[0] - BORDER, size[1] - old[1]],
                        });
                    }
                }
                FreeSpace::Shelf {
                    cursor,
                    row_height,
                    left,
                } => {
                    if right_strip {
                        *cursor = [old[0], BORDER];
                        *row_height = 0;
                        *left = old[0];
                    } else if *left != BORDER && size[1] > old[1] {
                        // A new bottom strip can span the whole width. Previous
                        // right-strip rows still border existing allocations.
                        *cursor = [BORDER, old[1]];
                        *row_height = 0;
                        *left = BORDER;
                    }
                }
            }
        }
    }

    fn try_place(&mut self, size: [u32; 2]) -> Option<[u32; 2]> {
        match &mut self.free {
            FreeSpace::Shelf {
                cursor,
                row_height,
                left,
            } => {
                let mut origin = *cursor;
                let mut height = *row_height;
                if origin[0] + size[0] > self.size[0] {
                    origin = [*left, origin[1] + height + BORDER];
                    height = 0;
                }
                if origin[0] + size[0] > self.size[0] || origin[1] + size[1] > self.size[1] {
                    return None;
                }
                *cursor = [origin[0] + size[0], origin[1]];
                *row_height = height.max(size[1] - BORDER);
                Some(origin)
            }
            FreeSpace::Rectangles(free) => place(free, size, Heuristic::ShortSide),
        }
    }

    pub fn recover(&self, sizes: &[[u32; 2]]) -> Option<(Self, Vec<[u32; 2]>)> {
        let mut size = self.size;
        loop {
            if let Some(packed) = self.pack_at(size, sizes, true) {
                return Some(packed);
            }
            size = next_extent(size, self.maximum)?;
        }
    }

    pub fn shrink(&self, sizes: &[[u32; 2]]) -> Option<(Self, Vec<[u32; 2]>)> {
        let minimum = self.maximum.min(INITIAL_SIZE);
        let mut size = self.size;
        let mut best = None;
        loop {
            let [width, height] = size;
            let [half_width, half_height] = size.map(|side| minimum.max(side / 2));
            let mut candidates = [
                [half_width, half_height],
                [half_width, height],
                [width, half_height],
            ]
            .into_iter()
            .filter(|&candidate| candidate != size);
            let Some((allocator, origins)) =
                candidates.find_map(|size| self.pack_at(size, sizes, false))
            else {
                break;
            };
            size = allocator.size();
            best = Some((allocator, origins));
        }
        for axes in [[0, 1], [1, 0]] {
            let mut current = size;
            for axis in axes {
                while current[axis] > minimum {
                    let mut candidate = current;
                    candidate[axis] = minimum.max(current[axis].saturating_sub(SHRINK_STEP));
                    let Some(packed) = self.pack_at(candidate, sizes, false) else {
                        break;
                    };
                    current = candidate;
                    if best
                        .as_ref()
                        .is_none_or(|(allocator, _)| area(candidate) < area(allocator.size()))
                    {
                        best = Some(packed);
                    }
                }
            }
        }
        best.filter(|(allocator, _)| area(allocator.size()) * 4 <= area(self.size) * 3)
    }

    fn pack_at(
        &self,
        size: [u32; 2],
        sizes: &[[u32; 2]],
        allow_exact: bool,
    ) -> Option<(Self, Vec<[u32; 2]>)> {
        let bounds = Rectangle {
            origin: [BORDER; 2],
            size: size.map(|side| side - BORDER),
        };
        let padded: Vec<_> = sizes
            .iter()
            .map(|size| size.map(|side| side + BORDER))
            .collect();
        if padded
            .iter()
            .any(|size| size[0] > bounds.size[0] || size[1] > bounds.size[1])
            || padded.iter().map(|&size| area(size)).sum::<u64>() > area(bounds.size)
        {
            return None;
        }
        let (origins, free) = pack(bounds, &padded, allow_exact)?;
        Some((
            Self {
                size,
                maximum: self.maximum,
                free: FreeSpace::Rectangles(free),
            },
            origins,
        ))
    }
}

fn grow(mut side: u32, required: u32, maximum: u32) -> u32 {
    while side < required && side < maximum {
        side = (side * 2).min(maximum);
    }
    side
}

fn next_extent([width, height]: [u32; 2], maximum: u32) -> Option<[u32; 2]> {
    if height < maximum && (height <= width || width >= maximum) {
        Some([width, (height * 2).min(maximum)])
    } else if width < maximum {
        Some([(width * 2).min(maximum), height])
    } else {
        None
    }
}

#[derive(Clone, Copy)]
struct Rectangle {
    origin: [u32; 2],
    size: [u32; 2],
}

impl Rectangle {
    fn end(self) -> [u32; 2] {
        [self.origin[0] + self.size[0], self.origin[1] + self.size[1]]
    }

    fn overlaps(self, other: Self) -> bool {
        let end = self.end();
        let other_end = other.end();
        (0..2).all(|axis| self.origin[axis] < other_end[axis] && other.origin[axis] < end[axis])
    }

    fn contains(self, other: Self) -> bool {
        let end = self.end();
        let other_end = other.end();
        (0..2).all(|axis| self.origin[axis] <= other.origin[axis] && other_end[axis] <= end[axis])
    }
}

fn area([width, height]: [u32; 2]) -> u64 {
    u64::from(width) * u64::from(height)
}

#[derive(Clone, Copy)]
enum Heuristic {
    ShortSide,
    Area,
    BottomLeft,
}

fn place(free: &mut Vec<Rectangle>, size: [u32; 2], heuristic: Heuristic) -> Option<[u32; 2]> {
    let slot = free
        .iter()
        .copied()
        .filter(|space| size[0] <= space.size[0] && size[1] <= space.size[1])
        .min_by_key(|space| {
            let [x, y] = space.origin.map(u64::from);
            let dx = u64::from(space.size[0] - size[0]);
            let dy = u64::from(space.size[1] - size[1]);
            let short = dx.min(dy);
            let long = dx.max(dy);
            let waste = area(space.size) - area(size);
            match heuristic {
                Heuristic::ShortSide => [short, long, waste, y, x],
                Heuristic::Area => [waste, short, long, y, x],
                Heuristic::BottomLeft => [y + u64::from(size[1]), x, short, long, waste],
            }
        })?;
    split(
        free,
        Rectangle {
            origin: slot.origin,
            size,
        },
    );
    Some(slot.origin)
}

fn split(free: &mut Vec<Rectangle>, used: Rectangle) {
    let mut generated = Vec::new();
    let used_end = used.end();
    free.retain(|space| {
        if !space.overlaps(used) {
            return true;
        }
        let end = space.end();
        for axis in 0..2 {
            if used.origin[axis] > space.origin[axis] {
                let mut before = *space;
                before.size[axis] = used.origin[axis] - space.origin[axis];
                generated.push(before);
            }
            if used_end[axis] < end[axis] {
                let mut after = *space;
                after.origin[axis] = used_end[axis];
                after.size[axis] = end[axis] - used_end[axis];
                generated.push(after);
            }
        }
        false
    });
    for candidate in generated {
        if !free.iter().any(|space| space.contains(candidate)) {
            free.retain(|space| !candidate.contains(*space));
            free.push(candidate);
        }
    }
}

fn pack(
    bounds: Rectangle,
    sizes: &[[u32; 2]],
    allow_exact: bool,
) -> Option<(Vec<[u32; 2]>, Vec<Rectangle>)> {
    let mut order: Vec<_> = (0..sizes.len()).collect();
    let mut origins = vec![[0; 2]; sizes.len()];
    let mut free = Vec::with_capacity(sizes.len().saturating_mul(2).max(4));
    for sort in 0..4 {
        order.sort_unstable_by_key(|&index| {
            let [width, height] = sizes[index];
            let [width, height] = [u64::from(width), u64::from(height)];
            let area = width * height;
            let largest = width.max(height);
            let primary = match sort {
                1 => width,
                2 => height,
                3 => largest,
                _ => area,
            };
            (Reverse([primary, area, largest, height, width]), index)
        });
        for heuristic in [Heuristic::ShortSide, Heuristic::Area, Heuristic::BottomLeft] {
            free.clear();
            free.push(bounds);
            if order.iter().all(|&index| {
                place(&mut free, sizes[index], heuristic).is_some_and(|origin| {
                    origins[index] = origin;
                    true
                })
            }) {
                return Some((origins, free));
            }
        }
    }
    if !allow_exact || sizes.len() > EXACT_PATH_LIMIT || incompatible(sizes, bounds.size) {
        return None;
    }
    order.sort_unstable_by_key(|&index| {
        let [width, height] = sizes[index].map(u64::from);
        (
            Reverse([width * height, width.max(height), height, width]),
            index,
        )
    });
    let coordinates =
        std::array::from_fn(|axis| subset_coordinates(sizes, axis, bounds.size[axis]));
    let mut search = Search {
        bounds: bounds.size,
        coordinates,
        ordered_sizes: order.iter().map(|&i| sizes[i]).collect(),
        placed: Vec::with_capacity(order.len()),
        remaining_nodes: EXACT_NODE_LIMIT,
        remaining_candidates: EXACT_CANDIDATE_LIMIT,
    };
    if !search.place() {
        return None;
    }
    free.clear();
    free.push(bounds);
    for (&index, mut rectangle) in order.iter().zip(search.placed) {
        rectangle.origin = rectangle.origin.map(|side| side + BORDER);
        origins[index] = rectangle.origin;
        split(&mut free, rectangle);
    }
    Some((origins, free))
}

fn incompatible(sizes: &[[u32; 2]], bounds: [u32; 2]) -> bool {
    (0..2).any(|axis| {
        (3..1 << sizes.len()).any(|subset| {
            let mut required = 0;
            for (index, size) in sizes.iter().enumerate() {
                if subset & (1 << index) == 0 {
                    continue;
                }
                required += size[1 - axis];
                if (index + 1..sizes.len()).any(|other| {
                    subset & (1 << other) != 0 && size[axis] + sizes[other][axis] <= bounds[axis]
                }) {
                    return false;
                }
            }
            required > bounds[1 - axis]
        })
    })
}

fn subset_coordinates(sizes: &[[u32; 2]], axis: usize, limit: u32) -> Vec<u32> {
    let mut coordinates = vec![0];
    for size in sizes {
        for index in 0..coordinates.len() {
            let next = coordinates[index] + size[axis];
            if next <= limit {
                coordinates.push(next);
            }
        }
        coordinates.sort_unstable();
        coordinates.dedup();
    }
    coordinates
}

struct Search {
    bounds: [u32; 2],
    coordinates: [Vec<u32>; 2],
    ordered_sizes: Vec<[u32; 2]>,
    placed: Vec<Rectangle>,
    remaining_nodes: usize,
    remaining_candidates: usize,
}

impl Search {
    fn place(&mut self) -> bool {
        if self.remaining_nodes == 0 {
            return false;
        }
        self.remaining_nodes -= 1;
        let Some(&size) = self.ordered_sizes.get(self.placed.len()) else {
            return true;
        };
        for yi in 0..self.coordinates[1].len() {
            let y = self.coordinates[1][yi];
            if y + size[1] > self.bounds[1] {
                break;
            }
            for xi in 0..self.coordinates[0].len() {
                if self.remaining_candidates == 0 {
                    return false;
                }
                self.remaining_candidates -= 1;
                let x = self.coordinates[0][xi];
                if x + size[0] > self.bounds[0] {
                    break;
                }
                let candidate = Rectangle {
                    origin: [x, y],
                    size,
                };
                if self.placed.iter().any(|&placed| placed.overlaps(candidate)) {
                    continue;
                }
                self.placed.push(candidate);
                if self.place() {
                    return true;
                }
                self.placed.pop();
                if self.remaining_nodes == 0 || self.remaining_candidates == 0 {
                    return false;
                }
            }
        }
        false
    }
}
