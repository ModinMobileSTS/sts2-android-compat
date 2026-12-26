shader_type canvas_item;
render_mode blend_add, unshaded;

uniform vec2 blur_center = vec2(0.45, 0.55);
uniform float blur_power = 0.005;
uniform int sampling_count = 12;
varying float strength;

void vertex() {
    strength = 0.085 * clamp(blur_power * float(sampling_count) * 16.0, 0.0, 1.0);
}

void fragment() {
    // Fade short peripheral rays instead of resampling the entire scene.
    vec2 p = SCREEN_UV - blur_center;
    float radius = dot(p, p);
    vec2 rays = abs(p) * inversesqrt(max(radius, 0.001));
    float band = abs(fract(dot(rays, vec2(39.0, 29.0))) - 0.5);
    COLOR = vec4(0.92, 0.93, 1.0, strength * smoothstep(0.06, 0.34, radius) * (0.4 + band));
}
