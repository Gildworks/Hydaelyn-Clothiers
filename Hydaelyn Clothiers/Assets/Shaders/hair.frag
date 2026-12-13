#version 450

// Hair fragment shading, compiled twice by the renderer with different defines:
//
//   HAIR_CORE — the near-opaque strand cores. Renders into the main color target
//               with depth writes so hair occludes correctly, discarding anything
//               below the core threshold.
//
//   OIT_PASS  — the semi-transparent remainder (strand edges and soft tips).
//               Renders into the weighted-blended OIT targets with depth testing
//               but no depth writes, discarding what the core pass already drew.
//
// The shading itself is identical to the HAIR branch of the standard shader.
// Weighted Blended OIT reference: McGuire & Bavoil, JCGT 2013.

layout(location = 0) in vec3 fs_Position_VS;
layout(location = 1) in vec2 fs_UV_VS;
layout(location = 2) in vec2 fs_UV2_VS;
layout(location = 3) in vec3 fs_Normal_VS;
layout(location = 4) in vec3 fs_Tangent_VS;
layout(location = 5) in vec3 fs_BiTangent_VS;
layout(location = 6) in vec4 fs_Color_VS;

// charTexLayout, shared with character_colored.frag. Every binding in it must
// be declared here with the same type even where hair never reads it, or the
// pipeline fails validation against the layout rather than at compile time.
//
// Hair has no diffuse texture in the game data at all -- only a normal and a
// mask -- and hair.shpk samples no tile arrays, so bindings 0, 3 and 4 are
// present for the layout and unread.
layout(set = 1, binding = 0) uniform texture2D tex_Diffuse;
layout(set = 1, binding = 1) uniform texture2D tex_Normal;   // b: highlight influence, a: alpha
layout(set = 1, binding = 2) uniform texture2D tex_Mask;     // r: spec, g: roughness, b: sss, a: light
layout(set = 1, binding = 3) uniform texture2DArray tex_TileNorm;
layout(set = 1, binding = 4) uniform texture2DArray tex_TileOrb;
layout(set = 1, binding = 5) uniform sampler SharedSampler;

layout(set = 1, binding = 6) uniform CharParams {
    vec4 diffuseMul;
    vec4 emissiveMul;
    vec4 secondary;
    vec4 misc;      // x: alpha multiplier, y: allow translucency, z: has diffuse, w: metalness
    vec4 roles;     // x: bonus colour role
    vec4 flags;     // x: sample alpha from UV2 (PART_HAIR) rather than UV1
// Constants hair.shpk reads directly, by their real ids:
// x g_AlphaThreshold 0x29AC0223, y g_NormalScale 0xB5545FBB,
// z vertex alpha blend 0xAD94E254, w LOD bias 0x39551220
    vec4 hairParams;
} charParams;

layout(set = 3, binding = 0) uniform CharacterPalette {
    vec4 colors[9]; // 0 skin, 1 hair, 2 highlight, 3 eye(left), 4 lip,
// 5 m_OptionColor0, 6 eye(right)
} palette;

#ifdef OIT_PASS
layout(location = 0) out vec4 fsout_Accum;
layout(location = 1) out float fsout_Revealage;
#else
layout(location = 0) out vec4 fsout_Color;
#endif

layout(set = 0, binding = 0) uniform TransformsBuffer {
    mat4 u_WorldViewProjection;
    mat4 u_WorldView;
// Direction FROM the surface TO the light, already in view space. The
// renderer decides what that means: held constant so the light rides with
// the camera, or a world direction rotated into view space every frame so
// it stays put while the camera orbits.
    vec4 u_LightDirVS;
};
const vec3 LIGHT_COLOR         = vec3(1.0, 0.947, 0.888);
const vec3 AMBIENT_LIGHT_COLOR = vec3(0.154, 0.203, 0.33);

// How far back a back-facing hair fragment is pushed to break depth ties with
// a coincident front face. Depth is [0,1] with 0 nearest, so this is a very
// small fraction of the range: large enough to win the comparison reliably,
// small enough not to visibly reorder anything genuinely separate.
const float BACKFACE_DEPTH_NUDGE = 2e-6;

