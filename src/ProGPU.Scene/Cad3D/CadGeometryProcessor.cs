using System;
using System.Collections.Generic;
using System.Numerics;

namespace ProGPU.Scene.Cad3D
{
    /// <summary>
    /// Engineering-grade 3D geometry utilities: WebGPU frustum plane extraction,
    /// world AABB transformation, smooth normal & MikkTSpace-style tangent generation,
    /// CAD B-Rep feature edge adjacency extraction, and procedural engineering meshes.
    /// </summary>
    public static class CadGeometryProcessor
    {
        /// <summary>
        /// Extracts the 6 normalized world-space frustum planes (Left, Right, Bottom, Top, Near, Far)
        /// for WebGPU NDC z in [0, 1] from a System.Numerics row-vector ViewProjection matrix (View * Projection).
        /// Inside points satisfy dot(plane.xyz, worldPos) + plane.w >= 0.
        /// </summary>
        public static void ExtractFrustumPlanes(Matrix4x4 viewProjection, Span<Vector4> planes)
        {
            if (planes.Length < 6)
            {
                throw new ArgumentException("At least 6 plane slots are required.", nameof(planes));
            }

            Vector4 col0 = new(viewProjection.M11, viewProjection.M21, viewProjection.M31, viewProjection.M41);
            Vector4 col1 = new(viewProjection.M12, viewProjection.M22, viewProjection.M32, viewProjection.M42);
            Vector4 col2 = new(viewProjection.M13, viewProjection.M23, viewProjection.M33, viewProjection.M43);
            Vector4 col3 = new(viewProjection.M14, viewProjection.M24, viewProjection.M34, viewProjection.M44);

            planes[0] = NormalizePlane(col3 + col0); // Left:   x + w >= 0
            planes[1] = NormalizePlane(col3 - col0); // Right:  w - x >= 0
            planes[2] = NormalizePlane(col3 + col1); // Bottom: y + w >= 0
            planes[3] = NormalizePlane(col3 - col1); // Top:    w - y >= 0
            planes[4] = NormalizePlane(col2);        // Near:   z >= 0 (WebGPU NDC [0, 1])
            planes[5] = NormalizePlane(col3 - col2); // Far:    w - z >= 0
        }

        private static Vector4 NormalizePlane(Vector4 plane)
        {
            float length = MathF.Sqrt(plane.X * plane.X + plane.Y * plane.Y + plane.Z * plane.Z);
            if (length <= 1e-8f)
            {
                return new Vector4(0f, 0f, 1f, 0f);
            }
            return plane / length;
        }

        /// <summary>
        /// Computes exact local AABB and bounding sphere radius from positions.
        /// </summary>
        public static void ComputeLocalBounds(
            ReadOnlySpan<Vector3> positions,
            out Vector3 min,
            out Vector3 max,
            out float radius)
        {
            if (positions.Length == 0)
            {
                min = Vector3.Zero;
                max = Vector3.Zero;
                radius = 0f;
                return;
            }

            min = new Vector3(float.PositiveInfinity);
            max = new Vector3(float.NegativeInfinity);
            for (int i = 0; i < positions.Length; i++)
            {
                min = Vector3.Min(min, positions[i]);
                max = Vector3.Max(max, positions[i]);
            }

            Vector3 center = (min + max) * 0.5f;
            float maxDistSq = 0f;
            for (int i = 0; i < positions.Length; i++)
            {
                float dSq = Vector3.DistanceSquared(center, positions[i]);
                if (dSq > maxDistSq)
                {
                    maxDistSq = dSq;
                }
            }
            radius = MathF.Sqrt(maxDistSq);
        }

