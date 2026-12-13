#version 450

// Live shading for the character-colour material families: skin, iris and
// tattoo. These have no colorset. What the CPU bake did for them was composite
// the player's chosen colours into the diffuse map, texel by texel, and that is
// all this shader does instead -- with the colours arriving as uniforms.
//
// The consequence worth the work: changing skin, hair or eye colour is a write
// to one shared uniform buffer. Nothing rebuilds, nothing re-uploads.
//
// The maths below is a transcription of the corresponding branches of the
// framework's ModelTexture.GetShaderMapper, followed by the same lighting the
// baked path applies. It is deliberately faithful rather than improved: any
// difference from the baked output is a porting bug, not a choice.
//
// Which family runs is fixed at pipeline creation, as in character_live.frag.

layout(constant_id = 0) const int SHADER_PACK = 2;

const int PACK_IRIS   = 1;
const int PACK_SKIN   = 2;
const int PACK_TATTOO = 4;

layout(location = 0) in vec3 fs_Position_VS;
layout(location = 1) in vec2 fs_UV_VS;
// skin.shpk tiles its detail against UV2, not UV1
layout(location = 2) in vec2 fs_UV2_VS;
layout(location = 3) in vec3 fs_Normal_VS;
layout(location = 4) in vec3 fs_Tangent_VS;
layout(location = 5) in vec3 fs_BiTangent_VS;
// Iris selects between the left and right eye colour with COLOR.xy
layout(location = 6) in vec4 fs_Color_VS;

// Raw game textures. Skin and iris carry a diffuse; tattoo does not.
layout(set = 1, binding = 0) uniform texture2D tex_Diffuse;
layout(set = 1, binding = 1) uniform texture2D tex_Normal;
layout(set = 1, binding = 2) uniform texture2D tex_Mask;
// The shared 64-layer tile arrays, which skin samples exactly as gear does
layout(set = 1, binding = 3) uniform texture2DArray tex_TileNorm;
layout(set = 1, binding = 4) uniform texture2DArray tex_TileOrb;
layout(set = 1, binding = 5) uniform sampler SharedSampler;

layout(set = 1, binding = 6) uniform CharParams {
    vec4 diffuseMul;    // material's diffuse colour constant, linearised
    vec4 emissiveMul;   // material's emissive colour constant, linearised
    vec4 secondary;     // iris: the sclera colour constant, linearised
// x: alpha multiplier, y: allow translucency, z: has diffuse, w: metalness const
    vec4 misc;
// x: bonus colour role, y: bonus blends (1) or replaces (0),
// z: second bonus role, w: is hrothgar
    vec4 roles;
// x: hair reads its alpha from UV2 rather than UV1 (unused by these packs)
// y: skin's lip roughness multiplier, 0x3632401A (cb0[3].w)
    vec4 flags;
// Shared with hair.frag, which declares the same buffer up to here:
// x g_AlphaThreshold 0x29AC0223, y g_NormalScale 0xB5545FBB,
// z vertex alpha blend 0xAD94E254, w LOD bias 0x39551220
    vec4 hairParams;
// iris.shpk constants, by their real ids. See the iris block in main().
// x iris size 0x37DEA328 (cb0[12].w), yz limbal ring inner/outer radius
// 0xE18398AE (cb0[7].zw), w option-colour influence 0x29253809 (cb0[13].w)
    vec4 irisA;
// xy ring edge softness 0x5B608CFE (cb0[8].xy),
// zw sclera skin-tint range 0x1A60F60E (cb0[8].zw)
    vec4 irisB;
// xyz limbal ring colour override 0x58DE06E2 (cb0[5].xyz), squared;
// all-zero means "unset", which is what selects the option colour instead.
// w left/right ring strength blend 0x285F72D2 (cb0[13].y)
    vec4 irisRing;
// skin.shpk's tile detail: xy scale 0x2E60B071 (cb0[7].xy),
// zw unused
    vec4 tileA;
// x layer index 0x4255F2F4 (cb0[10].z), y strength 0x12C6AC9F (cb0[10].w),
// z LOD bias 0x6421DD30 (cb0[19].x)
    vec4 tileB;
} charParams;

// The player's palette, shared by every character material and rewritten in
// place when a colour changes. Roles index into it; a role of 0 means the
// material does not use a bonus colour at all.
// skin.shpk's g_SamplerDecal: the face paint, bound on the face's skin and
// blank black on every other material
layout(set = 1, binding = 7) uniform texture2D tex_Decal;

layout(set = 3, binding = 0) uniform CharacterPalette {
    vec4 colors[9];     // 0 skin, 1 hair, 2 highlight, 3 eye(left), 4 lip,
// 5 m_OptionColor0, 6 eye(right),
// 7 face paint colour (g_DecalColor, strength in a),
// 8 face paint U scale and offset in xy
//
// Slot 5 is one value the game presents under different
// names per race -- a limbal ring on Au Ra, an ear clasp
// on Elezen, facial markings otherwise. iris.shpk and
// charactertattoo.shpk both read it.
} palette;

