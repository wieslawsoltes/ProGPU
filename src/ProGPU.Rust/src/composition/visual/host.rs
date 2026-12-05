//! Original element-child visual attachment and topmost host ordering.

use super::*;

/// One actual element scene host and its independently attached composition
/// child. Host aliases share the same element and child-attachment identity.
#[derive(Clone, Debug)]
pub struct ElementCompositionHost(ContainerVisual);

impl ElementCompositionHost {
    /// Access the actual existing container as an element composition host.
    pub fn from_container(container: ContainerVisual) -> Self {
        Self(container)
    }

    /// The original existing element node, including its ordinary children.
    pub fn element_visual(&self) -> ContainerVisual {
        self.0.clone()
    }

    /// The exact child currently attached through this element's host binding.
    /// Moving it to another host or ordinary parent clears this lookup.
    pub fn child_visual(&self) -> Option<Visual> {
        self.0.0.0.borrow().external_child.upgrade().map(Visual)
    }

    /// Bind one child above the element's ordinary and existing topmost
    /// children. Parent sizing and resource-domain admission use the same
    /// actual node and ordered scene tree as ordinary visual rendering.
    pub fn set_child_visual(&self, child: Option<Visual>) -> Result<(), Error> {
        let host = &self.0.0;
        let previous = self.child_visual();
        if previous == child {
            return Ok(());
        }
        if let Some(child) = &child {
            host.ensure_child(child)?;
            host.0
                .borrow_mut()
                .children
                .try_reserve(1)
                .map_err(|_| Error::Capacity)?;
        }
        if let Some(previous) = previous {
            host.remove_child(&previous);
        }
        if let Some(child) = child {
            host.add_topmost_child(child.clone())?;
            host.0.borrow_mut().external_child = Rc::downgrade(&child.0);
        }
        Ok(())
    }
}

impl VisualCompositor {
    /// Create an element host whose own immutable recording precedes its
    /// ordered ordinary children and attached overlays.
    pub fn create_element_host(&self, scene: Arc<Scene>) -> ElementCompositionHost {
        ElementCompositionHost(ContainerVisual(Visual::create(
            self.0.clone(),
            true,
            Content::Drawing(scene),
            false,
        )))
    }
}
