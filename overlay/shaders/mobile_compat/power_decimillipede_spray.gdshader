shader_type canvas_item;
render_mode blend_mix;

uniform int direction = 1;
uniform sampler2D suckPattern : repeat_enable;
uniform sampler2D suckShape;
uniform float opacity = 1.0;

varying vec4 current_uv;

void vertex() {
    float travel = TIME * float(direction);
    current_uv = vec4(UV * 3.0 + fract(vec2(-0.5 * TIME, 4.0 * travel)),
                      UV * 2.0 + fract(vec2(TIME, 3.0 * travel)));
}

void fragment() {
    vec2 droplets = texture(suckPattern, current_uv.xy).rg * texture(suckPattern, current_uv.zw).rg;
    // Collapse the vertical gradient and its threshold into one moving front.
    float front = smoothstep(0.81, 0.89, UV.y + droplets.g);
    float jet = texture(suckShape, UV + vec2(0.03 * droplets.r, 0.0)).r;
    COLOR = vec4(0.016, 0.09, 0.17, opacity * front * smoothstep(0.4, 0.7, jet));
}
