shader_type canvas_item;
render_mode blend_mix;

uniform sampler2D lut;
uniform float frame_count = 4.0;
uniform vec2 flipbook_size = vec2(2.0);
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
	phase = dot(UV + fract(TIME * distortion_panning_speed), vec2(2.0, 1.0));
	float frame = floor(INSTANCE_CUSTOM.z * (frame_count * 0.99));
	vec2 cell = vec2(mod(frame, flipbook_size.x), floor(frame / flipbook_size.x));
	UV = (UV + cell) / flipbook_size;
}

void fragment() {
	float wave = abs(fract(phase) * 2.0 - 1.0) - 0.5;
	vec2 drop = texture(TEXTURE, UV + wave * distortion_strength).rg;
	vec3 paint = texture(lut, vec2(drop.r, 0.5)).rgb;
	COLOR = tint * vec4(paint, smoothstep(cutoff, cutoff + erosion_offset, drop.g));
}
