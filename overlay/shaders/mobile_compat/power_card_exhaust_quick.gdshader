shader_type canvas_item;
render_mode blend_mix;

uniform vec2 pivot_offset = vec2(0.0);
uniform float frame_count = 4.0;
uniform vec2 flipbook_size = vec2(2.0);
uniform sampler2D erosion_curve : hint_default_black;
uniform float erosion_offset = 0.1;
uniform float bright_offset : hint_range(0.0, 1.0, 0.05);
uniform sampler2D bright_lut : repeat_disable;
instance uniform float hue_shift;

varying vec4 tint;
varying vec3 hue;
varying float threshold;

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
	VERTEX += pivot_offset / TEXTURE_PIXEL_SIZE;
	float cell = floor(INSTANCE_CUSTOM.z * frame_count * 0.99);
	vec2 index = vec2(cell, floor(cell / flipbook_size.x));
	UV = (UV + mod(index, flipbook_size)) / flipbook_size;
	float age = INSTANCE_CUSTOM.y / INSTANCE_CUSTOM.w;
	threshold = textureLod(erosion_curve, vec2(age), 0.0).r;
	hue = hue_row(hue_shift);
	tint = COLOR;
}

void fragment() {
	vec2 flake = texture(TEXTURE, UV).ra;
	float grain = flake.x - threshold;
	float heat = smoothstep(0.0, bright_offset, grain);
	vec3 ink = texture(bright_lut, vec2(heat)).rgb;
	float opacity = flake.y * smoothstep(0.0, erosion_offset, grain);
	COLOR = tint * vec4(rotate_rgb(ink, hue), opacity);
}