// What the eyelid shadow pass left for this frame (occlusion.frag): x and y
// the two factors, and the depth they were drawn at. Cleared to one and to the
// far plane, so a pixel no shadow touched reads as no change.
layout(set = 4, binding = 0) uniform texture2D tex_Occlusion;
layout(set = 4, binding = 1) uniform texture2D tex_OcclusionDepth;
layout(set = 4, binding = 2) uniform sampler OcclusionSampler;

layout(location = 0) out vec4 fsout_Color;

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

// ModelTexture's shared tuning constants. These are the framework's inventions
// rather than the game's, so each one is a candidate for removal as its pack is
// transliterated -- EYE_SPECULAR went that way when iris turned out to read a
// real material constant. METAL_MULTIPLIER and SKIN_SPEC_MUL were already
// declared and never used.
const float METAL_FLOOR      = 0.1;
const vec3  BODY_FUR_MUL     = vec3(0.4);

vec3 fresnelSchlick(float cosTheta, vec3 F0){ return F0 + (1.0 - F0) * pow(1.0 - cosTheta, 5.0); }

vec3 toneMapGamma(vec3 lightingLinear){
    float maxWhite = 2.5;
    vec3 conv = lightingLinear * (1.0 + (lightingLinear / vec3(maxWhite * maxWhite)));
    vec3 toneMapped = conv / (1.0 + lightingLinear);

    bvec3 cutoff = lessThan(toneMapped, vec3(0.0031308));
    vec3 higher = vec3(1.055) * pow(toneMapped, vec3(1.0 / 2.4)) - vec3(0.055);
    vec3 lower  = toneMapped * vec3(12.92);
    return mix(higher, lower, cutoff);
}

// Soft light, which is how skin composes roughness against the tile orb --
// the same construction character.shpk uses.
float softLight(float base, float top){
    return (top <= 0.5)
    ? 2.0 * base * top + base * base * (1.0 - 2.0 * top)
    : 2.0 * base * (1.0 - top) + sqrt(base) * (2.0 * top - 1.0);
}


vec4 roleColor(float role){
    int r = int(role + 0.5);
    return (r <= 0) ? vec4(1.0) : palette.colors[clamp(r - 1, 0, 5)];
}

