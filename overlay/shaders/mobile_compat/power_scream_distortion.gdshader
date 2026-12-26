shader_type canvas_item;
render_mode blend_add, unshaded;

uniform float distortion_base_intensity = 0.05;
uniform vec2 tiling = vec2(1.0);
uniform vec2 offset_speed;
varying vec2 phase;
varying float pulse;

void vertex() {
    phase = fract(TIME * offset_speed);
    pulse = min(0.22, abs(distortion_base_intensity) * 4.0) * COLOR.a;
}

void fragment() {
    vec2 p = UV * 2.0 - 1.0;
    float radius = dot(p, p);
    float wave = texture(TEXTURE, vec2(radius, UV.y) * tiling + phase).r;
    float edge = clamp(4.0 * radius * (1.0 - radius), 0.0, 1.0);
    COLOR = vec4(0.81, 0.91, 1.0, wave * edge * pulse);
}
