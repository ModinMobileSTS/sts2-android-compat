shader_type canvas_item;
render_mode blend_mix;

uniform vec2 pixel_offset;
uniform sampler2D noise_texture : source_color, repeat_enable;
uniform sampler2D ramp_texture : source_color, repeat_enable;

varying vec2 fire_uv;
varying vec3 fire_tint;

void vertex() {
	// All highlights follow the same two-second scale and brightness curves.
	vec2 phase = vec2(fract(0.5 * TIME), 0.5);
	vec2 zoom = textureLod(noise_texture, phase, 0.0).rg;
	fire_tint = COLOR.rgb * textureLod(ramp_texture, phase, 0.0).rgb;
	vec2 size = vec2(length(MODEL_MATRIX[0].xy), length(MODEL_MATRIX[1].xy));
	vec2 center = vec2(0.5) - pixel_offset * TEXTURE_PIXEL_SIZE / size;
	fire_uv = center + (UV - vec2(0.5)) / zoom;
}

void fragment() {
	// COLOR already contains the original silhouette and sprite opacity.
	float coverage = COLOR.a;
	if (coverage > 0.0) {
		vec4 flame = textureLod(TEXTURE, fire_uv, 0.0);
		COLOR = vec4(flame.rgb * fire_tint, flame.a * coverage);
	}
}
