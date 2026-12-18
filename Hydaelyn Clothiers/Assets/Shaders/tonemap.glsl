// One tone map for the whole picture, applied once, after everything has been
// drawn and blended.
//
// The game does the same. Its surfaces are composed into a float target that
// holds the square root of light (encoding.glsl), and
// shader/sm5/posteffect/tonemapping.shcd turns that into what is shown:
//
//   mul r0.xyz, r0.xyzx, r0.xyzx          the target holds square roots
//   dp3 r0.w, r0.xyzx, l(0.298910, 0.586610, 0.114480, 0)
//   sample r1.xyz, <that luminance>, sToneMap
//   mul r0.xyz, r0.xyzx, r1.xyzx          one gain for all three channels
//   sqrt o0.xyz, r0.xyzx
//
// so the curve works on luminance and leaves hue alone, where a curve run on
// each channel pulls every bright colour toward white. The gain comes from a
// table tonemaplut.shcd fills:
//
//   mad r0.y, -cb0[0].z, L, l(1.0)        1 - k L
//   div r0.w, A, cb0[0].z                 A / k
//   log / mul / exp ; add r0.y, -r0.y, l(1.0)
//   div r0.x, r0.y, L                     gain = (1 - (1 - k L)^(A / k)) / L
//
// A is the scene's adapted luminance and k is where white lands (at L = 1/k).
// Both are the zone's and the moment's -- there is no file to read them from
// -- so they are set here, to keep a picture about as bright as it was under
// the curve this replaces: an exposure of one, white at 2.5.
//
// What leaves is square-rooted, as the game's is. That is the same pair the
// game's shaders use on the way in, where every colour texture is squared as
// it is sampled: a texel lit by exactly one unit of light is shown as the
// value it was painted.

#include "encoding.glsl"

const vec3  TONE_LUMA     = vec3(0.298910, 0.586610, 0.114480);
const float TONE_EXPOSURE = 1.0;
const float TONE_WHITE    = 2.5;

vec3 toneMap(vec3 light){
    light = max(light, vec3(0.0));
    float k = 1.0 / TONE_WHITE;
    float L = dot(light, TONE_LUMA);
    float curve = 1.0 - pow(max(1.0 - k * L, 0.0), TONE_EXPOSURE / k);
    //   mul r0.w, A, l(0.001) ; max r0.y, r0.y, r0.w ; max L, l(0.001)
    curve = max(curve, TONE_EXPOSURE * 0.001);
    return light * (curve / max(L, 0.001));
}

vec3 displayEncode(vec3 mapped){
    return sqrt(clamp(mapped, 0.0, 1.0));
}

// The other way: the light that toneMap and displayEncode turn into this
// colour. The backdrop and the grid are colours the theme chose, not surfaces
// under a light, and this is what puts them into the scene so that they come
// out as chosen.
vec3 sceneLightOf(vec3 shown){
    vec3 mapped = shown * shown;
    float k = 1.0 / TONE_WHITE;
    float curve = dot(mapped, TONE_LUMA);
    if (curve <= TONE_EXPOSURE * 0.001) return mapped / TONE_EXPOSURE;
    float L = (1.0 - pow(1.0 - min(curve, 1.0), k / TONE_EXPOSURE)) / k;
    return mapped * (L / curve);
}
