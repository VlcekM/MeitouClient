namespace Meitou.Game.Rendering.Objects;

/// <summary>
/// The lamps' GLSL (docs/render-lights.md), shared by the world's lighting (<c>kenshiLight</c>) and the probe trace. It needs the declarations
/// of <c>uLightGrid</c> (x, z of the grid's corner, its cell size, its cells per side: 0 while there are no lamps) and the samplers
/// <c>uLightCells</c> (RG32F per cell: first entry, count), <c>uLightIndex</c> (R32F entries: lamp numbers, <see cref="WorldLamps.IndexWidth"/>
/// per row) and <c>uLightData</c> (RGBA32F, a row per lamp: position and radius; radiance and type (1 a spot, else a point: 1 - n for n identical
/// fires as one); spot direction and cos of the outer half angle; cos of the inner half angle, falloff and room edge count; room heights and tile,
/// source radius and room run, inward footprint planes). <c>LAMP_DIFFUSE_ONLY</c> leaves the specular out; <c>LAMP_VISIBILITY</c> supplies the
/// trace's shadow query for interior sources; <c>LAMP_SKIN</c> (the characters) takes the diffuse term from
/// <c>vec3 lampSkinDiffuse(vec3 n, vec3 l)</c>, which the including shader defines.
/// </summary>
static class LampShaders
{
    /// <summary>
    /// A lamp tile's mapping (Gi.LampTiles): a sphere by octahedral directions, a cone by its plane, a little wider than the cone so a lookup at the
    /// rim stays inside. For the fill and for the lookup.
    /// </summary>
    public const string TileMapping = """
        const float LAMP_TILE_GUARD = 1.04;
        void lampBasis(vec3 a, out vec3 x, out vec3 y)
        {
            float s = a.z >= 0.0 ? 1.0 : -1.0, e = -1.0 / (s + a.z), f = a.x * a.y * e;
            x = vec3(1.0 + s * a.x * a.x * e, s * f, -s * a.x);
            y = vec3(f, s + a.y * a.y * e, -a.y);
        }
        float lampTileTan(float cosOuter) { return sqrt(max(1.0 - cosOuter * cosOuter, 0.0)) / max(cosOuter, 0.05) * LAMP_TILE_GUARD; }
        vec2 lampOctWrap(vec2 v) { return (1.0 - abs(v.yx)) * vec2(v.x >= 0.0 ? 1.0 : -1.0, v.y >= 0.0 ? 1.0 : -1.0); }
        vec2 lampOctUv(vec3 d)
        {
            vec2 p = d.xz / (abs(d.x) + abs(d.y) + abs(d.z));
            if (d.y < 0.0) p = lampOctWrap(p);
            return p * 0.5 + 0.5;
        }
        vec3 lampOctDir(vec2 uv)
        {
            vec2 p = uv * 2.0 - 1.0;
            float y = 1.0 - abs(p.x) - abs(p.y);
            if (y < 0.0) p = lampOctWrap(p);
            return normalize(vec3(p.x, y, p.y));
        }

        """;