void main(){
    // The game's view-space basis, normalized and NOT orthogonalized. Iris uses
    // it before its texture samples, because the UV it reads the diffuse at
    // depends on the geometric normal.
    vec3 Ng = normalize(fs_Normal_VS);
    vec3 Tg = normalize(fs_Tangent_VS);
    vec3 Bg = normalize(fs_BiTangent_VS);
    vec3 V  = normalize(-fs_Position_VS);

    // Every pack but iris reads all three maps at the mesh UV. Iris warps them,
    // and reads its diffuse through a refraction offset that needs the mask
    // first, so the samples are staged rather than taken together.
    vec2 normalUV  = fs_UV_VS;
    vec2 maskUV    = fs_UV_VS;
    vec2 diffuseUV = fs_UV_VS;

    // Skin's tile detail, shared with the normal construction below. Neutral
    // defaults mean every other pack falls through it unchanged.
    vec3  skinTileNormal = vec3(0.0, 0.0, 1.0);
    float skinTileAlbedo = 1.0;

    // Iris state shared between the UV warp and the shading below
    vec2  irisXY     = vec2(0.0);   // iris-relative, radius 1 at the rim
    float ringRadius = 0.0;         // radius in UV units, for the limbal ring
    bool  insideIris = false;

    if (SHADER_PACK == PACK_IRIS){
        // --- Pupil dilation, transliterated from iris.shpk pixel shader 6 ---
        //
        // m_IrisParam[eye] is an INSTANCE parameter the game animates -- pupils
        // widen and narrow with scene brightness. A previewer has no such
        // animation, and (1,1,1) is the identity: every branch below reduces to
        // the plain UV, which is worth knowing because it makes a regression
        // here immediately separable from the shading that follows.
        //
        //   r0.zw = dir * irisParam.xy / irisSize
        //   r0.xy = (uv - 0.5) * irisParam.xy / irisSize
        //   inside : pow(r, irisParam.z) * normalize * irisSize
        //   outside: ((r - 1) * 0.5 / |dirHalf| + irisSize) * normalize
        vec3  irisParam = vec3(1.0);
        float irisSize  = charParams.irisA.x;

        vec2  c    = fs_UV_VS - 0.5;
        vec2  dir  = c / max(length(c), 0.00001);
        vec2  s    = irisParam.xy / irisSize;
        vec2  cS   = c * s;
        float r    = length(cS);
        vec2  nDir = cS / max(r, 0.00001);

        float outer = (r - 1.0) * 0.5 / max(length(dir * s * 0.5), 0.00001) + irisSize;
        insideIris  = r < 1.0;
        vec2 warped = insideIris ? (pow(r, irisParam.z) * nDir * irisSize)
        : (outer * nDir);

        // The normal is read at the UNwarped position scaled by the iris param,
        // not at the dilated one -- the cornea surface does not move when the
        // pupil does. Its radius is also what the limbal ring is measured in.
        vec2 ringVec = cS * irisSize;
        normalUV   = ringVec + 0.5;
        ringRadius = length(ringVec);

        maskUV    = warped + 0.5;
        diffuseUV = maskUV;
        irisXY    = warped / irisSize;
    }

    float lodBias = charParams.hairParams.w;
    vec4 normalSample = texture(sampler2D(tex_Normal, SharedSampler), normalUV, lodBias);
    vec4 maskSample   = texture(sampler2D(tex_Mask,   SharedSampler), maskUV,   lodBias);

    if (SHADER_PACK == PACK_IRIS){
        // --- Cornea refraction, the parallax that gives the eye depth ---
        //
        // The game refracts the view direction through the GEOMETRIC normal at
        // eta = 0.750180 = 1/1.333 -- water, which is what the front of an eye
        // is -- and walks the refracted ray to displace the iris lookup:
        //
        //   mad r0.z, -r4.z, r4.z, l(1.0)
        //   mad r0.z, -r0.z, l(0.562770), l(1.000000)      1 - eta^2(1 - N.z^2)
        //   mad r0.w, r4.z, l(-0.750180), r0.w
        //   mad r4.xyz, -r0.wwww, r4.xyzx, l(0,0,-0.750180,0)
        //
        // That is refract() with an incident of (0,0,-1), which only makes
        // sense in view space -- and confirms the basis these varyings carry.
        const float ETA = 0.750180;
        float k = 1.0 - ETA * ETA * (1.0 - Ng.z * Ng.z);
        vec3 refracted = vec3(0.0);
        if (k >= 0.0){
            refracted = vec3(0.0, 0.0, -ETA) - (sqrt(k) - ETA * Ng.z) * Ng;
        }

        // Depth is the mask's blue channel faded out toward the rim, scaled by
        // how obliquely the eye is being viewed, then divided by how much of
        // the refracted ray points into the surface.
        // The game normalizes this with a bare rsq, which is inf where the
        // tangent frame has no z extent at all. On a sphere that is a single
        // point rather than a region, but a NaN here would paint a fragment
        // black, so the reciprocal is floored instead.
        vec2  edgeVec = vec2(-Tg.z, Bg.z);
        vec2  edgeDir = edgeVec / max(length(edgeVec), 0.00001);
        float edge    = 1.0 - clamp(dot(edgeDir, irisXY), 0.0, 1.0);
        float depth   = maskSample.b * (1.0 - dot(irisXY, irisXY));
        float amount  = edge * depth * 0.1 / max(dot(refracted, -V), 0.00001);

        vec3 off = refracted * amount;
        vec2 shifted = irisXY + vec2(dot(Tg, off), dot(-Bg, off)) / charParams.irisA.x;

        //   mad_sat r1.xy, r1.xy, l(0.5), l(0.5)
        //   add/mul/mad back into UV space -- the saturate is a rim guard
        vec2 uvR = clamp(shifted * 0.5 + 0.5, 0.0, 1.0);
        uvR = (uvR - 0.5) * charParams.irisA.x * 2.0 + 0.5;
        if (insideIris) diffuseUV = uvR;
    }

    vec4 diffuseSample = vec4(1.0);
    if (charParams.misc.z > 0.5){
        diffuseSample = texture(sampler2D(tex_Diffuse, SharedSampler), diffuseUV, lodBias);
    }

    vec3  diffuse   = diffuseSample.rgb;
    float alpha     = diffuseSample.a;
    vec3  specular  = vec3(1.0);
    vec3  emissive  = vec3(0.0);
    float roughness = 0.0;
    float metalness = 0.0;
    float occlusion = 1.0;

    // ===== SKIN =====
    if (SHADER_PACK == PACK_SKIN){
        metalness = charParams.misc.w;

        // Transliterated from skin.shpk. cb5 is g_CustomizeParameter, so
        // cb5[0].xyz is the skin colour and cb5[1].xyz the lip colour:
        //
        //   sample_b r4.xyz, v2.xyxx, t1 (diffuse)
        //   mul  r4.xyz, r4.xyzx, r4.xyzx           diffuse SQUARED
        //   add  r7.xyzw, cb5[0].wxyz, l(-1,...)
        //   mad  r7.xyz, r5.zzzz, r7.yzwy, l(1,1,1) 1 + normal.b * (skin - 1)
        //   mul  r0.xyz, r7.xyzx, r4.xyzx
        //   mul  r3.w, r5.w, cb5[1].w               normal.a * lip strength
        //   mad  r0.xyz, r3.wwww, ..., r0.xyzx      lerp toward lip colour
        //   mul  r2.xyz, cb0[0].xyzx, cb0[0].xyzx   g_DiffuseColor squared
        //
        // The square on the diffuse is the piece that was missing: the texture
        // is sRGB and the game linearises it before anything else touches it.
        diffuse = diffuse * diffuse;

        float skinInfluence = normalSample.b;
        diffuse *= mix(vec3(1.0), palette.colors[0].rgb, skinInfluence);

        float bonusInfluence = normalSample.a;

        // The lip term is normal.a scaled by the lip colour's OWN alpha, and it
        // does more than tint: it also smooths. Both uses take the same value.
        //
        //   mul r3.w, r5.w, cb5[1].w                normal.a * m_LipColor.w
        //   add r0.z, cb0[3].w, l(-1.000000)
        //   mad r0.z, r3.w, r0.z, l(1.000000)       mix(1, cb0[3].w, that)
        //   mul r0.z, r0.z, r3.y                    * mask.g
        float lipTerm = bonusInfluence * roleColor(charParams.roles.x).a;

        // Specular is the mask's red modulated by VERTEX COLOUR BLUE, which was
        // going nowhere:
        //
        //   mul r0.x, r3.x, v1.z
        //   dp3 o1.x, r0.xxxx, l(0.298910, 0.586610, 0.114480, 0.000000)
        //
        // (The tile orb's alpha multiplies in here too; that arrives with the
        // tile path.)
        // --- Tile detail, transliterated from skin.shpk ---
        //
        // The framework's bake had no tile evaluation at all, which is why skin
        // has never had micro detail. The game tiles against UV2:
        //
        //   min      r0.w, cb0[7].y, cb0[7].x
        //   mul      r0.w, r0.w, l(0.007812)         / 128
        //   log/max/add cb0[19].x                    LOD from the scale alone
        //   round_z  r2.z, cb0[10].z                 layer index
        //   mul      r2.xy, v2.zwzz, cb0[7].xyxx     tileUV = UV2 * scale
        //   sample_b r3.xy, r2.xyzx, t6, s2, r0.w
        //   sample_b r2.xyzw, r2.xyzx, t5, s2, r0.w
        //   add      r2.xyzw, r2.xyzw, l(-1, -0.5, -1, -1)
        vec2  tileScale = charParams.tileA.xy;
        vec2  tileUV    = fs_UV2_VS * tileScale;
        float tileLayer = clamp(trunc(charParams.tileB.x), 0.0, 63.0);

        // The LOD comes from the tiling scale, not the fragment footprint. As
        // in the gear shader, the game then lets the hardware supply the base
        // LOD; scaling stable derivatives by 2^bias applies the same bias
        // without differencing a UV that jumps at material boundaries.
        float tileBias = max(log2(min(tileScale.x, tileScale.y) * 0.0078125), 0.0)
        + charParams.tileB.z;
        float tGrow = exp2(tileBias);
        vec2  tdx = dFdx(fs_UV2_VS) * tileScale * tGrow;
        vec2  tdy = dFdy(fs_UV2_VS) * tileScale * tGrow;

        vec2 tileN = textureGrad(sampler2DArray(tex_TileNorm, SharedSampler),
                vec3(tileUV, tileLayer), tdx, tdy).xy - 0.5;
        vec4 tileOrb = textureGrad(sampler2DArray(tex_TileOrb, SharedSampler),
                vec3(tileUV, tileLayer), tdx, tdy);

        // Strength is the normal's blue -- the same channel that drives the skin
        // colour blend -- scaled by a constant and by vertex alpha:
        //
        //   mul r1.w, r5.z, cb0[10].w
        //   mul r1.w, r1.w, v1.w
        float tileStrength =
        clamp(skinInfluence * charParams.tileB.y * fs_Color_VS.a, 0.0, 1.0);

        tileOrb = mix(vec4(1.0, 0.5, 1.0, 1.0), tileOrb, tileStrength);

        // xy scaled by the strength after z is derived against 0.25, so zero
        // strength yields a flat detail normal and the blend is a no-op
        float tnz = sqrt(max(0.25 - dot(tileN, tileN), 0.000001));
        skinTileNormal = normalize(vec3(tileN * tileStrength, tnz));

        // Skin multiplies albedo by the orb's B and specular by its A, the same
        // pair character.shpk uses. The albedo term is applied after the lip
        // and fur blends, which is where the game puts it.
        skinTileAlbedo = tileOrb.b;

        specular = vec3(maskSample.r * fs_Color_VS.b * tileOrb.a);
        roughness = softLight(
                clamp(maskSample.g * mix(1.0, charParams.flags.y, lipTerm), 0.0, 1.0),
                tileOrb.g);

        vec4 bonus = roleColor(charParams.roles.x);
        if (charParams.roles.x > 0.5){
            if (charParams.roles.y > 0.5){
                // Blend mode: lips. The game scales the influence by the bonus
                // colour's own alpha, which is cb5[1].w.
                diffuse = mix(diffuse, bonus.rgb, lipTerm);
            } else {
                // Replace mode: hrothgar fur, optionally two-toned
                vec3 furColor = bonus.rgb;
                if (charParams.roles.z > 0.5){
                    furColor = mix(furColor, roleColor(charParams.roles.z).rgb, maskSample.a);
                }
                furColor *= BODY_FUR_MUL;
                float delta = clamp(bonusInfluence - skinInfluence, 0.0, 1.0);
                diffuse = mix(diffuse, furColor, delta);
            }
        }

        // The roughness and metalness reshaping of specular that the mapper does
        // here lives inside `if (!GeneratePbrMaps)`, and the app bakes with
        // pbrMaps = true (GetTextures calls GetModelMaps(mat, true, colors)).
        // So specular stays the raw mask, and the metalness merge never runs.

        //   mul r2.xyw, r2.zzzz, r0.xyxz    albedo *= orb.B, after the blends
        diffuse *= skinTileAlbedo;

        // Face paint, straight after, and before the material's own colour:
        //
        //   mad r3.x, cb5[2].w, v2.z, cb5[3].w      u = scale * uv2.x + offset
        //   mov r3.y, v2.w
        //   sample r0.w, r3.xyxx, t4.yzwx, s1       the paint's red
        //   mul r0.w, r0.w, cb4[0].w                * g_DecalColor.a
        //   mad r0.xyz, r0.wwww, r0.xyzx, r2.xywx   albedo -> g_DecalColor.rgb
        //
        // Parts that are not meant to take paint park their second UV set at
        // (-1, 2), well off the texture; reading nothing outside it keeps the
        // wrapping sampler from finding paint there.
        vec2 paintUV = vec2(palette.colors[8].x * fs_UV2_VS.x + palette.colors[8].y, fs_UV2_VS.y);
        if (all(greaterThanEqual(paintUV, vec2(0.0))) && all(lessThanEqual(paintUV, vec2(1.0)))){
            float paint = texture(sampler2D(tex_Decal, SharedSampler), paintUV).r * palette.colors[7].a;
            diffuse = mix(diffuse, palette.colors[7].rgb, clamp(paint, 0.0, 1.0));
        }

        // g_DiffuseColor, already squared when the constant was read
        diffuse *= charParams.diffuseMul.rgb;

        alpha = clamp(alpha * charParams.misc.x, 0.0, 1.0);
        if (charParams.misc.y < 0.5) alpha = (alpha < 1.0) ? 0.0 : 1.0;
        // Hrothgar skin is always opaque; its fur mask would otherwise cut holes
        if (charParams.roles.w > 0.5) alpha = 1.0;

        emissive = charParams.emissiveMul.rgb;
    }
    // ===== IRIS =====
    // Transliterated from iris.shpk pixel shader 6 -- the G-buffer shader this
    // pack's materials resolve to. mt_c0101f0001_iri_a declares one shader key,
    // 0x63030C80 = EFDEA8F6; constraining node slot 13 to it leaves 16
    // candidates (6 7 9 10 22 23 25 26 ...), which are the same algorithm
    // compiled for four render contexts times the two G-buffer passes.
    else if (SHADER_PACK == PACK_IRIS){
        // The diffuse is sRGB and the game linearises it by hand, exactly as
        // skin does. The texture is uploaded raw so the hardware does not do it
        // a second time -- see LinearizeDiffuseInShader.
        diffuse = diffuse * diffuse;

        // Left and right eye colours, chosen per vertex. The game keeps them
        // apart as m_LeftColor / m_RightColor and the eye mesh carries the
        // selector in COLOR.xy -- measured: exactly two values on the mesh,
        // (1,0,0) and (0,1,0). The same attribute also indexes m_IrisParam.
        // With heterochromia off both slots hold the same colour and the blend
        // collapses to it.
        vec4 leftColor  = palette.colors[3];
        vec4 rightColor = palette.colors[6];

        //   add r1.x, -cb4[4].w, cb4[5].w
        //   mad r1.x, cb0[13].y, r1.x, cb4[4].w
        //   mul r3.w, r1.x, v1.y
        //   mul r3.xyz, v1.yyyy, cb4[5].xyzx
        //   mad r3.xyzw, cb4[4].xyzw, v1.xxxx, r3.xyzw
        float ringAlphaR = mix(leftColor.a, rightColor.a, charParams.irisRing.w);
        vec3  eyeRGB     = leftColor.rgb * fs_Color_VS.x + rightColor.rgb * fs_Color_VS.y;
        float ringAlpha  = leftColor.a * fs_Color_VS.x + ringAlphaR * fs_Color_VS.y;

        // m_OptionColor0 -- the ring's colour, and the target of the mask.r
        // blend below. charactertattoo.shpk reads the same slot for its
        // markings, so this is one colour in the game rather than two.
        vec3 optionColor = palette.colors[5].rgb;

        //   mul r0.w, r2.x, cb0[13].w        mask.r * option influence
        //   add/mad r1.xyw                   lerp(eye, option, that)
        vec3 irisRGB = mix(eyeRGB, optionColor, maskSample.r * charParams.irisA.w);

        // The sclera is the material's own colour constant, tinted toward the
        // player's skin colour by how bright that skin is:
        //
        //   dp3 r0.w, cb4[0].xyzx, l(0.298910, 0.586610, 0.114480, 0)
        //   add r2.x, -cb0[8].z, cb0[8].w
        //   mad r0.w, r0.w, r2.x, cb0[8].z
        //   mad r2.xyw, r0.wwww, cb4[0].xyz - 1, l(1,1,0,1)
        //   mul r3.xyz, cb0[2].xyzx, cb0[2].xyzx      the constant, SQUARED
        const vec3 LUMA = vec3(0.298910, 0.586610, 0.114480);
        float skinLum  = dot(palette.colors[0].rgb, LUMA);
        float tintT    = mix(charParams.irisB.z, charParams.irisB.w, skinLum);
        vec3  skinTint = mix(vec3(1.0), palette.colors[0].rgb, tintT);
        vec3  sclera   = charParams.secondary.rgb * skinTint;

        // mask.b is the iris/sclera mask -- the same channel the refraction
        // above reads as depth
        vec3 blended = mix(sclera, irisRGB, maskSample.b);
        vec3 albedo  = diffuse * blended;

        // --- Limbal ring ---
        //
        // A soft annulus at the outer edge of the iris. Its colour is the
        // material's override constant where that is set, and m_OptionColor0
        // where it is not:
        //
        //   dp3 r0.w, cb0[5].xyzx, l(1,1,1,0)
        //   lt  r0.w, l(0.000000), r0.w
        //   mad r3.xyz, r0.wwww, cb0[5]^2 - cb4[6], cb4[6].xyzx
        float overrideSet = (dot(charParams.irisRing.rgb, vec3(1.0)) > 0.0) ? 1.0 : 0.0;
        vec3  ringColor   = mix(optionColor, charParams.irisRing.rgb, overrideSet);

        float ringCentre = (charParams.irisA.y + charParams.irisA.z) * 0.5;
        float ringHalf   = (charParams.irisA.z - charParams.irisA.y) * 0.5;
        vec2  soft       = charParams.irisB.xy + 0.000001;
        float d          = ringRadius - ringCentre;
        float band = (d < 0.0) ? clamp((d + ringHalf + soft.x) / soft.x, 0.0, 1.0)
        : clamp((ringHalf + soft.y - d) / soft.y, 0.0, 1.0);

        //   mad r0.w, r0.w, 1 - band^2, band^2
        //   mul r0.w, r0.w, max(overrideSet, ringAlpha)
        //   mul r0.w, band^2, r0.w
        //
        // So the ring's strength is the eye colour's ALPHA, which is what that
        // channel means in m_LeftColor / m_RightColor. This app has no limbal
        // ring data, so toPalette holds that alpha at zero and the ring is off;
        // the machinery is here for when it is not.
        float band2   = band * band;
        float ringMix = mix(band2, 1.0, overrideSet) * max(overrideSet, ringAlpha) * band2;

        // The G-buffer stores sqrt(albedo) and the lighting pass squares it
        // back; a forward path keeps the value.
        diffuse = mix(albedo, ringColor, ringMix);

        // g_DiffuseColor is not read by this shader at all -- unlike skin and
        // hair, which both multiply by it. The multiply that used to be here
        // came from the framework's mapper, not from the game's shader.
        //
        // Nor is there an emissive term: mask.r drives the option-colour blend
        // above, and this material's emissive constant is zero regardless.

        // The game writes mask.g as the G-buffer's roughness. The lighting
        // branch below already consumes roughness and was being handed 0.
        // The game writes mask.g as the G-buffer's roughness, and
        // luminance(cb0[1].xyz) as its specular -- a MATERIAL constant, where
        // this shader had the framework's hardcoded EYE_SPECULAR. For
        // mt_c0101f0001_iri_a that constant is 0.8 against the old 0.2, so the
        // eye highlight gains real strength. The lighting branch's eye F0 curve
        // was fitted against the old value and is a candidate for retuning when
        // the lighting work happens; the material value itself is not in doubt.
        //
        //   dp3 o1.x, cb0[1].xyzx, l(0.298910, 0.586610, 0.114480, 0.000000)
        //   mov o1.y, r2.y                                   mask.g
        roughness = maskSample.g;
        specular  = vec3(charParams.secondary.a);
        alpha     = 1.0;
    }
    // ===== TATTOO =====
    // Transliterated from charactertattoo.shpk pixel shader 1, which is what
    // mt_c0101f0001_etc_b resolves to through its one shader key. The pack is
    // 22 instructions and appears in NO pass but the two G-buffer ones, and
    // writes only SV_Target2 -- it is a decal into albedo, nothing else.
    else {
        //   mad r0.z, v1.w, r0.y, l(-0.001000)
        //   lt  r0.z, r0.z, l(0.000000)
        //   discard_nz r0.z
        //
        // The mesh covers the whole face and its normal map is transparent
        // almost everywhere -- alpha averages 0.08 -- so this discard is what
        // confines it to the markings themselves.
        alpha = normalSample.a * fs_Color_VS.a;
        if (alpha < 0.001) discard;

        // The base is the VERTEX COLOUR, mixed toward the character's tattoo
        // colour by the normal's blue:
        //
        //   add r1.xyz, -v1.xyzx, cb3[6].xyzx
        //   mad r1.xyz, r0.xxxx, r1.xyzx, v1.xyzx
        //
        // The framework's mapper used a fixed dark brown "mole colour" as the
        // base instead, which is its own invention -- the game has no such
        // constant. On this face the vertex colour is white, so the markings
        // read as tattoo colour over a white highlight rather than over brown.
        //
        // cb3[6] is m_OptionColor0, the same slot iris.shpk reads for the
        // limbal ring: in the game those are ONE colour, not two.
        diffuse = mix(fs_Color_VS.rgb, palette.colors[5].rgb, normalSample.b);

        // g_DiffuseColor, already squared when the constant was read. The role
        // switch that used to choose between the tattoo and highlight colours
        // came from the framework; this shader reads one slot unconditionally.
        diffuse *= charParams.diffuseMul.rgb;

        // Not carried across yet: the facepaint decal. The shader samples a
        // second texture at UV2 with m_MainColor.w and m_MeshColor.w scaling
        // and offsetting the U -- an atlas selector -- and blends toward
        // g_DecalColor by decal.r * g_DecalColor.w * (0.7 + 0.3 * its own
        // luminance). This material binds no decal texture, so the term is
        // zero here, and the same sampler is what skin and gear need for their
        // decal paths.
    }

    // --- TBN & normal ---
    vec3 N;
    if (SHADER_PACK == PACK_IRIS){
        // The game normalizes its three basis vectors and does NOT
        // orthogonalize them, and it reconstructs z against 0.25 rather than
        // 1.0 -- it subtracts 0.5 and leaves the half-length vector, exactly as
        // hair.shpk does. g_NormalScale then scales xy only, after z is derived
        // from the unscaled pair.
        //
        //   add  r0.zw, r0.zzzw, l(0, 0, -0.5, -0.5)
        //   dp2  r2.x, r0.zwzz, r0.zwzz
        //   mul  r3.xy, r0.zwzz, cb0[11].yyyy
        //   add  r0.z, -r2.x, l(0.250000)
        //   max  r0.z, r0.z, l(0.000001)
        //   sqrt r3.z, r0.z
        vec2  rawNXY = normalSample.xy - 0.5;
        float nz     = sqrt(max(0.25 - dot(rawNXY, rawNXY), 0.000001));
        vec3  n_ts   = normalize(vec3(rawNXY * charParams.hairParams.y, nz));
        N = normalize(mat3(Tg, Bg, Ng) * n_ts);
    } else {
        vec3 T = normalize(Tg - Ng * dot(Ng, Tg));
        mat3 TBN = mat3(T, Bg, Ng);

        // Skin scales the normal's XY, and not by g_NormalScale the way hair
        // and iris do -- by the SKIN COLOUR'S ALPHA, faded in by vertex colour
        // red:
        //
        //   add r7.xyzw, cb5[0].wxyz, l(-1, -1, -1, -1)
        //   mad r1.w, v1.x, r7.x, l(1.000000)      mix(1, m_SkinColor.w, v.r)
        //   mul r6.xy, r1.wwww, r5.xyxx
        //
        // That alpha is muscle tone: the palette carries the Muscle Tone slider
        // there (BodyScaling.muscleDepth), and body meshes paint vertex red
        // over the torso and legs and leave the hands at zero.
        float nScale = (SHADER_PACK == PACK_SKIN)
        ? mix(1.0, palette.colors[0].a, fs_Color_VS.r)
        : 1.0;

        // The game subtracts 0.5 and derives z against 0.25; doubling first and
        // deriving against 1.0 gives the same vector twice as long, which
        // normalize removes. The scale must still be applied AFTER z, as here.
        vec2 nXY = normalSample.xy * 2.0 - 1.0;
        vec3 n_ts = normalize(vec3(nXY * nScale, sqrt(max(1.0 - dot(nXY, nXY), 0.0))));

        // Reoriented normal mapping against the tile detail, which skin.shpk
        // performs with the same construction gear uses:
        //
        //   mad r5.xyz, r6.xyzx, r1.wwww, l(0, 0, 1, 0)     t = baseN + (0,0,1)
        //   mul r4.xyz, r3.xyzx, l(-1, -1, 1, 0)            u = detail * (-1,-1,1)
        //   dp3/mul/div by t.z, subtract u
        //
        // A flat tile normal leaves this exactly equal to the base, so the
        // other packs pass through untouched.
        vec3 tsk = n_ts + vec3(0.0, 0.0, 1.0);
        vec3 usk = skinTileNormal * vec3(-1.0, -1.0, 1.0);
        n_ts = normalize(tsk * dot(tsk, usk) - usk * tsk.z);
        N = normalize(TBN * n_ts);
    }

    vec3 L = normalize(u_LightDirVS.xyz);
    vec3 H = normalize(L + V);

    float NdotL = max(dot(N, L), 0.0);
    float NdotH = max(dot(N, H), 0.0);

    // The eyelid's shadow. The game multiplies it into the G-buffer wherever
    // the shadow mesh passes the depth test, which is wherever it lies in
    // front of the surface already there -- so the same test, asked from the
    // surface's side. Its albedo factor is in the G-buffer's square-root
    // space; the highlight has a factor of its own, which every face sets to
    // one, and that is the point of doing it here and not as a darkening over
    // the finished picture: the eye goes dark under the lid and keeps its
    // catchlight.
    ivec2 pixel = ivec2(gl_FragCoord.xy);
    if (texelFetch(sampler2D(tex_OcclusionDepth, OcclusionSampler), pixel, 0).r <= gl_FragCoord.z){
        vec2 shade = texelFetch(sampler2D(tex_Occlusion, OcclusionSampler), pixel, 0).xy;
        diffuse  *= shade.x * shade.x;
        specular *= shade.y;
    }

    vec3 baseColor = diffuse;
    float roughCombined = clamp(roughness, 0.0, 1.0);

    // Body and surface reflection are accumulated apart, because they behave
    // differently through transparency -- see the composition at the end.
    vec3 bodyLinear = vec3(0.0);
    vec3 specLinear = vec3(0.0);

    // --- Lighting, matching the baked path's branches for these packs ---
    if (SHADER_PACK == PACK_IRIS){
        float roughEye = clamp(mix(roughCombined, 0.15, 0.5), 0.10, 0.22);
        float shininessEye = mix(160.0, 300.0, clamp(1.0 - roughEye, 0.0, 1.0));

        float specStrength = clamp(max(max(specular.r, specular.g), specular.b), 0.0, 1.0);
        vec3  F0_eye_base = mix(vec3(0.05), vec3(5.0), specStrength);
        vec3  F0_eye      = mix(F0_eye_base, specular, specStrength * 0.3);
        vec3  F_eye       = fresnelSchlick(max(dot(H, V), 0.0), F0_eye);

        vec3 specularTerm = pow(NdotH, shininessEye) * F_eye * 1.2;
        vec3 diffuseTerm  = NdotL * baseColor;
        vec3 ambient      = AMBIENT_LIGHT_COLOR * baseColor * 0.5;
        bodyLinear = ambient + (diffuseTerm * LIGHT_COLOR) + emissive;
        specLinear = specularTerm * LIGHT_COLOR;
    } else {
        // Skin and tattoo both use the wrapped-diffuse skin model; tattoo rides
        // on skin geometry and reads wrong under anything harder.
        float roughSkin = max(roughCombined, 0.55);
        float shininessSkin = mix(8.0, 128.0, clamp(1.0 - roughSkin, 0.0, 1.0));
        vec3  specTint = clamp(specular, 0.0, 1.0);

        float wrap = 1.0;
        float diffuseWrap = max((dot(N, L) + wrap) / (1.0 + wrap), 0.0);
        diffuseWrap = diffuseWrap * diffuseWrap;

        vec3 specularTerm = pow(NdotH, shininessSkin) * specTint * 0.025;
        vec3 diffuseTerm  = diffuseWrap * baseColor;
        vec3 ambient      = AMBIENT_LIGHT_COLOR * baseColor;
        bodyLinear = ambient + (diffuseTerm * LIGHT_COLOR) + emissive;
        specLinear = specularTerm * LIGHT_COLOR;
    }

    vec3 bodySRGB = toneMapGamma(bodyLinear);
    vec3 fullSRGB = toneMapGamma(bodyLinear + specLinear);

    // Premultiplied output; the pipeline blends One / InvSrcAlpha.
    //
    // A surface reflection is not attenuated by how transparent the material
    // is, but straight alpha blending scales the whole colour, highlight
    // included. So the body fades with alpha and the highlight rides on top at
    // full strength. At alpha 1 this is exactly the old result, which is most
    // of what these packs are.
    vec3 premultiplied = bodySRGB * alpha + (fullSRGB - bodySRGB);

    fsout_Color = vec4(premultiplied, alpha);
}
