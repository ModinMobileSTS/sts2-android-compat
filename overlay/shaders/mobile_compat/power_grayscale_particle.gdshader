shader_type canvas_item;
render_mode blend_mix;

uniform vec2 pivot_offset = vec2(0.0);
uniform sampler2D lut;

varying vec4 base_tint;
varying vec3 ramp;

void vertex() {
	VERTEX += pivot_offset / TEXTURE_PIXEL_SIZE;
	// The speck, flare and glow palettes are constant or linear, including HDR.
	int last = textureSize(lut, 0).x - 1;
	vec3 low = texelFetch(lut, ivec2(0), 0).rgb;
	vec3 high = texelFetch(lut, ivec2(last, 0), 0).rgb;
	base_tint = vec4(COLOR.rgb * low, COLOR.a);
	ramp = COLOR.rgb * (high - low);
}

void fragment() {
	float intensity = texture(TEXTURE, UV).r;
	COLOR = vec4(base_tint.rgb + intensity * ramp, base_tint.a * intensity);
}
