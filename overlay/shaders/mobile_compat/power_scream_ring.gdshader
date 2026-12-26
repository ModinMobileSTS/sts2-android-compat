shader_type canvas_item;
render_mode blend_mix;

uniform vec2 tiling;
uniform vec2 x_offsets;
uniform sampler2D offset_curve : repeat_disable;

varying vec4 tint;
varying vec2 radial;
varying vec2 angular;
varying vec2 travel;

void vertex() {
	tint = COLOR;
	float age = INSTANCE_CUSTOM.y / max(INSTANCE_CUSTOM.w, 0.0001);
	float phase = textureLod(offset_curve, vec2(age, 0.5), 0.0).r;
	// The atlas can be transposed: the repeating dimension runs around the ring.
	vec2 axis = tiling.x <= tiling.y ? vec2(1.0, 0.0) : vec2(0.0, 1.0);
	radial = axis * tiling;
	angular = axis.yx * tiling;
	travel = axis * mix(x_offsets.x, x_offsets.y, phase);
	UV = UV * 2.0 - 1.0;
}

void fragment() {
	float radius = length(UV);
	float x = UV.x / max(abs(UV.x) + abs(UV.y), 0.0001);
	float turn = (1.0 - x) * (UV.y < 0.0 ? -0.25 : 0.25);
	float crest = texture(TEXTURE, travel + radial * radius + angular * turn).r;
	// A soft annulus replaces a second, unwarped sample of the same sprite.
	float fade = max(4.0 * radius * (1.0 - radius), 0.0);
	fade *= fade;
	COLOR = vec4(tint.rgb, tint.a * crest * fade * fade);
}
