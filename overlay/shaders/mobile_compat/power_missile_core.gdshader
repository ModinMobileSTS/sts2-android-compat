shader_type canvas_item;
render_mode blend_mix;

uniform sampler2D lut;
uniform float flipbook_speed = 1.0;
uniform float frame_count = 9.0;
uniform vec2 flipbook_size = vec2(3.0, 3.0);

varying vec4 tint;

void vertex() {
	tint = COLOR;
	// All particles share a clock. Interpolate the selected cell rather than the frame index.
	float frame = mod(floor(TIME * flipbook_speed), frame_count);
	float row = floor(frame / flipbook_size.x);
	vec2 cell = vec2(frame - row * flipbook_size.x, row);
	UV = (cell + UV) / flipbook_size;
}

void fragment() {
	vec4 core = texture(TEXTURE, UV);
	vec3 glow = texture(lut, vec2(core.r, 0.5)).rgb;
	COLOR = tint * vec4(glow, core.a);
}
