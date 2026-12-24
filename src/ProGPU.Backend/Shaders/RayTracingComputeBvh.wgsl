// Algorithm: Iterative SAH-BVH compute path tracer with progressive accumulation, PBR diffuse/metallic/dielectric/emissive/checkerboard materials, direct soft-shadow lighting, ambient occlusion, and ACES Filmic / Reinhard tone mapping.
// Time complexity: O(W * H * S * B * log(T)) where WxH is pixel resolution, S is samples per frame, B is max bounces, and T is triangle count.
// Space complexity: O(W * H + T + N) for RGBA32F accumulation buffer, flat triangle buffer, and linear SAH-BVH node buffer.

struct RayTracingUniforms {
    camera_origin: vec4<f32>,
    camera_forward: vec4<f32>,
    camera_right: vec4<f32>,
    camera_up: vec4<f32>,
    camera_params: vec4<f32>, // x = tan_half_fov, y = aspect, z = aperture, w = focus_distance
    render_params: vec4<u32>, // x = width, y = height, z = frame_index, w = samples_per_frame
    trace_params: vec4<u32>,  // x = max_bounces, y = flags, z = tone_mapping, w = triangle_count
    counts: vec4<u32>,        // x = bvh_node_count, y = material_count, z = light_count, w = accumulated_frames
    sky_top: vec4<f32>,       // xyz = rgb, w = exposure
    sky_bottom: vec4<f32>,    // xyz = rgb, w = ambient_intensity
    sun_dir_radius: vec4<f32>,// xyz = normalized dir to sun, w = angular radius
    sun_color_int: vec4<f32>, // xyz = rgb, w = intensity
};

struct GpuBvhNode {
    min_bounds: vec3<f32>,
    left_or_first: u32,
    max_bounds: vec3<f32>,
    tri_count: u32,
};

struct GpuTriangle {
    v0_mat: vec4<f32>, // xyz = v0, w = bitcast<f32>(material_index)
    v1_pad: vec4<f32>, // xyz = v1
    v2_pad: vec4<f32>, // xyz = v2
    n0_pad: vec4<f32>, // xyz = n0
    n1_pad: vec4<f32>, // xyz = n1
    n2_pad: vec4<f32>, // xyz = n2
};

struct GpuMaterial {
    albedo_roughness: vec4<f32>,  // xyz = albedo, w = roughness
    emissive_ior: vec4<f32>,      // xyz = emissive * intensity, w = ior
    extra_color_scale: vec4<f32>, // xyz = secondary color (checkerboard), w = checker scale
    kind_flags: vec4<u32>,        // x = kind (0=Diffuse, 1=Metallic, 2=Dielectric, 3=Emissive, 4=Checkerboard)
};

struct GpuPointLight {
    pos_radius: vec4<f32>,      // xyz = world position, w = soft shadow radius
    color_intensity: vec4<f32>, // xyz = color, w = intensity
};

struct RayHit {
    hit: bool,
    t: f32,
    tri_index: u32,
    u: f32,
    v: f32,
};

const FLAG_SHADOWS: u32 = 1u;
const FLAG_REFLECTIONS: u32 = 2u;
const FLAG_AMBIENT_OCCLUSION: u32 = 4u;
const FLAG_ACCUMULATE: u32 = 8u;

const MAT_DIFFUSE: u32 = 0u;
const MAT_METALLIC: u32 = 1u;
const MAT_DIELECTRIC: u32 = 2u;
const MAT_EMISSIVE: u32 = 3u;
const MAT_CHECKERBOARD: u32 = 4u;

const PI: f32 = 3.14159265359;
const RAY_EPS: f32 = 0.0005;
const RAY_MAX_T: f32 = 1.0e20;

@group(0) @binding(0) var<uniform> uniforms: RayTracingUniforms;
@group(0) @binding(1) var<storage, read> bvh_nodes: array<GpuBvhNode>;
@group(0) @binding(2) var<storage, read> triangles: array<GpuTriangle>;
@group(0) @binding(3) var<storage, read> materials: array<GpuMaterial>;
@group(0) @binding(4) var<storage, read> lights: array<GpuPointLight>;
@group(0) @binding(5) var<storage, read_write> accum_buffer: array<vec4<f32>>;
@group(0) @binding(6) var output_tex: texture_storage_2d<rgba8unorm, write>;

fn pcg_hash(state: ptr<function, u32>) -> f32 {
    let old = *state;
    *state = old * 747796405u + 2891336453u;
    let word = ((*state >> ((*state >> 28u) + 4u)) ^ *state) * 277803737u;
    let result = (word >> 22u) ^ word;
    return f32(result) * (1.0 / 4294967296.0);
}

