// What a character-colour material is drawn from: skin, iris, tattoo and hair.
// One declaration for the shaders that share it (charTexLayout and the palette),
// so the block here and the floats the renderer packs into it -- one line to a
// vec4, in BuildCharacterMaterial -- have a single shape to agree on.

// Raw game textures. Skin and iris carry a diffuse; hair and tattoo do not.
layout(set = 1, binding = 0) uniform texture2D tex_Diffuse;
layout(set = 1, binding = 1) uniform texture2D tex_Normal;
layout(set = 1, binding = 2) uniform texture2D tex_Mask;
// The shared 64-layer tile arrays, which skin samples exactly as gear does
layout(set = 1, binding = 3) uniform texture2DArray tex_TileNorm;
layout(set = 1, binding = 4) uniform texture2DArray tex_TileOrb;
layout(set = 1, binding = 5) uniform sampler SharedSampler;

layout(set = 1, binding = 6) uniform CharParams {
    vec4 diffuseMul;    // g_DiffuseColor, squared
    vec4 emissiveMul;   // g_EmissiveColor, squared
// rgb: iris, the sclera colour constant, squared
// a:   iris, the luminance of g_SpecularColor -- what it writes as o1.x
    vec4 secondary;
// x: alpha multiplier, y: allow translucency, z: has diffuse,
// w: g_ShaderID 0x59BDA0B1, the row of the lighting table (scene.glsl)
    vec4 misc;
// x: bonus colour role, y: bonus blends (1) or replaces (0),
// z: second bonus role, w: is hrothgar
    vec4 roles;
// x: hair reads its alpha from UV2 rather than UV1
// y: skin's lip roughness multiplier, 0x3632401A (cb0[3].w)
// z: skin, the body variant of skin.shpk (shader key 0x380CAED0 = 0x2BDB45F1)
    vec4 flags;
// x g_AlphaThreshold 0x29AC0223, y g_NormalScale 0xB5545FBB,
// z vertex alpha blend 0xAD94E254, w LOD bias 0x39551220
    vec4 hairParams;
// iris.shpk constants, by their real ids. See the iris block in
// character_colored.frag.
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
// skin.shpk's tile detail: xy scale 0x2E60B071 (cb0[7].xy)
    vec4 tileA;
// x layer index 0x4255F2F4 (cb0[10].z), y strength 0x12C6AC9F (cb0[10].w),
// z LOD bias 0x6421DD30 (cb0[19].x)
    vec4 tileB;
// The sheen the composites add to albedo: x rate 0x800EE35F (cb0[11].z),
// y tint 0x1F264897 (cb0[11].w), z aperture 0xF490F76E (cb0[12].x)
// w: iris, what it writes as the G-buffer's third channel 0x66C93D3E
//    (cb0[13].z)
    vec4 sheen;
// rgb: g_SpecularColor 0xCB0338DC (cb0[1].xyz), as authored
// w:   iris, the sphere map layer of its catchlight 0x074953E9 (cb0[4].w)
    vec4 specColor;
// iris.shpk's glow: x 0x8EA14846 (cb0[14].x) carries the emissive colour
// toward the option colour scaled by y 0x7918D232 (cb0[14].y);
// z 0x7DABA471 (cb0[13].x) is how strongly a limbal ring glows
    vec4 irisGlow;
} charParams;

// g_SamplerDecal: the face paint, bound on the face's skin and on its brows
// and lashes (hair.shpk's face variant), and blank black on every other
// material
layout(set = 1, binding = 7) uniform texture2D tex_Decal;

// The player's palette, shared by every character material and rewritten in
// place when a colour changes. Roles index into it; a role of 0 means the
// material does not use a bonus colour at all.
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
