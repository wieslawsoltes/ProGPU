//! Owned font lifetime, native compatibility and malformed-input controls.
use progpu::font::{FontError, SfntFace, Tag};
use std::sync::Arc;
#[path = "support/font_fixture.rs"]
mod fixture;

#[cfg(feature = "native-freetype")]
#[test]
fn signed_freetype_outline_and_paired_scan_replay() {
    use progpu::text::{
        font_policy::{FontReplayGeometry, capture_unfitted_font_replay},
        hinting::{
            FreeTypeBackendFactory, FreeTypeHintedFontCache, NATIVE_HINTED_NO_OUTLINE,
            NativeHintedCoverage, NativeHintedTarget, create_native_hinted_face,
        },
        native_pipeline::{
            NativeHintPolicy, NativeHintedProjection, NativeHintedRequest, NativeOutlineLoadPolicy,
        },
    };

    const SCAN_MASK: u32 = 7 | 0x200 | (0x38 << 16);
    let sources = [
        include_bytes!("../../../tests/Shared/ProGPU-Authored-Scan-1.ttf").as_slice(),
        include_bytes!("../../../tests/Shared/ProGPU-Authored-Curve-Scan-1.ttf").as_slice(),
    ];
    let ids = [1, 0, 2, 1];
    let positions = [[-0.0, 1.0], [12.0, 1.0], [24.0, 1.0], [36.0, 1.0]];
    let projection = NativeHintedProjection::Automatic;
    let coverage = NativeHintedCoverage::Monochrome;
    let target = NativeHintedTarget::current().expect("signed FreeType target");
    let mut changed = 0;
    for data in sources {
        for hint_policy in [NativeHintPolicy::TrueType35, NativeHintPolicy::TrueType40] {
            let bytes: Arc<[u8]> = data.into();
            let source = Arc::downgrade(&bytes);
            let font = SfntFace::new(bytes, 0).unwrap();
            let request = NativeHintedRequest {
                pixels_per_em_26_6: [2048; 2],
                hint_policy,
                phase_26_6: [0; 2],
                variation_coordinates_16_16: Vec::new(),
                outline_policy: NativeOutlineLoadPolicy::Unhinted,
            };
            let mut factory = FreeTypeBackendFactory::new();
            let mut face = create_native_hinted_face(&mut factory, font.clone(), &request).unwrap();
            let evidence = face.dependency_evidence();
            assert_eq!(evidence.receipt.target, target);
            assert_eq!(evidence.header_version, [2, 14, 3]);
            assert_ne!(evidence.receipt.manifest_sha256, [0; 32]);
            assert_ne!(evidence.receipt.archive_sha256, [0; 32]);
            assert_ne!(evidence.producer_image, 0);
            assert_eq!(evidence.function_images, [evidence.producer_image; 17]);
            assert_eq!(face.metrics().pixels_per_em, [32; 2]);
            let direct = face.capture(&ids).unwrap();
            drop(face);

            let mut cache = FreeTypeHintedFontCache::new(factory);
            let raw = cache.capture_shared(&font, &request, &ids).unwrap();
            assert_eq!(raw.glyphs(), direct.glyphs());
            drop(direct);
            let original_owner = Arc::downgrade(&raw);
            let original =
                FontReplayGeometry::from_batch(raw, &positions, 1.0, projection, coverage).unwrap();
            let witness = cache
                .capture_shared(
                    &font,
                    &NativeHintedRequest {
                        outline_policy: NativeOutlineLoadPolicy::Monochrome,
                        ..request.clone()
                    },
                    &ids,
                )
                .unwrap();
            let witness_owner = Arc::downgrade(&witness);
            let witness =
                FontReplayGeometry::from_batch(witness, &positions, 1.0, projection, coverage)
                    .unwrap();
            let paired = capture_unfitted_font_replay(
                &mut cache, &font, &ids, &positions, &request, 1.0, projection,
            )
            .unwrap();
            assert_eq!(cache.statistics().unwrap().batch_hits, 2);
            assert!(paired.requires_binary_scan_conversion());
            assert_eq!(paired.coverage(), coverage);
            assert!(!paired.has_shaping_metadata());
            assert!(paired.shaped_occurrences().is_none());
            assert_eq!(
                bytemuck::cast_slice::<_, u8>(paired.outlines()),
                bytemuck::cast_slice::<_, u8>(original.outlines())
            );
            assert_eq!(paired.placements(), original.placements());
            let placements = paired.font_placements().unwrap();
            assert_eq!(placements.len(), ids.len());
            assert_eq!(placements[1].outline_index, NATIVE_HINTED_NO_OUTLINE);
            for (index, placement) in placements.iter().enumerate() {
                assert_eq!(placement.descriptor_index, index as u32);
                assert_eq!(placement.glyph_id, ids[index]);
                assert_eq!(
                    placement.position.map(f32::to_bits),
                    positions[index].map(f32::to_bits)
                );
            }
            assert_eq!(paired.segments().len(), original.segments().len());
            assert_eq!(paired.segments().len(), witness.segments().len());
            for ((&paired, raw), mono) in paired
                .segments()
                .iter()
                .zip(original.segments())
                .zip(witness.segments())
            {
                let expected = (raw.parameters[0] & !SCAN_MASK) | (mono.parameters[0] & SCAN_MASK);
                assert_eq!(paired.parameters[0], expected);
                changed += usize::from(expected != raw.parameters[0]);
                let mut restored = paired;
                restored.parameters[0] = raw.parameters[0];
                assert_eq!(bytemuck::bytes_of(&restored), bytemuck::bytes_of(raw));
            }

            let selected = paired.select_occurrences(&[3, 1, 0, 3]).unwrap();
            assert!(selected.same_generation(&paired));
            assert_eq!(selected.segments().as_ptr(), paired.segments().as_ptr());
            drop((paired, original, witness, cache, font));
            assert!(witness_owner.upgrade().is_none());
            let retained = selected.source_geometry().unwrap().source();
            assert_eq!(retained.request(), &request);
            assert!(std::ptr::eq(retained.as_ref(), original_owner.as_ptr()));
            let selected_placements = selected.font_placements().unwrap();
            assert_eq!(selected_placements[0], selected_placements[3]);
            assert_eq!(selected_placements[2].descriptor_index, 0);
            assert_eq!(
                selected_placements[1].outline_index,
                NATIVE_HINTED_NO_OUTLINE
            );
            assert_eq!(retained.font().data(), data);
            assert!(!selected.segments().is_empty());
            drop(selected);
            assert!(original_owner.upgrade().is_none());
            assert!(source.upgrade().is_none());
        }
    }
    assert!(
        changed > 0,
        "the monochrome witness must change actual scan bits"
    );
}

