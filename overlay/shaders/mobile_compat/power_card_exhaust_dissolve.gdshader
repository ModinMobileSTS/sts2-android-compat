shader_type canvas_item;
render_mode blend_mix;

uniform sampler2D erosion_texture : repeat_enable;
instance uniform float erosion_texture_x_offset : hint_range(0.0, 1.0, 0.01);
instance uniform float erosion_base : hint_range(-0.2, 1.0, 0.001);
// Serialized on this material, but the dissolve has a hard alpha cut.
uniform float erosion_offset : hint_range(0.0, 1.0, 0.05);
uniform float bright_offset : hint_range(0.0, 1.0, 0.05);
uniform sampler2D bright_lut : repeat_disable;
instance uniform float hue_shift;

varying vec3 dark;
varying vec3 middle;
varying vec3 hot;

// RGB hue rotation is circulant: a single row describes all three channels.
vec3 hue_row(float turns) {
	float angle = TAU * turns;
	float c = cos(angle);
	float s = sin(angle) * 0.57735027;
	return vec3(c, -s, s) + (1.0 - c) / 3.0;
}

vec3 rotate_rgb(vec3 rgb, vec3 row) {
	return vec3(dot(rgb, row), dot(rgb, row.zxy), dot(rgb, row.yzx));
}

void vertex() {
	// Pre-tint the burn ramp at three points. The card's own colors are
	// never hue shifted; only the advancing edge uses this palette.
	vec3 row = hue_row(hue_shift);
	dark = COLOR.rgb * rotate_rgb(textureLod(bright_lut, vec2(0.0), 0.0).rgb, row);
	middle = COLOR.rgb * rotate_rgb(textureLod(bright_lut, vec2(0.5), 0.0).rgb, row);
	hot = COLOR.rgb * rotate_rgb(textureLod(bright_lut, vec2(1.0), 0.0).rgb, row);
}

void fragment() {
	float distance_left = texture(erosion_texture, UV + vec2(erosion_texture_x_offset, 0.0)).r - erosion_base;
	float clear = smoothstep(0.0, bright_offset, distance_left);
	float ramp = 2.0 * clear - 1.0;
	vec3 fire = middle + max(-ramp, 0.0) * (dark - middle) + max(ramp, 0.0) * (hot - middle);
	COLOR.rgb = mix(fire, COLOR.rgb, clear);
	COLOR.a *= step(0.0, distance_left);
}