        /// <summary>
        /// Computes tight world-space AABB center, half-extent, and bounding sphere radius
        /// by transforming a local AABB through an arbitrary affine 4x4 transform.
        /// </summary>
        public static void TransformBounds(
            Vector3 localMin,
            Vector3 localMax,
            Matrix4x4 modelTransform,
            out Vector3 worldCenter,
            out Vector3 worldExtent,
            out float worldRadius)
        {
            Vector3 localCenter = (localMin + localMax) * 0.5f;
            Vector3 localExtent = (localMax - localMin) * 0.5f;

            worldCenter = Vector3.Transform(localCenter, modelTransform);

            // Arvo's exact AABB transform: extent_world = |M_3x3|^T * extent_local (row-vector layout)
            Vector3 axisX = new(MathF.Abs(modelTransform.M11), MathF.Abs(modelTransform.M12), MathF.Abs(modelTransform.M13));
            Vector3 axisY = new(MathF.Abs(modelTransform.M21), MathF.Abs(modelTransform.M22), MathF.Abs(modelTransform.M23));
            Vector3 axisZ = new(MathF.Abs(modelTransform.M31), MathF.Abs(modelTransform.M32), MathF.Abs(modelTransform.M33));
            worldExtent = axisX * localExtent.X + axisY * localExtent.Y + axisZ * localExtent.Z;
            worldRadius = worldExtent.Length();
        }

        /// <summary>
        /// Computes smooth area-weighted vertex normals when not provided by the source geometry.
        /// </summary>
        public static Vector3[] ComputeSmoothNormals(ReadOnlySpan<Vector3> positions, ReadOnlySpan<uint> indices)
        {
            var normals = new Vector3[positions.Length];
            for (int i = 0; i + 2 < indices.Length; i += 3)
            {
                uint i0 = indices[i];
                uint i1 = indices[i + 1];
                uint i2 = indices[i + 2];
                if (i0 >= (uint)positions.Length || i1 >= (uint)positions.Length || i2 >= (uint)positions.Length)
                {
                    continue;
                }
                Vector3 faceNormal = Vector3.Cross(positions[(int)i1] - positions[(int)i0], positions[(int)i2] - positions[(int)i0]);
                normals[i0] += faceNormal;
                normals[i1] += faceNormal;
                normals[i2] += faceNormal;
            }
            for (int i = 0; i < normals.Length; i++)
            {
                float len = normals[i].Length();
                normals[i] = len > 1e-6f ? normals[i] / len : Vector3.UnitY;
            }
            return normals;
        }

        /// <summary>
        /// Computes MikkTSpace-compatible orthogonalized vertex tangents with bitangent handedness in W.
        /// </summary>
        public static Vector4[] ComputeTangents(
            ReadOnlySpan<Vector3> positions,
            ReadOnlySpan<Vector3> normals,
            ReadOnlySpan<Vector2> texCoords,
            ReadOnlySpan<uint> indices)
        {
            int count = positions.Length;
            var tangents = new Vector4[count];
            if (count == 0)
            {
                return tangents;
            }

            if (texCoords.Length != count)
            {
                for (int i = 0; i < count; i++)
                {
                    Vector3 n = i < normals.Length ? normals[i] : Vector3.UnitY;
                    Vector3 fallbackAxis = MathF.Abs(n.Y) < 0.99f ? Vector3.UnitY : Vector3.UnitX;
                    Vector3 t = Vector3.Normalize(Vector3.Cross(fallbackAxis, n));
                    tangents[i] = new Vector4(t, 1.0f);
                }
                return tangents;
            }

            var tan1 = new Vector3[count];
            var tan2 = new Vector3[count];

            for (int i = 0; i + 2 < indices.Length; i += 3)
            {
                uint i0 = indices[i];
                uint i1 = indices[i + 1];
                uint i2 = indices[i + 2];
                if (i0 >= (uint)count || i1 >= (uint)count || i2 >= (uint)count)
                {
                    continue;
                }

                Vector3 v0 = positions[(int)i0];
                Vector3 v1 = positions[(int)i1];
                Vector3 v2 = positions[(int)i2];

                Vector2 w0 = texCoords[(int)i0];
                Vector2 w1 = texCoords[(int)i1];
                Vector2 w2 = texCoords[(int)i2];

                Vector3 e1 = v1 - v0;
                Vector3 e2 = v2 - v0;
                float du1 = w1.X - w0.X;
                float dv1 = w1.Y - w0.Y;
                float du2 = w2.X - w0.X;
                float dv2 = w2.Y - w0.Y;

                float denom = du1 * dv2 - du2 * dv1;
                if (MathF.Abs(denom) < 1e-8f)
                {
                    continue;
                }
                float r = 1.0f / denom;
                Vector3 sdir = (e1 * dv2 - e2 * dv1) * r;
                Vector3 tdir = (e2 * du1 - e1 * du2) * r;

                tan1[i0] += sdir;
                tan1[i1] += sdir;
                tan1[i2] += sdir;
                tan2[i0] += tdir;
                tan2[i1] += tdir;
                tan2[i2] += tdir;
            }

            for (int i = 0; i < count; i++)
            {
                Vector3 n = i < normals.Length && normals[i].LengthSquared() > 1e-8f
                    ? Vector3.Normalize(normals[i])
                    : Vector3.UnitY;
                Vector3 t = tan1[i];
                Vector3 ortho = t - n * Vector3.Dot(n, t);
                if (ortho.LengthSquared() <= 1e-8f)
                {
                    Vector3 fallbackAxis = MathF.Abs(n.Y) < 0.99f ? Vector3.UnitY : Vector3.UnitX;
                    ortho = Vector3.Cross(fallbackAxis, n);
                }
                ortho = Vector3.Normalize(ortho);
                float handedness = Vector3.Dot(Vector3.Cross(n, ortho), tan2[i]) < 0.0f ? -1.0f : 1.0f;
                tangents[i] = new Vector4(ortho, handedness);
            }
            return tangents;
        }

