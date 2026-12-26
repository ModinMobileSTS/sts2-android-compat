shader_type canvas_item;
render_mode blend_mix;

uniform vec2 pivot_offset = vec2(0.0);
uniform sampler2D lut : repeat_disable;
uniform sampler2D erosion_curve;
uniform float erosion_offset = 0.25;

varying vec4 tint;
varying float cutoff;

void vertex() {
	VERTEX += pivot_offset / TEXTURE_PIXEL_SIZE;
	tint = COLOR;
	float age = INSTANCE_CUSTOM.y / max(INSTANCE_CUSTOM.w, 0.0001);
	cutoff = textureLod(erosion_curve, vec2(age, 0.5), 0.0).r;
}

void fragment() {
	vec4 trail = texture(TEXTURE, UV);
	vec3 paint = texture(lut, trail.rr).rgb;
	COLOR = tint * vec4(paint, smoothstep(cutoff, cutoff + erosion_offset, trail.a));
}
