#version 450

// The stage backdrop: one colour over the whole target, before anything else
// is drawn. It is a colour the theme chose rather than a surface under a
// light, so it goes into the scene as the light that will be shown as that
// colour once the picture is tone mapped.

#include "stage.glsl"
#include "tonemap.glsl"

layout(location = 0) out vec4 fsout_Color;

void main(){
    fsout_Color = vec4(toScene(sceneLightOf(u_Backdrop.rgb, u_Tone)), 1.0);
}
