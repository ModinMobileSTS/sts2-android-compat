shader_type canvas_item;
render_mode blend_mix;

uniform vec2 pivot_offset;
uniform sampler2D erosion_curve;
uniform float erosion_offset = 0.1;
uniform sampler2D lut;

varying vec4 tint;
varying float cutoff;

void vertex() {
	VERTEX += pivot_offset / TEXTURE_PIXEL_SIZE;
	tint = COLOR;
	float age = INSTANCE_CUSTOM.y / max(INSTANCE_CUSTOM.w, 0.0001);
	cutoff = textureLod(erosion_curve, vec2(age, 0.5), 0.0).r;
}

void fragment() {
	float density = texture(TEXTURE, UV).r;
	vec3 paint = texture(lut, vec2(density, 0.5)).rgb;
	COLOR = tint * vec4(paint, smoothstep(cutoff, cutoff + erosion_offset, density));
}
