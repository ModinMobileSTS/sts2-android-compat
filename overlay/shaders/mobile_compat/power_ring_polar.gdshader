shader_type canvas_item;
render_mode blend_mix;

uniform sampler2D erosion_curve;
uniform float erosion_offset = 0.1;

varying vec4 tint;
varying float cutoff;

void vertex() {
	tint = COLOR;
	float age = INSTANCE_CUSTOM.y / max(INSTANCE_CUSTOM.w, 0.0001);
	cutoff = textureLod(erosion_curve, vec2(age, 0.5), 0.0).r;
	UV = UV * 2.0 - 1.0;
}

void fragment() {
	// Diamond coordinates retain the tapered arc's seam on the positive X axis.
	float x = UV.x / max(abs(UV.x) + abs(UV.y), 0.0001);
	float turn = (1.0 - x) * 0.25;
	vec2 ring = vec2(length(UV), UV.y < 0.0 ? 1.0 - turn : turn);
	float ink = texture(TEXTURE, ring).r;
	COLOR = vec4(tint.rgb, tint.a * smoothstep(cutoff, cutoff + erosion_offset, ink));
}
