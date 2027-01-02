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
// The pack draws more than the hair on a head: eyebrows, eyelashes and tails are
// hair.shpk materials too. What tells them apart to the light is g_ShaderID --
// 3 on head hair, which the game's lighting table lights with its strand model,
// and 2 on the rest, which it lights like any other surface.
//
// Weighted Blended OIT reference: McGuire & Bavoil, JCGT 2013.

layout(location = 0) in vec3 fs_Position_VS;
layout(location = 1) in vec2 fs_UV_VS;
layout(location = 2) in vec2 fs_UV2_VS;
layout(location = 3) in vec3 fs_Normal_VS;
layout(location = 4) in vec3 fs_Tangent_VS;
layout(location = 5) in vec3 fs_BiTangent_VS;
layout(location = 6) in vec4 fs_Color_VS;
layout(location = 7) in vec3 fs_Flow_VS;

// Hair has no diffuse texture in the game data at all -- only a normal and a
// mask -- and hair.shpk samples no tile arrays, so those bindings of the shared
// layout are present and unread.
//   tex_Normal   b: highlight influence, a: alpha
//   tex_Mask     r: specular, g: roughness, b: thickness, a: light
#include "scene.glsl"
#include "lighting.glsl"
#include "scenelight.glsl"
#include "charparams.glsl"

