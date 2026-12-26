shader_type canvas_item;
render_mode unshaded, blend_premul_alpha;

uniform float s : hint_range(0.0, 5.0) = 1.0;
uniform float v = 1.0;
uniform vec4 gradient_color : source_color;

varying vec4 veil;
varying vec3 glow;

void vertex() {
    // Fade toward a neutral midtone instead of reading the scene for its luma.
    float fade = COLOR.a;
    float value = mix(1.0, clamp(v, 0.0, 1.0), fade);
    float neutral = value * fade * clamp(1.0 - s, 0.0, 1.0);
    veil = vec4(vec3(0.36 * neutral), 1.0 - value + neutral);
    glow = gradient_color.rgb * fade * (0.58 + 0.12 * sin(12.0 * TIME));
}

void fragment() {
    float height2 = SCREEN_UV.y * SCREEN_UV.y;
    COLOR = vec4(veil.rgb + glow * (height2 * height2 * height2), veil.a);
}
