use super::*;
pub(super) fn compile(
    compiler: &mut NativeDirectVectorCompiler,
    source: &NativeDirectVectorSource,
    frame: NativeDirectFrame,
    opacity: f32,
) -> Result<NativeDirectVectorPacket, Error> {
    frame.validate()?;
    if !opacity.is_finite() || !(0.0..=1.0).contains(&opacity) {
        return Err(Error::InvalidInput);
    }
    compiler.begin(source.family());
    source.preflight_counts()?;
    let mut expose_hash = false;
    let mut revision = None;
    if let NativeDirectVectorSource::Geometry(g) = source {
        expose_hash = g.captures_hash();
        if g.retains_payload() {
            revision = Some(g.content_revision);
            if let Some((old_revision, old)) = &compiler.retained {
                if *old_revision == g.content_revision {
                    let changed = old.opacity != opacity;
                    let payload = if changed {
                        let mut brushes = allocated(old.brushes.len())?;
                        brushes.extend_from_slice(&old.brushes);
                        set_opacity(&mut brushes, opacity);
                        Arc::new(Payload {
                            geometry: old.geometry.clone(),
                            hash: hash_payload(&old.geometry, &brushes),
                            brushes: Arc::new(brushes),
                            source: old.source.clone(),
                            opacity,
                        })
                    } else {
                        old.clone()
                    };
                    compiler.retained = Some((g.content_revision, payload.clone()));
                    return Ok(NativeDirectVectorPacket {
                        payload,
                        compiled_cache_hit: true,
                        material_opacity_changed: changed,
                        expose_hash,
                        execution: compiler.execution,
                    });
                }
            }
        }
    }
    // A failed cold source invalidates subsequent revision lookup, while already
    // published packets keep their original strong owners.
    compiler.retained = None;
    let (vertices, indices, brushes) = match source {
        NativeDirectVectorSource::Solid(rectangles) => {
            let vertices =
                analytic::solid(rectangles, frame.dpi_scale, opacity, compiler.execution)?;
            (vertices, Vec::new(), Vec::new())
        }
        NativeDirectVectorSource::Analytic(primitives) => {
            let (vertices, indices) = analytic::analytic(primitives, opacity, compiler.execution)?;
            // The original analytic route preserves the current shared material
            // buffer; its unit-opacity sentinel is initialized by the GPU owner.
            (vertices, indices, Vec::new())
        }
        NativeDirectVectorSource::Geometry(g) => {
            let (vertices, indices, colors) =
                crate::native_scene::engine_resources::vector::direct_support::compile(g)?;
            let mut brushes = zero_brushes(colors.len(), opacity)?;
            for (index, color) in colors.into_iter().enumerate().skip(1) {
                for (channel, value) in [color.r, color.g, color.b, color.a].into_iter().enumerate()
                {
                    let start = index * 256 + 64 + channel * 4;
                    brushes[start..start + 4].copy_from_slice(&value.to_le_bytes());
                }
            }
            (vertices, indices, brushes)
        }
    };
    let geometry = Arc::new(GeometryBytes { vertices, indices });
    let hash = if expose_hash || revision.is_some() {
        hash_payload(&geometry, &brushes)
    } else {
        0
    };
    let payload = Arc::new(Payload {
        geometry,
        brushes: Arc::new(brushes),
        source: source.clone(),
        hash,
        opacity,
    });
    if let Some(revision) = revision {
        compiler.retained = Some((revision, payload.clone()));
    }
    Ok(NativeDirectVectorPacket {
        payload,
        compiled_cache_hit: false,
        material_opacity_changed: false,
        expose_hash,
        execution: compiler.execution,
    })
}