        private readonly struct QuantizedPointKey : IEquatable<QuantizedPointKey>, IComparable<QuantizedPointKey>
        {
            public readonly long X;
            public readonly long Y;
            public readonly long Z;

            public QuantizedPointKey(Vector3 p)
            {
                X = (long)MathF.Round(p.X * 10000.0f);
                Y = (long)MathF.Round(p.Y * 10000.0f);
                Z = (long)MathF.Round(p.Z * 10000.0f);
            }

            public bool Equals(QuantizedPointKey other) => X == other.X && Y == other.Y && Z == other.Z;
            public override bool Equals(object? obj) => obj is QuantizedPointKey o && Equals(o);
            public override int GetHashCode() => HashCode.Combine(X, Y, Z);

            public int CompareTo(QuantizedPointKey other)
            {
                int cmp = X.CompareTo(other.X);
                if (cmp != 0) return cmp;
                cmp = Y.CompareTo(other.Y);
                if (cmp != 0) return cmp;
                return Z.CompareTo(other.Z);
            }
        }

        private readonly struct EdgeKey : IEquatable<EdgeKey>
        {
            public readonly QuantizedPointKey A;
            public readonly QuantizedPointKey B;

            public EdgeKey(QuantizedPointKey p0, QuantizedPointKey p1)
            {
                if (p0.CompareTo(p1) <= 0)
                {
                    A = p0;
                    B = p1;
                }
                else
                {
                    A = p1;
                    B = p0;
                }
            }

            public bool Equals(EdgeKey other) => A.Equals(other.A) && B.Equals(other.B);
            public override bool Equals(object? obj) => obj is EdgeKey o && Equals(o);
            public override int GetHashCode() => HashCode.Combine(A, B);
        }

        private struct EdgeAccumulator
        {
            public Vector3 Start;
            public Vector3 End;
            public Vector3 Normal0;
            public Vector3 Normal1;
            public uint SubPart0;
            public uint SubPart1;
            public int IncidenceCount;
        }

