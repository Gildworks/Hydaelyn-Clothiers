#version 450

// characterocclusion.shpk: the shadow an eyelid casts on the eye under it.
// Every face carries one small mesh for it (mt_..._etc_c), spanning the eye
// opening a few millimetres in front of the eyeball, textured with
// chara/common/texture/eye/eyelids_shadow.tex -- a gradient in the alpha
// channel, dense under the upper lid and gone by the lower.
//
// The game draws it into the G-buffer after everything else and it is not a
// surface: it writes ones everywhere except two channels, which only makes
// sense multiplied into what is already there.
//
//   mul  r0.x, r0.x, v1.w                 a = normal.a * vertex alpha
//   mad  r0.y, v1.w, r0.x, l(-0.001)      discard below 0.001
//   add  r0.yz, v1.yyzy, l(0, -1, -1, 0)
//   mad  r0.xy, r0.xxxx, r0.yzyy, l(1, 1, 0, 0)
//   mov  o2.xyz, r0.xxxx                  albedo  *= mix(1, colour.g, a)
//   mov  o1.x, r0.y                       specular *= mix(1, colour.b, a)
//   mov  o1.yzw, l(1, 1, 1) ; mov o2.w, l(1)
//
// and its vertex shader squares the colour on the way in (mul o1.xyz, v1, v1),
// as every character vertex shader does, and as character.vert does here.
//
// A forward renderer has no G-buffer to multiply into, so this pass writes the
// two factors to a target of their own, with the depth they were drawn at, and
// character_colored.frag applies them to whatever lies behind.

layout(location = 1) in vec2 fs_UV_VS;
layout(location = 6) in vec4 fs_Color_VS;

// The face's material set, of which this reads one texture
layout(set = 1, binding = 1) uniform texture2D tex_Normal;
layout(set = 1, binding = 5) uniform sampler SharedSampler;

layout(location = 0) out vec4 fsout_Factors;
layout(location = 1) out vec4 fsout_Depth;

void main(){
    float a = texture(sampler2D(tex_Normal, SharedSampler), fs_UV_VS).a * fs_Color_VS.a;
    if (a < 0.001) discard;

    vec2 tint = fs_Color_VS.gb;

    // x multiplies the G-buffer's albedo, which the game keeps as a square
    // root: the surface shader squares this before using it. y multiplies the
    // specular strength as it stands.
    fsout_Factors = vec4(mix(1.0, tint.x, a), mix(1.0, tint.y, a), 1.0, 1.0);
    fsout_Depth   = vec4(gl_FragCoord.z, 0.0, 0.0, 1.0);
}
