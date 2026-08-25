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

layout(set = 1, binding = 0) uniform texture2D tex_Diffuse;
layout(set = 1, binding = 1) uniform texture2D tex_Normal;      // xy: normal, b: opacity
layout(set = 1, binding = 2) uniform texture2D tex_Mask;        // r: spec mask, g: roughness, b: occlusion
layout(set = 1, binding = 3) uniform texture2D tex_Index;       // r: row pair, g: pair blend
layout(set = 1, binding = 4) uniform texture2DArray tex_TileNorm;
layout(set = 1, binding = 5) uniform texture2DArray tex_TileOrb;
layout(set = 1, binding = 6) uniform sampler SharedSampler;
layout(set = 1, binding = 7) uniform sampler IndexSampler;      // point: row indices must not be mip/blend filtered

layout(set = 1, binding = 8) uniform LiveParams {
    vec4 emissiveMul;   // rgb: emissive color constant (linearized), w: unused
    vec4 misc;          // x: alpha multiplier, y: allow translucency, z: has diffuse, w: specular power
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


// Everything one point in the index map resolves to
struct RowValues {
    vec3  diffuse;
    vec3  specular;
    vec3  emissive;
    float rough;
    float metal;
    float tileLayer;
    float tileAlpha;
    vec4  tileTransform;
};


// Matches the bake's ReadColorIndex / GetColorsetRow
RowValues resolveRow(vec2 uv){
    vec4 indexSample = texture(sampler2D(tex_Index, IndexSampler), uv);

    int byteRed = int(round(indexSample.r * 255.0));
    int pairId  = clamp(int(round(float(byteRed) / 17.0)), 0, 15);
    float blend = 1.0 - indexSample.g;
    int row0 = pairId * 2;
    int row1 = min(row0 + 1, 31);

    vec4 v0 = mix(colorset.rows[row0 * 8 + 0], colorset.rows[row1 * 8 + 0], blend);
    vec4 v1 = mix(colorset.rows[row0 * 8 + 1], colorset.rows[row1 * 8 + 1], blend);
    vec4 v2 = mix(colorset.rows[row0 * 8 + 2], colorset.rows[row1 * 8 + 2], blend);
    vec4 v4 = mix(colorset.rows[row0 * 8 + 4], colorset.rows[row1 * 8 + 4], blend);

    RowValues r;
    r.diffuse  = v0.rgb;
    r.specular = v1.rgb;
    r.emissive = v2.rgb;

    if (COLORSET_LEGACY == 1){
        // The bake estimates roughness from SE's gloss value, which the colorset
        // upgrade parks in the diffuse row's w slot, and leaves metalness at zero.
        r.rough = clamp(1.0 - v0.w / 16.0, 0.0, 1.0);
        r.metal = 0.0;
    } else {
        r.rough = clamp(v4.x, 0.0, 1.0);
        r.metal = v4.z;
    }

    // Tile parameters name a texture and how to place it, so they are taken
    // whole from the dominant row rather than blended across the pair.
    //
    // Blending them is meaningless in the same way blending the index map is:
    // on chara/equipment/e6222 the two rows of pair 15 -- a third of that
    // garment -- reference tiles 42 and 17, so an interpolated index swept
    // every integer between them and neighbouring texels drew unrelated
    // fabrics. That is what dissolved tiled surfaces into speckle, and why it
    // looked like fabric detail gone wrong rather than like colour banding.
    int tileRow = (blend < 0.5) ? row0 : row1;
    vec4 t6 = colorset.rows[tileRow * 8 + 6];
    vec4 t7 = colorset.rows[tileRow * 8 + 7];

    // The stored half is (index + 0.5) / 64 -- the half-offset is already encoded,
    // so decoding is a plain floor; adding another 0.5 lands on the wrong layer
    r.tileLayer     = clamp(floor(t6.y * 64.0), 0.0, 63.0);
    r.tileAlpha     = clamp(t6.z, 0.0, 1.0);
    r.tileTransform = t7;
    return r;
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
    float tileAlpha   = 0.25 * (r0.tileAlpha + r1.tileAlpha + r2.tileAlpha + r3.tileAlpha);

    // A layer index and a UV transform average no better than the index itself,
    // so one tap decides them. Tile detail is low-contrast modulation, which
    // makes a representative sample far less visible here than it is for albedo.
    float tileLayer = r0.tileLayer;
    mat2 tileTransform = mat2(r0.tileTransform.x, r0.tileTransform.y,
                              r0.tileTransform.z, r0.tileTransform.w);

    // --- Tile material (the part the baked path never had) ---
    vec2 tileUV = tileTransform * fs_UV_VS;

    // Derivatives are supplied explicitly rather than inferred from tileUV.
    // tileTransform is read from the colorset, so it changes discontinuously
    // wherever the index map crosses a row boundary; letting the hardware
    // difference tileUV across that seam reports an enormous footprint for one
    // pixel and collapses it to the smallest mip, drawing a blurred line along
    // every boundary. Differencing the base UV and transforming that treats the
    // transform as locally constant, which it is everywhere except the seam.
    vec2 tileDx = tileTransform * dFdx(fs_UV_VS);
    vec2 tileDy = tileTransform * dFdy(fs_UV_VS);
    vec4 tileNorm = textureGrad(sampler2DArray(tex_TileNorm, SharedSampler), vec3(tileUV, tileLayer), tileDx, tileDy);
    vec4 tileOrb  = textureGrad(sampler2DArray(tex_TileOrb,  SharedSampler), vec3(tileUV, tileLayer), tileDx, tileDy);

    // The two orb channels are NOT the same kind of signal, which is what made
    // tiled gear break up into blown-out speckle. Measured over the game's
    // tile_orb_array (see the MaterialProbe tool):
    //
    //   R  layer 0 mean 1.000, layer 1 mean 0.852 (range 0.26-1.00), layer 20 1.000
    //   G  layer 0 mean 0.502, layer 1 mean 0.406, layer 20 mean 0.506
    //
    // G is a signed modulation centred on 0.5, so doubling it is the right
    // rescale and lands neutral at 1.0. R is already a multiplier centred on
    // 1.0 -- an occlusion-shaped term -- so doubling it pinned the albedo at
    // clamp(2.0) almost everywhere and slammed it downward wherever the tile
    // dipped. Applied directly it is neutral where the tile is neutral.
    float diffuseDetail = clamp(tileOrb.r, 0.0, 2.0);
    float specDetail    = clamp(tileOrb.g * 2.0, 0.0, 2.0);

    // --- Mask semantics (Dawntrail character family) ---
    float specMask  = maskSample.r;
    float roughness = maskSample.g;
    float occlusion = maskSample.b;

    // Screen-blend the mask roughness with the row roughness, like the bake
    roughness = 1.0 - ((1.0 - roughness) * (1.0 - rowRough));

    // --- Composite surface values ---
    vec3 baseColor = diffuseTex * rowDiffuse * mix(1.0, diffuseDetail, tileAlpha);
    vec3 specColorMap = vec3(specMask) * rowSpecular * mix(1.0, specDetail, tileAlpha);
    vec3 emissive = rowEmissive * liveParams.emissiveMul.rgb;
    float metalness = clamp(rowMetal, 0.0, 1.0);

    // Alpha policy: opacity lives in the normal's blue channel
    float outAlpha = clamp(normalSample.b * liveParams.misc.x, 0.0, 1.0);
    if (liveParams.misc.y < 0.5){
        outAlpha = outAlpha < 1.0 ? 0.0 : 1.0;
    }

    // --- TBN with tile detail perturbation ---
    vec3 N = normalize(fs_Normal_VS);
    vec3 T = normalize(fs_Tangent_VS);
    vec3 B = normalize(fs_BiTangent_VS);
    T = normalize(T - N * dot(N, T));
    mat3 TBN = mat3(T, B, N);

    vec2 baseNXY = normalSample.xy * 2.0 - 1.0;
    vec3 baseN = vec3(baseNXY, sqrt(max(1.0 - dot(baseNXY, baseNXY), 0.0)));

    vec2 detailXY = tileNorm.xy * 2.0 - 1.0;
    vec3 detailN = vec3(detailXY, sqrt(max(1.0 - dot(detailXY, detailXY), 0.0)));

    // Reoriented normal mapping (Barre-Brisebois & Hill): rotate the detail
    // normal into the base normal's frame. Adding the XY components instead --
    // as this did -- can push their combined length past 1, at which point the
    // reconstructed Z collapses to zero and the normal lies flat in the tangent
    // plane. That produces the hard, over-embossed shading of a bump map with
    // its depth wound too far up, concentrated wherever the base normal was
    // already steep.
    vec3 t = baseN + vec3(0.0, 0.0, 1.0);
    vec3 u = detailN * vec3(-1.0, -1.0, 1.0);
    vec3 reoriented = normalize(t * dot(t, u) - u * t.z);

    vec3 n_ts = normalize(mix(baseN, reoriented, tileAlpha));
    N = normalize(TBN * n_ts);

    // --- Lighting: identical to the baked path's default/gear branch ---
    vec3 V = normalize(-fs_Position_VS);
    vec3 L = LIGHT_VECTOR_TO_SOURCE;
    vec3 H = normalize(L + V);

    float NdotL = max(dot(N,L),0.0);
    float NdotV = max(dot(N,V),0.0);
    float NdotH = max(dot(N,H),0.0);

    float specStrength = clamp(max(max(specColorMap.r,specColorMap.g), specColorMap.b), 0.0, 1.0);
    vec3  dielectricF0 = mix(vec3(0.02), vec3(0.06), specStrength);
    vec3  F0_specTint  = mix(dielectricF0, specColorMap, specStrength * 0.9);
    vec3  F0_base      = mix(F0_specTint, baseColor, metalness);

    float specMaskTerm = dot(specColorMap, vec3(1.0));
    specMaskTerm = smoothstep(0.2, 1.0, specMaskTerm);

    // Shininess follows the material's roughness, which is read from the mask
    // and screen-blended with the colorset row above and was then going nowhere.
    // The exponent used to be a hardcoded 16 for every surface in the game --
    // low enough to smear one broad highlight across a whole garment, and
    // identical for matte cotton and polished leather. The range matches the
    // skin branch's.
    float shininess = mix(8.0, 128.0, clamp(1.0 - roughness, 0.0, 1.0));
    float specBP = pow(NdotH, shininess);
    vec3  specularTerm = (specBP * specMaskTerm) * F0_base;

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
