using System;
using System.Numerics;
using ProGPU.Backend;
using ProGPU.Scene.Cad3D;
using ProGPU.Vector;

namespace Microsoft.UI.Xaml.Media.Media3D
{
    /// <summary>
    /// Engineering-grade glTF 2.0 Metallic-Roughness PBR material with clearcoat,
    /// index-of-refraction (IOR), emissive strength, unlit mode, alpha modes,
    /// dual-UV texture transforms, and bindless texture inputs.
    /// </summary>
    public class PbrMaterial3D : Material
    {
        public string Name { get; set; } = string.Empty;

        public Vector4 BaseColorFactor { get; set; } = Vector4.One;
        public float MetallicFactor { get; set; } = 0.0f;
        public float RoughnessFactor { get; set; } = 0.5f;
        public float NormalScale { get; set; } = 1.0f;
        public float OcclusionStrength { get; set; } = 1.0f;
        public Vector3 EmissiveFactor { get; set; } = Vector3.Zero;
        public float EmissiveStrength { get; set; } = 1.0f;
        public CadAlphaMode AlphaMode { get; set; } = CadAlphaMode.Opaque;
        public float AlphaCutoff { get; set; } = 0.5f;
        public bool DoubleSided { get; set; }
        public float Ior { get; set; } = 1.5f;
        public float ClearcoatFactor { get; set; }
        public float ClearcoatRoughness { get; set; } = 0.1f;
        public float TransmissionFactor { get; set; }
        public bool Unlit { get; set; }

        public CadTextureInput? BaseColorTexture { get; set; }
        public CadTextureUvTransform BaseColorUvTransform { get; set; } = CadTextureUvTransform.Identity;

        public CadTextureInput? MetallicRoughnessTexture { get; set; }
        public CadTextureUvTransform MetallicRoughnessUvTransform { get; set; } = CadTextureUvTransform.Identity;

        public CadTextureInput? NormalTexture { get; set; }
        public CadTextureUvTransform NormalUvTransform { get; set; } = CadTextureUvTransform.Identity;

        public CadTextureInput? OcclusionTexture { get; set; }
        public CadTextureUvTransform OcclusionUvTransform { get; set; } = CadTextureUvTransform.Identity;

        public CadTextureInput? EmissiveTexture { get; set; }
        public CadTextureUvTransform EmissiveUvTransform { get; set; } = CadTextureUvTransform.Identity;

        public bool IsTransparent =>
            AlphaMode == CadAlphaMode.Blend ||
            BaseColorFactor.W < 0.999f ||
            TransmissionFactor > 0.001f;

        /// <summary>
        /// Converts this WinUI PBR material into the Scene-layer descriptor consumed
        /// by <see cref="ProGPU.Scene.Extensions.CadViewport3DExtensionPipeline"/>.
        /// </summary>
        public CadPbrMaterialData ToCadMaterialData()
        {
            float transmission = Math.Clamp(TransmissionFactor, 0.0f, 1.0f);
            Vector4 baseColor = BaseColorFactor;
            CadAlphaMode effectiveAlphaMode = AlphaMode;
            if (transmission > 0.001f)
            {
                // KHR_materials_transmission maps to physical translucent blending while
                // preserving Fresnel specular reflectance controlled by Ior/Clearcoat.
                baseColor.W = Math.Clamp(baseColor.W * (1.0f - transmission * 0.92f), 0.06f, 1.0f);
                effectiveAlphaMode = CadAlphaMode.Blend;
            }

            return new CadPbrMaterialData
            {
                BaseColorFactor = baseColor,
                MetallicFactor = Math.Clamp(MetallicFactor, 0.0f, 1.0f),
                RoughnessFactor = Math.Clamp(RoughnessFactor, 0.04f, 1.0f),
                NormalScale = NormalScale,
                OcclusionStrength = Math.Clamp(OcclusionStrength, 0.0f, 1.0f),
                EmissiveFactor = EmissiveFactor,
                EmissiveStrength = MathF.Max(0.0f, EmissiveStrength),
                AlphaMode = effectiveAlphaMode,
                AlphaCutoff = Math.Clamp(AlphaCutoff, 0.0f, 1.0f),
                DoubleSided = DoubleSided || transmission > 0.001f,
                Ior = Math.Clamp(Ior, 1.0f, 3.0f),
                ClearcoatFactor = Math.Clamp(ClearcoatFactor, 0.0f, 1.0f),
                ClearcoatRoughness = Math.Clamp(ClearcoatRoughness, 0.04f, 1.0f),
                Unlit = Unlit,
                BaseColorTexture = BaseColorTexture,
                BaseColorUvTransform = BaseColorUvTransform,
                MetallicRoughnessTexture = MetallicRoughnessTexture,
                MetallicRoughnessUvTransform = MetallicRoughnessUvTransform,
                NormalTexture = NormalTexture,
                NormalUvTransform = NormalUvTransform,
                OcclusionTexture = OcclusionTexture,
                OcclusionUvTransform = OcclusionUvTransform,
                EmissiveTexture = EmissiveTexture,
                EmissiveUvTransform = EmissiveUvTransform,
            };
        }

        /// <summary>
        /// Creates a <see cref="CadTextureInput"/> from an RGBA8 pixel buffer for bindless
        /// texture-array upload.
        /// </summary>
        public static CadTextureInput CreateRgbaTexture(
            byte[] rgbaPixels,
            uint width,
            uint height,
            bool isSrgb = true,
            object? cacheKey = null,
            int version = 1) => new()
        {
            RgbaPixels = rgbaPixels,
            Width = width,
            Height = height,
            IsSrgb = isSrgb,
            CacheKey = cacheKey ?? rgbaPixels,
            Version = version,
        };

