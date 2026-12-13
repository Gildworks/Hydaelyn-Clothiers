#version 450

// Grid lines derived analytically from world position rather than drawn as
// geometry, so a line is always about a pixel wide however close the camera
// gets and there is nothing to alias into moire in the distance.

layout(set = 0, binding = 0) uniform GridBuffer {
    mat4 u_ViewProjection;
    vec4 u_LineColor;
// x = spacing between lines, y = distance the fade starts,
// z = distance the grid is gone by, w = half-extent of the plane
    vec4 u_Params;
};

// How wide a line is, in the pixels this pass renders at. The scene is
// supersampled and scaled down afterwards, so the renderer passes its
// supersampling factor here: that keeps a line one pixel wide on screen,
// rather than one pixel wide before the downscale and half as strong after it.
#ifndef LINE_WIDTH
#define LINE_WIDTH 1.0
#endif

layout(location = 0) in vec3 fs_WorldPos;
layout(location = 0) out vec4 fsout_Color;

// Coverage of the nearest grid line at this fragment, anti-aliased by
// comparing the distance to a line against how fast the coordinate is
// changing across the pixel.
float lineCoverage(vec2 coord, float width){
    vec2 derivative = fwidth(coord);
    vec2 distanceToLine = abs(fract(coord - 0.5) - 0.5) / max(derivative, vec2(1e-8));
    return 1.0 - min(min(distanceToLine.x, distanceToLine.y) / width, 1.0);
}

void main(){
    float spacing = max(u_Params.x, 1e-3);

    // Minor lines every `spacing`, major every tenth, drawn a little stronger
    float minor = lineCoverage(fs_WorldPos.xz / spacing, LINE_WIDTH);
    float major = lineCoverage(fs_WorldPos.xz / (spacing * 10.0), LINE_WIDTH);
    float coverage = max(minor * 0.55, major);
    if (coverage <= 0.002) discard;

    // Fade out with distance so the plane's edge is never visible
    float distance = length(fs_WorldPos.xz);
    coverage *= 1.0 - smoothstep(u_Params.y, u_Params.z, distance);
    if (coverage <= 0.002) discard;

    fsout_Color = vec4(u_LineColor.rgb, coverage * u_LineColor.a);
}