    /// <summary>
    /// <c>lampTileVisibility</c>: how much of a lamp reaches a point, from its tile (<c>uLampTiles</c>; column 4 of the lamp's row: z the place, w
    /// the side, negative for a sphere, 0 none; column 5: x the lamp's radius). The penumbra is the lamp's own: its radius seen past the blockers a
    /// fixed spiral of lookups finds. A lookup r texels off counts only what stands nearer the lamp than the point by what the surface can gain over
    /// r texels on its slope: its own near edge is not a blocker, and a real blocker of that penumbra stands far nearer still. The depth of the
    /// surface's plane at each lookup was tried and dropped: at a graze it swings with the normal, and drew the ripples, then the terrain's facets,
    /// into the penumbra (**Observed**, spotlight-cross). Nothing here changes from frame to frame.
    /// </summary>
    public const string TileVisibility = """
        float lampTileAt(ivec2 corner, int side, ivec2 q)
        {
            return texelFetch(uLampTiles, corner + clamp(q, ivec2(0), ivec2(side - 1)), 0).r;
        }
        // Whether a point at depth receiver gets past the blockers, filtered over a texel.
        float lampTileLit(ivec2 corner, int side, vec2 st, float receiver)
        {
            vec2 at = st - 0.5, base = floor(at), f = at - base;
            ivec2 q = clamp(ivec2(base), ivec2(0), ivec2(side - 1)), r = clamp(ivec2(base) + 1, ivec2(0), ivec2(side - 1));
            float l00 = step(receiver, texelFetch(uLampTiles, corner + ivec2(q.x, q.y), 0).r);
            float l10 = step(receiver, texelFetch(uLampTiles, corner + ivec2(r.x, q.y), 0).r);
            float l01 = step(receiver, texelFetch(uLampTiles, corner + ivec2(q.x, r.y), 0).r);
            float l11 = step(receiver, texelFetch(uLampTiles, corner + ivec2(r.x, r.y), 0).r);
            return mix(mix(l00, l10, f.x), mix(l01, l11, f.x), f.y);
        }
        float lampTileVisibility(int lamp, vec3 toLamp, float d, vec3 n)
        {
            vec4 t = texelFetch(uLightData, ivec2(4, lamp), 0);
            int side = int(abs(t.w));
            if (side < 1) return 1.0;
            vec4 m = texelFetch(uLightData, ivec2(5, lamp), 0);
            float reach = texelFetch(uLightData, ivec2(0, lamp), 0).w, radius = m.x;
            vec3 l = toLamp / max(d, 1e-4);
            vec2 uv;
            float texelPerDepth;
            if (t.w < 0.0)
            {
                uv = lampOctUv(-l);
                texelPerDepth = 3.5 / float(side);
            }
            else
            {
                vec4 s = texelFetch(uLightData, ivec2(2, lamp), 0);
                float span = lampTileTan(s.w);
                vec3 x, y;
                lampBasis(s.xyz, x, y);
                float z = max(dot(-l, s.xyz), 1e-3);
                uv = vec2(dot(-l, x), dot(-l, y)) / z / span * 0.5 + 0.5;
                texelPerDepth = 2.0 * span / float(side);
            }
            float texel = texelPerDepth * d;
            float nl = clamp(dot(n, l), 0.03, 1.0);
            float slope = min(sqrt(1.0 - nl * nl) / nl, 3.0), margin = 0.5 + texel * (1.0 + slope);
            float slopeStep = texelPerDepth * slope, invReach = 1.0 / reach, dInv = d * invReach, marginInv = margin * invReach;
            int place = int(t.z), row = place / 128;
            ivec2 corner = ivec2(place - row * 128, row) * LAMP_TILE_UNIT;
            vec2 st = uv * float(side);
            #if defined(LAMP_SKIN) || defined(LAMP_TILE_CHEAP)
            // A character's skin, a hit of the traced light: one filtered lookup. Small, busy surfaces that overlap by the dozen, a light blurred anyway.
            return lampTileLit(corner, side, st, (d - margin - 2.0) * invReach);
            #endif

            // Is anything in the way of any part of the lamp, and how far off it: the region a blocker near the lamp can cover, read by a spiral.
            float search = clamp(radius / (texelPerDepth * max(0.1 * d, 15.0)), 1.5, 48.0);
            // The count is a constant on purpose: with one that follows the search's size (fewer lookups for a far lamp's coarse tile) the spiral's
            // cosines and sines are no longer folded at compile time, and every lit fragment paid 0.75 ms more a frame in a town.
            float sum = 0.0, held = 0.0;
            for (int k = 0; k < 48; k++)
            {
                float a = float(k) * 2.39996323, r = sqrt((float(k) + 0.5) / 48.0) * search;
                vec2 p = st + vec2(cos(a), sin(a)) * r;
                float v = lampTileAt(corner, side, ivec2(floor(p)));
                if (v < 0.9999 && v < dInv / (1.0 + r * slopeStep) - marginInv) { sum += v; held += 1.0; }
            }
            if (held < 0.5) return 1.0;
            float blocker = sum / held * reach;
            float spread = clamp(radius * max(d - blocker, 0.0) / max(blocker, 1.0) / texel, 1.5, 64.0);
            // Every lookup of the search blocked, and the penumbra no wider than the search: the lamp's whole disc is hidden. The filter would read 16 to
            // 256 more texels to say so, for every fragment in a building's shadow.
            if (held > 47.5 && spread <= search) return 0.0;

            // The filter: a fixed spiral of lookups over the penumbra, more for a wide one.
            float lit = 0.0;
            if (spread < 2.5)
            {
                // A narrow edge: a 12-tap Vogel spiral keeps close-up diagonal edges smooth without sawtooth steps (constant count so trig folds).
                for (int k = 0; k < 12; k++)
                {
                    float a = float(k) * 2.39996323, r = sqrt((float(k) + 0.5) / 12.0) * spread;
                    lit += lampTileLit(corner, side, st + vec2(cos(a), sin(a)) * r, dInv / (1.0 + r * slopeStep) - marginInv);
                }
                return lit / 12.0;
            }
            // A wide one: a spiral of filtered lookups (a single texel per lookup steps along the texels' grid, in plates at a close view).
            // Two loops of constant counts, not one whose count follows the spread: the spiral's cosines and sines fold at compile time only then.
            if (spread > 8.0)
            {
                for (int k = 0; k < 64; k++)
                {
                    float a = float(k) * 2.39996323, r = sqrt((float(k) + 0.5) / 64.0) * spread;
                    lit += lampTileLit(corner, side, st + vec2(cos(a), sin(a)) * r, dInv / (1.0 + r * slopeStep) - marginInv);
                }
                return lit / 64.0;
            }
            for (int k = 0; k < 32; k++)
            {
                float a = float(k) * 2.39996323, r = sqrt((float(k) + 0.5) / 32.0) * spread;
                lit += lampTileLit(corner, side, st + vec2(cos(a), sin(a)) * r, dInv / (1.0 + r * slopeStep) - marginInv);
            }
            return lit / 32.0;
        }

        """;

