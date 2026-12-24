shader_type canvas_item;
render_mode blend_mix;

uniform vec4 OuterColor : source_color = vec4(1.0, 0.0, 0.0, 1.0);
uniform vec4 InnerColor : source_color = vec4(1.0, 0.85, 0.0, 1.0);
uniform vec2 InnerColorStep = vec2(0.3, 0.4);
uniform vec2 OuterStep = vec2(0.1, 0.2);
uniform bool dark_core = false;
uniform vec2 GlobalOffset;
uniform sampler2D Noise1Texture : repeat_enable;
uniform float Noise1Strength = 1.0;
uniform float Noise2Strength = 1.0;
uniform vec2 Noise1Scaling = vec2(1.0);
uniform vec2 Noise1Panning = vec2(1.0);
uniform sampler2D NoiseMask : repeat_disable;
uniform vec2 NoiseMaskScale = vec2(1.0);
uniform vec2 NoiseMaskOffset;
uniform bool InvertNoiseMask = true;

varying vec4 tint;

void vertex() {
	tint = COLOR;
}

void fragment() {
	// Keep the authored silhouette, mask and scrolling flame. One moving field
	// supplies both noise factors; no dependent distortion texture reads.
	float grain = texture(Noise1Texture, UV * Noise1Scaling + TIME * Noise1Panning + GlobalOffset).b;
	vec2 pivot = vec2(0.0, 0.04);
	float mask = texture(NoiseMask, (UV - pivot) * NoiseMaskScale + pivot + NoiseMaskOffset).b;
	float power = grain * grain * Noise1Strength * Noise2Strength + (InvertNoiseMask ? 1.0 - mask : mask);
	float intensity = texture(TEXTURE, UV).b * power;
	float core = smoothstep(InnerColorStep.x, InnerColorStep.y, dark_core ? 1.0 - intensity : intensity);
	vec3 rgb = dark_core ? OuterColor.rgb * (vec3(core) + InnerColor.rgb) : OuterColor.rgb + core * InnerColor.rgb;
	COLOR = tint * vec4(rgb, smoothstep(OuterStep.x, OuterStep.y, intensity));
}
