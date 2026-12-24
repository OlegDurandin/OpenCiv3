shader_type canvas_item;
render_mode unshaded;

uniform vec3 tintColor;

// Blue cloth and painted markings carry the civilization's color.
void fragment() {
	float blue = COLOR.b - max(COLOR.r, COLOR.g);
	float weight = smoothstep(0.04, 0.13, blue);
	COLOR.rgb = mix(COLOR.rgb, tintColor * min(1.0, COLOR.b + 0.2), weight);
}