    /// <summary>
    /// The lamp functions (the class summary's inputs and switches): the game's attenuation, and <c>lampLight</c>, which adds the lamps around a
    /// surface point like the sun, with the surface's specular colour (<c>kenshiLight</c>) or a dielectric's (its shorter overload).
    /// </summary>
    public const string Lighting = """
        #ifndef LAMP_VISIBILITY
        #define LAMP_VISIBILITY(world, n, toLamp, indoor, emitter) 1.0
        #endif
        // How far past its room's footprint an interior lamp still lights this surface, beyond the rows' own margin (WorldLamps.RoomInteriorSlack).
        #ifndef LAMP_ROOM_SLACK
        #define LAMP_ROOM_SLACK 0.0
        #endif
        // The share of a lamp's light a ground-blended face takes (nFace the face's geometric normal, nGround the ground's, l towards the lamp,
        // share the fillet's indirect share): lamps behind the geometric face cannot leak through the upward-tilted fillet normal, and grazing lamps
        // fade to the face's own share as in tobSunFace.
        float lampBandFace(vec3 nFace, vec3 nGround, vec3 l, float share)
        {
            float faceNl = dot(nFace, l);
            if (faceNl <= 0.0) return 0.0;
            float groundNl = max(dot(nGround, l), 1e-3);
            float ratio = clamp(faceNl / groundNl, 0.0, 1.0);
            float whole = max(ratio, smoothstep(0.0, 0.5, ratio));
            float curve = mix(ratio, whole, smoothstep(-0.3, 0.0, nFace.y));
            return min(smoothstep(0.0, 0.05, faceNl), mix(1.0, curve, smoothstep(0.0, 0.25, share)));
        }
        #ifndef LAMP_FACE_SHARE
        #define LAMP_FACE_SHARE(l) 1.0
        #endif
        // The game's light attenuation (docs/formats/lights.md, WorldLights.Attenuation): not inverse-square, 1 at the lamp, 0 at its radius.
        float lampAttenuation(float d, float radius)
        {
            float x = clamp(d / radius, 0.0, 1.0);
            if (x < 0.649) return 0.2 + 0.8 * (1.0 - x) * (1.0 - x) * (1.0 - x);
            if (x < 0.8) return 0.242 - 3.0 * (x - 0.6) * (x - 0.6);
            return 3.0 * (x - 1.0) * (x - 1.0);
        }
        #ifdef LAMP_SKIN
        vec3 lampSkinDiffuse(vec3 n, vec3 l);
        #endif
        // How the lamps are lit (Sky.LightModel, uLightModel): x 1 the normalised specular, y 1 linear light, z the lamps' response in it. Set around
        // the call by kenshiLight (and the lamp shadows' kernel); every other caller (probes, particles) keeps the game's lamps.
        vec4 lampModel = vec4(0.0);
        // Encoded light to linear light, the 2.2 power the game's light is shown with, and back; odd, so a value a little below zero stays below.
        vec3 lightDecode(vec3 encoded) { return sign(encoded) * pow(abs(encoded), vec3(2.2)); }
        vec3 lightEncode(vec3 light) { return sign(light) * pow(abs(light), vec3(1.0 / 2.2)); }
        // Kulla-Conty / Turquin punctual multi-scatter compensation for the game's GGX_OPT3 lobe (KenshiNative knPunctualEss / knPunctualMultiScatter):
        // polynomial fit to the lobe's directional albedo Ess(a, N.V) over a = (1 - 0.99 * gloss)^2 and w = mu / (mu + 2a), clamped to [0.25, 1].
        vec3 lightPunctualMultiScatter(vec3 specColour, float a, float nv)
        {
            float mu = clamp(nv, 0.02, 1.0);
            float w = mu / (mu + 2.0 * a);
            float c0 = 0.53424742 + w * (0.54367675 + w * (0.32263926 + w * -0.40043228));
            float c1 = -0.03725003 + w * (-0.16194787 + w * (0.14518874 + w * -0.053706822));
            float c2 = -0.11312755 + w * (-0.67904835 + w * (-4.5518319 + w * 4.0227005));
            float c3 = 0.060656205 + w * (-0.10073931 + w * (3.7078526 + w * -3.0100178));
            float ess = clamp(c0 + a * (c1 + a * (c2 + a * c3)), 0.25, 1.0);
            return 1.0 + specColour * (1.0 / ess - 1.0);
        }
        // A lamp's highlight per unit of its light and of N.L (the sun's, CalcPunctualLight).
        vec3 lampGlint(vec3 n, vec3 v, vec3 l, float a, float a2, vec3 specColour)
        {
            vec3 h = normalize(v + l);
            float nh = clamp(dot(n, h), 0.0, 1.0), lh = clamp(dot(l, h), 0.0, 1.0);
            float denom = max(nh * nh * (a2 - 1.0) + 1.0, 1e-6);
            float D = a2 / (3.14159265358979 * denom * denom);
            float fresnel = exp2((-5.55473 * lh - 6.98316) * lh);
            float k2 = a * 0.5, vis = 1.0 / (lh * lh * (1.0 - k2 * k2) + k2 * k2);
            // lampModel.x: the specular made consistent with the diffuse (Sky.LightModel.SpecularNormalisation) and punctual multi-scatter.
            float norm = lampModel.x > 0.5 ? LIGHT_SPECULAR_NORM : 1.0;
            vec3 glint = D * (specColour * vis + (1.0 - specColour) * fresnel * vis);
            if (lampModel.x > 0.5) glint *= lightPunctualMultiScatter(specColour, a, dot(n, v));
            return glint / 3.14159265358979 * norm;
        }
        #ifndef LAMP_DIFFUSE_ONLY
        bool lampContainsPoint(int lamp, int edges, vec3 world)
        {
            vec2 height = texelFetch(uLightData, ivec2(4, lamp), 0).xy;
            if (world.y < height.x || world.y > height.y) return false;

            for (int e = 0; e < edges; e++)
            {
                vec3 plane = texelFetch(uLightData, ivec2(6 + e, lamp), 0).xyz;
                if (dot(plane.xy, world.xz) + plane.z + LAMP_ROOM_SLACK < 0.0) return false;
            }
            return true;
        }
        #endif
        // The lamps around a surface point, added like the sun (diffuse to be multiplied by the albedo, and the specular), unshadowed as in the game.
        // specColour: the surface's specular colour (F0), fresnelDiffuse the diffuse's share, as the sun's (deferred.hlsl light_fs: a metal's F0 is its
        // albedo, CalcPunctualLight's diffuse takes FresnelDiffuse of it).
        void lampLight(vec3 world, vec3 n, vec3 v, float a, float a2, vec3 specColour, float fresnelDiffuse, inout vec3 diffuse, inout vec3 specular)
        {
            ivec2 cell = ivec2(floor((world.xz - uLightGrid.xy) / uLightGrid.z));
            int cells = int(uLightGrid.w);
            if (cell.x < 0 || cell.y < 0 || cell.x >= cells || cell.y >= cells) return;
            vec2 entry = texelFetch(uLightCells, cell, 0).rg;
            int first = int(entry.x), count = int(entry.y);
            #ifndef LAMP_DIFFUSE_ONLY
            int lastRoom = -1;
            bool inside = false;
            #endif
            for (int i = 0; i < count; i++)
            {
                int k = first + i;
                int lamp = int(texelFetch(uLightIndex, ivec2(k % LAMP_INDEX_WIDTH, k / LAMP_INDEX_WIDTH), 0).r);
                #ifdef LAMP_ONLY
                if (lamp != LAMP_ONLY) continue;
                #endif
                vec4 p = texelFetch(uLightData, ivec2(0, lamp), 0);
                vec3 toLamp = p.xyz - world;
                float d = length(toLamp);
                if (d >= p.w) continue;
                vec4 s2 = texelFetch(uLightData, ivec2(3, lamp), 0);
                int edges = int(s2.z);
                vec3 l = toLamp / max(d, 1e-4);
                vec4 c = texelFetch(uLightData, ivec2(1, lamp), 0);
                // How many identical fires the lamp stands for (WorldLamps, MergedFires): their light adds up, each as this one's.
                float fires = max(1.0 - c.w, 1.0);
                float shape = lampAttenuation(d, p.w);
                if (c.w > 0.5)
                {
                    vec4 s = texelFetch(uLightData, ivec2(2, lamp), 0);
                    float cosAngle = dot(s.xyz, -l);
                    if (cosAngle <= s.w) continue;
                    shape *= s2.x - s.w < 1e-5 ? 1.0 : clamp(pow(clamp((cosAngle - s.w) / (s2.x - s.w), 0.0, 1.0), s2.y), 0.0, 1.0);
                }
                #ifndef LAMP_DIFFUSE_ONLY
                // Reject pixels outside the spotlight before walking the room walls. Traced lamps use actual visibility instead.
                if (edges > 0)
                {
                    int room = int(texelFetch(uLightData, ivec2(5, lamp), 0).y);
                    if (room != lastRoom)
                    {
                        inside = lampContainsPoint(lamp, edges, world);
                        lastRoom = room;
                    }
                    if (!inside) continue;
                }
                #endif
                float faceShare = LAMP_FACE_SHARE(l);
                if (faceShare <= 0.0) continue;
                #ifdef LAMP_RANK
                LAMP_RANK(lamp, l, d, c.rgb * fires, shape * faceShare, uint(s2.w));
                #endif
                float nl = dot(n, l);
                float lampNl = abs(nl);   // the linear response's N.L (deferred.hlsl light_fs: the raw N.L)
                #ifdef LAMP_SKIN
                // The characters' Meitou skin (CharacterShaders.lampSkinDiffuse): the lamp's diffuse term wraps past the terminator as the sun's does.
                vec3 diffuseNl = lampSkinDiffuse(n, l);
                if (max(diffuseNl.r, max(diffuseNl.g, diffuseNl.b)) <= 0.0) continue;
                nl = max(nl, 0.0);
                #else
                if (nl <= 0.0) continue;
                vec3 diffuseNl = vec3(nl);
                #endif
                // Linear light (lampModel.y): the colour times the power is the encoded light the game's lamps were tuned by, as it shows on a white
                // surface facing the lamp (CalcPunctualLight's pi), so it is decoded at pi times the colour and the pi handed back; the attenuation and
                // the cone are fractions of that light and stay out of the decode. Their product with N.L, and the visibility, are raised to the lamps'
                // response (lampModel.z), so one lamp shows as the game's (KenshiNative's tuned linear look).
                bool linear = lampModel.y > 0.5;
                bool tuned = linear && lampModel.z > 0.0;
                // The fires' count goes on after the decode: n lamps add as light, not as one of n times the encoded colour.
                vec3 radiance = (linear ? lightDecode(c.rgb * 3.14159265358979) / 3.14159265358979 : c.rgb) * (shape * fires);
                if (tuned) radiance *= pow(max(lampNl * shape, 1e-6), lampModel.z - 1.0);
                if (faceShare < 1.0) radiance *= tuned ? pow(faceShare, lampModel.z) : faceShare;
                float seen = LAMP_VISIBILITY(world, n, toLamp, edges, uint(s2.w));
                if (seen <= 0.0) continue;
                if (seen < 1.0) radiance *= tuned ? pow(seen, lampModel.z) : seen;
                diffuse += 3.14159265358979 * diffuseNl * radiance * fresnelDiffuse;
                #ifndef LAMP_DIFFUSE_ONLY
                vec3 glint = nl > 0.0 ? nl * lampGlint(n, v, l, a, a2, specColour) : vec3(0.0);
                specular += radiance * glint;
                #endif
            }
        }
        // A dielectric's lamps (F0 0.04): the probes, the particles, the lamp shadows' rebuilt light.
        void lampLight(vec3 world, vec3 n, vec3 v, float a, float a2, inout vec3 diffuse, inout vec3 specular)
        {
            lampLight(world, n, v, a, a2, vec3(0.04), LAMP_DIFFUSE, diffuse, specular);
        }

        """;

    /// <summary>
    /// The defines <see cref="Lighting"/> needs, ahead of it.
    /// </summary>
    public static string Defines => $"#define LAMP_INDEX_WIDTH {WorldLamps.IndexWidth}\n" +
        $"#define LAMP_TILE_UNIT {Gi.LampTiles.MinTile}\n" +
        $"#define LIGHT_SPECULAR_NORM {Sky.LightModel.SpecularNormalisation.ToString("0.0########", System.Globalization.CultureInfo.InvariantCulture)}\n" +
        $"#define LAMP_DIFFUSE {(1 - Data.World.KenshiLighting.DielectricSpecular).ToString("0.0########",
            System.Globalization.CultureInfo.InvariantCulture)}\n";
}