fn rand_unit_sphere(rng: ptr<function, u32>) -> vec3<f32> {
    let z = pcg_hash(rng) * 2.0 - 1.0;
    let a = pcg_hash(rng) * 2.0 * PI;
    let r = sqrt(max(0.0, 1.0 - z * z));
    return vec3<f32>(r * cos(a), r * sin(a), z);
}

fn cosine_hemisphere(normal: vec3<f32>, rng: ptr<function, u32>) -> vec3<f32> {
    let dir = normal + rand_unit_sphere(rng);
    let len_sq = dot(dir, dir);
    if (len_sq < 1.0e-8) {
        return normal;
    }
    return dir * inverseSqrt(len_sq);
}

fn intersect_aabb(
    origin: vec3<f32>,
    inv_dir: vec3<f32>,
    bmin: vec3<f32>,
    bmax: vec3<f32>,
    t_max: f32,
) -> f32 {
    let t0 = (bmin - origin) * inv_dir;
    let t1 = (bmax - origin) * inv_dir;
    let tmin_v = min(t0, t1);
    let tmax_v = max(t0, t1);
    let t_near = max(max(tmin_v.x, tmin_v.y), max(tmin_v.z, RAY_EPS));
    let t_far = min(min(tmax_v.x, tmax_v.y), min(tmax_v.z, t_max));
    if (t_near <= t_far) {
        return t_near;
    }
    return RAY_MAX_T;
}

fn intersect_triangle(
    origin: vec3<f32>,
    dir: vec3<f32>,
    tri: GpuTriangle,
    t_max: f32,
) -> vec3<f32> {
    let v0 = tri.v0_mat.xyz;
    let e1 = tri.v1_pad.xyz - v0;
    let e2 = tri.v2_pad.xyz - v0;
    let pvec = cross(dir, e2);
    let det = dot(e1, pvec);
    if (abs(det) < 1.0e-7) {
        return vec3<f32>(-1.0, 0.0, 0.0);
    }
    let inv_det = 1.0 / det;
    let tvec = origin - v0;
    let u = dot(tvec, pvec) * inv_det;
    if (u < 0.0 || u > 1.0) {
        return vec3<f32>(-1.0, 0.0, 0.0);
    }
    let qvec = cross(tvec, e1);
    let v = dot(dir, qvec) * inv_det;
    if (v < 0.0 || u + v > 1.0) {
        return vec3<f32>(-1.0, 0.0, 0.0);
    }
    let t = dot(e2, qvec) * inv_det;
    if (t > RAY_EPS && t < t_max) {
        return vec3<f32>(t, u, v);
    }
    return vec3<f32>(-1.0, 0.0, 0.0);
}

fn trace_bvh(origin: vec3<f32>, dir: vec3<f32>, t_limit: f32, any_hit: bool) -> RayHit {
    var best = RayHit(false, t_limit, 0u, 0.0, 0.0);
    if (uniforms.counts.x == 0u || uniforms.trace_params.w == 0u) {
        return best;
    }

    let safe_dir = vec3<f32>(
        select(dir.x, select(-1.0e-8, 1.0e-8, dir.x >= 0.0), abs(dir.x) < 1.0e-8),
        select(dir.y, select(-1.0e-8, 1.0e-8, dir.y >= 0.0), abs(dir.y) < 1.0e-8),
        select(dir.z, select(-1.0e-8, 1.0e-8, dir.z >= 0.0), abs(dir.z) < 1.0e-8),
    );
    let inv_dir = vec3<f32>(1.0) / safe_dir;

    var stack: array<u32, 32>;
    var sp: u32 = 0u;
    let root = bvh_nodes[0u];
    if (intersect_aabb(origin, inv_dir, root.min_bounds, root.max_bounds, best.t) >= best.t) {
        return best;
    }
    stack[0u] = 0u;
    sp = 1u;

    while (sp > 0u) {
        sp -= 1u;
        let node_idx = stack[sp];
        let node = bvh_nodes[node_idx];
        if (node.tri_count > 0u) {
            let first = node.left_or_first;
            let count = node.tri_count;
            for (var i: u32 = 0u; i < count; i += 1u) {
                let tri_idx = first + i;
                let res = intersect_triangle(origin, dir, triangles[tri_idx], best.t);
                if (res.x > 0.0) {
                    best.hit = true;
                    best.t = res.x;
                    best.tri_index = tri_idx;
                    best.u = res.y;
                    best.v = res.z;
                    if (any_hit) {
                        return best;
                    }
                }
            }
        } else {
            let left_idx = node.left_or_first;
            let right_idx = left_idx + 1u;
            let left_node = bvh_nodes[left_idx];
            let right_node = bvh_nodes[right_idx];
            let dist_l = intersect_aabb(origin, inv_dir, left_node.min_bounds, left_node.max_bounds, best.t);
            let dist_r = intersect_aabb(origin, inv_dir, right_node.min_bounds, right_node.max_bounds, best.t);
            if (dist_l < best.t && dist_r < best.t) {
                if (dist_l < dist_r) {
                    if (sp + 2u <= 32u) {
                        stack[sp] = right_idx;
                        stack[sp + 1u] = left_idx;
                        sp += 2u;
                    }
                } else {
                    if (sp + 2u <= 32u) {
                        stack[sp] = left_idx;
                        stack[sp + 1u] = right_idx;
                        sp += 2u;
                    }
                }
            } else if (dist_l < best.t) {
                if (sp < 32u) {
                    stack[sp] = left_idx;
                    sp += 1u;
                }
            } else if (dist_r < best.t) {
                if (sp < 32u) {
                    stack[sp] = right_idx;
                    sp += 1u;
                }
            }
        }
    }
    return best;
}

