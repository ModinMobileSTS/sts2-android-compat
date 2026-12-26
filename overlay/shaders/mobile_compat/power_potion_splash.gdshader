shader_type canvas_item;
render_mode blend_mix;

uniform vec2 distortion_panning_speed;
uniform float distortion_strength;
uniform sampler2D lut;
uniform sampler2D erosion_curve;
uniform float erosion_offset = 0.25;

varying vec4 tint;
varying float cutoff;
varying float phase;

void vertex() {
	tint = COLOR;
	float age = INSTANCE_CUSTOM.y / max(INSTANCE_CUSTOM.w, 0.0001);
	cutoff = textureLod(erosion_curve, vec2(age, 0.5), 0.0).r;
	phase = dot(UV + fract(TIME * distortion_panning_speed), vec2(2.0, 3.0));
}

void fragment() {
	float ripple = distortion_strength * (0.25 + abs(fract(phase) - 0.5));
	vec4 splash = texture(TEXTURE, UV + ripple);
	vec3 paint = texture(lut, vec2(splash.r, 0.5)).rgb;
	COLOR = tint * vec4(paint, smoothstep(cutoff, cutoff + erosion_offset, splash.a));
}
