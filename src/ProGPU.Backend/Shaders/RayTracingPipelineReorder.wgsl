// Algorithm: Hardware ray tracing pipeline with Shader Execution Reordering (wgpu 31 `wgpu_ray_tracing_invocation_reorder` / `VK_EXT_ray_tracing_invocation_reorder`), using `hit_object`, `hitObjectTraceRay`, `reorderThread`, and `hitObjectExecuteShader` to sort divergent bounce rays for improved GPU warp coherence.
// Time complexity: O(W * H * S * B * log(T)) hardware-dispatched SBT traversal with SER coherence sorting.
// Space complexity: O(W * H + T_unique) plus compacted hardware BLAS/TLAS and SBT memory.

enable wgpu_ray_tracing_pipeline;
enable wgpu_ray_tracing_invocation_reorder;
enable primitive_index;

struct RayTracingUniforms {
    camera_origin: vec4<f32>,
    camera_forward: vec4<f32>,
    camera_right: vec4<f32>,
    camera_up: vec4<f32>,
    camera_params: vec4<f32>,
    render_params: vec4<u32>,
    trace_params: vec4<u32>,
    counts: vec4<u32>,
    sky_top: vec4<f32>,
    sky_bottom: vec4<f32>,
    sun_dir_radius: vec4<f32>,
    sun_color_int: vec4<f32>,
};

struct GpuTriangle {
    v0_mat: vec4<f32>,
    v1_pad: vec4<f32>,
    v2_pad: vec4<f32>,
    n0_pad: vec4<f32>,
    n1_pad: vec4<f32>,
    n2_pad: vec4<f32>,
};

struct GpuMaterial {
    albedo_roughness: vec4<f32>,
    emissive_ior: vec4<f32>,
    extra_color_scale: vec4<f32>,
    kind_flags: vec4<u32>,
};

struct GpuPointLight {
    pos_radius: vec4<f32>,
    color_intensity: vec4<f32>,
};

struct GpuInstanceMeta {
    mesh_tri_offset: u32,
    material_index: u32,
    flags: u32,
    pad: u32,
};

