shader_type canvas_item;
render_mode blend_mix;

uniform vec2 pivot_offset = vec2(0.0);
uniform vec4 main_st_a;
uniform vec4 main_st_b;
uniform vec2 main_st_a_initial_offset;
uniform vec2 main_st_b_initial_offset;
uniform vec2 erosion;
uniform float mask_divisor = 0.5;
uniform sampler2D lut;

varying vec4 layers;
varying vec4 tint;

void vertex() {
    VERTEX += pivot_offset / TEXTURE_PIXEL_SIZE;
    tint = COLOR;
    tint.a *= (1.0 - UV.x) / mask_divisor;
    layers.xy = UV * main_st_a.xy + fract(TIME * main_st_a.zw + main_st_a_initial_offset);
    layers.zw = UV * main_st_b.xy + fract(TIME * main_st_b.zw + main_st_b_initial_offset);
}

void fragment() {
    // Shape the two moving scales with a warm root and a rounded plume.
    float root = max(0.0, UV.x * 2.2 - 1.2);
    float plume = max(0.0, 1.0 - length(UV - vec2(0.7, 0.5)) * 1.67);
    float grain = mix(texture(TEXTURE, layers.xy).r, texture(TEXTURE, layers.zw).r, 0.45);
    float heat = smoothstep(erosion.x, erosion.x + erosion.y, plume * (grain + root));
    COLOR = tint * vec4(texture(lut, vec2(heat, 0.5)).rgb, heat);
}
