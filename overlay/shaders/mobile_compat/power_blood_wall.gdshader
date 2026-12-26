shader_type canvas_item;
render_mode blend_mix;

uniform vec2 NoiseStep = vec2(0.1, 0.2);
uniform float Noise2Strength = 1.0;
uniform vec2 Noise2Scaling = vec2(1.0);
uniform vec2 Noise2Panning = vec2(1.0);
uniform sampler2D Noise2Texture : repeat_enable;
uniform float Noise1Strength = 1.0;
uniform vec2 Noise1Scaling = vec2(1.0);
uniform vec2 Noise1Panning = vec2(1.0);
uniform sampler2D Noise1Texture : repeat_enable;
uniform bool InvertNoiseMask = true;
uniform vec2 NoiseMaskScale = vec2(1.0);
uniform vec2 NoiseMaskOffset;
uniform sampler2D NoiseMask : repeat_disable;

varying vec4 tint;
varying vec2 noise_uv;
varying vec2 mask_uv;
varying float amplitude;

void vertex() {
	tint = COLOR;
	// The first layer is uniform white on both stock emitters. Let the second carry detail.
	vec2 broad_uv = UV * Noise1Scaling + fract(TIME * Noise1Panning);
	amplitude = Noise1Strength * Noise2Strength * textureLod(Noise1Texture, broad_uv, 0.0).b;
	noise_uv = UV * Noise2Scaling + fract(TIME * Noise2Panning);
	mask_uv = UV * NoiseMaskScale + NoiseMaskOffset;
	mask_uv.y += 0.04 * (1.0 - NoiseMaskScale.y);
}

void fragment() {
	// The baked silhouette is also the particle's own sprite; sample it only once.
	vec4 sprite = texture(TEXTURE, UV);
	float mask = texture(NoiseMask, mask_uv).b;
	float grain = texture(Noise2Texture, noise_uv).b * amplitude;
	float density = (InvertNoiseMask ? 1.0 - mask : mask) + grain * sprite.a * tint.a;
	float coverage = smoothstep(NoiseStep.x, NoiseStep.y, sprite.a * density);
	COLOR = vec4(sprite.rgb * tint.rgb, coverage);
}
