shader_type canvas_item;
render_mode blend_mix;

instance uniform vec2 noise_initial_offset;
instance uniform float use_r_as_alpha : hint_range(0.0, 1.0, 1.0);
uniform vec2 pivot_offset = vec2(0.0);
uniform sampler2D lut;
uniform sampler2D noise : repeat_enable;
uniform vec4 noise_st;
uniform vec2 scale_multiplier_range;
uniform vec2 scale_strength = vec2(1.0);

varying vec4 tint;
varying vec3 low_color;
varying vec3 mid_color;
varying vec3 high_color;

void vertex() {
    vec2 scroll = noise_initial_offset + noise_st.zw * TIME;
    float pulse = textureLod(noise, UV * noise_st.xy + scroll, 0.0).r;
    float size = mix(scale_multiplier_range.x, scale_multiplier_range.y, pulse);
    VERTEX *= vec2(1.0) + scale_strength * (size - 1.0);
    VERTEX += pivot_offset * size / TEXTURE_PIXEL_SIZE;
    tint = COLOR;
    // Constant for the glow, with a short bright knee on the Void spikes.
    low_color = textureLod(lut, vec2(0.15, 0.5), 0.0).rgb;
    mid_color = textureLod(lut, vec2(0.51, 0.5), 0.0).rgb;
    high_color = textureLod(lut, vec2(0.998, 0.5), 0.0).rgb;
}

void fragment() {
    vec4 shape = texture(TEXTURE, UV);
    float knee = clamp((shape.r - 0.44) * 14.0, 0.0, 1.0);
    vec3 light = mix(low_color, mid_color, knee);
    light += (high_color - mid_color) * max(0.0, 2.04 * shape.r - 1.04);
    COLOR = tint * vec4(light, mix(shape.a, shape.r, use_r_as_alpha));
}
