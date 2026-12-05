//! Canonical, pointer-free command framing for the original MIL channel.
//!
//! Command values and header sizes mirror the frozen neutral WPF inventory in
//! `eng/mil/wpf-mil-protocol.json` and its checked-in native header.
use super::{MilStatus, Result};

macro_rules! mil_commands {
    ($($name:ident = $id:literal => $size:literal),+ $(,)?) => {
        /// Original MIL opcodes, including recognized packets outside renderer admission.
        #[derive(Clone, Copy, Debug, PartialEq, Eq, Hash)]
        #[repr(u32)]
        pub enum MilCommand {
            $(
                #[doc = concat!("Original MIL opcode ", stringify!($id),
                    " with a ", stringify!($size), "-byte fixed packet prefix.")]
                $name = $id,
            )+
        }
        impl MilCommand {
            /// Decode a numeric opcode from the original protocol inventory.
            pub fn from_raw(value: u32) -> Option<Self> {
                match value { $($id => Some(Self::$name),)+ _ => None }
            }
            /// Exact fixed prefix, excluding the outer length word.
            pub const fn fixed_header_size(self) -> usize {
                match self { $(Self::$name => $size,)+ }
            }
        }
    };
}

mil_commands! {
    TransportSyncFlush = 0x01 => 4,
    TransportDestroyResourcesOnChannel = 0x02 => 8,
    PartitionRegisterForNotifications = 0x03 => 8,
    ChannelRequestTier = 0x04 => 8,
    PartitionSetVblankSyncMode = 0x05 => 8,
    PartitionNotifyPresent = 0x06 => 12,
    ChannelCreateResource = 0x07 => 12,
    ChannelDeleteResource = 0x08 => 12,
    ChannelDuplicateHandle = 0x09 => 16,
    D3dImage = 0x0a => 24,
    D3dImagePresent = 0x0b => 16,
    BitmapSource = 0x0c => 16,
    BitmapInvalidate = 0x0d => 28,
    DoubleResource = 0x0e => 16,
    ColorResource = 0x0f => 24,
    PointResource = 0x10 => 24,
    RectResource = 0x11 => 40,
    SizeResource = 0x12 => 24,
    MatrixResource = 0x13 => 56,
    Point3dResource = 0x14 => 20,
    Vector3dResource = 0x15 => 20,
    QuaternionResource = 0x16 => 24,
    MediaPlayer = 0x17 => 20,
    RenderData = 0x18 => 12,
    EtwEventResource = 0x19 => 12,
    VisualCreate = 0x1a => 8,
    VisualSetOffset = 0x1b => 24,
    VisualSetTransform = 0x1c => 12,
    VisualSetEffect = 0x1d => 12,
    VisualSetCacheMode = 0x1e => 12,
    VisualSetClip = 0x1f => 12,
    VisualSetAlpha = 0x20 => 16,
    VisualSetRenderOptions = 0x21 => 36,
    VisualSetContent = 0x22 => 12,
    VisualSetAlphaMask = 0x23 => 12,
    VisualRemoveAllChildren = 0x24 => 8,
    VisualRemoveChild = 0x25 => 12,
    VisualInsertChildAt = 0x26 => 16,
    VisualSetGuidelineCollection = 0x27 => 16,
    VisualSetScrollableAreaClip = 0x28 => 44,
    Viewport3dVisualSetCamera = 0x29 => 12,
    Viewport3dVisualSetViewport = 0x2a => 40,
    Viewport3dVisualSet3dChild = 0x2b => 12,
    Visual3dSetContent = 0x2c => 12,
    Visual3dSetTransform = 0x2d => 12,
    Visual3dRemoveAllChildren = 0x2e => 8,
    Visual3dRemoveChild = 0x2f => 12,
    Visual3dInsertChildAt = 0x30 => 16,
    HwndTargetCreate = 0x31 => 92,
    HwndTargetSuppressLayered = 0x32 => 12,
    TargetUpdateWindowSettings = 0x33 => 72,
    GenericTargetCreate = 0x34 => 36,
    TargetSetRoot = 0x35 => 12,
    TargetSetClearColor = 0x36 => 24,
    TargetInvalidate = 0x37 => 24,
    TargetSetFlags = 0x38 => 12,
    HwndTargetDpiChanged = 0x39 => 28,
    GlyphRunCreate = 0x3a => 76,
    DoubleBufferedBitmap = 0x3b => 20,
    DoubleBufferedBitmapCopyForward = 0x3c => 16,
    PartitionNotifyPolicyChangeForNonInteractiveMode = 0x3d => 8,
    DrawLine = 0x3e => 44,
    DrawLineAnimate = 0x3f => 52,
    DrawRectangle = 0x40 => 44,
    DrawRectangleAnimate = 0x41 => 52,
    DrawRoundedRectangle = 0x42 => 60,
    DrawRoundedRectangleAnimate = 0x43 => 76,
    DrawEllipse = 0x44 => 44,
    DrawEllipseAnimate = 0x45 => 60,
    DrawGeometry = 0x46 => 20,
    DrawImage = 0x47 => 44,
    DrawImageAnimate = 0x48 => 44,
    DrawGlyphRun = 0x49 => 12,
    DrawDrawing = 0x4a => 12,
    DrawVideo = 0x4b => 44,
    DrawVideoAnimate = 0x4c => 44,
    PushClip = 0x4d => 12,
    PushOpacityMask = 0x4e => 28,
    PushOpacity = 0x4f => 12,
    PushOpacityAnimate = 0x50 => 20,
    PushTransform = 0x51 => 12,
    PushGuidelineSet = 0x52 => 12,
    PushGuidelineY1 = 0x53 => 12,
    PushGuidelineY2 = 0x54 => 20,
    PushEffect = 0x55 => 12,
    Pop = 0x56 => 4,
    AxisAngleRotation3d = 0x57 => 36,
    QuaternionRotation3d = 0x58 => 28,
    PerspectiveCamera = 0x59 => 96,
    OrthographicCamera = 0x5a => 96,
    MatrixCamera = 0x5b => 140,
    Model3dGroup = 0x5c => 16,
    AmbientLight = 0x5d => 32,
    DirectionalLight = 0x5e => 48,
    PointLight = 0x5f => 96,
    SpotLight = 0x60 => 136,
    GeometryModel3d = 0x61 => 24,
    MeshGeometry3d = 0x62 => 24,
    MaterialGroup = 0x63 => 12,
    DiffuseMaterial = 0x64 => 44,
    SpecularMaterial = 0x65 => 36,
    EmissiveMaterial = 0x66 => 28,
    Transform3dGroup = 0x67 => 12,
    TranslateTransform3d = 0x68 => 44,
    ScaleTransform3d = 0x69 => 80,
    RotateTransform3d = 0x6a => 48,
    MatrixTransform3d = 0x6b => 72,
    PixelShader = 0x6c => 20,
    ImplicitInputBrush = 0x6d => 28,
    BlurEffect = 0x6e => 28,
    DropShadowEffect = 0x6f => 80,
    ShaderEffect = 0x70 => 80,
    DrawingImage = 0x71 => 12,
    TransformGroup = 0x72 => 12,
    TranslateTransform = 0x73 => 32,
    ScaleTransform = 0x74 => 56,
    SkewTransform = 0x75 => 56,
    RotateTransform = 0x76 => 44,
    MatrixTransform = 0x77 => 60,
    LineGeometry = 0x78 => 52,
    RectangleGeometry = 0x79 => 72,
    EllipseGeometry = 0x7a => 56,
    GeometryGroup = 0x7b => 20,
    CombinedGeometry = 0x7c => 24,
    PathGeometry = 0x7d => 20,
    SolidColorBrush = 0x7e => 48,
    LinearGradientBrush = 0x7f => 84,
    RadialGradientBrush = 0x80 => 108,
    ImageBrush = 0x81 => 148,
    DrawingBrush = 0x82 => 148,
    VisualBrush = 0x83 => 148,
    BitmapCacheBrush = 0x84 => 36,
    DashStyle = 0x85 => 24,
    Pen = 0x86 => 52,
    GeometryDrawing = 0x87 => 20,
    GlyphRunDrawing = 0x88 => 16,
    ImageDrawing = 0x89 => 48,
    VideoDrawing = 0x8a => 48,
    DrawingGroup = 0x8b => 52,
    GuidelineSet = 0x8c => 20,
    BitmapCache = 0x8d => 28,
}