#[test]
fn original_metrics_mapping_and_owner_lifetime() {
    let data: Arc<[u8]> = fixture::base().into();
    let face = SfntFace::new(data.clone(), 0).unwrap();
    assert_eq!(face.data().as_ptr(), data.as_ptr());
    let retained = face.select_face(0).unwrap();
    assert_eq!(retained.data().as_ptr(), face.data().as_ptr());
    assert!(face.select_face(1).is_err());
    drop(face);
    drop(data);
    assert_eq!(
        retained.header_metrics().unwrap().bounds,
        [-20, -200, 900, 800]
    );
    assert_eq!(retained.header_metrics().unwrap().units_per_em, 1000);
    assert_eq!(
        retained.horizontal_header_metrics().unwrap().descender,
        -200
    );
    assert_eq!(
        retained.horizontal_glyph_metrics(3).unwrap().advance_width,
        600
    );
    assert_eq!(
        retained
            .horizontal_glyph_metrics(3)
            .unwrap()
            .left_side_bearing,
        30
    );
    assert_eq!(
        retained
            .horizontal_glyph_metrics(u16::MAX)
            .unwrap()
            .left_side_bearing,
        0
    );
    assert_eq!(retained.glyph_count(), Some(8));
    assert_eq!(retained.glyph_index(0x41), Some(3));
    assert_eq!(retained.glyph_index(0x42), Some(0));
    assert_eq!(retained.glyph_index(0x1f600), Some(7));
    assert_eq!(retained.variation_glyph(0x41, 0xfe0f), Some(3));
    assert_eq!(retained.variation_glyph(0x42, 0xfe0f), Some(7));
    assert_eq!(retained.variation_glyph(0x43, 0xfe0f), None);
    assert!(retained.glyph_data(3).unwrap().bytes.is_empty());
    assert_eq!(retained.glyph_data(4).unwrap().bounds, [10, 0, 30, 40]);
    assert_eq!(retained.glyph_data(4).unwrap().bytes.len(), 22);
    assert_eq!(retained.table(Tag::new(*b"cmap")).unwrap().checksum, 0x1006);
    let standalone = retained.standalone_font().unwrap();
    let independent = SfntFace::new(standalone, 0).unwrap();
    drop(retained);
    assert_eq!(independent.glyph_index(0x41), Some(3));
    assert_eq!(independent.glyph_data(4).unwrap().bytes.len(), 22);
    fn thread_safe<T: Send + Sync>() {}
    thread_safe::<SfntFace>();
}

