shader_type canvas_item;
render_mode blend_mix;

uniform float alpha = 1.0;
uniform float alpha_multiplier = 1.0;
uniform vec4 main_color : source_color;
uniform float inner_radius = 0.0;
uniform float outer_radius = 1.0;
uniform vec2 smoothstep_factors = vec2(0.0, 1.0);
uniform sampler2D noise : repeat_enable;
uniform vec2 noise_tiling = vec2(1.0);
uniform vec2 noise_panning = vec2(0.0);
uniform vec2 noise_initial_offset = vec2(0.0);
uniform float noise_additional_offset;

varying vec3 ramp;
varying vec2 grain_uv;

void vertex() {
    // Fit the vignette in squared distance. Only the four corners need to
    // evaluate the curve coefficients, animated tint and texture drift.
    float inner = outer_radius * inner_radius;
    float span = max(outer_radius * outer_radius - inner * inner, 0.0001);
    float low = clamp(smoothstep_factors.x, 0.0, 1.0);
    float width = max(min(smoothstep_factors.y, 1.0 - low), 0.0001);
    float slope = alpha / span;
    ramp = vec3(slope, 0.25, -inner * inner * slope - low) / width;
    grain_uv = UV * noise_tiling + fract(TIME * noise_panning) + noise_initial_offset;
    grain_uv.x += noise_additional_offset;
    UV = 2.0 * UV - 1.0;
    COLOR *= vec4(main_color.rgb, clamp(alpha_multiplier, 0.0, 1.0));
}

void fragment() {
    float radius_sq = dot(UV, UV);
    vec2 drift = grain_uv + vec2(0.5 * noise_tiling.x * radius_sq, 0.0);
    float grain = texture(noise, drift).r;
    float edge = dot(ramp, vec3(radius_sq, grain, 1.0));
    COLOR.a *= smoothstep(0.0, 1.0, edge);
}
