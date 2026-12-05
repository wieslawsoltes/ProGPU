//! Ordered postfix Boolean and signed-winding geometry programs.
use super::{
    leaf::{self, Combined, Group, Source},
    *,
};

pub(super) struct Program<'a, 'b> {
    pub(super) graph: &'a ResourceGraph,
    pub(super) segments: &'b mut Vec<wire::PathSegment>,
    pub(super) nodes: &'b mut Vec<wire::PathBooleanNode>,
    pub(super) per_point_guidelines: bool,
}

#[derive(Clone, Copy)]
struct Mark {
    segments: usize,
    nodes: usize,
}

impl Program<'_, '_> {
    pub(super) fn clip(&mut self, handle: u32, transform: Affine) -> Result<Leaf> {
        match leaf::source(self.graph, handle)? {
            Source::Combined(_) => self.boolean(handle, transform, 1, false),
            Source::Group(group) => {
                if group.fill_rule == FILL_RULE_EVEN_ODD {
                    return self.boolean(handle, transform, 1, true);
                }
                let mark = self.mark();
                match self.shallow(handle, transform, 1) {
                    Err(MilStatus::UnsupportedCommand) => {
                        self.rewind(mark);
                        self.boolean(handle, transform, 1, true)
                    }
                    result => result,
                }
            }
            source => leaf::append(self.graph, source, transform, false, self.segments),
        }
    }

    pub(super) fn paint_group(&mut self, group: Group<'_>) -> Result<Leaf> {
        let parent = Affine::default();
        if group.fill_rule == FILL_RULE_EVEN_ODD {
            return self.winding_group(group, group.fill_rule, parent, 1, false);
        }
        let mark = self.mark();
        match self.shallow_group(group, parent, 0, false) {
            Err(MilStatus::UnsupportedCommand) => {
                self.rewind(mark);
                self.winding_group(group, group.fill_rule, parent, 1, false)
            }
            result => result,
        }
    }

    pub(super) fn paint_combined(&mut self, combined: Combined) -> Result<Leaf> {
        self.combine(combined, Affine::default(), 0, false)
    }

    pub(super) fn shallow(&mut self, handle: u32, parent: Affine, depth: usize) -> Result<Leaf> {
        match leaf::source(self.graph, handle)? {
            Source::Group(group) => {
                admit_depth(depth)?;
                self.shallow_group(group, parent, depth, true)
            }
            source => leaf::append(
                self.graph,
                source,
                parent,
                self.per_point_guidelines,
                self.segments,
            ),
        }
    }

    fn shallow_group(
        &mut self,
        group: Group<'_>,
        parent: Affine,
        depth: usize,
        apply_transform: bool,
    ) -> Result<Leaf> {
        let transform = if apply_transform {
            composed(self.graph, group.transform, parent)?
        } else {
            parent
        };
        let mut tree = Leaf::new(self.segments.len(), group.fill_rule);
        if zero_area(transform) {
            return Ok(tree);
        }
        for child in group.children() {
            let leaf = self.shallow(child, transform, depth + 1)?;
            tree.include(leaf.bounds);
        }
        tree.segment_count = self.segments.len() - tree.segment_offset;
        Ok(tree)
    }

    fn boolean(
        &mut self,
        handle: u32,
        parent: Affine,
        depth: usize,
        expand_root_group: bool,
    ) -> Result<Leaf> {
        admit_depth(depth)?;
        let mark = self.mark();
        if handle == 0 {
            return self.empty(mark.segments);
        }
        let source = leaf::source(self.graph, handle)?;
        if !expand_root_group || !matches!(&source, Source::Group(_)) {
            match self.shallow(handle, parent, depth) {
                Ok(tree) => {
                    self.push_node(tree.node(PATH_BOOLEAN_LEAF))?;
                    return Ok(tree);
                }
                Err(MilStatus::UnsupportedCommand) => self.rewind(mark),
                Err(error) => return Err(error),
            }
        }
        match source {
            Source::Group(group) => self.winding_group(group, group.fill_rule, parent, depth, true),
            Source::Combined(combined) => {
                let transform = composed(self.graph, combined.transform, parent)?;
                if zero_area(transform) {
                    self.empty(mark.segments)
                } else {
                    self.combine(combined, transform, depth, true)
                }
            }
            _ => Err(MilStatus::UnsupportedCommand),
        }
    }

    fn combine(
        &mut self,
        combined: Combined,
        transform: Affine,
        depth: usize,
        reduce: bool,
    ) -> Result<Leaf> {
        let mark = self.mark();
        let first = self.boolean(combined.operands[0], transform, depth + 1, false)?;
        let second_start = self.nodes.len();
        let second = self.boolean(combined.operands[1], transform, depth + 1, false)?;
        let operation = match combined.mode {
            0 => PATH_BOOLEAN_UNION,
            1 => PATH_BOOLEAN_INTERSECT,
            2 => PATH_BOOLEAN_XOR,
            3 => PATH_BOOLEAN_DIFFERENCE,
            _ => return Err(MilStatus::InvalidGraph),
        };
        if reduce && (first.bounds.is_none() || second.bounds.is_none()) {
            // Both operands were resolved above, including the actual IDs of
            // source resources whose supported fill resolved to empty.
            if combined.mode == 1 || (combined.mode == 3 && first.bounds.is_none()) {
                self.rewind(mark);
                return self.empty(mark.segments);
            }
            if first.bounds.is_some() {
                return Ok(self.retain_operand(first, mark, mark.nodes..second_start));
            }
            if second.bounds.is_some() {
                return Ok(self.retain_operand(second, mark, second_start..self.nodes.len()));
            }
            self.rewind(mark);
            return self.empty(mark.segments);
        }
        self.operation(operation)?;
        let mut tree = Leaf::new(mark.segments, FILL_RULE_NON_ZERO);
        tree.include(first.bounds);
        tree.include(second.bounds);
        tree.segment_count = self.segments.len() - mark.segments;
        Ok(tree)
    }

