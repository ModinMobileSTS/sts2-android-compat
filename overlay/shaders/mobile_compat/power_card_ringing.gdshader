shader_type canvas_item;
render_mode blend_mix;

uniform float animation_speed = 1.0;
uniform sampler2D ring_base_alpha;
uniform sampler2D thin_ring_animation;

varying vec3 ink;
varying vec3 bands;
varying vec2 ripple;

void vertex() {
	float beat = fract(TIME * animation_speed);
	bands = textureLod(ring_base_alpha, vec2(beat), 0.0).rgb;
	ripple = textureLod(thin_ring_animation, vec2(beat), 0.0).rg;
	ink = COLOR.rgb;
}

void fragment() {
	// The moving ring's profile occupies identical rows of the alpha
	// channel. Only distance is needed, not the polar angle.
	float radius = 0.5 * fract(1.6 * length(UV - 0.5));
	float echo = texture(TEXTURE, vec2(radius + ripple.x, 0.5)).a * ripple.y;
	vec3 levels = texture(TEXTURE, UV).rgb * bands;
	COLOR = vec4(ink, max(max(levels.r, levels.g), max(levels.b, echo)));
}
