// What the stage around the character is drawn from: the backdrop and the
// ground grid. Declared once for the three shaders that read it.

layout(set = 0, binding = 0) uniform GridBuffer {
    mat4 u_ViewProjection;
    vec4 u_LineColor;
// x = spacing between lines, y = distance the fade starts,
// z = distance the grid is gone by, w = half-extent of the plane
    vec4 u_Params;
// The backdrop, as the colour it is to be shown as
    vec4 u_Backdrop;
// The tone curve the picture is shown through (tonemap.glsl), so the
// backdrop and the lines come out as chosen under any lighting
    vec4 u_Tone;
};
