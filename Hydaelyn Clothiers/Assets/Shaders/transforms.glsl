// The first binding of set 0, declared once for the vertex stage and for every
// fragment shader that reads the light out of it.

layout(set = 0, binding = 0) uniform TransformsBuffer {
    mat4 u_WorldViewProjection;
    mat4 u_WorldView;
// Direction FROM the surface TO the light, already in view space. The
// renderer decides what that means: held constant so the light rides with
// the camera, or a world direction rotated into view space every frame so
// it stays put while the camera orbits.
//
// w is 1 while a picture without a background is drawn, 0 otherwise. Only
// glass needs to know: it reads what is behind it, and there there may be
// nothing.
    vec4 u_LightDirVS;
// x: seconds, the clock a scrolling glow moves by
    vec4 u_Clock;
};