void main(){
    vec4 normalSample =
    texture(sampler2D(tex_Normal, SharedSampler), fs_UV_VS, charParams.hairParams.w);
    vec4 maskSample =
    texture(sampler2D(tex_Mask, SharedSampler), fs_UV_VS, charParams.hairParams.w);

    // Which UV set the alpha comes from is declared by the material, not
    // guessed from the geometry. Shader key 0x24826489 picks one of two pixel
    // shader permutations that differ by exactly one operand:
    //
    //   PART_HAIR   sample_b r0.z, v2.zwzz, t0.xywz, s0, r0.z   -> UV2
    //   PART_FACE   sample_b r0.z, v2.xyxx, t0.xywz, s0, r0.z   -> UV1
    //
    // Hair proper reads UV2; face parts -- eyelashes, eyebrows -- read UV1.
    // This replaces a heuristic that tested UV2.x against zero, which worked
    // only because eyelash meshes happen to carry UV2.x = 0 and happen to be
    // PART_FACE. Their normal map has alpha of zero down its whole leftmost
    // column, so sampling there discarded them entirely.
    vec2 alphaUV = (charParams.flags.x > 0.5) ? fs_UV2_VS : fs_UV_VS;

    // Alpha, transliterated from hair.shpk:
    //   add  r0.x, -v1.w, l(1.0)
    //   mad  r0.x, cb0[15].x, r0.x, v1.w        vertex alpha blended toward 1
    //   add  r0.z, cb0[16].x + m_MipBias, -4.0  the cutout samples 4 LODs sharper
    //   sample_b r0.z, <uv>, t0.w, s0, r0.z
    //   mad  r0.x, r0.z, r0.x, -cb0[0].w        * blend - threshold
    //   discard_nz (r0.x < 0)
    float vertexAlphaTerm =
    charParams.hairParams.z * (1.0 - fs_Color_VS.a) + fs_Color_VS.a;
    float alphaLod = charParams.hairParams.w - 4.0;
    float outAlpha =
    texture(sampler2D(tex_Normal, SharedSampler), alphaUV, alphaLod).a
    * vertexAlphaTerm;

    // The game's next instruction is a hard discard below the threshold. That
    // is the one line in this shader that is a COMPOSITING decision rather than
    // material evaluation, and it is not optional for the game: a G-buffer
    // stores one surface per pixel, so a deferred pass cannot represent a
    // half-transparent fragment at all. Hair is alpha TESTED there, and the
    // softness comes from temporal accumulation -- which is also why two of its
    // five render targets are motion vectors.
    //
    // This renderer has no TAA, so a hard cutout gives crunchy strand edges;
    // OIT is what replaced that. Discarding the sub-threshold remainder
    // wholesale therefore erased exactly what the OIT pass exists to
    // accumulate, and took eyelashes and eyebrows with it -- their material
    // declares a threshold of 1.0, so nothing at all survived.
    //
    // So the threshold is kept as the split point between the two passes rather
    // than as a cutoff. That is more faithful than what it replaced, not less:
    // the split was a hardcoded 1.0 for every material and is now whatever
    // g_AlphaThreshold each one declares.
    //
    // If TAA ever lands here, the game-exact answer flips back to a hard cutout
    // and this split becomes redundant.

    #ifdef HAIR_CORE
    if (outAlpha < charParams.hairParams.x) discard;

    // Parts of these hair meshes carry the same card twice with opposite
    // winding. Back-face culling used to pick one of each pair; drawing
    // double-sided sends both to the depth test at identical depth, and which
    // one wins comes down to rasterisation order and float noise -- it settles
    // when nothing moves and flickers the moment the camera or an animation
    // does.
    //
    // Nudging back faces fractionally further away breaks the tie the same way
    // every frame, so the front face wins wherever a pair exists and the back
    // face still draws wherever it is the only card there. This costs early-Z
    // for the hair core pass, which is a few thousand fragments.
    gl_FragDepth = gl_FragCoord.z + (gl_FrontFacing ? 0.0 : BACKFACE_DEPTH_NUDGE);
    #endif
    #ifdef OIT_PASS
    if (outAlpha >= charParams.hairParams.x) discard;  // already drawn by the core pass
    if (outAlpha < 0.003) discard;                     // nothing worth accumulating
    #endif

    // --- Albedo, transliterated from hair.shpk ---
    //
    //   sample_b r0.y, <alphaUV>, t0.z          highlight influence, from the
    //   add      r0.y, r0.y, l(-0.015)          SAME uv set as the alpha, not UV1
    //   mul_sat  r0.y, r0.y, l(1.015228)
    //   add/mad  lerp(cb4[2], cb4[3], r0.y)     hair -> highlight
    //   mul      * r1.y                         mask.a squared
    //   mul      * v1.xyz                       vertex colour
    //   mul      * cb0[0].xyz squared           g_DiffuseColor
    //   sqrt     o2.xyz                         G-buffer stores the root; a
    //                                           forward path keeps the value
    float rawInfluence =
    texture(sampler2D(tex_Normal, SharedSampler), alphaUV, charParams.hairParams.w).b;
    float bonusInfluence = clamp((rawInfluence - 0.015) * 1.015228, 0.0, 1.0);

    float lightInfluence = maskSample.a * maskSample.a;

    vec3 hairColor  = palette.colors[1].rgb;
    int  bonusRole  = int(charParams.roles.x + 0.5);
    vec3 bonusColor = (bonusRole <= 0) ? hairColor
    : palette.colors[clamp(bonusRole - 1, 0, 5)].rgb;

    vec3 baseColor = mix(hairColor, bonusColor, bonusInfluence)
    * lightInfluence
    * fs_Color_VS.rgb
    * charParams.diffuseMul.rgb;

    // The specular mask is SQUARED. The same instruction that squares mask.a
    // into the light influence squares mask.r alongside it, and only the second
    // half of that pair had been carried across:
    //
    //   mul r1.xy, r1.xwxx, r1.xwxx          mask.r^2 and mask.a^2
    //   dp3 o1.x, r1.xxxx, l(0.298910, ...)  the specular G-buffer channel
    vec3  specColorMap  = vec3(maskSample.r * maskSample.r);
    float roughCombined = clamp(maskSample.g, 0.0, 1.0);
    vec3  emissive      = charParams.emissiveMul.rgb;

    // --- Shading (unchanged; only its inputs moved to the live path) ---
    vec3 N = normalize(fs_Normal_VS);
    vec3 T = normalize(fs_Tangent_VS);
    vec3 B = normalize(fs_BiTangent_VS);
    T = normalize(T - N * dot(N, T));
    mat3 TBN = mat3(T, B, N);
    // Normal, transliterated. Note the game does NOT rescale xy to [-1,1]: it
    // subtracts 0.5 and leaves the half-length vector, so the implied z uses
    // 0.25 rather than 1.0. g_NormalScale then scales xy only, AFTER z is
    // derived from the unscaled pair -- scaling first would change the implied
    // slope rather than the strength of it.
    //
    //   add  r2.xy, r2.xy, l(-0.5)
    //   dp2  r1.w, r2.xy, r2.xy
    //   mul  r2.xy, r2.xy, cb0[11].yyyy
    //   add  r1.w, -r1.w, l(0.25)
    //   max  r1.w, r1.w, l(0.000001)
    //   sqrt r2.z, r1.w
    vec2 rawNXY = normalSample.xy - 0.5;
    float nz = sqrt(max(0.25 - dot(rawNXY, rawNXY), 0.000001));
    vec3 n_ts = normalize(vec3(rawNXY * charParams.hairParams.y, nz));
    N = normalize(TBN * n_ts);

    vec3 V = normalize(-fs_Position_VS);
    vec3 L = normalize(u_LightDirVS.xyz);
    vec3 H = normalize(L + V);
    // Two-sided lighting. Hair draws with culling off, so a card can be seen
    // from either side, and its normal only describes one of them.
    //
    // Flipping the normal on back faces is the obvious fix and the wrong one:
    // gl_FrontFacing is constant per primitive, so on a curved shell -- where
    // neighbouring triangles face opposite ways -- it makes shading jump at
    // every triangle edge and the hair breaks into hard-edged patches. Taking
    // the magnitude instead lights both sides identically and stays continuous
    // straight across the facing boundary.
    float NdotL = abs(dot(N,L));
    float NdotH = abs(dot(N,H));

    float roughHair     = max(roughCombined, 0.60);
    float shininessHair = mix(64.0, 128.0, clamp(1.0 - roughHair, 0.0, 1.0));
    float specBP        = pow(NdotH, shininessHair);
    vec3  specularTerm  = specBP * specColorMap * 0.02;

    vec3 diffuseTerm = NdotL * baseColor;
    vec3 ambient     = AMBIENT_LIGHT_COLOR * baseColor;

    vec3 lightingLinear = ambient + (diffuseTerm * LIGHT_COLOR) + (specularTerm * LIGHT_COLOR) + emissive;

    // Tone map + gamma (identical to the standard shader). The accumulation
    // deliberately happens on the encoded color: every pass in this renderer
    // blends in gamma space on a UNorm target, and mixing spaces would make
    // the composited fringes visibly darker than the core they extend.
    float maxWhite = 2.5;
    vec3 conv = lightingLinear * (1.0 + (lightingLinear / vec3(maxWhite * maxWhite)));
    vec3 toneMapped = conv / (1.0 + lightingLinear);
    bvec3 cutoff = lessThan(toneMapped, vec3(0.0031308));
    vec3 higher = vec3(1.055) * pow(toneMapped, vec3(1.0/2.4)) - vec3(0.055);
    vec3 lower  = toneMapped * vec3(12.92);
    vec3 finalSRGB = mix(higher, lower, cutoff);

    #ifdef HAIR_CORE
    fsout_Color = vec4(finalSRGB, 1.0);
    #endif
    #ifdef OIT_PASS
    // Depth-based weight (McGuire & Bavoil eq. 10 variant). Nearer fragments
    // and more opaque fragments dominate the average; gl_FragCoord.z is [0,1].
    float w = clamp(
            pow(min(1.0, outAlpha * 10.0) + 0.01, 3.0) * 1e8 *
            pow(1.0 - gl_FragCoord.z * 0.9, 3.0),
            1e-2, 3e3);

    fsout_Accum = vec4(finalSRGB * outAlpha, outAlpha) * w;
    fsout_Revealage = outAlpha;
    #endif
}
