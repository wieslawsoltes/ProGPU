using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Text;
using System.Text.Json;
using ProGPU.Scene.Cad3D;
using StbImageSharp;

namespace Microsoft.UI.Xaml.Media.Media3D
{
    /// <summary>
    /// Loaded glTF 2.0 / GLB scene asset containing parsed geometries, PBR materials,
    /// decoded bindless textures, and an automatically instanced visual hierarchy ready
    /// for <see cref="Microsoft.UI.Xaml.Controls.Viewport3D"/>.
    /// </summary>
    public sealed class LoadedGltfAsset
    {
        public string Name { get; init; } = string.Empty;
        public List<MeshGeometry3D> Geometries { get; } = new();
        public List<PbrMaterial3D> Materials { get; } = new();
        public List<CadTextureInput?> Textures { get; } = new();
        public List<Visual3D> Visuals { get; } = new();
        public int TotalNodeCount { get; internal set; }
        public int TotalInstanceCount { get; internal set; }
        public int TotalVertexCount { get; internal set; }
        public int TotalTriangleCount { get; internal set; }
    }

    /// <summary>
    /// Zero-dependency glTF 2.0 (<c>.gltf</c> JSON + data/external URI and <c>.glb</c> binary)
    /// reader supporting Metallic-Roughness PBR materials, normal/occlusion/emissive maps,
    /// sparse accessors, <c>EXT_mesh_gpu_instancing</c>, <c>KHR_materials_transmission</c>,
    /// <c>KHR_materials_clearcoat</c>, <c>KHR_materials_ior</c>,
    /// <c>KHR_materials_emissive_strength</c>, <c>KHR_materials_unlit</c>,
    /// <c>KHR_texture_transform</c>, dual UVs, vertex colors, MikkTSpace tangent completion,
    /// and automatic GPU instancing of repeated mesh primitives across scene nodes.
    /// </summary>
    public static class GltfReader
    {
        private const uint GlbMagic = 0x46546C67u;      // "glTF"
        private const uint GlbChunkJson = 0x4E4F534Au;  // "JSON"
        private const uint GlbChunkBin = 0x004E4942u;   // "BIN\0"