struct RayPayload {
    hit_t: f32,
    world_nx: f32,
    world_ny: f32,
    world_nz: f32,
    mat_index: u32,
    hit_flag: u32,
    pad0: u32,
    pad1: u32,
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
const RAY_EPS: f32 = 0.001;
const RAY_MAX_T: f32 = 10000.0;
const RAY_FLAG_OPAQUE: u32 = 1u;
const RAY_FLAG_TERMINATE_ON_FIRST: u32 = 4u;

@group(0) @binding(0) var<uniform> uniforms: RayTracingUniforms;
@group(0) @binding(1) var acc_struct: acceleration_structure;
@group(0) @binding(2) var<storage, read> triangles: array<GpuTriangle>;
@group(0) @binding(3) var<storage, read> materials: array<GpuMaterial>;
@group(0) @binding(4) var<storage, read> lights: array<GpuPointLight>;
@group(0) @binding(5) var<storage, read_write> accum_buffer: array<vec4<f32>>;
@group(0) @binding(6) var output_tex: texture_storage_2d<rgba8unorm, write>;
@group(0) @binding(7) var<storage, read> instances: array<GpuInstanceMeta>;

var<ray_payload> outgoing_payload: RayPayload;
var<incoming_ray_payload> incoming_payload: RayPayload;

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

fn trace_pipeline_shadow(origin: vec3<f32>, dir: vec3<f32>, t_max: f32) -> bool {
    var ho: hit_object;
    outgoing_payload = RayPayload(t_max, 0.0, 1.0, 0.0, 0u, 0u, 0u, 0u);
    hitObjectTraceRay(
        &ho,
        acc_struct,
        RayDesc(RAY_FLAG_TERMINATE_ON_FIRST | RAY_FLAG_OPAQUE, 0xFFu, RAY_EPS, t_max, origin, dir),
        &outgoing_payload,
    );
    return hitObjectIsHit(&ho);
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
    let shadow_origin = hit_pos + normal * 0.002;

    if (uniforms.sun_color_int.w > 0.001) {
        let jitter = rand_unit_sphere(rng) * uniforms.sun_dir_radius.w;
        let sun_dir = normalize(uniforms.sun_dir_radius.xyz + jitter);
        let ndotl = max(dot(normal, sun_dir), 0.0);
        if (ndotl > 0.0) {
            let occluded = shadows_on && trace_pipeline_shadow(shadow_origin, sun_dir, RAY_MAX_T);
            if (!occluded) {
                direct += (albedo / PI) * uniforms.sun_color_int.xyz * uniforms.sun_color_int.w * ndotl;
            }
        }
    }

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
            let occluded = shadows_on && trace_pipeline_shadow(shadow_origin, ldir, max(dist - 0.01, RAY_EPS));
            if (!occluded) {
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
        let a = 2.51;
        let b = 0.03;
        let c = 2.43;
        let d = 0.59;
        let e = 0.14;
        return clamp((exposed * (a * exposed + b)) / (exposed * (c * exposed + d) + e), vec3<f32>(0.0), vec3<f32>(1.0));
    } else if (mode == 1u) {
        return exposed / (vec3<f32>(1.0) + exposed);
    }
    return clamp(exposed, vec3<f32>(0.0), vec3<f32>(1.0));
}

fn linear_to_srgb(c: vec3<f32>) -> vec3<f32> {
    return pow(clamp(c, vec3<f32>(0.0), vec3<f32>(1.0)), vec3<f32>(1.0 / 2.2));
}

@ray_generation
fn ray_gen(
    @builtin(ray_invocation_id) launch_id: vec3<u32>,
    @builtin(num_ray_invocations) launch_size: vec3<u32>,
) {
    let width = uniforms.render_params.x;
    let height = uniforms.render_params.y;
    if (launch_id.x >= width || launch_id.y >= height || launch_size.x == 0u) {
        return;
    }

    let pixel_idx = launch_id.y * width + launch_id.x;
    let frame_idx = uniforms.render_params.z;
    let spp = max(uniforms.render_params.w, 1u);
    let max_bounces = max(uniforms.trace_params.x, 1u);
    let flags = uniforms.trace_params.y;
    let reflections_on = (flags & FLAG_REFLECTIONS) != 0u;
    let ao_on = (flags & FLAG_AMBIENT_OCCLUSION) != 0u;
    let max_mat = max(arrayLength(&materials), 1u) - 1u;

    var rng = pixel_idx * 1973u + frame_idx * 9277u + 26699u;
    let tan_half_fov = uniforms.camera_params.x;
    let aspect = uniforms.camera_params.y;
    let aperture = uniforms.camera_params.z;
    let focus_dist = uniforms.camera_params.w;

    var sample_sum = vec3<f32>(0.0);
    for (var s: u32 = 0u; s < spp; s += 1u) {
        let jx = pcg_hash(&rng);
        let jy = pcg_hash(&rng);
        let u = ((f32(launch_id.x) + jx) / f32(width)) * 2.0 - 1.0;
        let v = 1.0 - ((f32(launch_id.y) + jy) / f32(height)) * 2.0;

        let pinhole_dir = normalize(
            uniforms.camera_forward.xyz
            + uniforms.camera_right.xyz * (u * aspect * tan_half_fov)
            + uniforms.camera_up.xyz * (v * tan_half_fov)
        );

        var origin = uniforms.camera_origin.xyz;
        var dir = pinhole_dir;
        if (aperture > 0.0001) {
            let disk = rand_unit_sphere(&rng).xy * (aperture * 0.5);
            let offset = uniforms.camera_right.xyz * disk.x + uniforms.camera_up.xyz * disk.y;
            let focus_point = origin + pinhole_dir * focus_dist;
            origin += offset;
            dir = normalize(focus_point - origin);
        }

        var throughput = vec3<f32>(1.0);
        var radiance = vec3<f32>(0.0);

        for (var bounce: u32 = 0u; bounce < max_bounces; bounce += 1u) {
            var ho: hit_object;
            outgoing_payload = RayPayload(RAY_MAX_T, 0.0, 1.0, 0.0, 0u, 0u, 0u, 0u);
            hitObjectTraceRay(
                &ho,
                acc_struct,
                RayDesc(0u, 0xFFu, RAY_EPS, RAY_MAX_T, origin, dir),
                &outgoing_payload,
            );
            // Hardware Shader Execution Reordering (SER): sort divergent threads by hit coherence
            // before invoking `@closest_hit` / `@miss`.
            reorderThread(&ho);
            hitObjectExecuteShader(&ho, &outgoing_payload);

            if (outgoing_payload.hit_flag == 0u) {
                radiance += throughput * eval_sky(dir);
                break;
            }

            let mat_idx = min(outgoing_payload.mat_index, max_mat);
            let mat = materials[mat_idx];
            let hit_pos = origin + dir * outgoing_payload.hit_t;
            let interp_n = vec3<f32>(
                outgoing_payload.world_nx,
                outgoing_payload.world_ny,
                outgoing_payload.world_nz,
            );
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
                var direct = eval_direct_lighting(hit_pos, normal, albedo, flags, &rng);
                if (ao_on && bounce == 0u) {
                    let ao_dir = cosine_hemisphere(normal, &rng);
                    let ao_factor = select(1.0, 0.35, trace_pipeline_shadow(hit_pos + normal * 0.002, ao_dir, 1.25));
                    direct *= ao_factor;
                }
                radiance += throughput * direct;
                if (!reflections_on && bounce == 0u) {
                    radiance += throughput * albedo * uniforms.sky_bottom.xyz * uniforms.sky_bottom.w * 0.25;
                    break;
                }
                throughput *= albedo;
                origin = hit_pos + normal * 0.002;
                dir = cosine_hemisphere(normal, &rng);
            } else if (kind == MAT_METALLIC) {
                if (!reflections_on) {
                    radiance += throughput * eval_direct_lighting(hit_pos, normal, albedo, flags, &rng);
                    break;
                }
                let reflected = reflect(dir, normal);
                let fuzz = clamp(mat.albedo_roughness.w, 0.0, 1.0);
                let scattered = normalize(reflected + rand_unit_sphere(&rng) * (fuzz * fuzz));
                if (dot(scattered, normal) <= 0.0) {
                    break;
                }
                throughput *= albedo;
                origin = hit_pos + normal * 0.002;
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
                if (cannot_refract || refl_prob > pcg_hash(&rng)) {
                    next_dir = normalize(reflect(dir, normal) + rand_unit_sphere(&rng) * fuzz);
                    origin = hit_pos + normal * 0.002;
                } else {
                    next_dir = normalize(refract(dir, normal, eta) + rand_unit_sphere(&rng) * fuzz);
                    origin = hit_pos - normal * 0.002;
                }
                throughput *= albedo;
                dir = next_dir;
            }

            if (bounce >= 4u) {
                let p = clamp(max(throughput.x, max(throughput.y, throughput.z)), 0.05, 0.95);
                if (pcg_hash(&rng) > p) {
                    break;
                }
                throughput /= p;
            }
        }
        sample_sum += radiance;
    }