fn eval_sky(dir: vec3<f32>) -> vec3<f32> {
    let t = clamp(0.5 * (dir.y + 1.0), 0.0, 1.0);
    var sky = mix(uniforms.sky_bottom.xyz, uniforms.sky_top.xyz, pow(t, 0.75)) * uniforms.sky_bottom.w;
    let sun_dir = normalize(uniforms.sun_dir_radius.xyz);
    let sun_cos = dot(dir, sun_dir);
    let sun_glow = pow(max(sun_cos, 0.0), 128.0) * uniforms.sun_color_int.xyz * uniforms.sun_color_int.w * 0.35;
    if (sun_cos > 0.9992) {
        sky += uniforms.sun_color_int.xyz * uniforms.sun_color_int.w * 2.5;
    }
    return sky + sun_glow;
}

fn schlick_fresnel(cosine: f32, ref_idx: f32) -> f32 {
    var r0 = (1.0 - ref_idx) / (1.0 + ref_idx);
    r0 = r0 * r0;
    return r0 + (1.0 - r0) * pow(clamp(1.0 - cosine, 0.0, 1.0), 5.0);
}

fn eval_albedo(mat: GpuMaterial, hit_pos: vec3<f32>) -> vec3<f32> {
    if (mat.kind_flags.x == MAT_CHECKERBOARD) {
        let scale = max(mat.extra_color_scale.w, 0.01);
        let cx = i32(floor(hit_pos.x * scale));
        let cy = i32(floor(hit_pos.y * scale + 0.001));
        let cz = i32(floor(hit_pos.z * scale));
        let parity = (cx + cy + cz) & 1;
        if (parity == 0) {
            return mat.albedo_roughness.xyz;
        }
        return mat.extra_color_scale.xyz;
    }
    return mat.albedo_roughness.xyz;
}

fn eval_direct_lighting(
    hit_pos: vec3<f32>,
    normal: vec3<f32>,
    albedo: vec3<f32>,
    flags: u32,
    rng: ptr<function, u32>,
) -> vec3<f32> {
    var direct = vec3<f32>(0.0);
    let shadows_on = (flags & FLAG_SHADOWS) != 0u;
    let shadow_origin = hit_pos + normal * 0.0015;

    // Directional sun light
    if (uniforms.sun_color_int.w > 0.001) {
        let jitter = rand_unit_sphere(rng) * uniforms.sun_dir_radius.w;
        let sun_dir = normalize(uniforms.sun_dir_radius.xyz + jitter);
        let ndotl = max(dot(normal, sun_dir), 0.0);
        if (ndotl > 0.0) {
            var visible = true;
            if (shadows_on) {
                let shadow_hit = trace_bvh(shadow_origin, sun_dir, RAY_MAX_T, true);
                visible = !shadow_hit.hit;
            }
            if (visible) {
                direct += (albedo / PI) * uniforms.sun_color_int.xyz * uniforms.sun_color_int.w * ndotl;
            }
        }
    }

    // Point / area lights
    let light_count = uniforms.counts.z;
    for (var li: u32 = 0u; li < light_count; li += 1u) {
        let light = lights[li];
        let target_pos = light.pos_radius.xyz + rand_unit_sphere(rng) * light.pos_radius.w;
        let to_light = target_pos - hit_pos;
        let dist_sq = max(dot(to_light, to_light), 0.01);
        let dist = sqrt(dist_sq);
        let ldir = to_light / dist;
        let ndotl = max(dot(normal, ldir), 0.0);
        if (ndotl > 0.0) {
            var visible = true;
            if (shadows_on) {
                let shadow_hit = trace_bvh(shadow_origin, ldir, dist - 0.01, true);
                visible = !shadow_hit.hit;
            }
            if (visible) {
                let atten = light.color_intensity.w / (1.0 + 0.35 * dist_sq);
                direct += (albedo / PI) * light.color_intensity.xyz * atten * ndotl;
            }
        }
    }

    return direct;
}