/// Bounded borrowed command view. The packet includes the command kind and its
/// source payload, and the offset identifies the outer item-length word.
#[derive(Clone, Copy, Debug)]
pub struct MilCommandView<'a> {
    /// Opcode decoded from the packet's original command word.
    pub kind: MilCommand,
    /// Packet bytes beginning with the opcode and excluding the outer length word.
    pub packet: &'a [u8],
    /// Byte offset of the packet's outer length word in the original batch.
    pub offset: u32,
}
impl<'a> MilCommandView<'a> {
    pub(crate) fn exact(self) -> Result<Self> {
        if self.packet.len() == self.kind.fixed_header_size() {
            Ok(self)
        } else {
            Err(MilStatus::MalformedBatch)
        }
    }
    pub(crate) fn word(self, offset: usize) -> Result<u32> {
        Ok(u32::from_le_bytes(read(self.packet, offset)?))
    }
    pub(crate) fn signed(self, offset: usize) -> Result<i32> {
        Ok(i32::from_le_bytes(read(self.packet, offset)?))
    }
    pub(crate) fn long(self, offset: usize) -> Result<u64> {
        Ok(u64::from_le_bytes(read(self.packet, offset)?))
    }
    pub(crate) fn float(self, offset: usize) -> Result<f32> {
        Ok(f32::from_le_bytes(read(self.packet, offset)?))
    }
    pub(crate) fn double(self, offset: usize) -> Result<f64> {
        Ok(f64::from_le_bytes(read(self.packet, offset)?))
    }
    pub(crate) fn doubles<const N: usize>(self, offset: usize) -> Result<[f64; N]> {
        let mut values = [0.0; N];
        for (i, value) in values.iter_mut().enumerate() {
            *value = self.double(offset + i * 8)?;
        }
        Ok(values)
    }
    pub(crate) fn floats<const N: usize>(self, offset: usize) -> Result<[f32; N]> {
        let mut values = [0.0; N];
        for (i, value) in values.iter_mut().enumerate() {
            *value = self.float(offset + i * 4)?;
        }
        Ok(values)
    }
}