    fn retain_operand(
        &mut self,
        mut tree: Leaf,
        mark: Mark,
        nodes: std::ops::Range<usize>,
    ) -> Leaf {
        let delta = tree.segment_offset - mark.segments;
        let node_count = nodes.len();
        self.segments.copy_within(
            tree.segment_offset..tree.segment_offset + tree.segment_count,
            mark.segments,
        );
        self.nodes.copy_within(nodes, mark.nodes);
        self.segments.truncate(mark.segments + tree.segment_count);
        self.nodes.truncate(mark.nodes + node_count);
        for node in &mut self.nodes[mark.nodes..] {
            if matches!(node.kind, PATH_BOOLEAN_LEAF | PATH_BOOLEAN_WINDING_LEAF) {
                node.segment_offset -= delta as u64;
            }
        }
        tree.segment_offset = mark.segments;
        tree
    }

    fn winding_group(
        &mut self,
        group: Group<'_>,
        root_fill_rule: u32,
        parent: Affine,
        depth: usize,
        apply_transform: bool,
    ) -> Result<Leaf> {
        admit_depth(depth)?;
        if group.children().len() > 32 {
            return Err(MilStatus::UnsupportedCommand);
        }
        let mark = self.mark();
        let transform = if apply_transform {
            composed(self.graph, group.transform, parent)?
        } else {
            parent
        };
        let mut tree = Leaf::new(mark.segments, root_fill_rule);
        if zero_area(transform) {
            self.operation(PATH_BOOLEAN_EMPTY)?;
            return Ok(tree);
        }
        let ordered_by_parity = root_fill_rule == FILL_RULE_EVEN_ODD;
        for handle in group.children() {
            let child_mark = self.mark();
            let child = match leaf::source(self.graph, handle)? {
                Source::Group(child) => {
                    self.winding_group(child, root_fill_rule, transform, depth + 1, true)?
                }
                Source::Combined(_) => {
                    let leaf = self.boolean(handle, transform, depth + 1, false)?;
                    if leaf.bounds.is_some() && !ordered_by_parity && determinant(transform) < 0.0 {
                        self.operation(PATH_BOOLEAN_WINDING_NEGATE)?;
                    }
                    leaf
                }
                source => {
                    let mut leaf = leaf::append(
                        self.graph,
                        source,
                        transform,
                        self.per_point_guidelines,
                        self.segments,
                    )?;
                    if leaf.bounds.is_some() {
                        leaf.fill_rule = root_fill_rule;
                        let node = if ordered_by_parity {
                            PATH_BOOLEAN_LEAF
                        } else {
                            PATH_BOOLEAN_WINDING_LEAF
                        };
                        self.push_node(leaf.node(node))?;
                    }
                    leaf
                }
            };
            if child.bounds.is_none() {
                self.rewind(child_mark);
                continue;
            }
            if tree.bounds.is_some() {
                self.operation(if ordered_by_parity {
                    PATH_BOOLEAN_XOR
                } else {
                    PATH_BOOLEAN_WINDING_ADD
                })?;
            }
            tree.include(child.bounds);
            if self.nodes.len() - mark.nodes > 63 {
                self.rewind(mark);
                return Err(MilStatus::UnsupportedCommand);
            }
        }
        if tree.bounds.is_none() {
            self.operation(PATH_BOOLEAN_EMPTY)?;
        }
        tree.segment_count = self.segments.len() - mark.segments;
        Ok(tree)
    }

    fn empty(&mut self, segment_offset: usize) -> Result<Leaf> {
        self.operation(PATH_BOOLEAN_EMPTY)?;
        Ok(Leaf::new(segment_offset, FILL_RULE_NON_ZERO))
    }

    fn operation(&mut self, kind: u32) -> Result<()> {
        self.push_node(wire::PathBooleanNode {
            kind,
            ..Default::default()
        })
    }

    fn push_node(&mut self, node: wire::PathBooleanNode) -> Result<()> {
        reserve(self.nodes, 1)?;
        self.nodes.push(node);
        Ok(())
    }

    fn mark(&self) -> Mark {
        Mark {
            segments: self.segments.len(),
            nodes: self.nodes.len(),
        }
    }

    fn rewind(&mut self, mark: Mark) {
        self.segments.truncate(mark.segments);
        self.nodes.truncate(mark.nodes);
    }
}

pub(super) fn admit_depth(depth: usize) -> Result<()> {
    if depth == 0 || depth > MAX_VISUAL_DEPTH {
        Err(MilStatus::InvalidGraph)
    } else {
        Ok(())
    }
}
