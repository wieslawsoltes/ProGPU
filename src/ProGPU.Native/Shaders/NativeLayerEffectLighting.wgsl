// Algorithm: Split fullscreen layer-effect multi-light diffuse/specular height-map lighting fragment shader.
// Time complexity: O(L) per fragment for up to 8 active point/spot/distant lights.
// Space complexity: O(1) per invocation.
const LIGHTS_START: u32 = 6u;
const LIGHT_VECTORS: u32 = 10u;

fn light_field(light: u32, field: u32) -> vec4<f32> {
    return block[LIGHTS_START + light * LIGHT_VECTORS + field];
}

fn falloff(light: u32, distance: f32) -> f32 {
    let limit = light_field(light, 6u);
    if (limit.y > 0.5 && distance > limit.x) {
        return 0.0;
    }
    let terms = light_field(light, 5u);
    let d = max(max(distance, terms.w), 0.0);
    let divisor = terms.x + terms.y * d + terms.z * d * d;
    return select(1.0, 1.0 / divisor, divisor > 0.0);
}

fn cone_factor(light: u32, point: vec2<f32>) -> f32 {
    let origin = light_field(light, 3u).xyz;
    let aim = light_field(light, 4u).xyz;
    let to_point = vec3<f32>(point - origin.xy, -origin.z);
    let lengths = length(to_point) * length(aim);
    if (lengths <= 0.0) {
        return 0.0;
    }
    let cosine = dot(to_point, aim) / lengths;
    let kind = light_field(light, 0u);
    if (cosine >= kind.y) {
        return 1.0;
    }
    if (cosine <= kind.z || kind.y <= kind.z) {
        return 0.0;
    }
    let t = clamp((cosine - kind.z) / (kind.y - kind.z), 0.0, 1.0);
    return t * t * (3.0 - 2.0 * t);
}

fn highlight(to_light: vec3<f32>, shine: f32) -> f32 {
    let distance = length(to_light);
    if (distance <= 0.0 || to_light.z <= 0.0) {
        return 0.0;
    }
    let half_vector = to_light / distance + vec3<f32>(0.0, 0.0, 1.0);
    let half_length = length(half_vector);
    if (half_length <= 0.0) {
        return 0.0;
    }
    return pow(max(half_vector.z / half_length, 0.0), max(shine, 1.0));
}

fn reflected_light(light: u32, drawing: vec2<f32>) -> vec3<f32> {
    let row = vec3<f32>(drawing, 1.0);
    let w = dot(light_field(light, 9u).xyz, row);
    if (abs(w) < 1.0e-12) {
        return vec3<f32>(0.0);
    }
    let point = vec2<f32>(dot(light_field(light, 7u).xyz, row), dot(light_field(light, 8u).xyz, row)) / w;
    let origin = light_field(light, 3u).xyz;
    let to_light = vec3<f32>(origin.xy - point, origin.z);
    let distance = length(to_light);
    var color = light_field(light, 1u).rgb;
    var strength = 1.0;
    if (light_field(light, 0u).x > 1.5) {
        strength = cone_factor(light, point);
        if (strength <= 0.0) {
            return vec3<f32>(0.0);
        }
        color = mix(light_field(light, 2u).rgb, color, strength);
    }
    let reach = strength * falloff(light, distance);
    var incidence = 0.0;
    if (distance > 0.0 && origin.z > 0.0) {
        incidence = origin.z / distance;
    }
    let surface = block[2];
    let diffuse = color * reach * incidence * surface.y;
    if (surface.z == 0.0) {
        return diffuse;
    }
    return diffuse + color * reach * highlight(to_light, surface.w) * surface.z;
}

fn light_at(position: vec2<f32>) -> vec3<f32> {
    let drawing = through_rows(block[3], block[4], position + block[5].xy);
    var light = block[1].rgb;
    let count = min(u32(clamp(block[0].w, 0.0, 8.0)), 8u);
    for (var index = 0u; index < count; index++) {
        light += reflected_light(index, drawing);
    }
    return light;
}

@fragment
fn fs_lighting(@builtin(position) position: vec4<f32>) -> @location(0) vec4<f32> {
    let pixel = pixel_of(position);
    if (!in_area(pixel)) {
        return vec4<f32>(0.0);
    }
    let light = light_at(position.xy);
    if (block[0].z < 0.5) {
        return vec4<f32>(clamp(light, vec3<f32>(0.0), vec3<f32>(1.0)), 1.0);
    }
    let content = textureLoad(firstInput, pixel, 0);
    let factors = clamp(light, vec3<f32>(0.0), vec3<f32>(block[1].w));
    return vec4<f32>(min(content.rgb * factors, vec3<f32>(content.a)), content.a);
}