#[test]
fn symbol_precedence_and_cmap_missing_are_independent() {
    let cm = fixture::cmap(&[
        (3, 0, fixture::format4(true, false)),
        (3, 10, fixture::groups(12, 0x41, 0x41, 99)),
        (3, 1, fixture::format4(false, true)),
    ]);
    let face = SfntFace::new(fixture::sfnt(&fixture::tables(cm), 0), 0).unwrap();
    assert!(face.uses_symbol_character_map());
    assert_eq!(face.glyph_index(0x41), Some(3));
    assert_eq!(face.glyph_index(0xf041), Some(3));
    assert_eq!(face.glyph_index(0x1f600), Some(0));
    let absent = SfntFace::new(fixture::sfnt(&fixture::tables(vec![]), 0), 0).unwrap();
    assert_eq!(absent.glyph_index(0x41), None);
}

#[test]
fn duplicate_tables_and_cmap_fallback_keep_original_order() {
    let mut records = vec![
        (3, 10, fixture::groups(12, 0x41, 0x41, 0)),
        (3, 10, fixture::groups(13, 0x41, 0x43, 9)),
    ];
    let face = SfntFace::new(
        fixture::sfnt(&fixture::tables(fixture::cmap(&records)), 0),
        0,
    )
    .unwrap();
    // Native 12/13 fallback is conditional on format 4 being present.
    assert_eq!(face.glyph_index(0x41), Some(0));
    records.push((3, 1, fixture::format4(false, false)));
    let face = SfntFace::new(
        fixture::sfnt(&fixture::tables(fixture::cmap(&records)), 0),
        0,
    )
    .unwrap();
    assert_eq!(face.glyph_index(0x41), Some(9));

    let mut tables = fixture::tables(vec![]);
    tables.push((*b"head", vec![0; 54]));
    let mut data = fixture::sfnt(&tables, 0);
    let face = SfntFace::new(data.clone(), 0).unwrap();
    assert_eq!(face.header_metrics().unwrap().units_per_em, 0);
    fixture::u32_at(&mut data, 12 + 7 * 16 + 8, u32::MAX);
    let face = SfntFace::new(data, 0).unwrap();
    assert_eq!(face.header_metrics().unwrap().units_per_em, 1000);
    let standalone = SfntFace::new(face.standalone_font().unwrap(), 0).unwrap();
    assert_eq!(standalone.table_count(), 7);
    assert_eq!(standalone.header_metrics().unwrap().units_per_em, 1000);
}

#[test]
fn complete_malformed_corpus_never_panics_or_rewrites_source() {
    for (index, data) in fixture::corpus() {
        let original = data.clone();
        if let Ok(face) = SfntFace::new(data, index) {
            for code in [0, 0x41, 0x42, 0xffff, 0x1f600, 0x10ffff, u32::MAX] {
                face.glyph_index(code);
                face.variation_glyph(code, 0xfe0f);
            }
            face.header_metrics();
            face.horizontal_header_metrics();
            face.glyph_count();
            for glyph in [0, 3, 4, 7, u16::MAX] {
                face.glyph_data(glyph);
                face.horizontal_glyph_metrics(glyph);
            }
            if let Ok(output) = face.standalone_font() {
                SfntFace::new(output, 0).unwrap();
            }
            assert_eq!(face.data(), original);
        }
    }
    assert_eq!(
        SfntFace::face_count(b"wOFF12345678"),
        Err(FontError::UnsupportedContainer)
    );
    assert_eq!(
        SfntFace::face_count(b"ttcf1234\0\0\0\0"),
        Err(FontError::InvalidCollection)
    );
    assert!(matches!(
        SfntFace::new(fixture::base(), 1),
        Err(FontError::InvalidArgument)
    ));
}

