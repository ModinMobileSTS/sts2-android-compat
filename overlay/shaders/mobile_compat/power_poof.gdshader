shader_type canvas_item;
render_mode blend_mix;

uniform sampler2D lut : repeat_disable;
uniform vec2 pivot_offset = vec2(0.0);
uniform vec2 distortion_panning_speed;
uniform float distortion_strength;
uniform sampler2D erosion_curve;
uniform float erosion_offset = 0.25;

varying vec4 tint;
varying vec2 distortion_uv;
varying vec2 erosion;

void vertex() {
	tint = COLOR;
	VERTEX += pivot_offset / TEXTURE_PIXEL_SIZE;
	// Wrap just the translation so the repeat seam never crosses the quad's UVs.
	distortion_uv = UV + fract(TIME * distortion_panning_speed);
	vec2 age = vec2(INSTANCE_CUSTOM.y / INSTANCE_CUSTOM.w);
	erosion = vec2(textureLod(erosion_curve, age, 0.0).r, 1.0 / erosion_offset);
}

void fragment() {
	float drift = texture(TEXTURE, distortion_uv).b * distortion_strength;
	float density = texture(TEXTURE, UV + vec2(drift)).r;
	float opacity = tint.a * smoothstep(0.0, 1.0, (density - erosion.x) * erosion.y);
	vec3 rgb = vec3(0.0);
	if (opacity != 0.0) {
		rgb = tint.rgb * textureLod(lut, vec2(density), 0.0).rgb;
	}
	COLOR = vec4(rgb, opacity);
}
