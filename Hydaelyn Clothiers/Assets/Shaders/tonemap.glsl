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
// A is the scene's adapted luminance (the exposure) and k is where white
// lands (at L = 1/k). The game's ToneMapLut then pulls the curve toward the
// exposure and the identity by two strengths the zone sets (envb type 9):
//
//   add r0.x, -A, g ; mad r0.x, cb0[0].y, r0.x, A      g' = A + s (g - A)
//   add r0.x, r0.x, -1 ; mad o0.xyz, cb0[0].x, r0.x, 1  1 + x (g' - 1)
//
// and on a screen that is not HDR its white is 1 (0x140278E73), so at an
// exposure of one the curve leaves the picture alone and only clips.
//
// `tone` is (k, A, s, x). A negative k is the app's own curve for the
// neutral modes, kept exactly as it was: an exposure of one, white at 2.5,
// held to keep a picture about as bright as it was under the curve that
// curve replaced.
//
// What leaves is square-rooted, as the game's is. That is the same pair the
// game's shaders use on the way in, where every colour texture is squared as
// it is sampled: a texel lit by exactly one unit of light is shown as the
// value it was painted.

#include "encoding.glsl"

const vec3  TONE_LUMA     = vec3(0.298910, 0.586610, 0.114480);

/// The neutral modes' curve
const vec4  TONE_NEUTRAL  = vec4(-1.0 / 2.5, 1.0, 1.0, 1.0);

// The gain a pixel of luminance L is given
float toneGain(float L, vec4 tone){
    if (tone.x < 0.0){
        float k = -tone.x;
        float A = tone.y;
        float curve = 1.0 - pow(max(1.0 - k * L, 0.0), A / k);
        //   mul r0.w, A, l(0.001) ; max r0.y, r0.y, r0.w ; max L, l(0.001)
        curve = max(curve, A * 0.001);
        return curve / max(L, 0.001);
    }
    float k = tone.x;
    float A = tone.y;
    // the table covers luminance up to 1/k (mul_sat r0.w, L, cb1[0].z)
    float Lc = clamp(L, 0.001, 1.0 / k);
    float g = max(1.0 - pow(max(1.0 - k * Lc, 0.0), A / k), A * 0.001) / Lc;
    g = A + tone.z * (g - A);
    return 1.0 + tone.w * (g - 1.0);
}

vec3 toneMap(vec3 light, vec4 tone){
    light = max(light, vec3(0.0));
    return light * toneGain(dot(light, TONE_LUMA), tone);
}

vec3 displayEncode(vec3 mapped){
    return sqrt(clamp(mapped, 0.0, 1.0));
}

// The other way: the light that toneMap and displayEncode turn into this
// colour. The backdrop and the grid are colours the theme chose, not surfaces
// under a light, and this is what puts them into the scene so that they come
// out as chosen.
vec3 sceneLightOf(vec3 shown, vec4 tone){
    vec3 mapped = shown * shown;
    float target = dot(mapped, TONE_LUMA);
    if (tone.x < 0.0){
        float k = -tone.x;
        float A = tone.y;
        if (target <= A * 0.001) return mapped / A;
        float L = (1.0 - pow(1.0 - min(target, 1.0), k / A)) / k;
        return mapped * (L / target);
    }
    // The game's curve has no closed inverse once its strengths blend it;
    // L * gain(L) only ever rises, so halve the interval until it lands
    if (target <= 0.0) return vec3(0.0);
    float lo = 0.0;
    float hi = 1.0 / tone.x;
    for (int i = 0; i < 24; i++){
        float mid = 0.5 * (lo + hi);
        if (mid * toneGain(mid, tone) < target) lo = mid; else hi = mid;
    }
    float L = 0.5 * (lo + hi);
    return mapped * (L / target);
}
