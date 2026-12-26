shader_type canvas_item;
render_mode blend_mix;

uniform vec2 pivot_offset = vec2(0.0);
uniform vec2 scale_center = vec2(0.5);
uniform float scale_factor = 1.1;
uniform vec2 scale_alpha_smoothstep = vec2(0.0, 1.0);

varying vec2 echo_uv;
varying vec4 tint;

void vertex() {
    VERTEX += pivot_offset / TEXTURE_PIXEL_SIZE;
    echo_uv = mix(scale_center, UV, 1.0 / scale_factor);
    tint = COLOR;
}

void fragment() {
    // Fade the outer arc with squared distance rather than a third texture.
    float arc = 1.0 - smoothstep(0.21, 0.74, dot(UV, UV));
    float rim = texture(TEXTURE, echo_uv).a - texture(TEXTURE, UV).a;
    COLOR = tint;
    COLOR.a *= arc * smoothstep(scale_alpha_smoothstep.x, scale_alpha_smoothstep.y, rim);
}
