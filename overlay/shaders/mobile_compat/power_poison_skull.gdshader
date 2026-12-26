shader_type canvas_item;
render_mode blend_mix;

uniform sampler2D lut;
uniform vec2 distortion_panning_speed;
uniform float distortion_strength;
uniform sampler2D erosion_curve;
uniform float erosion_offset = 0.25;

varying vec4 tint;
varying float cutoff;
varying float phase;

void vertex() {
	tint = COLOR;
	float age = INSTANCE_CUSTOM.y / max(INSTANCE_CUSTOM.w, 0.0001);
	cutoff = textureLod(erosion_curve, vec2(age, 0.5), 0.0).r;
	phase = dot(UV + fract(TIME * distortion_panning_speed), vec2(1.0, 2.0));
}

void fragment() {
	// Ripple vertically so the eyes and jaw retain their lateral alignment.
	float lift = distortion_strength * (0.25 + abs(fract(phase) - 0.5));
	vec4 skull = texture(TEXTURE, UV + vec2(0.0, lift));
	vec3 paint = texture(lut, vec2(skull.r, 0.5)).rgb;
	float fade = smoothstep(cutoff, cutoff + erosion_offset, skull.g);
	COLOR = tint * vec4(paint, skull.a * fade);
}