        /// <summary>
        /// Extracts unique CAD feature edges with exact topological adjacency across split-normal seams:
        /// Boundary (1 face), Manifold (2 faces with both face normals for GPU crease/silhouette evaluation),
        /// SubPartSeam (2 faces belonging to distinct CAD B-Rep sub-part IDs), and NonManifold (3+ faces).
        /// </summary>
        public static GpuCadFeatureEdge[] ExtractFeatureEdges(
            ReadOnlySpan<Vector3> positions,
            ReadOnlySpan<uint> indices,
            ReadOnlySpan<uint> subPartIds = default)
        {
            if (positions.Length == 0 || indices.Length < 3)
            {
                return Array.Empty<GpuCadFeatureEdge>();
            }

            var quantized = new QuantizedPointKey[positions.Length];
            for (int i = 0; i < positions.Length; i++)
            {
                quantized[i] = new QuantizedPointKey(positions[i]);
            }

            var edgeMap = new Dictionary<EdgeKey, EdgeAccumulator>(indices.Length);

            for (int i = 0; i + 2 < indices.Length; i += 3)
            {
                uint i0 = indices[i];
                uint i1 = indices[i + 1];
                uint i2 = indices[i + 2];
                if (i0 >= (uint)positions.Length || i1 >= (uint)positions.Length || i2 >= (uint)positions.Length)
                {
                    continue;
                }

                Vector3 p0 = positions[(int)i0];
                Vector3 p1 = positions[(int)i1];
                Vector3 p2 = positions[(int)i2];
                Vector3 cross = Vector3.Cross(p1 - p0, p2 - p0);
                float len = cross.Length();
                if (len <= 1e-8f)
                {
                    continue;
                }
                Vector3 faceNormal = cross / len;
                uint subPart = (int)i0 < subPartIds.Length ? subPartIds[(int)i0] : 0u;

                AddEdge(edgeMap, quantized[i0], quantized[i1], p0, p1, faceNormal, subPart);
                AddEdge(edgeMap, quantized[i1], quantized[i2], p1, p2, faceNormal, subPart);
                AddEdge(edgeMap, quantized[i2], quantized[i0], p2, p0, faceNormal, subPart);
            }

            var result = new GpuCadFeatureEdge[edgeMap.Count];
            int outIndex = 0;
            foreach (EdgeAccumulator acc in edgeMap.Values)
            {
                CadFeatureEdgeTopology topology;
                if (acc.IncidenceCount == 1)
                {
                    topology = CadFeatureEdgeTopology.Boundary;
                }
                else if (acc.IncidenceCount == 2)
                {
                    topology = acc.SubPart0 != acc.SubPart1
                        ? CadFeatureEdgeTopology.SubPartSeam
                        : CadFeatureEdgeTopology.Manifold;
                }
                else
                {
                    topology = CadFeatureEdgeTopology.NonManifold;
                }

                result[outIndex++] = new GpuCadFeatureEdge
                {
                    StartPos = new Vector4(acc.Start, 1.0f),
                    EndPos = new Vector4(acc.End, 1.0f),
                    FirstNormal = new Vector4(acc.Normal0, 0.0f),
                    SecondNormal = new Vector4(acc.IncidenceCount >= 2 ? acc.Normal1 : Vector3.Zero, 0.0f),
                    Topology = (uint)topology,
                    SubPartId = acc.SubPart0,
                };
            }
            return result;
        }

        private static void AddEdge(
            Dictionary<EdgeKey, EdgeAccumulator> map,
            QuantizedPointKey k0,
            QuantizedPointKey k1,
            Vector3 p0,
            Vector3 p1,
            Vector3 faceNormal,
            uint subPart)
        {
            if (k0.Equals(k1))
            {
                return;
            }
            var key = new EdgeKey(k0, k1);
            if (!map.TryGetValue(key, out EdgeAccumulator acc))
            {
                acc = new EdgeAccumulator
                {
                    Start = p0,
                    End = p1,
                    Normal0 = faceNormal,
                    SubPart0 = subPart,
                    IncidenceCount = 1,
                };
            }
            else
            {
                if (acc.IncidenceCount == 1)
                {
                    acc.Normal1 = faceNormal;
                    acc.SubPart1 = subPart;
                }
                acc.IncidenceCount++;
            }
            map[key] = acc;
        }