#ifdef OIT_PASS
layout(location = 0) out vec4 fsout_Accum;
layout(location = 1) out float fsout_Revealage;
#else
layout(location = 0) out vec4 fsout_Color;
#endif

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
    // winding. A material that hides its back faces has one of each pair
    // culled; one that does not sends both to the depth test at identical
    // depth, and which one wins comes down to rasterisation order and float
    // noise -- it settles when nothing moves and flickers the moment the
    // camera or an animation does.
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

    vec3 albedo = mix(hairColor, bonusColor, bonusInfluence)
    * lightInfluence
    * fs_Color_VS.rgb;

    // --- Face paint, on the face's own strands ---
    //
    // The face variant -- brows and lashes, which read their alpha from UV1
    // -- reads the face paint where skin does and carries the strands under
    // it to the paint's colour. Where the paint is heavy they stop being lit
    // by their own row of the lighting table and take row 0, and the paint
    // thins them to light from behind as well:
    //
    //   mad r2.x, cb5[2].w, v2.z, cb5[3].w ; mov r2.y, v2.w
    //   sample_indexable r1.y, r2.xyxx, t2.yxzw, s1      the paint's red
    //   mul r1.z, r1.y, cb4[0].w                         * g_DecalColor.a
    //   mad r1.y, -cb4[0].w, r1.y, l(1.0) ; mul o1.z, r1.y, <mask.b>
    //   ge r1.y, r1.z, l(0.75) ; movc o0.w, r1.y, l(0.125490), <g_ShaderID + 32>
    //   mad r1.xyz, r1.zzzz, <paint colour - albedo>, <albedo>
    //
    // (cb5 is g_CustomizeParameter here and cb4 g_DecalColor.) As on skin,
    // UV that falls off the paint texture reads none of it.
    float paint = 0.0;
    if (charParams.flags.x < 0.5){
        vec2 paintUV = vec2(palette.colors[8].x * fs_UV2_VS.x + palette.colors[8].y, fs_UV2_VS.y);
        if (all(greaterThanEqual(paintUV, vec2(0.0))) && all(lessThanEqual(paintUV, vec2(1.0)))){
            paint = clamp(texture(sampler2D(tex_Decal, SharedSampler), paintUV).r * palette.colors[7].a, 0.0, 1.0);
        }
    }
    albedo = mix(albedo, palette.colors[7].rgb, paint) * charParams.diffuseMul.rgb;

    // --- The rest of what hair.shpk writes to the G-buffer ---
    //
    // The specular channel is the mask's red SQUARED; roughness and thickness
    // are its green and blue as they stand:
    //
    //   mul r1.xy, r1.xwxx, r1.xwxx          mask.r^2 and mask.a^2
    //   dp3 o1.x, r1.xxxx, l(0.298910, ...)
    //   mov o1.yz, r1.yyzy
    float specularMask = maskSample.r * maskSample.r;

    // The three basis vectors are normalised and used as they come
    vec3 Ngeo = normalize(fs_Normal_VS);
    vec3 T = normalize(fs_Tangent_VS);
    vec3 B = normalize(fs_BiTangent_VS);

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
    vec3 N = normalize(mat3(T, B, Ngeo) * n_ts);

    // The fifth target is which way the strand runs: the model's flow
    // direction laid flat on the surface, and the normal itself where the mesh
    // has no flow to give.
    //
    //   two cross products of the normal with v7, normalised
    //   dp3 r0.y, v7, v7 ; ge r0.y, l(0.0), r0.y ; movc <normal>, <that>
    vec3 strand = N;
    if (dot(fs_Flow_VS, fs_Flow_VS) > 0.0){
        vec3 along = fs_Flow_VS - N * dot(N, fs_Flow_VS);
        if (dot(along, along) > 1e-10) strand = normalize(along);
    }

    // --- The light pass ---
    //
    // A card seen from behind is lit by the normal it was given, like one seen
    // from the front: no pixel shader in hair.shpk reads which way a face is
    // turned.
    vec3 V = normalize(-fs_Position_VS);
    vec3 L = normalize(u_LightDirVS.xyz);

    ShaderType type = shaderType((paint >= 0.75) ? 0 : int(charParams.misc.w + 0.5));

    LitSurface surface;
    surface.N         = N;
    surface.V         = V;
    surface.albedo    = albedo;
    surface.specular  = specularMask;
    surface.roughness = clamp(maskSample.g, 0.0, 1.0);
    surface.channelZ  = maskSample.b * (1.0 - paint);
    surface.strand    = strand;

    // The light pass, then the composite's camera light over it
    // (scenelight.glsl; both are the app's light in a neutral mode)
    LightBuffers light = sceneDirect(type, surface, fs_Position_VS, L);
    LightBuffers camera = cameraLight(type, surface, fs_Position_VS, false);
    vec3 lightDiffuse  = light.diffuse + camera.diffuse;
    vec3 lightSpecular = light.specular + camera.specular;

    // --- The composite, as hair.shpk's second pass makes it ---
    //
    // The diffuse colour is the albedo with the material's sheen, lit by the
    // diffuse light and six tenths of the ambient:
    //
    //   mad r4.xyz, <ambient>, l(0.6, 0.6, 0.6, 0), <diffuse light>
    //
    // and everything specular -- the light's and the surroundings' -- is scaled
    // by the specular mask and by how light the hair itself is, so a pale head
    // shines more than a dark one:
    //
    //   mad r0.y, lum(albedo), l(2.0), l(1.0)
    //   mul r0.x, r0.y, <mask.r squared>
    float metalness = metalnessOf(type, surface.channelZ);
    vec3  F0 = mix(vec3(0.04), albedo, metalness);
    vec3  around = surroundings(F0, surface.roughness, N, V, lightDiffuse);

    vec3  irradiance = sceneAmbient(N) * AMBIENT_GEAR + lightDiffuse;
    vec3  colour = (albedo + sheenOf(albedo, charParams.sheen.xyz, N, V)) * (1.0 - metalness);
    float shine  = specularMask * (1.0 + 2.0 * luminance(albedo));

    // The scene holds the square root of light, as the game's does, and is
    // tone mapped once, when it is resolved (encoding.glsl, resolve.frag). The
    // fringes are accumulated in that encoding too, which is the one the
    // game's own blended pass mixes them in.
    vec3 lit = toScene(irradiance * colour + (lightSpecular + around) * shine);

    #ifdef HAIR_CORE
    fsout_Color = vec4(lit, 1.0);
    #endif
    #ifdef OIT_PASS
    // Depth-based weight (McGuire & Bavoil eq. 10 variant). Nearer fragments
    // and more opaque fragments dominate the average; gl_FragCoord.z is [0,1].
    float w = clamp(
            pow(min(1.0, outAlpha * 10.0) + 0.01, 3.0) * 1e8 *
            pow(1.0 - gl_FragCoord.z * 0.9, 3.0),
            1e-2, 3e3);

    fsout_Accum = vec4(lit * outAlpha, outAlpha) * w;
    fsout_Revealage = outAlpha;
    #endif
}
