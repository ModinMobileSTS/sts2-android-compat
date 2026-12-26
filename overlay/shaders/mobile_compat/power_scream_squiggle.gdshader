shader_type canvas_item;
render_mode blend_mix;

uniform vec2 tiling;
uniform vec2 x_offsets;
uniform sampler2D offset_curve : repeat_disable;
uniform float erosion_offset;
uniform sampler2D erosion_curve;
uniform float distortion_strength = 0.05;
uniform vec2 distortion_tiling;
uniform vec2 distortion_offset_speed;

varying vec4 tint;
varying vec2 axis;
varying vec2 drift;
varying float travel;
varying float cutoff;

void vertex() {
	tint = COLOR;
	float age = INSTANCE_CUSTOM.y / max(INSTANCE_CUSTOM.w, 0.0001);
	float phase = textureLod(offset_curve, vec2(age, 0.5), 0.0).r;
	travel = mix(x_offsets.x, x_offsets.y, phase);
	cutoff = textureLod(erosion_curve, vec2(age, 0.5), 0.0).r;
	// Both atlas orientations put the lower frequency of the noise along the radius.
	axis = distortion_tiling.x <= distortion_tiling.y ? vec2(1.0, 0.0) : vec2(0.0, 1.0);
	drift = fract(distortion_offset_speed * TIME + INSTANCE_CUSTOM.x);
	UV = UV * 2.0 - 1.0;
}

void fragment() {
	float radius = length(UV);
	float x = UV.x / max(abs(UV.x) + abs(UV.y), 0.0001);
	float turn = (1.0 - x) * (UV.y < 0.0 ? -0.25 : 0.25);
	vec2 coord = axis * radius + axis.yx * turn;
	vec2 ripple = texture(TEXTURE, coord * distortion_tiling + drift).gb;
	// Radial displacement leaves the angle unchanged. Avoid a second polar projection.
	coord -= axis * (2.0 * distortion_strength * ripple.x * ripple.y);
	float crest = texture(TEXTURE, coord * tiling + axis * travel).r;
	float fade = max(4.0 * radius * (1.0 - radius), 0.0);
	fade *= fade;
	float coverage = smoothstep(cutoff, cutoff + erosion_offset, crest);
	COLOR = vec4(tint.rgb, tint.a * coverage * fade * fade);
}
