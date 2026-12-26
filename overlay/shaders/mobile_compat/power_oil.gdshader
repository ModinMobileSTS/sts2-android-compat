shader_type canvas_item;

uniform float current_mana = 0.5;
uniform float max_mana = 1.0;
uniform float rank_advance_mana = 1.0;
uniform float inset = 0.8;
uniform float groove_opacity = 0.5;
uniform float groove_speed = 0.1;
uniform float groove_width = 0.075;
uniform float groove_distance = 0.3;
uniform sampler2D noise : repeat_enable;
uniform sampler2D groovy_noise : repeat_enable;
uniform vec4 border_color : source_color;
uniform float border_width = 0.1;
uniform float border_speed = 0.02;
uniform float glow_strength = 0.5;
uniform vec4 mana_color : source_color;

varying vec4 flow_uv;
varying vec3 bands;
varying vec4 pool;

void vertex() {
	float travel = TIME * groove_speed;
	float drift = fract(TIME * border_speed);
	flow_uv = vec4(UV + vec2(fract(travel)), UV.yx + vec2(drift, -drift));
	vec2 sweep = UV * 2.0 - 1.0 + vec2(0.0, sin(travel));
	bands = vec3(sweep, groove_width) / groove_distance;

	// Only a narrow annulus can move across the outline. Bound it in
	// squared distances so most of the sheet needs no edge sample.
	float radius = inset * min(max_mana / rank_advance_mana, 1.0);
	float outer = radius + border_width;
	vec2 bounds = vec2(max(0.0, outer - 0.07), outer + 0.07);
	pool = vec4(radius, bounds * bounds, radius * 1.05 * current_mana / max_mana);
}

void fragment() {
	vec2 p = UV * 2.0 - 1.0;
	float d2 = dot(p, p);
	vec4 film = vec4(0.0);
	if (d2 <= pool.z) {
		float rim = pool.x;
		if (d2 > pool.y) {
			rim += 0.14 * (textureLod(noise, flow_uv.zw, 0.0).r - 0.5);
		}
		float edge = rim + border_width;
		if (d2 <= edge * edge) {
			// Both stock layers have a transparent center and a zero-width
			// border. Only evaluate the extra gradients when they contribute.
			if (border_width > 0.0 || mana_color.a > 0.0) {
				float d = sqrt(d2);
				if (border_width > 0.0 && d > rim) {
					float t = (d - rim) / border_width;
					film = vec4(border_color.rgb, border_color.a * t * t);
				}
				if (mana_color.a > 0.0 && pool.w > 0.0 && d < rim + 0.667 * border_width) {
					float fill = 1.0 - smoothstep(0.05, 0.1, d - pool.w);
					if (fill > 0.0) {
						film = vec4(mana_color.rgb * (1.0 + glow_strength * d / pool.w), mana_color.a * fill);
					}
				}
			}

			// Bend parallel bands with a polynomial direction field over
			// the half-turn encoded by the cloud texture. No polar lookup.
			float turn = 1.5707963 - 3.0 * textureLod(groovy_noise, flow_uv.xy, 0.0).r;
			float q = turn * turn;
			vec2 axis = vec2(q * (0.4964 - 0.03715 * q) - 1.0,
				turn * (0.9997 + q * (0.00751 * q - 0.16567)));
			float line = 1.0 - step(bands.z, fract(dot(axis, bands.xy)));
			film = mix(film, border_color, line * groove_opacity);
		}
	}
	COLOR = film;
}