fn native_snapshot(index: u32, data: Vec<u8>) -> Vec<u8> {
    let mut output = Vec::new();
    fn emit(output: &mut Vec<u8>, value: u32) {
        output.extend_from_slice(&value.to_ne_bytes());
    }
    fn payload(output: &mut Vec<u8>, data: &[u8]) {
        emit(output, data.len() as u32);
        output.extend_from_slice(data);
    }
    match SfntFace::face_count(&data) {
        Ok(count) => {
            emit(&mut output, 0);
            emit(&mut output, count);
        }
        Err(error) => emit(&mut output, error as u32),
    }
    let face = match SfntFace::new(data, index) {
        Ok(face) => {
            emit(&mut output, 0);
            face
        }
        Err(error) => {
            emit(&mut output, error as u32);
            return output;
        }
    };
    for value in [
        face.face_index(),
        face.face_offset(),
        u32::from(face.table_count()),
        u32::from(face.uses_symbol_character_map()),
    ] {
        emit(&mut output, value);
    }
    for tag in [
        *b"head", *b"hhea", *b"hmtx", *b"maxp", *b"loca", *b"glyf", *b"cmap", *b"CFF2", *b"zzzz",
    ] {
        let table = face.table(Tag::new(tag));
        emit(&mut output, u32::from(table.is_some()));
        if let Some(table) = table {
            emit(&mut output, table.checksum);
            payload(&mut output, table.bytes);
        }
    }
    let head = face.header_metrics();
    emit(&mut output, u32::from(head.is_some()));
    if let Some(head) = head {
        emit(&mut output, u32::from(head.units_per_em));
        for value in head.bounds.into_iter().chain([head.index_to_loc_format]) {
            emit(&mut output, value as u32);
        }
    }
    let horizontal = face.horizontal_header_metrics();
    emit(&mut output, u32::from(horizontal.is_some()));
    if let Some(h) = horizontal {
        for value in [
            h.ascender as u32,
            h.descender as u32,
            h.line_gap as u32,
            u32::from(h.advance_width_max),
            u32::from(h.number_of_horizontal_metrics),
        ] {
            emit(&mut output, value);
        }
    }
    let count = face.glyph_count();
    emit(&mut output, u32::from(count.is_some()));
    if let Some(count) = count {
        emit(&mut output, u32::from(count));
    }
    for glyph in [0, 1, 2, 3, 4, 5, 6, 7, u16::MAX] {
        let metrics = face.horizontal_glyph_metrics(glyph);
        emit(&mut output, u32::from(metrics.is_some()));
        if let Some(m) = metrics {
            emit(&mut output, u32::from(m.advance_width));
            emit(&mut output, m.left_side_bearing as u32);
        }
        let data = face.glyph_data(glyph);
        emit(&mut output, u32::from(data.is_some()));
        if let Some(data) = data {
            for v in [data.contour_count].into_iter().chain(data.bounds) {
                emit(&mut output, v as u32);
            }
            payload(&mut output, data.bytes);
        }
    }
    for code in [
        0,
        32,
        0x41,
        0x42,
        0x43,
        0xff,
        0xf041,
        0xffff,
        0x1f600,
        0x10ffff,
        u32::MAX,
    ] {
        let glyph = face.glyph_index(code);
        emit(&mut output, u32::from(glyph.is_some()));
        if let Some(glyph) = glyph {
            emit(&mut output, u32::from(glyph));
        }
        for selector in [0, 0xfe0f, 0xe0100, u32::MAX] {
            let glyph = face.variation_glyph(code, selector);
            emit(&mut output, u32::from(glyph.is_some()));
            if let Some(glyph) = glyph {
                emit(&mut output, u32::from(glyph));
            }
        }
    }
    match face.standalone_font() {
        Ok(data) => {
            emit(&mut output, 0);
            payload(&mut output, &data);
        }
        Err(error) => emit(&mut output, error as u32),
    }
    output
}

