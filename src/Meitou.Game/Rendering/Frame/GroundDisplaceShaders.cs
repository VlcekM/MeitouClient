namespace Meitou.Game.Rendering.Frame;

/// <summary>
/// How far the drawn ground stands over the height map at a point (docs/render-terrain.md "Ground relief"): what the terrain's evaluation stage
/// (<c>Terrain.TerrainShaders.PatchEvaluation</c>, <c>reliefMove</c>) moves its mesh by, for what is drawn against the ground, the objects' and the
/// rocks' contact band (<see cref="GroundBandShaders"/>).
/// </summary>
static class GroundDisplaceShaders
{
    /// <summary>
    /// The names <see cref="Functions"/> takes from the frame's constants, as the terrain's own program calls the same resources.
    /// </summary>
    public const string TerrainNames = """

        uniform vec4 uGroundCliff;
        #define uGroundRelief uRelief
        #define uGroundHeightArray uHeight
        #define uGroundCellGrid uCellGrid
        #define uGroundCells uCells
        #define uGroundBlendMap uBlendMap
        #define uGroundRegion uRegion
        #define uGroundOverlay uOverlay
        #define uGroundParams uParams

        """;

    /// <summary>
    /// The GLSL: <c>groundDisplaceOffset(xz, height, normal, distance)</c>, the drawn ground's height over the smooth ground's (<c>height</c>, of
    /// <c>normal</c>), and <c>groundDisplaceMost</c>, the most it is there; <c>GROUND_DISPLACE_MOST</c>, the most it is anywhere. Needs
    /// <c>Terrain.TerrainShaders.CliffStrataFunctions</c> before it.
    /// </summary>
    public const string Functions = """

        #define GROUND_DISPLACE_MOST 10.0

        // A layer's depth factor (TerrainShaders reliefDepth).
        float groundReliefDepth(float layer, vec2 scale)
        {
            float r = texelFetch(uGroundRelief, ivec2(int(layer), 0), 0).r;
            if (r <= 0.0) return 0.0;
            float tile = 5000.0 / max(0.5 * (scale.x + scale.y), 1e-3);
            return min(pow(uGroundReliefTune.x * r * tile / 2.0, uGroundReliefTune.y), uGroundReliefTune.z);
        }

        // A layer's height is read at the level whose texels are half a segment apart, as the mesh carries it.
        float groundReliefLayerOffset(vec2 xz, float layer, vec2 scale, float share, float segment, float texels)
        {
            if (share <= 0.0) return 0.0;
            float depth = groundReliefDepth(layer, scale);
            if (depth <= 0.0) return 0.0;
            float texelsPerUnit = 0.5 * (scale.x + scale.y) * texels / 5000.0;
            vec3 c = vec3(xz / 5000.0 * scale, layer);
            float lod = segment > 0.0 ? max(0.0, log2(2.0 * segment * texelsPerUnit)) : 0.0;
            float broad = uGroundDisplace.w > 0.0 ? textureLod(uGroundHeightArray, c, max(0.0, log2(0.5 * uGroundDisplace.w * texelsPerUnit))).r : 0.5;
            return share * depth * (textureLod(uGroundHeightArray, c, lod).r - broad);
        }

        // The cliff layer's height about its middle at p on ground of normal n, in depth factors (reliefMove's cliff).
        float groundReliefCliff(vec3 p, vec3 n, float layer, vec2 scale, vec2 distort, float segment, float texels)
        {
            float depth = groundReliefDepth(layer, scale) * uGroundCliff.w;
            if (depth <= 0.0) return 0.0;
            vec2 cb = max(abs(normalize(n.xz + vec2(1e-5))) - 0.2, vec2(0.0)) * 7.0;
            cb *= cb;
            cb /= max(cb.x + cb.y, 1e-5);
            if (n.y > 0.995) cb = vec2(0.5);
            float vert = 1.0 - p.y / 5000.0 + (cos(p.x * distort.x) + cos(p.z * distort.x)) * distort.y;
            float lod = segment > 0.0 ? max(0.0, log2(2.0 * segment * 0.5 * (scale.x + scale.y) * texels / 5000.0)) : 0.0;
            float hx = textureLod(uGroundHeightArray, vec3(vec2(p.z / 5000.0, vert) * scale, layer), lod).r;
            float hz = textureLod(uGroundHeightArray, vec3(vec2(p.x / 5000.0, vert) * scale, layer), lod).r;
            return depth * (cb.x * hx + cb.y * hz - 0.5);
        }

        // The relief at p (x up by the ground's layers, y along the normal by the cliff's, both in depth factors, z the cliff layer's cover).
        vec3 groundReliefAt(vec3 p, vec3 planeN, float segment)
        {
            vec2 xz = p.xz;
            vec2 world01 = (xz + uAtmoMaps.w) / (2.0 * uAtmoMaps.w);
            ivec2 cell = clamp(ivec2(floor(world01 * uGroundCellGrid)), ivec2(0), ivec2(uGroundCellGrid) - 1);
            uvec4 slots = texelFetch(uGroundCells, ivec2(cell.x * 2, cell.y), 0);
            uint slot4 = texelFetch(uGroundCells, ivec2(cell.x * 2 + 1, cell.y), 0).r;
            vec4 weights = textureLod(uGroundBlendMap, world01, 0.0);
            float rest = max(0.0, 1.0 - dot(weights, vec4(1.0)));
            vec4 overlay = vec4(0.0);
            if (uGroundRegion.z > 0.0)
            {
                vec2 wuv = (xz - uGroundRegion.xy) * uGroundRegion.zw;
                if (all(greaterThan(wuv, vec2(0.0))) && all(lessThan(wuv, vec2(1.0))))
                {
                    overlay = textureLod(uGroundOverlay, fract((xz + uAtmoMaps.w) * uGroundRegion.zw), 0.0);
                    overlay.r = max(overlay.r, overlay.g);
                }
            }
            float slope = 1.0 - planeN.y;
            float texels = float(textureSize(uGroundHeightArray, 0).x);
            vec3 sum = vec3(0.0);
            float total = 0.0;
            for (int k = 0; k < 5; k++)
            {
                uint b = k == 0 ? slots.x : k == 1 ? slots.y : k == 2 ? slots.z : k == 3 ? slots.w : slot4;
                float wk = k == 0 ? weights.x : k == 1 ? weights.y : k == 2 ? weights.z : k == 3 ? weights.w : rest;
                if (b >= 254u || wk < 0.01) continue;
                total += wk;
                int bi = int(b);
                vec4 smin = texelFetch(uGroundParams, ivec2(5, bi), 0);
                vec4 smax = texelFetch(uGroundParams, ivec2(6, bi), 0);
                vec4 sblend = texelFetch(uGroundParams, ivec2(7, bi), 0);
                vec4 w = smoothstep(smin - sblend, smin, vec4(slope)) * smoothstep(smax + sblend, smax, vec4(slope));
                float top = 1.0 - w.y, aboveDirt = top * (1.0 - overlay.a), aboveSlope = aboveDirt * (1.0 - overlay.b);
                vec4 la = texelFetch(uGroundParams, ivec2(0, bi), 0);
                vec4 lb = texelFetch(uGroundParams, ivec2(1, bi), 0);
                vec4 sA = texelFetch(uGroundParams, ivec2(2, bi), 0);
                if (w.y > 0.0)
                {
                    vec2 distort = texelFetch(uGroundParams, ivec2(10, bi), 0).xy;
                    sum.yz += wk * w.y * vec2(lb.w * groundReliefCliff(p, planeN, la.z, sA.zw, distort, segment, texels), 1.0);
                }
                if (top <= 0.0) continue;
                vec4 sB = texelFetch(uGroundParams, ivec2(3, bi), 0);
                vec4 sC = texelFetch(uGroundParams, ivec2(4, bi), 0);
                float ground = groundReliefLayerOffset(xz, la.x, sB.xy, aboveSlope * (1.0 - w.x) * (1.0 - overlay.r), segment, texels);
                if (uGroundDisplace.z > 0.0)
                {
                    ground += groundReliefLayerOffset(xz, la.w, sB.zw, uGroundDisplace.z * aboveSlope * (1.0 - w.x) * overlay.r, segment, texels)
                         + groundReliefLayerOffset(xz, la.y, sA.xy, uGroundDisplace.z * aboveSlope * w.x, segment, texels)
                         + groundReliefLayerOffset(xz, lb.x, sC.xy, uGroundDisplace.z * aboveDirt * overlay.b, segment, texels)
                         + groundReliefLayerOffset(xz, lb.y, sC.zw, uGroundDisplace.z * top * overlay.a, segment, texels);
                }
                sum.x += wk * ground * lb.w;
            }
            return total > 0.0 ? sum / total : vec3(0.0);
        }

        // How far the mesh is moved at the undisplaced ground point p: x straight up, y along the normal (PatchEvaluation).
        vec2 groundMoveAt(vec3 p, vec3 planeN, float dist)
        {
            float segment = max(0.6, dist * 0.004) / max(abs(uGroundReliefTune.w), 0.1);
            vec3 relief = groundReliefAt(p, planeN, segment);
            float depth = uGroundDisplace.x * (1.0 - smoothstep(0.6 * uGroundDisplace.y, uGroundDisplace.y, dist));
            float strata = 0.0, cliffDepth = depth;
            float steep = uGroundCliff.x > 0.0 && dist < uGroundCliff.y ? smoothstep(uGroundCliff.z, uGroundCliff.z + 0.16, 1.0 - planeN.y) * relief.z : 0.0;
            if (steep > 0.0)
            {
                steep *= uGroundCliff.x * (1.0 - smoothstep(0.6 * uGroundCliff.y, uGroundCliff.y, dist));
                cliffDepth = max(cliffDepth, steep);
                strata = cliffStrata(p, segment) * 0.70 * steep;
            }
            float cap = max(uGroundDisplace.x, uGroundCliff.x) * 1.4;
            return vec2(relief.x * depth, clamp(relief.y * cliffDepth + strata, -cap, cap));
        }

        // The most the drawn ground stands over or under the smooth ground of this normal: the ripples, and a steep side's strata.
        float groundDisplaceMost(vec3 planeN, float dist)
        {
            if (uGroundDisplace.x <= 0.0 || dist >= uGroundDisplace.y) return 0.0;
            return uGroundCliff.x > 0.0 && 1.0 - planeN.y > uGroundCliff.z ? GROUND_DISPLACE_MOST : 2.5;
        }

        // A steep side moves along its normal, so the point drawn over xz comes from further along the slope: found in two steps.
        float groundDisplaceOffset(vec2 xz, float height, vec3 planeN, float dist)
        {
            if (uGroundDisplace.x <= 0.0 || dist >= uGroundDisplace.y || uGroundCellGrid.x <= 0.0) return 0.0;
            float up = max(planeN.y, 0.35);
            vec2 move = groundMoveAt(vec3(xz.x, height, xz.y), planeN, dist);
            if (abs(move.y) > 0.25)
            {
                vec2 back = -planeN.xz * move.y;
                move = groundMoveAt(vec3(xz.x + back.x, height - dot(planeN.xz, back) / up, xz.y + back.y), planeN, dist);
            }
            return clamp(move.x + move.y / up, -GROUND_DISPLACE_MOST, GROUND_DISPLACE_MOST);
        }

        """;
}
