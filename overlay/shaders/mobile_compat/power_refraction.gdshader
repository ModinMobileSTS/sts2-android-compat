shader_type canvas_item;
render_mode blend_add, unshaded;

uniform sampler2D noise : repeat_enable;
uniform sampler2D mask : repeat_disable;
uniform float speed = 0.1;
uniform float strength = 0.1;
uniform float angle_degrees = 45.0;
varying vec2 current;
varying float opacity;

void vertex() {
    float angle = radians(angle_degrees);
    current = UV - fract(TIME * speed * vec2(cos(angle), sin(angle)));
    opacity = min(0.11, abs(strength) * 4.0) * COLOR.a;
}

void fragment() {
    // The original mask already traces the bank or falling stream. A moving
    // specular highlight needs neither the scene behind it nor its mip chain.
    float coverage = texture(mask, UV).a * opacity;
    if (coverage > 0.0) {
        coverage *= smoothstep(0.53, 0.81, textureLod(noise, current, 0.0).r);
    }
    COLOR = vec4(vec3(1.0), coverage);
}