        public static LoadedGltfAsset LoadFile(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath))
            {
                throw new ArgumentException("glTF file path must not be empty.", nameof(filePath));
            }
            byte[] bytes = File.ReadAllBytes(filePath);
            string? baseDir = Path.GetDirectoryName(Path.GetFullPath(filePath));
            string name = Path.GetFileName(filePath);
            return LoadBytes(bytes, baseDir, name);
        }

        public static LoadedGltfAsset LoadBytes(
            ReadOnlySpan<byte> data,
            string? baseDirectory = null,
            string? assetName = null)
        {
            if (data.Length >= 12 && BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(0, 4)) == GlbMagic)
            {
                return LoadGlb(data, baseDirectory, assetName ?? "model.glb");
            }

            string jsonText = Encoding.UTF8.GetString(data);
            return ParseJson(jsonText, null, baseDirectory, assetName ?? "model.gltf");
        }

        public static LoadedGltfAsset LoadJson(
            string jsonText,
            byte[]? embeddedBinChunk = null,
            string? baseDirectory = null,
            string? assetName = null)
        {
            return ParseJson(jsonText, embeddedBinChunk, baseDirectory, assetName ?? "model.gltf");
        }

        private static LoadedGltfAsset LoadGlb(
            ReadOnlySpan<byte> data,
            string? baseDirectory,
            string assetName)
        {
            uint version = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(4, 4));
            if (version != 2)
            {
                throw new InvalidDataException($"Unsupported GLB version {version}; expected glTF 2.0.");
            }
            uint totalLength = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(8, 4));
            int limit = (int)Math.Min(totalLength, (uint)data.Length);

            string? jsonChunk = null;
            byte[]? binChunk = null;

            int offset = 12;
            while (offset + 8 <= limit)
            {
                uint chunkLen = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset, 4));
                uint chunkType = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset + 4, 4));
                offset += 8;
                if (offset + chunkLen > limit)
                {
                    throw new InvalidDataException("Truncated GLB chunk payload.");
                }

                ReadOnlySpan<byte> payload = data.Slice(offset, (int)chunkLen);
                if (chunkType == GlbChunkJson && jsonChunk == null)
                {
                    jsonChunk = Encoding.UTF8.GetString(payload).TrimEnd('\0', ' ');
                }
                else if (chunkType == GlbChunkBin && binChunk == null)
                {
                    binChunk = payload.ToArray();
                }

                offset += (int)chunkLen;
            }

            if (string.IsNullOrEmpty(jsonChunk))
            {
                throw new InvalidDataException("GLB container is missing its JSON chunk.");
            }

            return ParseJson(jsonChunk, binChunk, baseDirectory, assetName);
        }

        private readonly record struct BufferViewInfo(int BufferIndex, int ByteOffset, int ByteLength, int ByteStride);

        private readonly record struct SparseAccessorInfo(
            int Count,
            int IndicesBufferView,
            int IndicesByteOffset,
            int IndicesComponentType,
            int ValuesBufferView,
            int ValuesByteOffset);

        private readonly record struct AccessorInfo(
            int BufferViewIndex,
            int ByteOffset,
            int ComponentType,
            int Count,
            string Type,
            bool Normalized,
            SparseAccessorInfo? Sparse);

        private readonly record struct PrimitiveEntry(
            MeshGeometry3D Geometry,
            PbrMaterial3D Material,
            int MeshIndex,
            int PrimitiveIndex);

        private static LoadedGltfAsset ParseJson(
            string jsonText,
            byte[]? glbBinChunk,
            string? baseDirectory,
            string assetName)
        {
            using JsonDocument doc = JsonDocument.Parse(jsonText);
            JsonElement root = doc.RootElement;

            var asset = new LoadedGltfAsset { Name = assetName };

            // 1. Load buffers
            var buffers = new List<byte[]>();
            if (root.TryGetProperty("buffers", out JsonElement buffersElem) && buffersElem.ValueKind == JsonValueKind.Array)
            {
                int bufIdx = 0;
                foreach (JsonElement bufElem in buffersElem.EnumerateArray())
                {
                    if (bufElem.TryGetProperty("uri", out JsonElement uriElem) && uriElem.ValueKind == JsonValueKind.String)
                    {
                        buffers.Add(ResolveUriBytes(uriElem.GetString()!, baseDirectory));
                    }
                    else if (bufIdx == 0 && glbBinChunk != null)
                    {
                        buffers.Add(glbBinChunk);
                    }
                    else
                    {
                        int byteLen = bufElem.TryGetProperty("byteLength", out JsonElement lenElem) ? lenElem.GetInt32() : 0;
                        buffers.Add(new byte[Math.Max(0, byteLen)]);
                    }
                    bufIdx++;
                }
            }

            // 2. Parse bufferViews
            var bufferViews = new List<BufferViewInfo>();
            if (root.TryGetProperty("bufferViews", out JsonElement bvElem) && bvElem.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement bv in bvElem.EnumerateArray())
                {
                    int bufferIndex = bv.GetProperty("buffer").GetInt32();
                    int byteOffset = bv.TryGetProperty("byteOffset", out JsonElement bo) ? bo.GetInt32() : 0;
                    int byteLength = bv.GetProperty("byteLength").GetInt32();
                    int byteStride = bv.TryGetProperty("byteStride", out JsonElement bs) ? bs.GetInt32() : 0;
                    bufferViews.Add(new BufferViewInfo(bufferIndex, byteOffset, byteLength, byteStride));
                }
            }

            // 3. Parse accessors (including optional glTF 2.0 sparse overrides)
            var accessors = new List<AccessorInfo>();
            if (root.TryGetProperty("accessors", out JsonElement accElem) && accElem.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement acc in accElem.EnumerateArray())
                {
                    int bvIndex = acc.TryGetProperty("bufferView", out JsonElement bvi) ? bvi.GetInt32() : -1;
                    int byteOffset = acc.TryGetProperty("byteOffset", out JsonElement bo) ? bo.GetInt32() : 0;
                    int componentType = acc.GetProperty("componentType").GetInt32();
                    int count = acc.GetProperty("count").GetInt32();
                    string type = acc.GetProperty("type").GetString() ?? "SCALAR";
                    bool normalized = acc.TryGetProperty("normalized", out JsonElement norm) && norm.GetBoolean();

                    SparseAccessorInfo? sparse = null;
                    if (acc.TryGetProperty("sparse", out JsonElement sparseEl) && sparseEl.ValueKind == JsonValueKind.Object)
                    {
                        int sCount = sparseEl.GetProperty("count").GetInt32();
                        JsonElement sIdxEl = sparseEl.GetProperty("indices");
                        JsonElement sValEl = sparseEl.GetProperty("values");
                        sparse = new SparseAccessorInfo(
                            Count: sCount,
                            IndicesBufferView: sIdxEl.GetProperty("bufferView").GetInt32(),
                            IndicesByteOffset: sIdxEl.TryGetProperty("byteOffset", out JsonElement ibo) ? ibo.GetInt32() : 0,
                            IndicesComponentType: sIdxEl.GetProperty("componentType").GetInt32(),
                            ValuesBufferView: sValEl.GetProperty("bufferView").GetInt32(),
                            ValuesByteOffset: sValEl.TryGetProperty("byteOffset", out JsonElement vbo) ? vbo.GetInt32() : 0);
                    }

                    accessors.Add(new AccessorInfo(bvIndex, byteOffset, componentType, count, type, normalized, sparse));
                }
            }

            // 4. Decode images (missing external image URIs degrade gracefully to null texture)
            var images = new List<(byte[] Rgba, uint Width, uint Height)?>();
            if (root.TryGetProperty("images", out JsonElement imagesElem) && imagesElem.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement img in imagesElem.EnumerateArray())
                {
                    byte[]? encoded = null;
                    if (img.TryGetProperty("uri", out JsonElement uriEl) && uriEl.ValueKind == JsonValueKind.String)
                    {
                        encoded = TryResolveUriBytes(uriEl.GetString()!, baseDirectory);
                    }
                    else if (img.TryGetProperty("bufferView", out JsonElement bvEl))
                    {
                        int bvIndex = bvEl.GetInt32();
                        if (bvIndex >= 0 && bvIndex < bufferViews.Count)
                        {
                            BufferViewInfo bv = bufferViews[bvIndex];
                            if (bv.BufferIndex >= 0 && bv.BufferIndex < buffers.Count)
                            {
                                byte[] src = buffers[bv.BufferIndex];
                                if (bv.ByteOffset >= 0 && bv.ByteOffset + bv.ByteLength <= src.Length)
                                {
                                    encoded = src.AsSpan(bv.ByteOffset, bv.ByteLength).ToArray();
                                }
                            }
                        }
                    }

                    if (encoded != null && encoded.Length > 0)
                    {
                        try
                        {
                            ImageResult decoded = ImageResult.FromMemory(encoded, ColorComponents.RedGreenBlueAlpha);
                            images.Add((decoded.Data, (uint)decoded.Width, (uint)decoded.Height));
                        }
                        catch
                        {
                            images.Add(null);
                        }
                    }
                    else
                    {
                        images.Add(null);
                    }
                }
            }

            // 5. Build texture index -> image map
            var textureImageIndices = new List<int>();
            if (root.TryGetProperty("textures", out JsonElement texElem) && texElem.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement tex in texElem.EnumerateArray())
                {
                    int source = tex.TryGetProperty("source", out JsonElement srcEl) ? srcEl.GetInt32() : -1;
                    textureImageIndices.Add(source);
                    if (source >= 0 && source < images.Count && images[source] is { } imgData)
                    {
                        asset.Textures.Add(new CadTextureInput
                        {
                            RgbaPixels = imgData.Rgba,
                            Width = imgData.Width,
                            Height = imgData.Height,
                            IsSrgb = true,
                            CacheKey = imgData.Rgba,
                            Version = 1,
                        });
                    }
                    else
                    {
                        asset.Textures.Add(null);
                    }
                }
            }

            CadTextureInput? ResolveTexture(int textureIndex, bool isSrgb)
            {
                if (textureIndex < 0 || textureIndex >= textureImageIndices.Count)
                {
                    return null;
                }
                int imgIdx = textureImageIndices[textureIndex];
                if (imgIdx < 0 || imgIdx >= images.Count || images[imgIdx] is not { } imgData)
                {
                    return null;
                }
                return new CadTextureInput
                {
                    RgbaPixels = imgData.Rgba,
                    Width = imgData.Width,
                    Height = imgData.Height,
                    IsSrgb = isSrgb,
                    CacheKey = imgData.Rgba,
                    Version = 1,
                };
            }

            // 6. Parse PBR materials (following glTF 2.0 default metallicFactor=1, roughnessFactor=1)
            var defaultMaterial = new PbrMaterial3D { Name = "glTF Default" };
            if (root.TryGetProperty("materials", out JsonElement matElem) && matElem.ValueKind == JsonValueKind.Array)
            {
                int matIdx = 0;
                foreach (JsonElement m in matElem.EnumerateArray())
                {
                    var pbr = new PbrMaterial3D
                    {
                        Name = m.TryGetProperty("name", out JsonElement nm) ? (nm.GetString() ?? $"Material_{matIdx}") : $"Material_{matIdx}",
                        MetallicFactor = 1.0f,
                        RoughnessFactor = 1.0f,
                        DoubleSided = m.TryGetProperty("doubleSided", out JsonElement ds) && ds.GetBoolean(),
                        AlphaCutoff = m.TryGetProperty("alphaCutoff", out JsonElement ac) ? ac.GetSingle() : 0.5f,
                    };

                    if (m.TryGetProperty("alphaMode", out JsonElement am) && am.ValueKind == JsonValueKind.String)
                    {
                        pbr.AlphaMode = am.GetString() switch
                        {
                            "MASK" => CadAlphaMode.Mask,
                            "BLEND" => CadAlphaMode.Blend,
                            _ => CadAlphaMode.Opaque,
                        };
                    }

                    if (m.TryGetProperty("pbrMetallicRoughness", out JsonElement mr) && mr.ValueKind == JsonValueKind.Object)
                    {
                        if (mr.TryGetProperty("baseColorFactor", out JsonElement bcf) && bcf.ValueKind == JsonValueKind.Array)
                        {
                            pbr.BaseColorFactor = ReadVec4(bcf, Vector4.One);
                        }
                        if (mr.TryGetProperty("metallicFactor", out JsonElement mf))
                        {
                            pbr.MetallicFactor = mf.GetSingle();
                        }
                        if (mr.TryGetProperty("roughnessFactor", out JsonElement rf))
                        {
                            pbr.RoughnessFactor = rf.GetSingle();
                        }

                        if (mr.TryGetProperty("baseColorTexture", out JsonElement bct))
                        {
                            (int idx, CadTextureUvTransform uv) = ParseTextureInfo(bct);
                            pbr.BaseColorTexture = ResolveTexture(idx, isSrgb: true);
                            pbr.BaseColorUvTransform = uv;
                        }
                        if (mr.TryGetProperty("metallicRoughnessTexture", out JsonElement mrt))
                        {
                            (int idx, CadTextureUvTransform uv) = ParseTextureInfo(mrt);
                            pbr.MetallicRoughnessTexture = ResolveTexture(idx, isSrgb: false);
                            pbr.MetallicRoughnessUvTransform = uv;
                        }
                    }

                    if (m.TryGetProperty("normalTexture", out JsonElement nt) && nt.ValueKind == JsonValueKind.Object)
                    {
                        (int idx, CadTextureUvTransform uv) = ParseTextureInfo(nt);
                        pbr.NormalTexture = ResolveTexture(idx, isSrgb: false);
                        pbr.NormalUvTransform = uv;
                        if (nt.TryGetProperty("scale", out JsonElement ns))
                        {
                            pbr.NormalScale = ns.GetSingle();
                        }
                    }

                    if (m.TryGetProperty("occlusionTexture", out JsonElement ot) && ot.ValueKind == JsonValueKind.Object)
                    {
                        (int idx, CadTextureUvTransform uv) = ParseTextureInfo(ot);
                        pbr.OcclusionTexture = ResolveTexture(idx, isSrgb: false);
                        pbr.OcclusionUvTransform = uv;
                        if (ot.TryGetProperty("strength", out JsonElement os))
                        {
                            pbr.OcclusionStrength = os.GetSingle();
                        }
                    }

                    if (m.TryGetProperty("emissiveFactor", out JsonElement ef) && ef.ValueKind == JsonValueKind.Array)
                    {
                        pbr.EmissiveFactor = ReadVec3(ef, Vector3.Zero);
                    }
                    if (m.TryGetProperty("emissiveTexture", out JsonElement et) && et.ValueKind == JsonValueKind.Object)
                    {
                        (int idx, CadTextureUvTransform uv) = ParseTextureInfo(et);
                        pbr.EmissiveTexture = ResolveTexture(idx, isSrgb: true);
                        pbr.EmissiveUvTransform = uv;
                    }

                    if (m.TryGetProperty("extensions", out JsonElement ext) && ext.ValueKind == JsonValueKind.Object)
                    {
                        if (ext.TryGetProperty("KHR_materials_clearcoat", out JsonElement cc) && cc.ValueKind == JsonValueKind.Object)
                        {
                            if (cc.TryGetProperty("clearcoatFactor", out JsonElement ccf))
                            {
                                pbr.ClearcoatFactor = ccf.GetSingle();
                            }
                            if (cc.TryGetProperty("clearcoatRoughnessFactor", out JsonElement ccr))
                            {
                                pbr.ClearcoatRoughness = ccr.GetSingle();
                            }
                        }
                        if (ext.TryGetProperty("KHR_materials_ior", out JsonElement iorExt) && iorExt.ValueKind == JsonValueKind.Object)
                        {
                            if (iorExt.TryGetProperty("ior", out JsonElement iorVal))
                            {
                                pbr.Ior = iorVal.GetSingle();
                            }
                        }
                        if (ext.TryGetProperty("KHR_materials_emissive_strength", out JsonElement emExt) && emExt.ValueKind == JsonValueKind.Object)
                        {
                            if (emExt.TryGetProperty("emissiveStrength", out JsonElement emVal))
                            {
                                pbr.EmissiveStrength = emVal.GetSingle();
                            }
                        }
                        if (ext.TryGetProperty("KHR_materials_transmission", out JsonElement transExt) && transExt.ValueKind == JsonValueKind.Object)
                        {
                            if (transExt.TryGetProperty("transmissionFactor", out JsonElement tfVal))
                            {
                                pbr.TransmissionFactor = Math.Clamp(tfVal.GetSingle(), 0.0f, 1.0f);
                            }
                        }
                        if (ext.TryGetProperty("KHR_materials_unlit", out _))
                        {
                            pbr.Unlit = true;
                        }
                    }

                    asset.Materials.Add(pbr);
                    matIdx++;
                }
            }

            // 7. Parse meshes and primitives
            var meshPrimitives = new List<List<PrimitiveEntry>>();
            if (root.TryGetProperty("meshes", out JsonElement meshesElem) && meshesElem.ValueKind == JsonValueKind.Array)
            {
                int meshIdx = 0;
                foreach (JsonElement meshEl in meshesElem.EnumerateArray())
                {
                    var primList = new List<PrimitiveEntry>();
                    if (meshEl.TryGetProperty("primitives", out JsonElement primsElem) && primsElem.ValueKind == JsonValueKind.Array)
                    {
                        int primIdx = 0;
                        foreach (JsonElement prim in primsElem.EnumerateArray())
                        {
                            int mode = prim.TryGetProperty("mode", out JsonElement modeEl) ? modeEl.GetInt32() : 4;
                            if (mode is not (4 or 5 or 6))
                            {
                                primIdx++;
                                continue;
                            }

                            if (!prim.TryGetProperty("attributes", out JsonElement attrs) ||
                                !attrs.TryGetProperty("POSITION", out JsonElement posAccEl))
                            {
                                primIdx++;
                                continue;
                            }

                            Vector3[] positions = ReadVec3Array(accessors[posAccEl.GetInt32()], bufferViews, buffers);
                            if (positions.Length == 0)
                            {
                                primIdx++;
                                continue;
                            }

                            Vector3[] normals = attrs.TryGetProperty("NORMAL", out JsonElement normAccEl)
                                ? ReadVec3Array(accessors[normAccEl.GetInt32()], bufferViews, buffers)
                                : Array.Empty<Vector3>();
                            Vector4[] tangents = attrs.TryGetProperty("TANGENT", out JsonElement tanAccEl)
                                ? ReadVec4Array(accessors[tanAccEl.GetInt32()], bufferViews, buffers)
                                : Array.Empty<Vector4>();
                            Vector2[] uv0 = attrs.TryGetProperty("TEXCOORD_0", out JsonElement uv0AccEl)
                                ? ReadVec2Array(accessors[uv0AccEl.GetInt32()], bufferViews, buffers)
                                : Array.Empty<Vector2>();
                            Vector2[] uv1 = attrs.TryGetProperty("TEXCOORD_1", out JsonElement uv1AccEl)
                                ? ReadVec2Array(accessors[uv1AccEl.GetInt32()], bufferViews, buffers)
                                : Array.Empty<Vector2>();
                            Vector4[] colors = attrs.TryGetProperty("COLOR_0", out JsonElement colAccEl)
                                ? ReadColorArray(accessors[colAccEl.GetInt32()], bufferViews, buffers)
                                : Array.Empty<Vector4>();

                            int[] rawIndices = prim.TryGetProperty("indices", out JsonElement idxAccEl)
                                ? ReadIndexArray(accessors[idxAccEl.GetInt32()], bufferViews, buffers)
                                : CreateSequentialIndices(positions.Length);

                            int[] triangleIndices = ConvertTopologyToTriangles(rawIndices, mode);

                            var geom = new MeshGeometry3D
                            {
                                Positions = positions,
                                Normals = normals,
                                Tangents = tangents,
                                TextureCoordinates = uv0,
                                SecondaryTextureCoordinates = uv1,
                                VertexColors = colors,
                                TriangleIndices = triangleIndices,
                            };

                            int matIdx = prim.TryGetProperty("material", out JsonElement matIdxEl) ? matIdxEl.GetInt32() : -1;
                            PbrMaterial3D mat = matIdx >= 0 && matIdx < asset.Materials.Count
                                ? asset.Materials[matIdx]
                                : defaultMaterial;

                            asset.Geometries.Add(geom);
                            asset.TotalVertexCount += positions.Length;
                            asset.TotalTriangleCount += triangleIndices.Length / 3;
                            primList.Add(new PrimitiveEntry(geom, mat, meshIdx, primIdx));
                            primIdx++;
                        }
                    }
                    meshPrimitives.Add(primList);
                    meshIdx++;
                }
            }

            // 8. Traverse scene graph and collect per-(mesh, primitive) world transforms for automatic GPU instancing
            var instanceGroups = new Dictionary<(int MeshIndex, int PrimIndex), (PrimitiveEntry Prim, List<(Matrix4x4 Transform, uint NodeId)> Occurrences)>();
            var nodesList = new List<JsonElement>();
            if (root.TryGetProperty("nodes", out JsonElement nodesElem) && nodesElem.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement n in nodesElem.EnumerateArray())
                {
                    nodesList.Add(n);
                }
            }
            asset.TotalNodeCount = nodesList.Count;

            void AddNodeInstances(int nodeIdx, JsonElement node, int meshIdxRef, Matrix4x4 world)
            {
                if (meshIdxRef < 0 || meshIdxRef >= meshPrimitives.Count)
                {
                    return;
                }

                // Support EXT_mesh_gpu_instancing (TRANSLATION, ROTATION, SCALE, optional _ID / _FEATURE_ID_0)
                if (node.TryGetProperty("extensions", out JsonElement nodeExt) &&
                    nodeExt.ValueKind == JsonValueKind.Object &&
                    nodeExt.TryGetProperty("EXT_mesh_gpu_instancing", out JsonElement gpuInst) &&
                    gpuInst.ValueKind == JsonValueKind.Object &&
                    gpuInst.TryGetProperty("attributes", out JsonElement instAttrs) &&
                    instAttrs.ValueKind == JsonValueKind.Object)
                {
                    Vector3[]? translations = instAttrs.TryGetProperty("TRANSLATION", out JsonElement tAccEl)
                        ? ReadVec3Array(accessors[tAccEl.GetInt32()], bufferViews, buffers)
                        : null;
                    Vector4[]? rotations = instAttrs.TryGetProperty("ROTATION", out JsonElement rAccEl)
                        ? ReadVec4Array(accessors[rAccEl.GetInt32()], bufferViews, buffers)
                        : null;
                    Vector3[]? scales = instAttrs.TryGetProperty("SCALE", out JsonElement sAccEl)
                        ? ReadVec3Array(accessors[sAccEl.GetInt32()], bufferViews, buffers)
                        : null;
                    uint[]? ids = null;
                    if (instAttrs.TryGetProperty("_ID", out JsonElement idAccEl))
                    {
                        ids = ReadUIntScalarArray(accessors[idAccEl.GetInt32()], bufferViews, buffers);
                    }
                    else if (instAttrs.TryGetProperty("_FEATURE_ID_0", out JsonElement fidAccEl))
                    {
                        ids = ReadUIntScalarArray(accessors[fidAccEl.GetInt32()], bufferViews, buffers);
                    }

                    int instCount = translations?.Length ?? rotations?.Length ?? scales?.Length ?? ids?.Length ?? 0;
                    if (instCount > 0)
                    {
                        for (int k = 0; k < instCount; k++)
                        {
                            Vector3 t = translations != null && k < translations.Length ? translations[k] : Vector3.Zero;
                            Vector3 s = scales != null && k < scales.Length ? scales[k] : Vector3.One;
                            Quaternion q = Quaternion.Identity;
                            if (rotations != null && k < rotations.Length)
                            {
                                Vector4 rv = rotations[k];
                                q = new Quaternion(rv.X, rv.Y, rv.Z, rv.W);
                                q = q.LengthSquared() > 1e-12f ? Quaternion.Normalize(q) : Quaternion.Identity;
                            }
                            Matrix4x4 instWorld =
                                Matrix4x4.CreateScale(s) *
                                Matrix4x4.CreateFromQuaternion(q) *
                                Matrix4x4.CreateTranslation(t) *
                                world;
                            uint objId = ids != null && k < ids.Length && ids[k] != 0
                                ? ids[k]
                                : (uint)(nodeIdx * 1024 + k + 1);

                            foreach (PrimitiveEntry prim in meshPrimitives[meshIdxRef])
                            {
                                var key = (prim.MeshIndex, prim.PrimitiveIndex);
                                if (!instanceGroups.TryGetValue(key, out var group))
                                {
                                    group = (prim, new List<(Matrix4x4, uint)>());
                                    instanceGroups[key] = group;
                                }
                                group.Occurrences.Add((instWorld, objId));
                            }
                        }
                        return;
                    }
                }

                foreach (PrimitiveEntry prim in meshPrimitives[meshIdxRef])
                {
                    var key = (prim.MeshIndex, prim.PrimitiveIndex);
                    if (!instanceGroups.TryGetValue(key, out var group))
                    {
                        group = (prim, new List<(Matrix4x4, uint)>());
                        instanceGroups[key] = group;
                    }
                    group.Occurrences.Add((world, (uint)(nodeIdx + 1)));
                }
            }

            var activePath = new HashSet<int>();

            void TraverseNode(int nodeIdx, Matrix4x4 parentWorld)
            {
                if (nodeIdx < 0 || nodeIdx >= nodesList.Count || !activePath.Add(nodeIdx))
                {
                    return;
                }
                try
                {
                    JsonElement node = nodesList[nodeIdx];
                    Matrix4x4 local = ReadNodeTransform(node);
                    Matrix4x4 world = local * parentWorld;

                    if (node.TryGetProperty("mesh", out JsonElement meshRef))
                    {
                        AddNodeInstances(nodeIdx, node, meshRef.GetInt32(), world);
                    }

                    if (node.TryGetProperty("children", out JsonElement childrenEl) && childrenEl.ValueKind == JsonValueKind.Array)
                    {
                        foreach (JsonElement childIdxEl in childrenEl.EnumerateArray())
                        {
                            TraverseNode(childIdxEl.GetInt32(), world);
                        }
                    }
                }
                finally
                {
                    activePath.Remove(nodeIdx);
                }
            }

            bool traversedScene = false;
            if (root.TryGetProperty("scenes", out JsonElement scenesElem) &&
                scenesElem.ValueKind == JsonValueKind.Array &&
                scenesElem.GetArrayLength() > 0)
            {
                int sceneIdx = root.TryGetProperty("scene", out JsonElement activeScene) ? activeScene.GetInt32() : 0;
                sceneIdx = Math.Clamp(sceneIdx, 0, scenesElem.GetArrayLength() - 1);
                JsonElement sceneEl = scenesElem[sceneIdx];
                if (sceneEl.TryGetProperty("nodes", out JsonElement rootNodes) && rootNodes.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement rootIdx in rootNodes.EnumerateArray())
                    {
                        TraverseNode(rootIdx.GetInt32(), Matrix4x4.Identity);
                    }
                    traversedScene = true;
                }
            }

            if (!traversedScene && nodesList.Count > 0)
            {
                // Traverse only root nodes (nodes not referenced as a child of another node) to prevent duplicate child instancing.
                var isChild = new bool[nodesList.Count];
                for (int i = 0; i < nodesList.Count; i++)
                {
                    if (nodesList[i].TryGetProperty("children", out JsonElement childrenEl) && childrenEl.ValueKind == JsonValueKind.Array)
                    {
                        foreach (JsonElement childIdxEl in childrenEl.EnumerateArray())
                        {
                            int cIdx = childIdxEl.GetInt32();
                            if (cIdx >= 0 && cIdx < isChild.Length)
                            {
                                isChild[cIdx] = true;
                            }
                        }
                    }
                }

                bool anyRoot = false;
                for (int i = 0; i < nodesList.Count; i++)
                {
                    if (!isChild[i])
                    {
                        anyRoot = true;
                        TraverseNode(i, Matrix4x4.Identity);
                    }
                }
                if (!anyRoot)
                {
                    TraverseNode(0, Matrix4x4.Identity);
                }
            }

            // If no nodes existed at all, instantiate every mesh primitive once at identity.
            if (instanceGroups.Count == 0 && meshPrimitives.Count > 0)
            {
                uint id = 1;
                foreach (List<PrimitiveEntry> primList in meshPrimitives)
                {
                    foreach (PrimitiveEntry prim in primList)
                    {
                        instanceGroups[(prim.MeshIndex, prim.PrimitiveIndex)] = (prim, [(Matrix4x4.Identity, id++)]);
                    }
                }
            }

            // 9. Emit Visual3D list (InstancedMeshVisual3D for repeated meshes, ModelVisual3D for singletons)
            foreach (var group in instanceGroups.Values)
            {
                if (group.Occurrences.Count > 1)
                {
                    var instVisual = new InstancedMeshVisual3D
                    {
                        Name = $"{assetName}_mesh_{group.Prim.MeshIndex}_{group.Prim.PrimitiveIndex}",
                        Geometry = group.Prim.Geometry,
                        DefaultMaterial = group.Prim.Material,
                    };
                    foreach (var occ in group.Occurrences)
                    {
                        instVisual.Instances.Add(new MeshInstance3D
                        {
                            Transform = occ.Transform,
                            ObjectId = occ.NodeId,
                        });
                    }
                    asset.Visuals.Add(instVisual);
                    asset.TotalInstanceCount += group.Occurrences.Count;
                }
                else
                {
                    var occ = group.Occurrences[0];
                    asset.Visuals.Add(new ModelVisual3D
                    {
                        Content = new GeometryModel3D
                        {
                            Geometry = group.Prim.Geometry,
                            Material = group.Prim.Material,
                            Transform = occ.Transform,
                        }
                    });
                    asset.TotalInstanceCount += 1;
                }
            }

            return asset;
        }

        private static byte[]? TryResolveUriBytes(string uri, string? baseDirectory)
        {
            try
            {
                return ResolveUriBytes(uri, baseDirectory);
            }
            catch (FileNotFoundException)
            {
                return null;
            }
            catch (InvalidDataException)
            {
                return null;
            }
            catch (FormatException)
            {
                return null;
            }
        }

        private static byte[] ResolveUriBytes(string uri, string? baseDirectory)
        {
            if (uri.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                int comma = uri.IndexOf(',');
                if (comma < 0)
                {
                    throw new InvalidDataException("Malformed glTF data URI.");
                }
                string meta = uri.Substring(0, comma);
                string payload = uri.Substring(comma + 1);
                if (meta.Contains(";base64", StringComparison.OrdinalIgnoreCase))
                {
                    return Convert.FromBase64String(payload);
                }
                return Encoding.UTF8.GetBytes(Uri.UnescapeDataString(payload));
            }

            if (!string.IsNullOrEmpty(baseDirectory))
            {
                string fullPath = Path.Combine(baseDirectory, Uri.UnescapeDataString(uri));
                if (File.Exists(fullPath))
                {
                    return File.ReadAllBytes(fullPath);
                }
            }

            throw new FileNotFoundException($"Unable to resolve external glTF resource URI '{uri}'.");
        }

        private static (int TextureIndex, CadTextureUvTransform UvTransform) ParseTextureInfo(JsonElement texInfo)
        {
            int index = texInfo.TryGetProperty("index", out JsonElement idxEl) ? idxEl.GetInt32() : -1;
            int texCoord = texInfo.TryGetProperty("texCoord", out JsonElement tcEl) ? tcEl.GetInt32() : 0;
            Vector2 offset = Vector2.Zero;
            Vector2 scale = Vector2.One;
            float rotation = 0.0f;

            if (texInfo.TryGetProperty("extensions", out JsonElement ext) &&
                ext.TryGetProperty("KHR_texture_transform", out JsonElement xform) &&
                xform.ValueKind == JsonValueKind.Object)
            {
                if (xform.TryGetProperty("offset", out JsonElement offEl) && offEl.ValueKind == JsonValueKind.Array)
                {
                    offset = ReadVec2(offEl, Vector2.Zero);
                }
                if (xform.TryGetProperty("scale", out JsonElement scEl) && scEl.ValueKind == JsonValueKind.Array)
                {
                    scale = ReadVec2(scEl, Vector2.One);
                }
                if (xform.TryGetProperty("rotation", out JsonElement rotEl))
                {
                    rotation = rotEl.GetSingle();
                }
                if (xform.TryGetProperty("texCoord", out JsonElement xtcEl))
                {
                    texCoord = xtcEl.GetInt32();
                }
            }

            return (index, new CadTextureUvTransform(offset, scale, rotation, texCoord));
        }

        private static Matrix4x4 ReadNodeTransform(JsonElement node)
        {
            if (node.TryGetProperty("matrix", out JsonElement matEl) &&
                matEl.ValueKind == JsonValueKind.Array &&
                matEl.GetArrayLength() == 16)
            {
                float[] m = new float[16];
                int i = 0;
                foreach (JsonElement v in matEl.EnumerateArray())
                {
                    m[i++] = v.GetSingle();
                }
                // glTF column-major 16 floats match System.Numerics.Matrix4x4 row-vector layout directly.
                return new Matrix4x4(
                    m[0], m[1], m[2], m[3],
                    m[4], m[5], m[6], m[7],
                    m[8], m[9], m[10], m[11],
                    m[12], m[13], m[14], m[15]);
            }

            Vector3 translation = node.TryGetProperty("translation", out JsonElement tEl) ? ReadVec3(tEl, Vector3.Zero) : Vector3.Zero;
            Vector3 scale = node.TryGetProperty("scale", out JsonElement sEl) ? ReadVec3(sEl, Vector3.One) : Vector3.One;
            Quaternion rotation = Quaternion.Identity;
            if (node.TryGetProperty("rotation", out JsonElement rEl) && rEl.ValueKind == JsonValueKind.Array && rEl.GetArrayLength() == 4)
            {
                Vector4 qv = ReadVec4(rEl, new Vector4(0, 0, 0, 1));
                rotation = Quaternion.Normalize(new Quaternion(qv.X, qv.Y, qv.Z, qv.W));
            }

            return Matrix4x4.CreateScale(scale) *
                   Matrix4x4.CreateFromQuaternion(rotation) *
                   Matrix4x4.CreateTranslation(translation);
        }

        private static Vector2 ReadVec2(JsonElement arr, Vector2 fallback)
        {
            if (arr.ValueKind != JsonValueKind.Array || arr.GetArrayLength() < 2) return fallback;
            return new Vector2(arr[0].GetSingle(), arr[1].GetSingle());
        }

        private static Vector3 ReadVec3(JsonElement arr, Vector3 fallback)
        {
            if (arr.ValueKind != JsonValueKind.Array || arr.GetArrayLength() < 3) return fallback;
            return new Vector3(arr[0].GetSingle(), arr[1].GetSingle(), arr[2].GetSingle());
        }

        private static Vector4 ReadVec4(JsonElement arr, Vector4 fallback)
        {
            if (arr.ValueKind != JsonValueKind.Array || arr.GetArrayLength() < 4) return fallback;
            return new Vector4(arr[0].GetSingle(), arr[1].GetSingle(), arr[2].GetSingle(), arr[3].GetSingle());
        }

        private static int ComponentByteSize(int componentType) => componentType switch
        {
            5120 or 5121 => 1,
            5122 or 5123 => 2,
            5125 or 5126 => 4,
            _ => throw new InvalidDataException($"Unsupported glTF accessor componentType {componentType}."),
        };

        private static int ElementComponentCount(string type) => type switch
        {
            "SCALAR" => 1,
            "VEC2" => 2,
            "VEC3" => 3,
            "VEC4" => 4,
            "MAT2" => 4,
            "MAT3" => 9,
            "MAT4" => 16,
            _ => throw new InvalidDataException($"Unsupported glTF accessor type '{type}'."),
        };

        private static float ReadComponentFloat(ReadOnlySpan<byte> bytes, int componentType, bool normalized) => componentType switch
        {
            5126 => BinaryPrimitives.ReadSingleLittleEndian(bytes),
            5120 => normalized ? MathF.Max((sbyte)bytes[0] / 127.0f, -1.0f) : (sbyte)bytes[0],
            5121 => normalized ? bytes[0] / 255.0f : bytes[0],
            5122 => normalized ? MathF.Max(BinaryPrimitives.ReadInt16LittleEndian(bytes) / 32767.0f, -1.0f) : BinaryPrimitives.ReadInt16LittleEndian(bytes),
            5123 => normalized ? BinaryPrimitives.ReadUInt16LittleEndian(bytes) / 65535.0f : BinaryPrimitives.ReadUInt16LittleEndian(bytes),
            5125 => BinaryPrimitives.ReadUInt32LittleEndian(bytes),
            _ => 0.0f,
        };

        private static int ReadComponentInt(ReadOnlySpan<byte> bytes, int componentType) => componentType switch
        {
            5120 => (sbyte)bytes[0],
            5121 => bytes[0],
            5122 => BinaryPrimitives.ReadInt16LittleEndian(bytes),
            5123 => BinaryPrimitives.ReadUInt16LittleEndian(bytes),
            5125 => checked((int)BinaryPrimitives.ReadUInt32LittleEndian(bytes)),
            _ => throw new InvalidDataException($"Unsupported glTF index componentType {componentType}."),
        };

        private static ReadOnlySpan<byte> SliceAccessor(
            AccessorInfo acc,
            List<BufferViewInfo> bufferViews,
            List<byte[]> buffers,
            out int stride,
            out int componentSize)
        {
            componentSize = ComponentByteSize(acc.ComponentType);
            int comps = ElementComponentCount(acc.Type);
            if (acc.BufferViewIndex < 0 || acc.BufferViewIndex >= bufferViews.Count)
            {
                stride = componentSize * comps;
                return ReadOnlySpan<byte>.Empty;
            }
            BufferViewInfo bv = bufferViews[acc.BufferViewIndex];
            stride = bv.ByteStride > 0 ? bv.ByteStride : componentSize * comps;
            byte[] buf = buffers[bv.BufferIndex];
            int start = bv.ByteOffset + acc.ByteOffset;
            return buf.AsSpan(start);
        }

        private static bool TrySliceSparse(
            SparseAccessorInfo sparse,
            List<BufferViewInfo> bvs,
            List<byte[]> bufs,
            out ReadOnlySpan<byte> indicesSpan,
            out int indexStride,
            out ReadOnlySpan<byte> valuesSpan)
        {
            if (sparse.Count <= 0 ||
                sparse.IndicesBufferView < 0 || sparse.IndicesBufferView >= bvs.Count ||
                sparse.ValuesBufferView < 0 || sparse.ValuesBufferView >= bvs.Count)
            {
                indicesSpan = default;
                indexStride = 0;
                valuesSpan = default;
                return false;
            }
            BufferViewInfo idxBv = bvs[sparse.IndicesBufferView];
            BufferViewInfo valBv = bvs[sparse.ValuesBufferView];
            if (idxBv.BufferIndex < 0 || idxBv.BufferIndex >= bufs.Count ||
                valBv.BufferIndex < 0 || valBv.BufferIndex >= bufs.Count)
            {
                indicesSpan = default;
                indexStride = 0;
                valuesSpan = default;
                return false;
            }
            indexStride = ComponentByteSize(sparse.IndicesComponentType);
            indicesSpan = bufs[idxBv.BufferIndex].AsSpan(idxBv.ByteOffset + sparse.IndicesByteOffset);
            valuesSpan = bufs[valBv.BufferIndex].AsSpan(valBv.ByteOffset + sparse.ValuesByteOffset);
            return true;
        }

        private static Vector2[] ReadVec2Array(AccessorInfo acc, List<BufferViewInfo> bvs, List<byte[]> bufs)
        {
            ReadOnlySpan<byte> src = SliceAccessor(acc, bvs, bufs, out int stride, out int compSize);
            var dst = new Vector2[acc.Count];
            if (!src.IsEmpty)
            {
                for (int i = 0; i < acc.Count; i++)
                {
                    int o = i * stride;
                    dst[i] = new Vector2(
                        ReadComponentFloat(src.Slice(o, compSize), acc.ComponentType, acc.Normalized),
                        ReadComponentFloat(src.Slice(o + compSize, compSize), acc.ComponentType, acc.Normalized));
                }
            }
            if (acc.Sparse is { } sp && TrySliceSparse(sp, bvs, bufs, out var idxSpan, out int idxSize, out var valSpan))
            {
                int valStride = compSize * 2;
                for (int s = 0; s < sp.Count; s++)
                {
                    int target = ReadComponentInt(idxSpan.Slice(s * idxSize, idxSize), sp.IndicesComponentType);
                    if ((uint)target < (uint)dst.Length)
                    {
                        int vo = s * valStride;
                        dst[target] = new Vector2(
                            ReadComponentFloat(valSpan.Slice(vo, compSize), acc.ComponentType, acc.Normalized),
                            ReadComponentFloat(valSpan.Slice(vo + compSize, compSize), acc.ComponentType, acc.Normalized));
                    }
                }
            }
            return dst;
        }

        private static Vector3[] ReadVec3Array(AccessorInfo acc, List<BufferViewInfo> bvs, List<byte[]> bufs)
        {
            ReadOnlySpan<byte> src = SliceAccessor(acc, bvs, bufs, out int stride, out int compSize);
            var dst = new Vector3[acc.Count];
            if (!src.IsEmpty)
            {
                for (int i = 0; i < acc.Count; i++)
                {
                    int o = i * stride;
                    dst[i] = new Vector3(
                        ReadComponentFloat(src.Slice(o, compSize), acc.ComponentType, acc.Normalized),
                        ReadComponentFloat(src.Slice(o + compSize, compSize), acc.ComponentType, acc.Normalized),
                        ReadComponentFloat(src.Slice(o + compSize * 2, compSize), acc.ComponentType, acc.Normalized));
                }
            }
            if (acc.Sparse is { } sp && TrySliceSparse(sp, bvs, bufs, out var idxSpan, out int idxSize, out var valSpan))
            {
                int valStride = compSize * 3;
                for (int s = 0; s < sp.Count; s++)
                {
                    int target = ReadComponentInt(idxSpan.Slice(s * idxSize, idxSize), sp.IndicesComponentType);
                    if ((uint)target < (uint)dst.Length)
                    {
                        int vo = s * valStride;
                        dst[target] = new Vector3(
                            ReadComponentFloat(valSpan.Slice(vo, compSize), acc.ComponentType, acc.Normalized),
                            ReadComponentFloat(valSpan.Slice(vo + compSize, compSize), acc.ComponentType, acc.Normalized),
                            ReadComponentFloat(valSpan.Slice(vo + compSize * 2, compSize), acc.ComponentType, acc.Normalized));
                    }
                }
            }
            return dst;
        }

        private static Vector4[] ReadVec4Array(AccessorInfo acc, List<BufferViewInfo> bvs, List<byte[]> bufs)
        {
            ReadOnlySpan<byte> src = SliceAccessor(acc, bvs, bufs, out int stride, out int compSize);
            var dst = new Vector4[acc.Count];
            if (!src.IsEmpty)
            {
                for (int i = 0; i < acc.Count; i++)
                {
                    int o = i * stride;
                    dst[i] = new Vector4(
                        ReadComponentFloat(src.Slice(o, compSize), acc.ComponentType, acc.Normalized),
                        ReadComponentFloat(src.Slice(o + compSize, compSize), acc.ComponentType, acc.Normalized),
                        ReadComponentFloat(src.Slice(o + compSize * 2, compSize), acc.ComponentType, acc.Normalized),
                        ReadComponentFloat(src.Slice(o + compSize * 3, compSize), acc.ComponentType, acc.Normalized));
                }
            }
            if (acc.Sparse is { } sp && TrySliceSparse(sp, bvs, bufs, out var idxSpan, out int idxSize, out var valSpan))
            {
                int valStride = compSize * 4;
                for (int s = 0; s < sp.Count; s++)
                {
                    int target = ReadComponentInt(idxSpan.Slice(s * idxSize, idxSize), sp.IndicesComponentType);
                    if ((uint)target < (uint)dst.Length)
                    {
                        int vo = s * valStride;
                        dst[target] = new Vector4(
                            ReadComponentFloat(valSpan.Slice(vo, compSize), acc.ComponentType, acc.Normalized),
                            ReadComponentFloat(valSpan.Slice(vo + compSize, compSize), acc.ComponentType, acc.Normalized),
                            ReadComponentFloat(valSpan.Slice(vo + compSize * 2, compSize), acc.ComponentType, acc.Normalized),
                            ReadComponentFloat(valSpan.Slice(vo + compSize * 3, compSize), acc.ComponentType, acc.Normalized));
                    }
                }
            }
            return dst;
        }

        private static Vector4[] ReadColorArray(AccessorInfo acc, List<BufferViewInfo> bvs, List<byte[]> bufs)
        {
            if (acc.Type == "VEC4")
            {
                return ReadVec4Array(acc, bvs, bufs);
            }
            Vector3[] rgb = ReadVec3Array(acc, bvs, bufs);
            var rgba = new Vector4[rgb.Length];
            for (int i = 0; i < rgb.Length; i++)
            {
                rgba[i] = new Vector4(rgb[i], 1.0f);
            }
            return rgba;
        }

        private static int[] ReadIndexArray(AccessorInfo acc, List<BufferViewInfo> bvs, List<byte[]> bufs)
        {
            ReadOnlySpan<byte> src = SliceAccessor(acc, bvs, bufs, out int stride, out int compSize);
            var dst = new int[acc.Count];
            if (!src.IsEmpty)
            {
                for (int i = 0; i < acc.Count; i++)
                {
                    dst[i] = ReadComponentInt(src.Slice(i * stride, compSize), acc.ComponentType);
                }
            }
            if (acc.Sparse is { } sp && TrySliceSparse(sp, bvs, bufs, out var idxSpan, out int idxSize, out var valSpan))
            {
                for (int s = 0; s < sp.Count; s++)
                {
                    int target = ReadComponentInt(idxSpan.Slice(s * idxSize, idxSize), sp.IndicesComponentType);
                    if ((uint)target < (uint)dst.Length)
                    {
                        dst[target] = ReadComponentInt(valSpan.Slice(s * compSize, compSize), acc.ComponentType);
                    }
                }
            }
            return dst;
        }

        private static uint[] ReadUIntScalarArray(AccessorInfo acc, List<BufferViewInfo> bvs, List<byte[]> bufs)
        {
            ReadOnlySpan<byte> src = SliceAccessor(acc, bvs, bufs, out int stride, out int compSize);
            var dst = new uint[acc.Count];
            if (!src.IsEmpty)
            {
                for (int i = 0; i < acc.Count; i++)
                {
                    ReadOnlySpan<byte> elem = src.Slice(i * stride, compSize);
                    dst[i] = acc.ComponentType == 5126
                        ? (uint)MathF.Max(0.0f, MathF.Round(BinaryPrimitives.ReadSingleLittleEndian(elem)))
                        : (uint)Math.Max(0, ReadComponentInt(elem, acc.ComponentType));
                }
            }
            if (acc.Sparse is { } sp && TrySliceSparse(sp, bvs, bufs, out var idxSpan, out int idxSize, out var valSpan))
            {
                for (int s = 0; s < sp.Count; s++)
                {
                    int target = ReadComponentInt(idxSpan.Slice(s * idxSize, idxSize), sp.IndicesComponentType);
                    if ((uint)target < (uint)dst.Length)
                    {
                        ReadOnlySpan<byte> elem = valSpan.Slice(s * compSize, compSize);
                        dst[target] = acc.ComponentType == 5126
                            ? (uint)MathF.Max(0.0f, MathF.Round(BinaryPrimitives.ReadSingleLittleEndian(elem)))
                            : (uint)Math.Max(0, ReadComponentInt(elem, acc.ComponentType));
                    }
                }
            }
            return dst;
        }

        private static int[] CreateSequentialIndices(int vertexCount)
        {
            var indices = new int[vertexCount];
            for (int i = 0; i < vertexCount; i++)
            {
                indices[i] = i;
            }
            return indices;
        }

        private static int[] ConvertTopologyToTriangles(int[] rawIndices, int mode)
        {
            if (mode == 4)
            {
                return rawIndices;
            }
            if (mode == 5 && rawIndices.Length >= 3)
            {
                // Triangle strip
                int triCount = rawIndices.Length - 2;
                var tris = new int[triCount * 3];
                for (int i = 0; i < triCount; i++)
                {
                    if ((i & 1) == 0)
                    {
                        tris[i * 3] = rawIndices[i];
                        tris[i * 3 + 1] = rawIndices[i + 1];
                        tris[i * 3 + 2] = rawIndices[i + 2];
                    }
                    else
                    {
                        tris[i * 3] = rawIndices[i + 1];
                        tris[i * 3 + 1] = rawIndices[i];
                        tris[i * 3 + 2] = rawIndices[i + 2];
                    }
                }
                return tris;
            }
            if (mode == 6 && rawIndices.Length >= 3)
            {
                // Triangle fan
                int triCount = rawIndices.Length - 2;
                var tris = new int[triCount * 3];
                for (int i = 0; i < triCount; i++)
                {
                    tris[i * 3] = rawIndices[0];
                    tris[i * 3 + 1] = rawIndices[i + 1];
                    tris[i * 3 + 2] = rawIndices[i + 2];
                }
                return tris;
            }
            return Array.Empty<int>();
        }
    }
}
