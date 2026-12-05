//! Native 8-bit Huffman JPEG, retaining sequential and progressive scan order.
use super::{E, be16, filled};
use crate::image::native_codec::jpeg_encode::ZIGZAG;

mod entropy;
mod pixels;
mod scan;
use entropy::{DHT, DQT, DRI, EOI, HuffmanTables, SOS, has_length, is_sof, next_marker, segment};
use scan::Scan;

#[derive(Clone, Copy, Default)]
struct Shape {
    id: u8,
    sampling: [usize; 2],
    quantization: usize,
    blocks: [usize; 2],
    sample_size: [usize; 2],
}

struct Header {
    size: [usize; 2],
    progressive: bool,
    maximum_sampling: [usize; 2],
    mcus: [usize; 2],
    count: usize,
    components: [Shape; 4],
}
impl Header {
    fn parse(payload: &[u8], marker: u8) -> Result<Self, E> {
        if !matches!(marker, 0xc0..=0xc2) {
            return Err(E::UnsupportedFormat);
        }
        if payload.len() < 6 {
            return Err(E::InvalidChunk);
        }
        if payload[0] != 8 {
            return Err(E::UnsupportedFormat);
        }
        let size = [usize::from(be16(payload, 3)), usize::from(be16(payload, 1))];
        if size.contains(&0) {
            return Err(E::UnsupportedFormat);
        }
        let count = usize::from(payload[5]);
        if !matches!(count, 1 | 3 | 4) || payload.len() < 6 + count * 3 {
            return Err(E::InvalidChunk);
        }
        let mut components = [Shape::default(); 4];
        let mut maximum_sampling = [1; 2];
        for (part, bytes) in components[..count]
            .iter_mut()
            .zip(payload[6..].chunks_exact(3))
        {
            let sampling = [usize::from(bytes[1] >> 4), usize::from(bytes[1] & 15)];
            if !sampling.iter().all(|factor| (1..=4).contains(factor)) || bytes[2] > 3 {
                return Err(E::InvalidChunk);
            }
            for axis in 0..2 {
                maximum_sampling[axis] = maximum_sampling[axis].max(sampling[axis]);
            }
            *part = Shape {
                id: bytes[0],
                sampling,
                quantization: usize::from(bytes[2]),
                ..Shape::default()
            };
        }
        let mcus = std::array::from_fn(|axis| size[axis].div_ceil(8 * maximum_sampling[axis]));
        for part in &mut components[..count] {
            part.blocks = std::array::from_fn(|axis| mcus[axis] * part.sampling[axis]);
            part.sample_size = std::array::from_fn(|axis| {
                (size[axis] * part.sampling[axis]).div_ceil(maximum_sampling[axis])
            });
        }
        Ok(Self {
            size,
            progressive: marker == 0xc2,
            maximum_sampling,
            mcus,
            count,
            components,
        })
    }
}

#[derive(Default)]
struct Component {
    dc: usize,
    ac: usize,
    predictor: i32,
    coefficients: Vec<[i16; 64]>,
}
struct Frame {
    header: Header,
    parts: [Component; 4],
}
impl Frame {
    fn new(header: Header) -> Result<Self, E> {
        let mut parts: [Component; 4] = std::array::from_fn(|_| Component::default());
        for (part, shape) in parts[..header.count].iter_mut().zip(header.components) {
            let count = shape.blocks[0]
                .checked_mul(shape.blocks[1])
                .ok_or(E::OutOfMemory)?;
            part.coefficients = filled(count, [0; 64])?;
        }
        Ok(Self { header, parts })
    }
}

pub(super) fn read_size(input: &[u8]) -> Result<[u32; 2], E> {
    let mut at = 2;
    while let Some(marker) = next_marker(input, &mut at) {
        if matches!(marker, EOI | SOS) {
            break;
        }
        if !has_length(marker) {
            continue;
        }
        let (payload, end) = segment(input, at).ok_or(E::InvalidChunk)?;
        if is_sof(marker) {
            return Ok(Header::parse(payload, marker)?.size.map(|n| n as u32));
        }
        at = end;
    }
    Err(E::InvalidChunk)
}

fn parse_quantization(mut payload: &[u8], tables: &mut [Option<[u16; 64]>; 4]) -> Result<(), E> {
    while let Some((&spec, rest)) = payload.split_first() {
        let bytes = match spec >> 4 {
            0 => 1,
            1 => 2,
            _ => return Err(E::InvalidChunk),
        };
        let table = tables
            .get_mut(usize::from(spec & 15))
            .ok_or(E::InvalidChunk)?;
        let (data, remaining) = rest.split_at_checked(64 * bytes).ok_or(E::InvalidChunk)?;
        let mut values = [0; 64];
        for (&at, value) in ZIGZAG.iter().zip(data.chunks_exact(bytes)) {
            values[at] = if bytes == 1 {
                u16::from(value[0])
            } else {
                be16(value, 0)
            };
        }
        *table = Some(values);
        payload = remaining;
    }
    Ok(())
}

pub(super) fn decode(input: &[u8], rgba: &mut [u8]) -> Result<(), E> {
    let mut image: Option<Frame> = None;
    let mut huffman: HuffmanTables = std::array::from_fn(|_| std::array::from_fn(|_| None));
    let mut quantization = [None; 4];
    let mut restart_interval = 0;
    let mut adobe = None;
    let mut jfif = false;
    let mut decoded_scan = false;

    let mut at = 2;
    while let Some(marker) = next_marker(input, &mut at) {
        if marker == EOI {
            break;
        }
        if !has_length(marker) {
            continue;
        }
        let Some((payload, end)) = segment(input, at) else {
            // Complete earlier scans remain usable if a trailing segment is short.
            break;
        };
        at = end;
        match marker {
            DQT => parse_quantization(payload, &mut quantization)?,
            DHT => entropy::parse_huffman(payload, &mut huffman)?,
            DRI => {
                restart_interval = usize::from(be16(payload.get(..2).ok_or(E::InvalidChunk)?, 0));
            }
            0xe0 => jfif |= payload.starts_with(b"JFIF\0"),
            0xee if payload.len() >= 12 && payload.starts_with(b"Adobe") => {
                adobe = Some(payload[11]);
            }
            SOS => {
                let frame = image.as_mut().ok_or(E::InvalidChunk)?;
                let mut scan = Scan::parse(payload, frame, &huffman)?;
                at = scan.decode(input, at, frame, &huffman, restart_interval);
                decoded_scan = true;
            }
            _ if is_sof(marker) => {
                if image.is_some() {
                    return Err(E::UnsupportedFormat);
                }
                image = Some(Frame::new(Header::parse(payload, marker)?)?);
            }
            _ => {}
        }
    }
    let frame = image
        .filter(|_| decoded_scan)
        .ok_or(E::InvalidCompressedData)?;
    pixels::write_pixels(frame, &quantization, adobe, jfif, rgba)
}
