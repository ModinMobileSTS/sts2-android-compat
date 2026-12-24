shader_type canvas_item;
render_mode blend_mix;

uniform vec4 ColorParameter : source_color;
uniform vec2 Smooth_Step = vec2(0.48, 0.5);
uniform sampler2D NoiseTexture1 : repeat_enable;
uniform float NoiseScale1 = 1.0;
uniform vec2 Noise_Scroll_1 = vec2(0.2);
uniform float TimeOffset = 0.0;
uniform float Noise_Intensity_1 = 1.0;
uniform float Noise_Intensity_2 = 1.0;
uniform float MaskNoiseIntensity;
uniform sampler2D Shape_Mask;
uniform sampler2D top_gradient;

void fragment() {
	// Reuse the moving sample for both the edge and the flame height.
	float grain = texture(NoiseTexture1, UV * NoiseScale1 + (TIME + TimeOffset) * Noise_Scroll_1).r;
	float height = (1.0 - Noise_Intensity_1 + grain) * (1.0 - Noise_Intensity_2 + grain);
	float gradient = texture(top_gradient, UV + vec2(-1.065, -0.24) + vec2(height)).r;
	float eye = texture(Shape_Mask, UV + vec2(grain * MaskNoiseIntensity)).r;
	COLOR *= vec4(ColorParameter.rgb, smoothstep(Smooth_Step.x, Smooth_Step.y, gradient * eye));
}