        /// <summary>
        /// Builds a complete indexed CadMeshData with normals, tangents, bounds, and feature edges.
        /// </summary>
        public static CadMeshData BuildMeshData(
            object? geometryKey,
            int version,
            ReadOnlySpan<Vector3> positions,
            ReadOnlySpan<uint> indices,
            ReadOnlySpan<Vector3> normals = default,
            ReadOnlySpan<Vector4> tangents = default,
            ReadOnlySpan<Vector2> uv0 = default,
            ReadOnlySpan<Vector2> uv1 = default,
            ReadOnlySpan<Vector4> colors = default,
            ReadOnlySpan<float> scalars = default,
            ReadOnlySpan<uint> subPartIds = default,
            GpuCadFeatureEdge[]? precomputedEdges = null,
            bool extractFeatureEdges = true,
            bool doubleSided = false,
            bool castSectionCap = true)
        {
            Vector3[] resolvedNormals = normals.Length == positions.Length
                ? normals.ToArray()
                : ComputeSmoothNormals(positions, indices);
            Vector4[] resolvedTangents = tangents.Length == positions.Length
                ? tangents.ToArray()
                : ComputeTangents(positions, resolvedNormals, uv0, indices);

            var vertices = new GpuCadVertex[positions.Length];
            for (int i = 0; i < positions.Length; i++)
            {
                Vector2 t0 = i < uv0.Length ? uv0[i] : Vector2.Zero;
                Vector2 t1 = i < uv1.Length ? uv1[i] : t0;
                Vector4 col = i < colors.Length ? colors[i] : Vector4.One;
                float scalar = i < scalars.Length ? scalars[i] : positions[i].Y;
                uint subPart = i < subPartIds.Length ? subPartIds[i] : 0u;
                vertices[i] = new GpuCadVertex(
                    positions[i],
                    resolvedNormals[i],
                    resolvedTangents[i],
                    t0,
                    t1,
                    col,
                    scalar,
                    subPart);
            }

            ComputeLocalBounds(positions, out Vector3 min, out Vector3 max, out float radius);
            GpuCadFeatureEdge[] edges = precomputedEdges ??
                (extractFeatureEdges ? ExtractFeatureEdges(positions, indices, subPartIds) : Array.Empty<GpuCadFeatureEdge>());

            return new CadMeshData
            {
                GeometryKey = geometryKey,
                Version = version,
                Vertices = vertices,
                Indices = indices.ToArray(),
                FeatureEdges = edges,
                LocalBoundsMin = min,
                LocalBoundsMax = max,
                LocalBoundingRadius = radius,
                DoubleSided = doubleSided,
                CastSectionCap = castSectionCap,
            };
        }

