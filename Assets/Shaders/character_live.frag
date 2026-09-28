#version 450

// Live colorset + tile material evaluation for Dawntrail character-family
// materials (gear). Instead of sampling pre-baked composite maps, this shader
// receives the game's own textures and colorset table and performs the same
// per-pixel evaluation the game does:
//
//   1. The index texture selects a colorset row pair (R) and blends within
//      the pair (G) — red is quantized in steps of 17, green is inverted.
//   2. The blended row supplies diffuse/specular/emissive colors, roughness,
//      metalness, and the tile material reference.
//   3. The tile material (a 64-layer array of micro-detail maps) is tiled
//      across the surface using the row's 2x2 UV transform, perturbing the
//      normal and modulating the colors.
//
// Row layout (32 half-floats), confirmed against Penumbra's ColorTableRow:
//   0-2 diffuse | 4-6 specular | 8-10 emissive | 12-14 sheen | 16 roughness
//   18 metalness | 19 anisotropy | 24 shader id | 25 tile index (x64)
//   26 tile alpha | 27 sphere map | 28-31 tile UV transform (UU UV VU VV)
//
// The lighting model matches the baked path's default/gear branch so the two
// pipelines can be visually compared side by side.

layout(location = 0) in vec3 fs_Position_VS;
layout(location = 1) in vec2 fs_UV_VS;
layout(location = 3) in vec3 fs_Normal_VS;
layout(location = 4) in vec3 fs_Tangent_VS;
layout(location = 5) in vec3 fs_BiTangent_VS;
// character.shpk multiplies albedo by COLOR.g and specular by COLOR.b
layout(location = 6) in vec4 fs_Color_VS;

layout(set = 1, binding = 0) uniform texture2D tex_Diffuse;
layout(set = 1, binding = 1) uniform texture2D tex_Normal;      // xy: normal, b: opacity
layout(set = 1, binding = 2) uniform texture2D tex_Mask;        // r: spec mask, g: roughness, b: occlusion
layout(set = 1, binding = 3) uniform texture2D tex_Index;       // r: row pair, g: pair blend
layout(set = 1, binding = 4) uniform texture2DArray tex_TileNorm;
layout(set = 1, binding = 5) uniform texture2DArray tex_TileOrb;
layout(set = 1, binding = 6) uniform sampler SharedSampler;
layout(set = 1, binding = 7) uniform sampler IndexSampler;      // point: row indices must not be mip/blend filtered

layout(set = 1, binding = 8) uniform LiveParams {
    vec4 emissiveMul;   // rgb: emissive color constant (linearized)
                        // w: g_NormalScale 0xB5545FBB, applied to the base normal xy
    vec4 misc;          // x: alpha multiplier, y: allow translucency, z: has diffuse
                        // w: tile LOD bias 0x6421DD30 (cb0[19].x)
    vec4 misc2;         // x: occlusion floor 0xB61D7498 (cb0[16].y)
} liveParams;

// 32 rows x 8 vec4s of colorset data
layout(set = 1, binding = 9) uniform ColorSetRows {
    vec4 rows[256];
} colorset;

layout(location = 0) out vec4 fsout_Color;

const vec3 LIGHT_VECTOR_TO_SOURCE = normalize(-vec3(10.5, 10.8, -10.6));
const vec3 LIGHT_COLOR         = vec3(1.0, 0.947, 0.888);
const vec3 AMBIENT_LIGHT_COLOR = vec3(0.154, 0.203, 0.33);

vec3 fresnelSchlick(float cosTheta, vec3 F0){ return F0 + (1.0 - F0) * pow(1.0 - cosTheta, 5.0); }

vec3 toneMapGamma(vec3 lightingLinear){
    float maxWhite = 2.5;
    vec3 conv = lightingLinear * (1.0 + (lightingLinear / vec3(maxWhite * maxWhite)));
    vec3 toneMapped = conv / (1.0 + lightingLinear);

    bvec3 cutoff = lessThan(toneMapped, vec3(0.0031308));
    vec3 higher = vec3(1.055) * pow(toneMapped, vec3(1.0/2.4)) - vec3(0.055);
    vec3 lower  = toneMapped * vec3(12.92);
    return mix(higher, lower, cutoff);
}

