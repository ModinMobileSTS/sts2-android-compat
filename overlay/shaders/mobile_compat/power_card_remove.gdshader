shader_type canvas_item;
render_mode blend_mix;

uniform sampler2D lut;
uniform vec2 pivot_offset = vec2(0.0);
uniform sampler2D erosion_curve;
uniform float erosion_offset = 0.25;
uniform float bright_erosion_offset = 0.35;
uniform float distortion_strength = 1.0;
uniform float distortion_speed = 1.0;

varying vec4 tint;
varying vec2 flow;
varying float threshold;

void vertex() {
	// The entire particle shares an erosion key and a translation.
	float age = INSTANCE_CUSTOM.y / INSTANCE_CUSTOM.w;
	threshold = textureLod(erosion_curve, vec2(age), 0.0).r;
	flow = UV + fract(INSTANCE_CUSTOM.z + TIME * distortion_speed);
	VERTEX += pivot_offset / TEXTURE_PIXEL_SIZE;
	tint = COLOR;
}

void fragment() {
	float bend = distortion_strength * (texture(TEXTURE, flow).b - 0.5);
	float edge = texture(TEXTURE, UV + vec2(bend, 0.0)).a - threshold;
	float shade = smoothstep(0.0, bright_erosion_offset, edge);
	vec3 ink = texture(lut, vec2(shade)).rgb;
	COLOR = tint * vec4(ink, smoothstep(0.0, erosion_offset, edge));
}
