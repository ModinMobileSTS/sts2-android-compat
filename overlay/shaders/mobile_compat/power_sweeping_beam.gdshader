shader_type canvas_item;
render_mode blend_mix;

uniform vec2 pivot_offset;
uniform float frame_count = 9.0;
uniform vec2 flipbook_size = vec2(3.0);
uniform sampler2D flipbook_curve : repeat_disable;
uniform sampler2D lut : repeat_disable;
uniform sampler2D mask_texture : repeat_disable;
uniform float fov : hint_range(1, 179) = 90.0;
uniform float rot_y_deg : hint_range(-360, 360) = 0.0;
uniform float rot_x_deg : hint_range(-360, 360) = 0.0;
uniform float inset : hint_range(0, 1) = 0.0;

varying vec4 tint;
varying vec2 cell;
varying vec3 projection;

void vertex() {
	tint = COLOR;
	float age = INSTANCE_CUSTOM.y / max(INSTANCE_CUSTOM.w, 0.0001);
	float phase = textureLod(flipbook_curve, vec2(age, 0.5), 0.0).r;
	float frame = floor(phase * (0.99 * frame_count));
	cell = vec2(mod(frame, flipbook_size.x), floor(frame / flipbook_size.x));

	// Homogeneous plane coordinates keep the foreshortened sweep straight across both triangles.
	vec2 p = UV - 0.5;
	vec2 rotation = radians(vec2(rot_x_deg, rot_y_deg));
	vec2 s = sin(rotation);
	vec2 c = cos(rotation);
	float spread = tan(radians(0.5 * fov));
	float focus = 0.5 / spread;
	projection.xy = (focus + 0.5) * vec2(c.x * p.x, c.y * p.y - s.x * s.y * p.x);
	projection.z = c.y * (focus * c.x + s.x * p.y) - s.y * p.x;
	VERTEX += (pivot_offset + p * (spread * (1.0 - inset))) / TEXTURE_PIXEL_SIZE;
}

void fragment() {
	// Clip in homogeneous space, before dividing or accessing any of the textures.
	if (max(abs(projection.x), abs(projection.y)) >= 0.5 * projection.z) {
		discard;
	}
	vec2 uv = projection.xy / projection.z + 0.5;
	vec4 beam = texture(TEXTURE, (cell + uv) / flipbook_size);
	vec4 paint = texture(lut, vec2(beam.r, 0.5));
	paint.a *= beam.a * texture(mask_texture, uv).r;
	COLOR = paint * tint;
}