// Pre-Dawntrail colorset tables carry no roughness or metalness slot, so those
// two values are derived differently. Specialised at pipeline creation rather
// than branched per fragment: the renderer keeps one live pipeline per variant
// and routes batches by shader pack.
layout(constant_id = 0) const int COLORSET_LEGACY = 0;


// Everything one point in the index map resolves to. Tile parameters are NOT
// here: the game never resolves them to a single row -- see evalTile.
struct RowValues {
    vec3  diffuse;
    vec3  specular;
    vec3  emissive;
    float rough;
    float metal;
    float aniso;
};


// Which row pair a point names, and how far between them it sits.
//
//   mad r0.x, r0.x, l(255.0), l(8.0)
//   mul r0.x, r0.x, l(0.058824)      the +8 makes the truncation round
//   ftoi / ishl by 1                 pairId, then row0 = pairId * 2
//   add r0.y, -r0.y, l(1.0)          blend = 1 - index.g
ivec2 rowPairOf(vec2 uv, out float blend){
    vec4 indexSample = texture(sampler2D(tex_Index, IndexSampler), uv);
    int pairId = clamp(int((indexSample.r * 255.0 + 8.0) * 0.058824), 0, 15);
    blend = 1.0 - indexSample.g;
    int row0 = pairId * 2;
    return ivec2(row0, min(row0 + 1, 31));
}


// The game samples the table texture at a fractional row with a linear filter,
// which interpolates between the two row texel centres -- arithmetically the
// same mix this performs against the buffer.
RowValues resolveRow(vec2 uv){
    float blend;
    ivec2 rows = rowPairOf(uv, blend);

    vec4 v0 = mix(colorset.rows[rows.x * 8 + 0], colorset.rows[rows.y * 8 + 0], blend);
    vec4 v1 = mix(colorset.rows[rows.x * 8 + 1], colorset.rows[rows.y * 8 + 1], blend);
    vec4 v2 = mix(colorset.rows[rows.x * 8 + 2], colorset.rows[rows.y * 8 + 2], blend);
    vec4 v4 = mix(colorset.rows[rows.x * 8 + 4], colorset.rows[rows.y * 8 + 4], blend);

    RowValues r;
    r.diffuse  = v0.rgb;
    r.specular = v1.rgb;
    r.emissive = v2.rgb;
    r.aniso    = v4.w;

    if (COLORSET_LEGACY == 1){
        // characterlegacy.shpk converts SE's gloss to roughness outright, and
        // never involves the mask:
        //
        //   mul r0.w, r1.w, l(-0.066667)
        //   exp o1.y, r0.w                  exp2(-gloss / 15)
        //
        // The estimate that stood here, 1 - gloss/16, reaches 0.0 where this
        // reaches 0.48.
        r.rough = clamp(exp2(-v0.w * 0.0666667), 0.0, 1.0);
        r.metal = 0.0;
    } else {
        // Not roughness yet -- half 16 is one input to the soft light below
        r.rough = v4.x;
        r.metal = v4.z;
    }
    return r;
}


// Photoshop soft light, which is how the game composes roughness against the
// tile orb:
//
//   orb.g <= 0.5 : 2*b*o + b^2 * (1 - 2*o)
//   otherwise    : 2*b*(1 - o) + sqrt(b) * (2*o - 1)
float softLight(float base, float top){
    return (top <= 0.5)
        ? 2.0 * base * top + base * base * (1.0 - 2.0 * top)
        : 2.0 * base * (1.0 - top) + sqrt(base) * (2.0 * top - 1.0);
}


// What one row's tile contributes. The game evaluates this for BOTH rows of the
// pair and blends the results; it never picks a row. Choosing one was an
// approximation of exactly this, adopted because interpolating a layer INDEX is
// meaningless -- which remains true, and is why the two lookups stay separate
// right up until their outputs are mixed.
struct TileEval {
    vec3 normal;   // tangent space, rotated into the surface frame
    vec4 orb;      // recentred and faded by the tile's own strength
};