fn tone_map(color: vec3<f32>, exposure: f32, mode: u32) -> vec3<f32> {
    let exposed = max(color * exposure, vec3<f32>(0.0));
    if (mode == 0u) {
        // ACES Filmic
        let a = 2.51;
        let b = 0.03;
        let c = 2.43;
        let d = 0.59;
        let e = 0.14;
        return clamp((exposed * (a * exposed + b)) / (exposed * (c * exposed + d) + e), vec3<f32>(0.0), vec3<f32>(1.0));
    } else if (mode == 1u) {
        // Reinhard
        return exposed / (vec3<f32>(1.0) + exposed);
    }
    return clamp(exposed, vec3<f32>(0.0), vec3<f32>(1.0));
}

fn linear_to_srgb(c: vec3<f32>) -> vec3<f32> {
    let clamped = clamp(c, vec3<f32>(0.0), vec3<f32>(1.0));
    return pow(clamped, vec3<f32>(1.0 / 2.2));
}

fn trace_path(
    primary_origin: vec3<f32>,
    primary_dir: vec3<f32>,
    rng: ptr<function, u32>,
) -> vec3<f32> {
    var origin = primary_origin;
    var dir = primary_dir;
    var throughput = vec3<f32>(1.0);
    var radiance = vec3<f32>(0.0);
    let max_bounces = max(uniforms.trace_params.x, 1u);
    let flags = uniforms.trace_params.y;
    let reflections_on = (flags & FLAG_REFLECTIONS) != 0u;
    let ao_on = (flags & FLAG_AMBIENT_OCCLUSION) != 0u;

    for (var bounce: u32 = 0u; bounce < max_bounces; bounce += 1u) {
        let hit = trace_bvh(origin, dir, RAY_MAX_T, false);
        if (!hit.hit) {
            radiance += throughput * eval_sky(dir);
            break;
        }

        let tri = triangles[hit.tri_index];
        let mat_idx = min(bitcast<u32>(tri.v0_mat.w), max(uniforms.counts.y, 1u) - 1u);
        let mat = materials[mat_idx];
        let hit_pos = origin + dir * hit.t;
        let w = 1.0 - hit.u - hit.v;
        let interp_n = normalize(tri.n0_pad.xyz * w + tri.n1_pad.xyz * hit.u + tri.n2_pad.xyz * hit.v);
        let front_face = dot(dir, interp_n) < 0.0;
        let normal = select(-interp_n, interp_n, front_face);

        let kind = mat.kind_flags.x;
        if (kind == MAT_EMISSIVE) {
            radiance += throughput * mat.emissive_ior.xyz;
            break;
        }

        let albedo = eval_albedo(mat, hit_pos);
        radiance += throughput * mat.emissive_ior.xyz;

        if (kind == MAT_DIFFUSE || kind == MAT_CHECKERBOARD) {
            var direct = eval_direct_lighting(hit_pos, normal, albedo, flags, rng);
            if (ao_on && bounce == 0u) {
                let ao_dir = cosine_hemisphere(normal, rng);
                let ao_hit = trace_bvh(hit_pos + normal * 0.002, ao_dir, 1.25, true);
                let ao_factor = select(1.0, 0.35, ao_hit.hit);
                direct *= ao_factor;
            }
            radiance += throughput * direct;
            if (!reflections_on && bounce == 0u) {
                radiance += throughput * albedo * uniforms.sky_bottom.xyz * uniforms.sky_bottom.w * 0.25;
                break;
            }
            throughput *= albedo;
            origin = hit_pos + normal * 0.0015;
            dir = cosine_hemisphere(normal, rng);
        } else if (kind == MAT_METALLIC) {
            if (!reflections_on) {
                radiance += throughput * eval_direct_lighting(hit_pos, normal, albedo, flags, rng);
                break;
            }
            let reflected = reflect(dir, normal);
            let fuzz = clamp(mat.albedo_roughness.w, 0.0, 1.0);
            let scattered = normalize(reflected + rand_unit_sphere(rng) * (fuzz * fuzz));
            if (dot(scattered, normal) <= 0.0) {
                break;
            }
            throughput *= albedo;
            origin = hit_pos + normal * 0.0015;
            dir = scattered;
        } else if (kind == MAT_DIELECTRIC) {
            let ior = max(mat.emissive_ior.w, 1.01);
            let eta = select(ior, 1.0 / ior, front_face);
            let cos_theta = min(dot(-dir, normal), 1.0);
            let sin_theta = sqrt(max(0.0, 1.0 - cos_theta * cos_theta));
            let cannot_refract = eta * sin_theta > 1.0;
            let refl_prob = schlick_fresnel(cos_theta, eta);
            let fuzz = clamp(mat.albedo_roughness.w, 0.0, 0.4);
            var next_dir: vec3<f32>;
            if (cannot_refract || refl_prob > pcg_hash(rng)) {
                next_dir = normalize(reflect(dir, normal) + rand_unit_sphere(rng) * fuzz);
                origin = hit_pos + normal * 0.0015;
            } else {
                next_dir = normalize(refract(dir, normal, eta) + rand_unit_sphere(rng) * fuzz);
                origin = hit_pos - normal * 0.0015;
            }
            throughput *= albedo;
            dir = next_dir;
        }

        // Russian roulette termination after bounce 4 (preserves full glass refraction paths)
        if (bounce >= 4u) {
            let p = clamp(max(throughput.x, max(throughput.y, throughput.z)), 0.05, 0.95);
            if (pcg_hash(rng) > p) {
                break;
            }
            throughput /= p;
        }
    }

    return radiance;
}