        /// <summary>
        /// Creates a canonical engineering unit box with UVs, tangents, B-Rep face SubPartIds, and CAD feature edges.
        /// </summary>
        public static CadMeshData CreateBox(float width = 2f, float height = 2f, float depth = 2f)
        {
            float hx = width * 0.5f;
            float hy = height * 0.5f;
            float hz = depth * 0.5f;

            Vector3[] positions =
            [
                // Front (+Z)
                new(-hx, -hy,  hz), new( hx, -hy,  hz), new( hx,  hy,  hz), new(-hx,  hy,  hz),
                // Back (-Z)
                new( hx, -hy, -hz), new(-hx, -hy, -hz), new(-hx,  hy, -hz), new( hx,  hy, -hz),
                // Top (+Y)
                new(-hx,  hy,  hz), new( hx,  hy,  hz), new( hx,  hy, -hz), new(-hx,  hy, -hz),
                // Bottom (-Y)
                new(-hx, -hy, -hz), new( hx, -hy, -hz), new( hx, -hy,  hz), new(-hx, -hy,  hz),
                // Right (+X)
                new( hx, -hy,  hz), new( hx, -hy, -hz), new( hx,  hy, -hz), new( hx,  hy,  hz),
                // Left (-X)
                new(-hx, -hy, -hz), new(-hx, -hy,  hz), new(-hx,  hy,  hz), new(-hx,  hy, -hz),
            ];
            Vector3[] normals =
            [
                Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ,
                -Vector3.UnitZ, -Vector3.UnitZ, -Vector3.UnitZ, -Vector3.UnitZ,
                Vector3.UnitY, Vector3.UnitY, Vector3.UnitY, Vector3.UnitY,
                -Vector3.UnitY, -Vector3.UnitY, -Vector3.UnitY, -Vector3.UnitY,
                Vector3.UnitX, Vector3.UnitX, Vector3.UnitX, Vector3.UnitX,
                -Vector3.UnitX, -Vector3.UnitX, -Vector3.UnitX, -Vector3.UnitX,
            ];
            Vector2[] uvs =
            [
                new(0, 1), new(1, 1), new(1, 0), new(0, 0),
                new(0, 1), new(1, 1), new(1, 0), new(0, 0),
                new(0, 1), new(1, 1), new(1, 0), new(0, 0),
                new(0, 1), new(1, 1), new(1, 0), new(0, 0),
                new(0, 1), new(1, 1), new(1, 0), new(0, 0),
                new(0, 1), new(1, 1), new(1, 0), new(0, 0),
            ];
            uint[] subParts =
            [
                1, 1, 1, 1,
                2, 2, 2, 2,
                3, 3, 3, 3,
                4, 4, 4, 4,
                5, 5, 5, 5,
                6, 6, 6, 6,
            ];
            uint[] indices =
            [
                0, 1, 2, 0, 2, 3,
                4, 5, 6, 4, 6, 7,
                8, 9, 10, 8, 10, 11,
                12, 13, 14, 12, 14, 15,
                16, 17, 18, 16, 18, 19,
                20, 21, 22, 20, 22, 23,
            ];
            var scalars = new float[positions.Length];
            for (int i = 0; i < positions.Length; i++)
            {
                scalars[i] = (positions[i].Y + hy) / MathF.Max(height, 1e-4f);
            }
            return BuildMeshData(null, 1, positions, indices, normals, default, uvs, default, default, scalars, subParts);
        }

        /// <summary>
        /// Creates a smooth UV sphere with analytical tangents, scientific scalar field, and CAD feature edges.
        /// </summary>
        public static CadMeshData CreateSphere(float radius = 1f, int slices = 24, int stacks = 16)
        {
            slices = Math.Max(3, slices);
            stacks = Math.Max(2, stacks);
            var positions = new List<Vector3>((stacks + 1) * (slices + 1));
            var normals = new List<Vector3>((stacks + 1) * (slices + 1));
            var uvs = new List<Vector2>((stacks + 1) * (slices + 1));
            var scalars = new List<float>((stacks + 1) * (slices + 1));
            var indices = new List<uint>(stacks * slices * 6);

            for (int stack = 0; stack <= stacks; stack++)
            {
                float v = (float)stack / stacks;
                float phi = MathF.PI * v;
                float sinPhi = MathF.Sin(phi);
                float cosPhi = MathF.Cos(phi);

                for (int slice = 0; slice <= slices; slice++)
                {
                    float u = (float)slice / slices;
                    float theta = 2f * MathF.PI * u;
                    Vector3 n = new(MathF.Cos(theta) * sinPhi, cosPhi, MathF.Sin(theta) * sinPhi);
                    positions.Add(n * radius);
                    normals.Add(n);
                    uvs.Add(new Vector2(u, v));
                    scalars.Add(0.5f + 0.5f * cosPhi);
                }
            }

            for (int stack = 0; stack < stacks; stack++)
            {
                for (int slice = 0; slice < slices; slice++)
                {
                    uint r0 = (uint)(stack * (slices + 1) + slice);
                    uint r1 = r0 + 1;
                    uint r2 = (uint)((stack + 1) * (slices + 1) + slice);
                    uint r3 = r2 + 1;
                    indices.Add(r0); indices.Add(r2); indices.Add(r1);
                    indices.Add(r1); indices.Add(r2); indices.Add(r3);
                }
            }

            return BuildMeshData(
                null,
                1,
                positions.ToArray(),
                indices.ToArray(),
                normals.ToArray(),
                default,
                uvs.ToArray(),
                default,
                default,
                scalars.ToArray());
        }
    }
}