TileEval evalTile(int row, vec2 uv, vec2 duvdx, vec2 duvdy, float strengthScale){
    vec4 t6 = colorset.rows[row * 8 + 6];
    vec4 t7 = colorset.rows[row * 8 + 7];

    // The stored half is (index + 0.5) / 64, so decoding is a plain floor
    float layer    = clamp(floor(t6.y * 64.0), 0.0, 63.0);
    float strength = clamp(t6.z * strengthScale, 0.0, 1.0);

    // The transform is applied by ROWS, not columns -- mat2() in GLSL is
    // column-major, so building one from these four halves transposed it:
    //
    //   dp2 r6.x, r4.xyxx, v2.xyxx
    //   dp2 r6.y, r4.zwzz, v2.xyxx
    vec2 tileUV = vec2(dot(t7.xy, uv), dot(t7.zw, uv));

    // The tile lookup's LOD bias comes from the transform's own scale rather
    // than from the footprint:
    //
    //   dp2/sqrt |(x,z)| and |(y,w)| ; min ; * 1/128 ; log2 ; max 0 ; + cb0[19].x
    //
    // The game then lets the hardware derive the base LOD from tileUV. Doing
    // that here would reintroduce the seam this shader already solved -- the
    // transform changes discontinuously across a row boundary, so differencing
    // tileUV reports an enormous footprint for one pixel. Scaling stable
    // derivatives by 2^bias applies the same bias without the seam.
    float lx = max(length(vec2(t7.x, t7.z)), 0.000001);
    float ly = max(length(vec2(t7.y, t7.w)), 0.000001);
    float bias = max(log2(min(lx, ly) * 0.0078125), 0.0) + liveParams.misc.w;
    float grow = exp2(bias);

    vec2 tdx = vec2(dot(t7.xy, duvdx), dot(t7.zw, duvdx)) * grow;
    vec2 tdy = vec2(dot(t7.xy, duvdy), dot(t7.zw, duvdy)) * grow;

    vec2 tn = textureGrad(sampler2DArray(tex_TileNorm, SharedSampler),
                          vec3(tileUV, layer), tdx, tdy).xy - 0.5;
    vec4 orb = textureGrad(sampler2DArray(tex_TileOrb, SharedSampler),
                           vec3(tileUV, layer), tdx, tdy);

    // z from the UNSCALED pair against 0.25, xy scaled by the strength after --
    // so a strength of zero gives a flat normal and the blend below becomes a
    // no-op on its own, with no separate mix needed.
    float z = sqrt(max(0.25 - dot(tn, tn), 0.000001));
    vec3 n = normalize(vec3(tn * strength, z));

    // Rotated by the transform with each row divided by its own column length
    vec4 rot = vec4(t7.x / lx, t7.y / ly, t7.z / lx, t7.w / ly);

    TileEval e;
    e.normal = vec3(dot(rot.xy, n.xy), dot(rot.zw, n.xy), n.z);
    e.orb    = mix(vec4(1.0, 0.5, 1.0, 1.0), orb, strength);
    return e;
}


