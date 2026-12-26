shader_type canvas_item;
render_mode blend_mix;

uniform vec2 pivot_offset = vec2(0.0);
uniform vec4 main_st_a;
uniform vec4 main_st_b;
uniform vec2 main_st_a_initial_offset;
uniform vec2 main_st_b_initial_offset;
uniform vec2 erosion;
uniform float rotation_normalized = 0.0;
uniform sampler2D lut;
uniform sampler2D mask;

varying vec4 tint;
varying vec4 phase;

void vertex() {
    VERTEX += pivot_offset / TEXTURE_PIXEL_SIZE;
    tint = COLOR;
    vec2 spin = vec2(0.0, 0.25 - 0.5 * rotation_normalized);
    phase.xy = fract(main_st_a_initial_offset + spin * main_st_a.xy + TIME * main_st_a.zw);
    phase.zw = fract(main_st_b_initial_offset + spin * main_st_b.xy + TIME * main_st_b.zw);
}

void fragment() {
    // Diamond angle follows the four quadrants without atan or a rotation matrix.
    vec2 p = UV * 2.0 - 1.0;
    float w = p.x / max(0.0001, abs(p.x) + abs(p.y));
    float turn = (1.0 - w) * (p.y < 0.0 ? -0.25 : 0.25);
    vec2 ring = vec2(length(p), turn);
    float broad = texture(TEXTURE, ring * main_st_a.xy + phase.xy).r;
    float fine = texture(TEXTURE, ring * main_st_b.xy + phase.zw).r;
    float rim = clamp(1.58 * ring.x - 0.19, 0.0, 1.0);
    float energy = (mix(broad, fine, 0.5) + rim) * texture(mask, UV).r;
    float level = smoothstep(erosion.x, erosion.x + erosion.y, energy);
    COLOR = vec4(texture(lut, vec2(level, 0.5)).rgb, level) * tint;
}