        /// <summary>
        /// Upgrades a legacy <see cref="DiffuseMaterial"/> into an equivalent
        /// <see cref="PbrMaterial3D"/> for mixed Media3D/CAD scenes.
        /// </summary>
        public static PbrMaterial3D FromDiffuseMaterial(
            DiffuseMaterial diffuse,
            Vector4? resolvedBrushColor = null,
            IProGpuTextureLeaseSource? textureLeaseSource = null)
        {
            ArgumentNullException.ThrowIfNull(diffuse);

            Vector4 srgbColor = resolvedBrushColor ?? Vector4.One;
            float opacity = diffuse.Brush?.Opacity ?? 1.0f;
            srgbColor *= diffuse.Color;
            opacity = Math.Clamp(opacity * srgbColor.W, 0.0f, 1.0f);
            Vector4 linearColor = new(
                SrgbChannelToLinear(srgbColor.X),
                SrgbChannelToLinear(srgbColor.Y),
                SrgbChannelToLinear(srgbColor.Z),
                opacity);

            float roughness = Math.Clamp(MathF.Sqrt(2.0f / (MathF.Max(diffuse.Shininess, 1.0f) + 2.0f)), 0.08f, 0.95f);
            float specLum = Vector3.Dot(diffuse.SpecularColor, new Vector3(0.2126f, 0.7152f, 0.0722f));
            float metallic = specLum > 0.65f ? Math.Clamp((specLum - 0.65f) / 0.35f, 0.0f, 0.85f) : 0.0f;

            var pbr = new PbrMaterial3D
            {
                BaseColorFactor = linearColor,
                MetallicFactor = metallic,
                RoughnessFactor = roughness,
                EmissiveFactor = diffuse.SelfIllumination > 0f
                    ? new Vector3(linearColor.X, linearColor.Y, linearColor.Z) * diffuse.SelfIllumination
                    : Vector3.Zero,
                AlphaMode = opacity < 0.995f ? CadAlphaMode.Blend : CadAlphaMode.Opaque,
            };

            if (textureLeaseSource != null)
            {
                pbr.BaseColorTexture = new CadTextureInput
                {
                    LeaseSource = textureLeaseSource,
                    IsSrgb = true,
                    CacheKey = textureLeaseSource,
                    Version = 1,
                };
            }

            return pbr;
        }

        private static float SrgbChannelToLinear(float c)
        {
            c = Math.Clamp(c, 0.0f, 1.0f);
            return c <= 0.04045f ? c / 12.92f : MathF.Pow((c + 0.055f) / 1.055f, 2.4f);
        }

        // Engineering & CAD material presets

        public static PbrMaterial3D CreateMachinedAluminum() => new()
        {
            Name = "Machined Aluminum 6061-T6",
            BaseColorFactor = new Vector4(0.84f, 0.86f, 0.89f, 1.0f),
            MetallicFactor = 0.94f,
            RoughnessFactor = 0.24f,
            Ior = 1.5f,
        };

        public static PbrMaterial3D CreateAnodizedTitanium(Vector3? tint = null)
        {
            Vector3 c = tint ?? new Vector3(0.42f, 0.50f, 0.62f);
            return new PbrMaterial3D
            {
                Name = "Anodized Titanium Ti-6Al-4V",
                BaseColorFactor = new Vector4(c, 1.0f),
                MetallicFactor = 0.88f,
                RoughnessFactor = 0.30f,
                ClearcoatFactor = 0.25f,
                ClearcoatRoughness = 0.14f,
            };
        }

        public static PbrMaterial3D CreateAutomotiveClearcoat(Vector3? baseColor = null)
        {
            Vector3 c = baseColor ?? new Vector3(0.76f, 0.11f, 0.14f);
            return new PbrMaterial3D
            {
                Name = "Automotive Metallic Clearcoat",
                BaseColorFactor = new Vector4(c, 1.0f),
                MetallicFactor = 0.45f,
                RoughnessFactor = 0.28f,
                ClearcoatFactor = 1.0f,
                ClearcoatRoughness = 0.06f,
                Ior = 1.52f,
            };
        }

        public static PbrMaterial3D CreateArchitecturalGlass(Vector3? tint = null, float opacity = 0.32f)
        {
            Vector3 c = tint ?? new Vector3(0.68f, 0.88f, 0.96f);
            return new PbrMaterial3D
            {
                Name = "Optical Borosilicate Glass",
                BaseColorFactor = new Vector4(c, Math.Clamp(opacity, 0.05f, 0.95f)),
                MetallicFactor = 0.0f,
                RoughnessFactor = 0.06f,
                Ior = 1.52f,
                ClearcoatFactor = 0.85f,
                ClearcoatRoughness = 0.04f,
                AlphaMode = CadAlphaMode.Blend,
                DoubleSided = true,
            };
        }

        public static PbrMaterial3D CreateEngineeringPolymer(Vector3? color = null)
        {
            Vector3 c = color ?? new Vector3(0.20f, 0.23f, 0.28f);
            return new PbrMaterial3D
            {
                Name = "Glass-Filled Nylon Polymer",
                BaseColorFactor = new Vector4(c, 1.0f),
                MetallicFactor = 0.0f,
                RoughnessFactor = 0.56f,
                Ior = 1.48f,
            };
        }

        public static PbrMaterial3D CreateMachinedBrass() => new()
        {
            Name = "Machined Brass C360",
            BaseColorFactor = new Vector4(0.91f, 0.74f, 0.35f, 1.0f),
            MetallicFactor = 0.96f,
            RoughnessFactor = 0.22f,
        };
    }
}