void main(){
    // --- Raw game texture samples ---
    vec4 normalSample = texture(sampler2D(tex_Normal, SharedSampler), fs_UV_VS);
    vec4 maskSample   = texture(sampler2D(tex_Mask,   SharedSampler), fs_UV_VS);
    vec3 diffuseTex = vec3(1.0);
    if (liveParams.misc.z > 0.5){
        diffuseTex = texture(sampler2D(tex_Diffuse, SharedSampler), fs_UV_VS).rgb;
    }

    // --- Colorset row lookup, averaged over the fragment footprint ---
    //
    // The index map names a material per texel, so it cannot be filtered:
    // averaging a texel naming row 4 with one naming row 6 yields row 5, a third
    // material neither neighbour asked for. That is why IndexSampler is point and
    // why its mip chain is decimated rather than box filtered.
    //
    // Filtering still has to happen somewhere, or minified gear degenerates into
    // per-fragment row roulette and breaks up into row-coloured speckle. The
    // baked path resolves rows at texel density and filters the resulting
    // colours; this does the same thing per fragment -- resolve at four points
    // across the footprint and average the RESULTS, never the indices.
    vec2 duv = 0.25 * fwidth(fs_UV_VS);
    RowValues r0 = resolveRow(fs_UV_VS + vec2(-duv.x, -duv.y));
    RowValues r1 = resolveRow(fs_UV_VS + vec2( duv.x, -duv.y));
    RowValues r2 = resolveRow(fs_UV_VS + vec2(-duv.x,  duv.y));
    RowValues r3 = resolveRow(fs_UV_VS + vec2( duv.x,  duv.y));

    vec3  rowDiffuse  = 0.25 * (r0.diffuse  + r1.diffuse  + r2.diffuse  + r3.diffuse);
    vec3  rowSpecular = 0.25 * (r0.specular + r1.specular + r2.specular + r3.specular);
    vec3  rowEmissive = 0.25 * (r0.emissive + r1.emissive + r2.emissive + r3.emissive);
    float rowRough    = 0.25 * (r0.rough + r1.rough + r2.rough + r3.rough);
    float rowMetal    = 0.25 * (r0.metal + r1.metal + r2.metal + r3.metal);

    // --- Base normal, which the tile blend below depends on ---
    vec3 Ngeo = normalize(fs_Normal_VS);
    vec3 T = normalize(fs_Tangent_VS);
    vec3 B = normalize(fs_BiTangent_VS);
    T = normalize(T - Ngeo * dot(Ngeo, T));
    mat3 TBN = mat3(T, B, Ngeo);

    // g_NormalScale scales xy only, AFTER z is derived from the unscaled pair --
    // scaling first would change the implied slope rather than its strength.
    //
    //   add  r11.xy, r11.xyxx, l(-0.5, -0.5, 0, 0)
    //   dp2  r1.w, r11.xyxx, r11.xyxx
    //   mul  r11.xy, r11.xyxx, cb0[11].yyyy
    //   add  r1.w, -r1.w, l(0.25)
    vec2 baseNXY = normalSample.xy * 2.0 - 1.0;
    vec3 baseN = normalize(vec3(baseNXY * liveParams.emissiveMul.w,
                                sqrt(max(1.0 - dot(baseNXY, baseNXY), 0.0))));

    vec3 V = normalize(-fs_Position_VS);

    // --- The row blend is VIEW DEPENDENT ---
    //
    // Where the colorset's half 19 is non-zero, the factor mixing the pair is
    // itself scaled by a Fresnel term built from the BASE normal -- so which of
    // the two rows a surface leans toward changes with viewing angle:
    //
    //   lt  r0.z, l(0.0), r0.w              half19 > 0
    //   div r0.w, l(1.0), r0.w
    //   dp3 r1.w, r13.xyzx, r6.xyzx         dot(baseN, V)
    //   add r1.w, -|r1.w|, l(1.0)
    //   log/mul/exp                         pow(1 - |NdotV|, 1 / half19)
    //   add r0.w, -r0.w, l(1.0)
    //   mul r0.w, r0.w, r0.y                blend *= that
    //
    // Nothing in this shader resembled it before.
    float centreBlend;
    ivec2 rows = rowPairOf(fs_UV_VS, centreBlend);
    // Gated to the modern pack: this term was read out of character.shpk, and
    // half 19 in a legacy table is whatever the framework's upgrade left there.
    float aniso = (COLORSET_LEGACY == 1) ? 0.0 : colorset.rows[rows.x * 8 + 4].w;
    if (aniso > 0.0){
        float ndv = abs(dot(normalize(TBN * baseN), V));
        centreBlend *= 1.0 - pow(max(1.0 - ndv, 0.0), 1.0 / aniso);
    }

    // --- Tile material, evaluated for BOTH rows ---
    //
    // The decal fades the tile out where it covers; with no decal path yet this
    // stays 1.0, which is what a material without one supplies anyway.
    //
    //   mad r1.x, -r7.w, cb4[0].w, l(1.0)
    //   mul r0.z, r1.x, r9.z              strength = tileAlpha * (1 - decal)
    vec2 duvdx = dFdx(fs_UV_VS);
    vec2 duvdy = dFdy(fs_UV_VS);
    TileEval tile0 = evalTile(rows.x, fs_UV_VS, duvdx, duvdy, 1.0);
    TileEval tile1 = evalTile(rows.y, fs_UV_VS, duvdx, duvdy, 1.0);

    vec3 tileNormal = mix(tile0.normal, tile1.normal, centreBlend);
    vec4 tileOrb    = mix(tile0.orb,    tile1.orb,    centreBlend);

    // --- Mask semantics (Dawntrail character family) ---
    float specMask  = maskSample.r;
    float occlusion = maskSample.b;

    // Roughness composes in two stages: the mask against the colorset's own
    // value, then that against the tile orb's green.
    //
    //   mad r1.y, r0.y, l(2.0), l(-1.0)     b = half16 * 2 - 1
    //   b < 0 : mask.g * (1 + b)
    //   b >= 0: mask.g + b * (1 - mask.g)
    float roughness;
    if (COLORSET_LEGACY == 1){
        // characterlegacy.shpk writes exp2(-gloss/15) straight out and never
        // consults the mask at all
        roughness = rowRough;
    } else {
        float b = rowRough * 2.0 - 1.0;
        float staged = (b < 0.0) ? maskSample.g * (1.0 + b)
                                 : maskSample.g + b * (1.0 - maskSample.g);
        roughness = softLight(clamp(staged, 0.0, 1.0), tileOrb.g);
    }

    // --- Composite surface values ---
    //
    // Albedo carries the mask's occlusion SQUARED and vertex colour green;
    // specular carries the mask's red squared and vertex colour blue. None of
    // those four terms was reaching this shader.
    //
    //   mad r0.z, r12.z, 1 - cb0[16].y, cb0[16].y
    //   mul r0.y, r0.z, r0.z         occlusion squared
    //   mul r0.x, r0.x, v1.y         albedo   *= vertexColor.g
    //   mul r0.x, r2.z, r0.x         albedo   *= orb.b
    //   mul r0.z, r12.x, r12.x       mask.r squared
    //   mul r1.xyw, r1.xyw, v1.zzzz  specular *= vertexColor.b
    //   mul r1.xyw, r2.wwww, r1.xyw  specular *= orb.a
    //
    // The game selects between this and a flat 1.0 by a flag read from
    // g_ShaderTypeParameter, a structured buffer keyed on the row's shader id.
    // That buffer is not available here, so the common branch is taken.
    float occTerm = mix(liveParams.misc2.x, 1.0, occlusion);
    vec3 baseColor = diffuseTex * rowDiffuse
                   * (occTerm * occTerm) * tileOrb.b * fs_Color_VS.g;
    vec3 specColorMap = vec3(specMask * specMask) * rowSpecular
                      * tileOrb.a * fs_Color_VS.b;
    vec3 emissive = rowEmissive * liveParams.emissiveMul.rgb;
    float metalness = clamp(rowMetal, 0.0, 1.0);

    // Alpha policy: opacity lives in the normal's blue channel
    float outAlpha = clamp(normalSample.b * liveParams.misc.x, 0.0, 1.0);
    if (liveParams.misc.y < 0.5){
        outAlpha = outAlpha < 1.0 ? 0.0 : 1.0;
    }

    // Reoriented normal mapping (Barre-Brisebois & Hill), which is what
    // character.shpk uses:
    //
    //   mul r6.xyz, r5.xyzx, l(-1,-1,1,0)
    //   dp3 r0.z, r11.xyzx, r6.xyzx        t = baseN + (0,0,1)
    //   mul/div by t.z ; subtract u
    //
    // The mix toward the base by tileAlpha that used to follow is gone: the
    // tile's strength is already folded into its normal's xy, so a strength of
    // zero produces a flat detail normal and this returns the base unchanged.
    vec3 t = baseN + vec3(0.0, 0.0, 1.0);
    vec3 u = tileNormal * vec3(-1.0, -1.0, 1.0);
    vec3 n_ts = normalize(t * dot(t, u) - u * t.z);
    vec3 N = normalize(TBN * n_ts);

    // --- Lighting: identical to the baked path's default/gear branch ---
    // (V is already established above -- the row blend needs it.)
    vec3 L = LIGHT_VECTOR_TO_SOURCE;
    vec3 H = normalize(L + V);

    float NdotL = max(dot(N,L),0.0);
    float NdotV = max(dot(N,V),0.0);
    float NdotH = max(dot(N,H),0.0);

    // The colorset's specular is an INTENSITY, not a reflectance. The game's
    // G-buffer carries specular as a single scalar -- characterlegacy writes
    // `mul o1.x, r0.z, r0.y` into o1.x and skin collapses its specular to
    // luminance first -- so there is nowhere for a specular colour to survive,
    // and it cannot be an F0.
    //
    // Using it as one is half of why cotton read wet. Smallclothes author
    // specular at (1.000, 0.997, 0.902) with a mask.r of 0.98, which as an F0
    // puts underwear somewhere near chrome. Metals still take their F0 from
    // albedo, which is what metalness is for.
    float specIntensity = clamp(dot(specColorMap, vec3(0.29891, 0.58661, 0.11448)), 0.0, 1.0);
    vec3  F0_base = mix(vec3(0.04), baseColor, metalness);

    // Roughness has to reach genuinely matte, and the mapping that stood here
    // could not. mix(8, 128) spans Blinn-Phong exponents whose equivalent
    // roughness is 0.45 at the rough END and 0.12 at the smooth one, so every
    // surface in the game was rendered somewhere between satin and gloss.
    // Smallclothes carry mask.g = 0.59, which came out at exponent 61 -- an
    // exponent that belongs on polished leather. Legacy fabric is no better:
    // its roughest cloth is gloss 3, exp2(-3/15) = 0.87, which came out at 24.
    //
    // 2/a^2 - 2 is the standard Blinn-Phong equivalence and spans the whole
    // range: 0.59 lands near 4, and a mirror still reaches the hundreds.
    float a = max(roughness, 0.045);
    float shininess = clamp(2.0 / (a * a) - 2.0, 1.0, 4096.0);

    // Normalised, so that roughening a surface spreads the same energy over a
    // wider lobe rather than keeping the same PEAK over a wider one. Without
    // this, fixing the exponent alone trades a tight wet gleam for a broad wet
    // sheen.
    float D = (shininess + 2.0) * 0.15915494 * pow(NdotH, shininess);

    // Smith-Schlick visibility: the shadowing-masking term over the
    // 4*NdotL*NdotV the microfacet denominator asks for, with the NdotV and
    // NdotL cancelled out of it algebraically rather than left in a division.
    //
    // Dividing by NdotV alone and leaving shadowing-masking at 1 is what drew a
    // white line down every silhouette and seam: NdotV goes to zero along an
    // edge and nothing was there to cancel it, so the highlight ran away. The
    // real term goes to zero at the same rate and the two cancel, which is the
    // whole reason it exists.
    float k    = a * 0.5;
    float visV = 1.0 / (NdotV * (1.0 - k) + k);
    float visL = 1.0 / (NdotL * (1.0 - k) + k);
    vec3  specularTerm = (D * 0.25 * visV * visL * NdotL) * specIntensity * F0_base;

    vec3 diffuseTerm = NdotL * baseColor;
    vec3 ambient     = AMBIENT_LIGHT_COLOR * baseColor;

    // The two halves are encoded separately because they behave differently
    // through transparency. Emissive stays out of the sum to match the baked
    // gear branch.
    vec3 bodySRGB = toneMapGamma(ambient + (diffuseTerm * LIGHT_COLOR));
    vec3 fullSRGB = toneMapGamma(ambient + (diffuseTerm * LIGHT_COLOR) + (specularTerm * LIGHT_COLOR));

    // Premultiplied output; the pipeline blends One / InvSrcAlpha.
    //
    // A surface reflection is not attenuated by how transparent the material
    // is -- glass reflects the same whether it is clear or frosted -- but
    // straight alpha blending scales the whole colour, highlight included. So
    // the body fades with alpha and the highlight rides on top at full
    // strength. At alpha 1 this is exactly the old result.
    vec3 premultiplied = bodySRGB * outAlpha + (fullSRGB - bodySRGB);

    fsout_Color = vec4(premultiplied, outAlpha);
}
