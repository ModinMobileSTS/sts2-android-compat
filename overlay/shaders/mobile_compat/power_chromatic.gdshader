shader_type canvas_item;
render_mode blend_add, unshaded;

instance uniform float base_intensity = 1.0;
uniform sampler2D intensity_curve : repeat_disable;
uniform sampler2D distance_curve : repeat_disable;
varying float amount;

void vertex() {
    float life = INSTANCE_CUSTOM.y / max(INSTANCE_CUSTOM.w, 0.001);
    amount = textureLod(intensity_curve, vec2(life, 0.5), 0.0).r * min(abs(base_intensity) * 14.0, 0.35);
}

void fragment() {
    // Split the glow into cool and warm lobes rather than splitting the scene.
    float light = texture(TEXTURE, UV).r;
    vec3 fringe = mix(vec3(0.16, 0.85, 1.0), vec3(1.0, 0.22, 0.52), smoothstep(0.4, 0.6, UV.x));
    COLOR = vec4(fringe, amount * light);
}