    let frame_color = sample_sum / f32(spp);
    let accumulate = (flags & FLAG_ACCUMULATE) != 0u;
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
    textureStore(output_tex, vec2<i32>(launch_id.xy), vec4<f32>(srgb, 1.0));
}

@closest_hit
@incoming_payload(incoming_payload)
fn closest_hit(
    @builtin(instance_index) inst_idx: u32,
    @builtin(primitive_index) prim_idx: u32,
    @builtin(hit_barycentrics) bary: vec2<f32>,
    @builtin(ray_t_current_max) hit_t: f32,
    @builtin(world_to_object) w2o: mat4x3<f32>,
) {
    let max_inst = max(arrayLength(&instances), 1u) - 1u;
    let max_tri = max(arrayLength(&triangles), 1u) - 1u;
    let inst = instances[min(inst_idx, max_inst)];
    let tri = triangles[min(inst.mesh_tri_offset + prim_idx, max_tri)];
    let bw = 1.0 - bary.x - bary.y;
    let local_n = normalize(tri.n0_pad.xyz * bw + tri.n1_pad.xyz * bary.x + tri.n2_pad.xyz * bary.y);
    let wn_raw = vec3<f32>(
        dot(w2o[0], local_n),
        dot(w2o[1], local_n),
        dot(w2o[2], local_n),
    );
    let len_sq = dot(wn_raw, wn_raw);
    let wn = select(vec3<f32>(0.0, 1.0, 0.0), wn_raw * inverseSqrt(len_sq), len_sq > 1.0e-10);
    incoming_payload.hit_t = hit_t;
    incoming_payload.world_nx = wn.x;
    incoming_payload.world_ny = wn.y;
    incoming_payload.world_nz = wn.z;
    incoming_payload.mat_index = inst.material_index;
    incoming_payload.hit_flag = 1u;
}

@miss
@incoming_payload(incoming_payload)
fn miss() {
    incoming_payload.hit_flag = 0u;
}
