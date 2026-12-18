// How the scene target holds light: as its square root.
//
// That is the game's own choice. Every one of its composite passes ends
//
//   sqrt r0.xyz, r0.xyzx
//   mul  o0.xyz, r0.xyzx, cb1[3].xxxx
//
// and whatever reads the picture back squares it first -- characterglass.shpk
// on g_SamplerFinalColor, the tone map on its input. The target is still
// float, and a highlight can still be many times white.
//
// It matters because of everything that BLENDS into the target. A blend works
// on the numbers stored, so the game's soft things -- an eyebrow, the tip of a
// lock of hair, a veil -- are mixed in this encoding, and were painted to look
// right mixed in it. Held as plain light, a dark stroke at half strength over
// skin comes out a good deal paler than the same stroke does in the game.
// This renderer drew the scene that way for a while, and every eyebrow faded.

vec3 toScene(vec3 light){ return sqrt(max(light, vec3(0.0))); }

vec3 fromScene(vec3 stored){ return stored * stored; }