/// Read exact native batch items. A framing or unknown-command error retains the
/// original cursor position for callers reporting the failing byte.
pub struct MilBatchReader<'a> {
    bytes: &'a [u8],
    offset: u32,
}
impl<'a> MilBatchReader<'a> {
    /// Start reading the supplied batch from byte zero.
    pub const fn new(bytes: &'a [u8]) -> Self {
        Self { bytes, offset: 0 }
    }
    /// Byte offset of the next packet's outer length word.
    pub const fn offset(&self) -> u32 {
        self.offset
    }
    /// Read one framed command or return `None` at the exact end of the batch.
    pub fn next_command(&mut self) -> Result<Option<MilCommandView<'a>>> {
        let remaining = self
            .bytes
            .get(self.offset as usize..)
            .ok_or(MilStatus::MalformedBatch)?;
        if remaining.is_empty() {
            return Ok(None);
        }
        let bytes = u32::from_le_bytes(read(remaining, 0)?);
        if bytes < 8 || bytes & 3 != 0 || bytes as usize > remaining.len() {
            return Err(MilStatus::MalformedBatch);
        }
        let raw = u32::from_le_bytes(read(remaining, 4)?);
        let kind = MilCommand::from_raw(raw).ok_or(MilStatus::UnknownCommand)?;
        let offset = self.offset;
        self.offset = offset
            .checked_add(bytes)
            .ok_or(MilStatus::CapacityExceeded)?;
        Ok(Some(MilCommandView {
            kind,
            packet: &remaining[4..bytes as usize],
            offset,
        }))
    }
}

fn read<const N: usize>(bytes: &[u8], offset: usize) -> Result<[u8; N]> {
    bytes
        .get(offset..offset.checked_add(N).ok_or(MilStatus::MalformedBatch)?)
        .and_then(|value| value.try_into().ok())
        .ok_or(MilStatus::MalformedBatch)
}