#[test]
#[ignore = "requires a C++20 compiler and original sources; mandatory native parity lane"]
fn original_native_sfnt_and_standalone_bytes_match() {
    use std::process::{Command, Stdio};
    let root = std::path::Path::new(env!("CARGO_MANIFEST_DIR"));
    let directory = std::env::temp_dir().join(format!("progpu-font-oracle-{}", std::process::id()));
    std::fs::create_dir_all(&directory).unwrap();
    let executable = directory.join("font-oracle");
    let status = Command::new(std::env::var_os("CXX").unwrap_or_else(|| "clang++".into()))
        .args(["-std=c++20", "-O2", "-Wall", "-Wextra", "-Werror"])
        .arg(format!(
            "-I{}",
            root.join("src/ProGPU.Native/include").display()
        ))
        .arg(root.join("src/ProGPU.Rust/tests/native_font.cpp"))
        .arg(root.join("src/ProGPU.Native/src/Text/progpu_native_sfnt.cpp"))
        .arg(root.join("src/ProGPU.Native/src/Text/Metadata/progpu_native_sfnt_standalone.cpp"))
        .arg("-o")
        .arg(&executable)
        .status()
        .unwrap();
    assert!(status.success());
    let mut corpus = fixture::corpus();
    let mut fixtures: Vec<_> = std::fs::read_dir(root.join("tests/Shared"))
        .unwrap()
        .map(|entry| entry.unwrap().path())
        .filter(|p| {
            p.extension().is_some_and(|s| s == "ttf")
                && p.file_name()
                    .unwrap()
                    .to_string_lossy()
                    .starts_with("ProGPU-Authored-")
        })
        .collect();
    fixtures.sort();
    assert!(
        fixtures.len() >= 10,
        "original authored source inventory must remain present"
    );
    for path in fixtures {
        corpus.push((0, std::fs::read(path).unwrap()));
    }
    let mut input = Vec::new();
    let mut expected = Vec::new();
    let mut ends = Vec::new();
    for (index, data) in &corpus {
        input.extend_from_slice(&index.to_ne_bytes());
        input.extend_from_slice(&(data.len() as u32).to_ne_bytes());
        input.extend_from_slice(data);
        expected.extend_from_slice(&native_snapshot(*index, data.clone()));
        ends.push(expected.len());
    }
    let input_path = directory.join("input.bin");
    std::fs::write(&input_path, input).unwrap();
    let output = Command::new(&executable)
        .stdin(Stdio::from(std::fs::File::open(input_path).unwrap()))
        .output()
        .unwrap();
    assert!(output.status.success());
    if let Some(byte) = output
        .stdout
        .iter()
        .zip(&expected)
        .position(|(a, b)| a != b)
    {
        let case = ends.partition_point(|end| *end <= byte);
        panic!(
            "native font case {case} differs at byte {byte}: native={} rust={}",
            output.stdout[byte], expected[byte]
        );
    }
    assert_eq!(output.stdout.len(), expected.len());
    eprintln!(
        "native_sfnt: {} matched inputs, {} exact bytes",
        corpus.len(),
        expected.len()
    );
    // Every BMP code point across sorted, duplicate and unsorted inventories,
    // both sides of the lookup threshold, and direct/indirect/zero glyph slots.
    let inputs = fixture::format4_inventory();
    let mut input = Vec::new();
    let mut expected = Vec::new();
    for data in &inputs {
        input.extend_from_slice(&0u32.to_ne_bytes());
        input.extend_from_slice(&(data.len() as u32).to_ne_bytes());
        input.extend_from_slice(data);
        for value in [0u32, 1, 0] {
            expected.extend_from_slice(&value.to_ne_bytes());
        }
        let face = SfntFace::new(data.clone(), 0).unwrap();
        for code in 0..=65535 {
            let glyph = face.glyph_index(code);
            expected.extend_from_slice(&u32::from(glyph.is_some()).to_ne_bytes());
            expected.extend_from_slice(&u32::from(glyph.unwrap_or(0)).to_ne_bytes());
        }
    }
    let input_path = directory.join("cmap4-input.bin");
    std::fs::write(&input_path, input).unwrap();
    let output = Command::new(&executable)
        .arg("cmap4-exhaustive")
        .stdin(Stdio::from(std::fs::File::open(input_path).unwrap()))
        .output()
        .unwrap();
    assert!(output.status.success());
    assert_eq!(output.stdout.len(), expected.len());
    if let Some(byte) = output
        .stdout
        .iter()
        .zip(&expected)
        .position(|(a, b)| a != b)
    {
        panic!("native exhaustive cmap4 differs at byte {byte}");
    }
    eprintln!(
        "native_cmap4: {} complete BMP inventories, {} exact mappings",
        inputs.len(),
        inputs.len() * 65536
    );
    std::fs::remove_dir_all(directory).unwrap();
}