@compute @workgroup_size(8, 8, 1)
fn cs_ray_trace_bvh(@builtin(global_invocation_id) gid: vec3<u32>) {
    let width = uniforms.render_params.x;
    let height = uniforms.render_params.y;
    if (gid.x >= width || gid.y >= height) {
        return;
    }

    let pixel_idx = gid.y * width + gid.x;
    let frame_idx = uniforms.render_params.z;
    let spp = max(uniforms.render_params.w, 1u);
    var rng = pixel_idx * 1973u + frame_idx * 9277u + 26699u;

    let tan_half_fov = uniforms.camera_params.x;
    let aspect = uniforms.camera_params.y;
    let aperture = uniforms.camera_params.z;
    let focus_dist = uniforms.camera_params.w;

    var sample_sum = vec3<f32>(0.0);
    for (var s: u32 = 0u; s < spp; s += 1u) {
        let jx = pcg_hash(&rng);
        let jy = pcg_hash(&rng);
        let u = ((f32(gid.x) + jx) / f32(width)) * 2.0 - 1.0;
        let v = 1.0 - ((f32(gid.y) + jy) / f32(height)) * 2.0;

        let pinhole_dir = normalize(
            uniforms.camera_forward.xyz
            + uniforms.camera_right.xyz * (u * aspect * tan_half_fov)
            + uniforms.camera_up.xyz * (v * tan_half_fov)
        );

        var ray_origin = uniforms.camera_origin.xyz;
        var ray_dir = pinhole_dir;
        if (aperture > 0.0001) {
            let disk = rand_unit_sphere(&rng).xy * (aperture * 0.5);
            let offset = uniforms.camera_right.xyz * disk.x + uniforms.camera_up.xyz * disk.y;
            let focus_point = ray_origin + pinhole_dir * focus_dist;
            ray_origin += offset;
            ray_dir = normalize(focus_point - ray_origin);
        }

        sample_sum += trace_path(ray_origin, ray_dir, &rng);
    }

    let frame_color = sample_sum / f32(spp);
    let accumulate = (uniforms.trace_params.y & FLAG_ACCUMULATE) != 0u;
    var resolved: vec3<f32>;
    if (accumulate && frame_idx > 0u) {
        let prev = accum_buffer[pixel_idx];
        let total = prev.xyz + frame_color;
        let count = prev.w + 1.0;
        accum_buffer[pixel_idx] = vec4<f32>(total, count);
        resolved = total / count;
    } else {
        accum_buffer[pixel_idx] = vec4<f32>(frame_color, 1.0);
        resolved = frame_color;
    }

    let mapped = tone_map(resolved, uniforms.sky_top.w, uniforms.trace_params.z);
    let srgb = linear_to_srgb(mapped);
    textureStore(output_tex, vec2<i32>(gid.xy), vec4<f32>(srgb, 1.0));
}
