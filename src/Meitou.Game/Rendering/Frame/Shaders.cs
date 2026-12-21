using Meitou.Game.Rendering.Sky;

namespace Meitou.Game.Rendering.Frame;

/// <summary>
/// The viewer's own GLSL (GLSL 3.30 core): skinning, a directional light, optional normal and dual maps.
/// </summary>
static class Shaders
{
    /// <summary>
    /// The mesh vertex shader: skinned by up to four bones, passing the world position, normal, tangent, texture coordinates and vertex colour on.
    /// </summary>
    public const string MeshVertex = """
        #version 330 core
        layout(location = 0) in vec3 aPosition;
        layout(location = 1) in vec3 aNormal;
        layout(location = 2) in vec2 aUv;
        layout(location = 3) in vec4 aTangent;
        layout(location = 4) in vec4 aColour;
        layout(location = 5) in uvec4 aBones;
        layout(location = 6) in vec4 aWeights;

        uniform mat4 uViewProjection;
        uniform mat4 uModel;
        uniform bool uSkinned;
        uniform mat4 uBones[128];

        out vec3 vWorld;
        out vec3 vNormal;
        out vec4 vTangent;
        out vec2 vUv;
        out vec4 vColour;

        void main()
        {
            mat4 skin = mat4(1.0);
            if (uSkinned && dot(aWeights, vec4(1.0)) > 0.0)
                skin = uBones[aBones.x] * aWeights.x + uBones[aBones.y] * aWeights.y
                     + uBones[aBones.z] * aWeights.z + uBones[aBones.w] * aWeights.w;
            mat4 world = uModel * skin;
            vec4 p = world * vec4(aPosition, 1.0);
            vWorld = p.xyz;
            mat3 n = mat3(world);
            vNormal = n * aNormal;
            vTangent = vec4(n * aTangent.xyz, aTangent.w);
            vUv = aUv;
            vColour = aColour;
            gl_Position = uViewProjection * p;
        }
        """;

    /// <summary>
    /// The ground's height under a point for the terrain-object blend, from the terrain's published heightmaps (the fine one faded into the coarse
    /// grid over its band): <c>groundBlendHeight</c> with its uniforms, shared by the mesh fragment shader and the objects' band pass vertex
    /// shader (BuildingLodShaders.BandVertexNative).
    /// </summary>
    public const string GroundHeight = """
        uniform sampler2D uGroundHeightCoarse;
        uniform sampler2D uGroundHeightFine;
        uniform vec4 uGroundCoarseRect;
        uniform vec4 uGroundFineRect;
        uniform vec2 uGroundCoarseCells;
        uniform vec2 uGroundFineCells;
        uniform float uGroundFineBand;
        uniform int uGroundHasFine;

        float groundGridHeight(sampler2D s, vec2 p, vec4 rect, vec2 cells)
        {
            vec2 t = (p - rect.xy) / (rect.zw - rect.xy);
            return texture(s, (t * cells + 0.5) / (cells + 1.0)).r * 9800.0;
        }

        float groundFineWeight(vec2 p)
        {
            if (uGroundHasFine == 0 || uGroundFineCells.x <= 0.0) return 0.0;
            vec2 d = min(p - uGroundFineRect.xy, uGroundFineRect.zw - p);
            return clamp(min(d.x, d.y) / max(uGroundFineBand, 1.0), 0.0, 1.0);
        }

        float groundBlendHeight(vec2 p)
        {
            float w = groundFineWeight(p);
            if (w >= 1.0) return groundGridHeight(uGroundHeightFine, p, uGroundFineRect, uGroundFineCells);
            float c = groundGridHeight(uGroundHeightCoarse, p, uGroundCoarseRect, uGroundCoarseCells);
            return w <= 0.0 ? c : mix(c, groundGridHeight(uGroundHeightFine, p, uGroundFineRect, uGroundFineCells), w);
        }
        """;

    /// <summary>
    /// The mesh fragment shader: a directional light, optional normal and dual maps, with the sky's atmosphere functions included.
    /// </summary>
    public static readonly string MeshFragment = "#version 330 core\n" + AtmosphereShaders.Functions
        + "\n#ifndef NO_GROUND_BLEND\n" + GroundBandShaders.Functions + "\n#endif\n" + """
        in vec3 vWorld;
        in vec3 vNormal;
        in vec4 vTangent;
        in vec2 vUv;
        in vec4 vColour;

        uniform sampler2D uDiffuse;
        uniform sampler2D uNormal;
        uniform sampler2D uDiffuse2;
        uniform sampler2D uNormal2;
        uniform sampler2D uHeadDiffuse;
        uniform sampler2D uHeadNormal;
        uniform bool uHasHead;
        uniform bool uNormalSwizzled;   // X in alpha, Y in green, Z rebuilt ("DXT5 normal")
        uniform bool uHasDiffuse;
        uniform bool uHasNormal;
        uniform bool uHasDual;
        uniform bool uTriplanar;
        uniform float uTriplanarScale;
        uniform vec2 uTile;
        uniform int uAlphaSource;      // 0 none, 1 diffuse alpha, 2 normal-map alpha, 3 diffuse channel
        uniform int uAlphaChannel;
        uniform int uGreyChannel;      // >= 0: diffuse is one channel of the texture, tinted
        uniform vec3 uTint;
        uniform float uAlphaThreshold;
        uniform bool uEmissive;
        uniform bool uUseVertexColour;
        uniform float uSpecular;
        uniform vec3 uLightDir;        // towards the light
        uniform vec3 uEye;
        uniform bool uWireframe;
        uniform vec3 uFlatColour;
        uniform uint uSurface;         // weather bits of the draw (below)
        uniform vec3 uFogColour;       // world view: distance haze (off while uFogDistance is 0)
        uniform float uFogDistance;
        #ifndef NO_GROUND_BLEND
        uniform sampler2D uGroundColour;
        uniform vec4 uGroundRegion;
        uniform vec2 uGroundCellGrid;
        uniform float uGroundFarLod;   // far-array level threshold from which a layer sample reads the far arrays (the terrain's uFarLod)
        uniform sampler2DArray uGroundDiffuse;
        uniform sampler2DArray uGroundDiffuseFar;
        uniform sampler2DArray uGroundNormal;
        uniform sampler2DArray uGroundNormalFar;
        uniform sampler2DArray uGroundDiffuseMid;
        uniform sampler2DArray uGroundNormalMid;
        uniform sampler2DArray uGroundDiffuseHigh;
        uniform sampler2DArray uGroundNormalHigh;
        uniform sampler2D uGroundParams;
        uniform usampler2D uGroundCells;
        uniform sampler2D uGroundBlendMap;
        uniform sampler2D uGroundOverlay;
        uniform sampler2D uGroundColourMap;
        uniform sampler2DArray uGroundHeightArray;
        uniform sampler2D uGroundRelief;
        uniform vec4 uGroundDisplace;
        uniform vec4 uGroundReliefTune;
        #endif

        out vec4 fragColour;

        #ifndef NO_GROUND_BLEND

        """ + GroundHeight + """

        // groundGridHeight with the four heights fetched and blended here, as the terrain's gridHeightExact (a copy: the terrain program has its own
        // helpers): the sampler blends with 8 bits of a cell, so along a wall, where the point moves slowly through the cell, the height climbed in
        // steps, and the band's ground, read off the face in proportion to the height (tobFoldOut), drew them as teeth along the contact
        // (**Observed**, Sho Battai's walls at 17:30).
        float groundGridHeightExact(sampler2D s, vec2 p, vec4 rect, vec2 cells)
        {
            vec2 t = clamp((p - rect.xy) / (rect.zw - rect.xy), 0.0, 1.0) * cells, cell = min(floor(t), cells - 1.0), f = t - cell;
            ivec2 q = ivec2(cell);
            float h00 = texelFetch(s, q, 0).r, h10 = texelFetch(s, q + ivec2(1, 0), 0).r;
            float h01 = texelFetch(s, q + ivec2(0, 1), 0).r, h11 = texelFetch(s, q + ivec2(1, 1), 0).r;
            return mix(mix(h00, h10, f.x), mix(h01, h11, f.x), f.y) * 9800.0;
        }

        // groundGridHeightExact plus its analytic bilinear normal from the same four corner fetches (avoids 16 extra heightmap taps per band pixel).
        vec4 groundGridHeightNormalExact(sampler2D s, vec2 p, vec4 rect, vec2 cells)
        {
            vec2 step = (rect.zw - rect.xy) / max(cells, vec2(1.0));
            vec2 t = clamp((p - rect.xy) / (rect.zw - rect.xy), 0.0, 1.0) * cells, cell = min(floor(t), cells - 1.0), f = t - cell;
            ivec2 q = ivec2(cell);
            float h00 = texelFetch(s, q, 0).r * 9800.0, h10 = texelFetch(s, q + ivec2(1, 0), 0).r * 9800.0;
            float h01 = texelFetch(s, q + ivec2(0, 1), 0).r * 9800.0, h11 = texelFetch(s, q + ivec2(1, 1), 0).r * 9800.0;
            float h = mix(mix(h00, h10, f.x), mix(h01, h11, f.x), f.y);
            float dhdx = mix(h10 - h00, h11 - h01, f.y) / max(step.x, 1e-4);
            float dhdz = mix(h01 - h00, h11 - h10, f.x) / max(step.y, 1e-4);
            return vec4(normalize(vec3(-dhdx, 1.0, -dhdz)), h);
        }

        // Exact ground height (w) and cell normal (xyz) from one fine/coarse heightmap lookup.
        vec4 groundBlendHeightNormalExact(vec2 p)
        {
            float w = groundFineWeight(p);
            if (w >= 1.0) return groundGridHeightNormalExact(uGroundHeightFine, p, uGroundFineRect, uGroundFineCells);
            vec4 c = groundGridHeightNormalExact(uGroundHeightCoarse, p, uGroundCoarseRect, uGroundCoarseCells);
            if (w <= 0.0) return c;
            vec4 fn = groundGridHeightNormalExact(uGroundHeightFine, p, uGroundFineRect, uGroundFineCells);
            return vec4(normalize(mix(c.xyz, fn.xyz, w)), mix(c.w, fn.w, w));
        }

        // groundBlendHeight from groundGridHeightExact.
        float groundBlendHeightExact(vec2 p)
        {
            float w = groundFineWeight(p);
            if (w >= 1.0) return groundGridHeightExact(uGroundHeightFine, p, uGroundFineRect, uGroundFineCells);
            float c = groundGridHeightExact(uGroundHeightCoarse, p, uGroundCoarseRect, uGroundCoarseCells);
            return w <= 0.0 ? c : mix(c, groundGridHeightExact(uGroundHeightFine, p, uGroundFineRect, uGroundFineCells), w);
        }

        vec3 groundBlendNormal(vec2 p)
        {
            float coarse = (uGroundCoarseRect.z - uGroundCoarseRect.x) / max(uGroundCoarseCells.x, 1.0);
            float fine = (uGroundFineRect.z - uGroundFineRect.x) / max(uGroundFineCells.x, 1.0);
            float e = uGroundHasFine != 0 ? mix(coarse, fine, groundFineWeight(p)) : coarse;
            float hx = groundBlendHeight(p - vec2(e, 0.0)) - groundBlendHeight(p + vec2(e, 0.0));
            float hz = groundBlendHeight(p - vec2(0.0, e)) - groundBlendHeight(p + vec2(0.0, e));
            return normalize(vec3(hx, 2.0 * e, hz));
        }

        vec3 groundSmoothNormal(vec2 p)
        {
            const float e = 2.0;
            float hx = groundBlendHeight(p - vec2(e, 0.0)) - groundBlendHeight(p + vec2(e, 0.0));
            float hz = groundBlendHeight(p - vec2(0.0, e)) - groundBlendHeight(p + vec2(0.0, e));
            return normalize(vec3(hx, 2.0 * e, hz));
        }

        float groundReliefLayerOffset(vec2 xz, float layer, vec2 scale, float share, float segment, float texels)
        {
            if (share <= 0.0) return 0.0;
            float r = texelFetch(uGroundRelief, ivec2(int(layer), 0), 0).r;
            if (r <= 0.0) return 0.0;
            float tile = 5000.0 / max(0.5 * (scale.x + scale.y), 1e-3);
            float depth = min(pow(uGroundReliefTune.x * r * tile / 2.0, uGroundReliefTune.y), uGroundReliefTune.z);
            if (depth <= 0.0) return 0.0;
            float texelsPerUnit = 0.5 * (scale.x + scale.y) * texels / 5000.0;
            vec3 c = vec3(xz / 5000.0 * scale, layer);
            float lod = segment > 0.0 ? max(0.0, log2(2.0 * segment * texelsPerUnit)) : 0.0;
            float broad = uGroundDisplace.w > 0.0 ? textureLod(uGroundHeightArray, c, max(0.0, log2(0.5 * uGroundDisplace.w * texelsPerUnit))).r : 0.5;
            return share * depth * (textureLod(uGroundHeightArray, c, lod).r - broad);
        }

        float groundDisplaceOffset(vec2 xz, vec3 planeN, float dist)
        {
            if (uGroundDisplace.x <= 0.0 || dist >= uGroundDisplace.y || uGroundCellGrid.x <= 0.0) return 0.0;
            float fade = 1.0 - smoothstep(0.6 * uGroundDisplace.y, uGroundDisplace.y, dist);
            if (fade <= 0.0) return 0.0;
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
            float segment = max(0.6, dist * 0.004) / max(abs(uGroundReliefTune.w), 0.1);
            float texels = float(textureSize(uGroundHeightArray, 0).x);
            float ground = 0.0, total = 0.0;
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
                if (top <= 0.0) continue;
                vec4 la = texelFetch(uGroundParams, ivec2(0, bi), 0);
                vec4 lb = texelFetch(uGroundParams, ivec2(1, bi), 0);
                vec4 sA = texelFetch(uGroundParams, ivec2(2, bi), 0);
                vec4 sB = texelFetch(uGroundParams, ivec2(3, bi), 0);
                vec4 sC = texelFetch(uGroundParams, ivec2(4, bi), 0);
                float sum = groundReliefLayerOffset(xz, la.x, sB.xy, aboveSlope * (1.0 - w.x) * (1.0 - overlay.r), segment, texels);
                if (uGroundDisplace.z > 0.0)
                {
                    sum += groundReliefLayerOffset(xz, la.w, sB.zw, uGroundDisplace.z * aboveSlope * (1.0 - w.x) * overlay.r, segment, texels)
                         + groundReliefLayerOffset(xz, la.y, sA.xy, uGroundDisplace.z * aboveSlope * w.x, segment, texels)
                         + groundReliefLayerOffset(xz, lb.x, sC.xy, uGroundDisplace.z * aboveDirt * overlay.b, segment, texels)
                         + groundReliefLayerOffset(xz, lb.y, sC.zw, uGroundDisplace.z * top * overlay.a, segment, texels);
                }
                ground += wk * sum * lb.w;
            }
            return total > 0.0 ? (ground / total) * uGroundDisplace.x * fade : 0.0;
        }

        // The far-array level a layer sample takes before its bias, as the terrain's gradCoord: a sample past uGroundFarLod reads the far arrays,
        // tier-independently because every near tier shares the far array's size.
        bool groundLayerNear(float nearL, vec2 dx, vec2 dy)
        {
            if (nearL < 0.0) return false;
            float size = float(textureSize(uGroundDiffuseFar, 0).x), a = length(dx) * size, b = length(dy) * size;
            float hi = max(a, b), lo = max(min(a, b), 1e-6);
            return log2(max(hi / min(ceil(hi / lo), 16.0), 1e-6)) < uGroundFarLod;
        }

        // Samples a ground layer's diffuse and BC5 normal together so groundLayerNear and the tier decoding run once per layer. Branches over the
        // fixed uniform sampler arrays, as the terrain's sampleLayerPair does and for its reason (no nonuniformEXT on sampler2DArray).
        void groundSampleLayerPair(vec2 uv, vec2 dx, vec2 dy, float nearL, float farL, float mirrors, int k, out vec4 alb, out vec4 nrm)
        {
            vec4 n;
            if (!groundLayerNear(nearL, dx, dy))
            {
                alb = textureGrad(uGroundDiffuseFar, vec3(uv, farL), dx, dy);
                n = textureGrad(uGroundNormalFar, vec3(uv, farL), dx, dy);
            }
            else if (nearL >= 512.0)
            {
                alb = textureGrad(uGroundDiffuseHigh, vec3(uv, nearL - 512.0), dx, dy);
                n = textureGrad(uGroundNormalHigh, vec3(uv, nearL - 512.0), dx, dy);
            }
            else if (nearL >= 256.0)
            {
                alb = textureGrad(uGroundDiffuseMid, vec3(uv, nearL - 256.0), dx, dy);
                n = textureGrad(uGroundNormalMid, vec3(uv, nearL - 256.0), dx, dy);
            }
            else
            {
                alb = textureGrad(uGroundDiffuse, vec3(uv, nearL), dx, dy);
                n = textureGrad(uGroundNormal, vec3(uv, nearL), dx, dy);
            }

            if (uGroundReliefTune.w > 0.0 && ((int(mirrors) >> k) & 1) != 0) n.r = 1.0 - n.r;
            vec2 xy = n.rg * 2.0 - 1.0;
            nrm = vec4(n.rg, sqrt(max(1.0 - dot(xy, xy), 0.0)) * 0.5 + 0.5, 1.0);
        }

        // Biome bi's cliff layer at sampleXz on the ground of normal gn, as the terrain's cliffLayer (a copy: the terrain program has its own
        // helpers): two vertical projections by the ground's height, distorted (params texel 10), weighted by the facing (cliffBlend), tinted by
        // omult.x; the normals turned into the surface frame.
        void groundCliffLayer(int bi, vec2 sampleXz, vec3 gn, vec2 gDx, vec2 gDy, vec4 colour, float mirrors, out vec4 albedo, out vec4 normal)
        {
            vec4 layersA = texelFetch(uGroundParams, ivec2(0, bi), 0), sA = texelFetch(uGroundParams, ivec2(2, bi), 0);
            vec4 omult = texelFetch(uGroundParams, ivec2(8, bi), 0), distort = texelFetch(uGroundParams, ivec2(10, bi), 0);
            vec4 nearA = texelFetch(uGroundParams, ivec2(13, bi), 0);
            float y = groundBlendHeightExact(sampleXz);
            float k = -distort.x * distort.y, sx = sin(sampleXz.x * distort.x), sz = sin(sampleXz.y * distort.x);
            float vert = 1.0 - y / 5000.0 + (cos(sampleXz.x * distort.x) + cos(sampleXz.y * distort.x)) * distort.y;

            // The height's derivatives follow the ground's plane over the footprint (gDx, gDy: world / 5000).
            float invGy = 1.0 / max(gn.y, 0.25);
            vec2 vd = vec2(dot(gn.xz, gDx) * invGy + k * 5000.0 * (sx * gDx.x + sz * gDx.y),
                dot(gn.xz, gDy) * invGy + k * 5000.0 * (sx * gDy.x + sz * gDy.y));
            vec2 cb = max(abs(normalize(gn.xz + vec2(1e-5))) - 0.2, vec2(0.0)) * 7.0;
            cb *= cb;
            cb /= max(cb.x + cb.y, 1e-5);
            if (gn.y > 0.995) cb = vec2(0.5);

            vec4 aSum = vec4(0.0), nSum = vec4(0.0);
            if (cb.x != 0.0)
            {
                vec2 uvX = vec2(sampleXz.y / 5000.0, vert) * sA.zw, dxX = vec2(gDx.y, vd.x) * sA.zw, dyX = vec2(gDy.y, vd.y) * sA.zw;
                vec4 aX, nX;
                groundSampleLayerPair(uvX, dxX, dyX, nearA.z, layersA.z, mirrors, 2, aX, nX);
                nX.rg = vec2(1.0 - nX.r, gn.x > 0.0 ? nX.g : 1.0 - nX.g);
                aSum += aX * cb.x;
                nSum += nX * cb.x;
            }
            if (cb.y != 0.0)
            {
                vec2 uvZ = vec2(sampleXz.x / 5000.0, vert) * sA.zw, dxZ = vec2(gDx.x, vd.x) * sA.zw, dyZ = vec2(gDy.x, vd.y) * sA.zw;
                vec4 aZ, nZ;
                groundSampleLayerPair(uvZ, dxZ, dyZ, nearA.z, layersA.z, mirrors, 2, aZ, nZ);
                nZ.rg = vec2(1.0 - nZ.r, gn.z < 0.0 ? nZ.g : 1.0 - nZ.g);
                aSum += aZ * cb.y;
                nSum += nZ * cb.y;
            }
            albedo = aSum * mix(vec4(1.0), colour, omult.x);
            normal = nSum;
        }

        // Samples the exact local terrain diffuse, gloss and world-space normal at sampleXz (mirror-folded on walls, straight down on flat ledges)
        // from the
        // resident terrain layer arrays and overlay/colour maps (falls back to uGroundColour outside the loaded terrain region).
        void groundSampleMaterial(vec2 sampleXz, vec3 gn, float dist, vec2 gDx, vec2 gDy, out vec4 gAlbedo, out vec3 gNormal, out float gAbsorb)
        {
            vec2 world01 = (sampleXz + uAtmoMaps.w) / (2.0 * uAtmoMaps.w);
            gNormal = gn;
            gAbsorb = 0.5;   // the ground colour's, as the terrain's untextured ground (TerrainShaders absorbance)
            if (uGroundCellGrid.x <= 0.0) { gAlbedo = vec4(textureLod(uGroundColour, world01, 0.0).rgb, 0.16); return; }

            ivec2 cell = clamp(ivec2(floor(world01 * uGroundCellGrid)), ivec2(0), ivec2(uGroundCellGrid) - 1);
            uvec4 slots = texelFetch(uGroundCells, ivec2(cell.x * 2, cell.y), 0);
            uint slot4 = texelFetch(uGroundCells, ivec2(cell.x * 2 + 1, cell.y), 0).r;
            vec4 weights = textureLod(uGroundBlendMap, world01, 0.0);
            float rest = max(0.0, 1.0 - dot(weights, vec4(1.0)));

            vec4 map = vec4(0.0);
            vec4 colour = vec4(1.0);
            if (uGroundRegion.z > 0.0)
            {
                vec2 wuv = (sampleXz - uGroundRegion.xy) * uGroundRegion.zw;
                if (all(greaterThan(wuv, vec2(0.0))) && all(lessThan(wuv, vec2(1.0))))
                {
                    vec2 ruv = fract((sampleXz + uAtmoMaps.w) * uGroundRegion.zw);
                    map = textureGrad(uGroundOverlay, ruv, gDx * 5000.0 * uGroundRegion.zw, gDy * 5000.0 * uGroundRegion.zw);
                    map.r = max(map.r, map.g);
                    colour = textureGrad(uGroundColourMap, ruv, gDx * 5000.0 * uGroundRegion.zw, gDy * 5000.0 * uGroundRegion.zw) * 1.2;
                }
            }

            float slope = 1.0 - gn.y;
            vec2 baseUv = sampleXz / 5000.0;
            vec4 sumA = vec4(0.0), sumN = vec4(0.0);
            float total = 0.0, sumAbsorb = 0.0;
            for (int k = 0; k < 5; k++)
            {
                uint b = k == 0 ? slots.x : k == 1 ? slots.y : k == 2 ? slots.z : k == 3 ? slots.w : slot4;
                float rawW = k == 0 ? weights.x : k == 1 ? weights.y : k == 2 ? weights.z : k == 3 ? weights.w : rest;
                float wk = rawW * smoothstep(0.03, 0.06, rawW);
                if (b >= 254u || wk <= 0.0) continue;

                int bi = int(b);
                vec4 layersA = texelFetch(uGroundParams, ivec2(0, bi), 0);
                vec4 layersB = texelFetch(uGroundParams, ivec2(1, bi), 0);
                vec4 sA = texelFetch(uGroundParams, ivec2(2, bi), 0);
                vec4 sB = texelFetch(uGroundParams, ivec2(3, bi), 0);
                vec4 sC = texelFetch(uGroundParams, ivec2(4, bi), 0);
                vec4 smin = texelFetch(uGroundParams, ivec2(5, bi), 0);
                vec4 smax = texelFetch(uGroundParams, ivec2(6, bi), 0);
                vec4 sblend = texelFetch(uGroundParams, ivec2(7, bi), 0);
                vec4 omult = texelFetch(uGroundParams, ivec2(8, bi), 0);
                vec4 fade = texelFetch(uGroundParams, ivec2(9, bi), 0);
                float mirrors = texelFetch(uGroundParams, ivec2(12, bi), 0).z;
                vec4 nearA = texelFetch(uGroundParams, ivec2(13, bi), 0);
                vec4 nearB = texelFetch(uGroundParams, ivec2(14, bi), 0);

                float ws = smoothstep(smin.x - sblend.x, smin.x, slope) * smoothstep(smax.x + sblend.x, smax.x, slope);
                float far = clamp(dist * fade.a - 0.3, 0.0, 1.0);
                vec4 alb, nrm;
                groundSampleLayerPair(baseUv * sB.xy, gDx * sB.xy, gDy * sB.xy, nearA.x, layersA.x, mirrors, 0, alb, nrm);
                alb *= colour;
                if (map.r != 0.0)
                {
                    vec4 ga, gn2;
                    groundSampleLayerPair(baseUv * sB.zw, gDx * sB.zw, gDy * sB.zw, nearA.w, layersA.w, mirrors, 3, ga, gn2);
                    alb = mix(alb, ga * mix(vec4(1.0), colour, omult.y), map.r);
                    nrm = mix(nrm, gn2, map.r);
                }
                if (ws != 0.0)
                {
                    vec4 sa, sn;
                    groundSampleLayerPair(baseUv * sA.xy, gDx * sA.xy, gDy * sA.xy, nearA.y, layersA.y, mirrors, 1, sa, sn);
                    alb = mix(alb, sa * colour, ws);
                    nrm = mix(nrm, sn, ws);
                }
                if (map.b != 0.0)
                {
                    vec4 da, dn;
                    groundSampleLayerPair(baseUv * sC.xy, gDx * sC.xy, gDy * sC.xy, nearB.x, layersB.x, mirrors, 4, da, dn);
                    alb = mix(alb, da * mix(vec4(1.0), colour, omult.z), map.b);
                    nrm = mix(nrm, dn, map.b);
                }
                alb.rgb = mix(alb.rgb, fade.rgb * colour.rgb, far);
                nrm = mix(nrm, vec4(0.5, 0.5, 1.0, 1.0), far);
                if (map.a != 0.0)
                {
                    vec4 ra, rn;
                    groundSampleLayerPair(baseUv * sC.zw, gDx * sC.zw, gDy * sC.zw, nearB.y, layersB.y, mirrors, 5, ra, rn);
                    alb.rgb = mix(alb.rgb, (ra * mix(vec4(1.0), colour, omult.w)).rgb, map.a);
                    nrm = mix(nrm, rn, map.a);
                }
                // The cliff layer by its slope weight, as the terrain lays it even on level ground (its weight there is a tenth on Sho Battai's
                // sand): without it the band's albedo was 7 % darker than the ground it meets (**Observed**, a placed Concrete Wall at 17:30).
                float wc = smoothstep(smin.y - sblend.y, smin.y, slope) * smoothstep(smax.y + sblend.y, smax.y, slope);
                wc *= smoothstep(0.03, 0.06, wc);   // TerrainLayerSkip.CliffEps, as the terrain's patches drop it
                if (wc > 0.0)
                {
                    vec4 cliffA, cliffN;
                    groundCliffLayer(bi, sampleXz, gn, gDx, gDy, colour, mirrors, cliffA, cliffN);
                    alb = mix(alb, cliffA, wc);
                    nrm = mix(nrm, cliffN, wc);
                }
                alb.rgb *= layersB.z;
                // The layers' rain absorbance, blended as the terrain blends it (TerrainShaders biome, terrainfp4.hlsl computeBiome).
                vec4 ab0 = texelFetch(uGroundParams, ivec2(11, bi), 0), ab1 = texelFetch(uGroundParams, ivec2(12, bi), 0);
                float absorb = mix(ab0.x, ab0.w, map.r);
                absorb = mix(absorb, ab0.y, ws);
                absorb = mix(absorb, ab1.x, map.b);
                absorb = mix(absorb, ab1.y, map.a);
                absorb = mix(absorb, ab0.z, wc);
                sumAbsorb += absorb * wk;
                sumA += alb * wk;
                sumN += nrm * wk;
                total += wk;
            }
            if (total <= 0.0) { gAlbedo = vec4(textureLod(uGroundColour, world01, 0.0).rgb, 0.16); return; }

            gAlbedo = sumA / total;
            gAbsorb = sumAbsorb / total;
            vec3 tn = (sumN / total).rgb * 2.0 - 1.0;
            vec3 bn = normalize(cross(gn, vec3(-1.0, 0.0, 0.0)));
            vec3 t = normalize(cross(bn, gn));
            gNormal = normalize(t * tn.x + bn * tn.y + gn * tn.z);
        }

        // How much a surface of normal nObj is a face the band climbs (leaning against the ground of normal nGround), rather than lying flat on it.
        // The parallel-to-ground exclusion only applies to mostly upward-facing surfaces (nObj.y > 0.70), so battered walls and buttresses facing
        // downhill on steep slopes still take the full blend while floors, roofs, steps and bedrolls stay clear.
        float groundLeanShare(vec3 nObj, vec3 nGround)
        {
            float parallel = smoothstep(0.95, 0.99, dot(nObj, nGround)) * smoothstep(0.70, 0.88, nObj.y);
            return (1.0 - parallel) * (1.0 - smoothstep(0.90, 0.97, nObj.y));
        }

        // World-space terrain-object contact blend (Meitou look): mirror-folds ground texture across the wall/ground bisector over the displaced 3D
        // ground
        // surface and slerps normals onto a terminator-clamped fillet frame with displaced ripple detail.
        // The ground's rain absorbance the contact band brings to the surface's (its share w of it), for makeWet: the terrain adds its layers' to
        // 1 - gloss, and makeWet's dry term brightens by it, so the band without it was darker than the ground at the contact (**Observed**, raw
        // albedo of Sho Battai's walls at 17:30, 15 % darker).
        float groundBlendAbsorb = 0.0;
        float groundBlendCachedNoise = -1.0;

        float groundBlendSurface(float bandH, vec3 geomN, vec3 dWorldDx, vec3 dWorldDy, vec3 dNormalDx, vec3 dNormalDy,
            inout vec3 n, inout vec3 albedo, inout float glossLit)
        {
            vec3 eyeDelta = uEye - vWorld;
            float distSq = dot(eyeDelta, eyeDelta);
            if (distSq > 3600.0 * 3600.0) return 0.0;

            float below = max(2.0, 0.5 * bandH);
            float reachMax = tobReach(1.0, bandH);   // the band's highest sand
            vec4 exactHN = groundBlendHeightNormalExact(vWorld.xz);
            float baseH = exactHN.w;
            float roughAbove = vWorld.y - baseH;
            if (roughAbove < -below - 2.0 || roughAbove > reachMax + 2.5) return 0.0;

            // The band's own top here before the costly reads: the displacement moves the ground ~2 units at most.
            float bandNoise = groundBlendCachedNoise >= 0.0 ? groundBlendCachedNoise : tobNoise(vWorld, max(bandH, TOB_HEIGHT));
            float reach = tobReach(bandNoise, bandH);
            float maxDisp = uGroundDisplace.x > 0.0 && distSq < uGroundDisplace.y * uGroundDisplace.y ? 2.5 : 0.0;
            if (roughAbove >= reach + maxDisp) return 0.0;

            float dist = sqrt(distSq);
            vec3 nGround = exactHN.xyz;

            // Unweld vertical normal corruption where mesh welding averaged a wall vertex with a horizontal plinth shelf or bottom cap, while keeping
            // smooth
            // horizontal curvature round boulders, trunks and towers.
            vec3 foldN = geomN;
            float triScale = dot(dWorldDx, dWorldDx) * dot(dWorldDy, dWorldDy);
            vec3 triCross = cross(dWorldDx, dWorldDy);
            float crossSq = dot(triCross, triCross);
            if (crossSq > 1e-12 * max(triScale, 1e-12))
            {
                vec3 triN = triCross * inversesqrt(crossSq);
                if (dot(triN, geomN) < 0.0) triN = -triN;
                float yWeld = smoothstep(0.18, 0.42, abs(triN.y - geomN.y)) * tobFacetTrust(vWorld, dWorldDx, dWorldDy);
                if (yWeld > 0.0)
                {
                    float hLen = length(geomN.xz), triHLen = length(triN.xz);
                    vec3 unwelded = hLen > 0.15 && triHLen > 1e-4 ? normalize(vec3(geomN.xz * (triHLen / hLen), triN.y)) : triN;
                    foldN = normalize(mix(geomN, unwelded, yWeld));
                }
            }

            // The unwelded normal where it makes a face of the pixel, else the smooth one: scattered pixel quads of a wall's foot took a plane tipped
            // toward level and lost the band, holes that showed as dark grains (**Observed**, Sho Battai's walls at 10:00).
            if (groundLeanShare(geomN, nGround) > groundLeanShare(foldN, nGround)) foldN = geomN;
            float leanShare = groundLeanShare(foldN, nGround);
            float lieShare = smoothstep(0.97, 0.99, foldN.y);
            // Large natural rock formations (bandH > TOB_HEIGHT) blend smoothly across gently sloped rock shoulders too; buildings and props keep
            // the upright leanShare gate so flat steps, floors and bedrolls stay clear.
            float rockShare = smoothstep(TOB_HEIGHT, TOB_HEIGHT + 0.5, bandH);
            if (rockShare > 0.0)
            {
                leanShare = mix(leanShare, smoothstep(-0.25, 0.05, foldN.y), rockShare);
                lieShare *= 1.0 - rockShare;
            }
            float faceShare = leanShare + lieShare;
            if (faceShare <= 0.002) return 0.0;

            // The band over the drawn ground (GroundBandShaders tobFade); larger formations take the broader drift scale.
            float above = vWorld.y - (baseH + groundDisplaceOffset(vWorld.xz, nGround, dist));
            if (above < -below - 0.8 || above >= reach) return 0.0;

            // A flat top (a bedroll, a step, a platform) takes sand only where it lies flush with the ground: the band over it was a bedroll buried.
            // The material (w) runs on in the long fade over the top (tobFade), a thin coat of sand on the face; the drift's shape (wShape: its
            // normal and the sun's shadow) ends just over the top (tobShape). Shaped by the long fade, the coat faced the sky and stood out as a
            // light rim round the band (**Observed**, Sho Battai's walls at 17:30).
            float lie = tobBand(above, bandNoise, min(bandH, TOB_LIE_HEIGHT)) * lieShare;
            float sinkFade = smoothstep(-below - 0.8, -below + 0.4, above);
            float distFade = 1.0 - smoothstep(2200.0, 3600.0, dist);
            float w = clamp((tobFade(above, bandNoise, bandH) * leanShare + lie) * sinkFade * distFade, 0.0, 1.0);
            float wShape = clamp((tobShape(above, bandNoise, bandH) * leanShare + lie) * sinkFade * distFade, 0.0, 1.0);
            if (w <= 1.0 / 255.0) return 0.0;

            // What needs the face's and the ground's normals is done before the ground's layers are read: kept for after them they held the program at
            // 206 registers a thread instead of 168 (the driver's statistics), and every pixel of the object paid for it.
            bool haveSun = max(uAtmoSunLight.r, max(uAtmoSunLight.g, uAtmoSunLight.b)) > 1e-4 && dot(uAtmoLight.xyz, uAtmoLight.xyz) > 0.5;
            vec3 toSun = haveSun ? normalize(uAtmoLight.xyz) : vec3(0.0, 1.0, 0.0);
            if (haveSun) atmoSelfShadow *= tobSunFace(foldN, nGround, toSun, w);
            // The ground's normal map on its smooth normal rides the band the whole way up, as the ground's bump detail does KenshiNative's: the
            // fold continues the ground's ripples up the face, and faded out by half the band they left a smooth strip whose top stood against the
            // rippled ground as a seam (**Observed**, a placed Concrete Wall at 17:30, the band flat in N.L). The
            // terrain shades the same way (its height's normal under the layers' maps): the displacement's slope is that map integrated, and taken
            // under it as well it counted every ripple twice (dark troughs and upright streaks up the face, **Observed**).
            vec3 gGeomN = nGround;
            float turn = groundFilletTurn(geomN, gGeomN, toSun, haveSun) * tobRise(above, bandNoise, bandH);
            if (wShape > 0.0)
            {
                atmoFilletDrop = max(above, 0.0) * (1.0 - tobCoord(above, bandNoise, bandH));
                atmoShadowLift = max(atmoShadowLift, (max(baseH - vWorld.y, 0.0) + 0.6) * wShape);
            }

            // The band shows the ground folded up the face (tobFoldOut), fixed in the world: carried along the view ray it slid as the eye moved.
            // Its footprint keeps its own shape (tobGroundWiden): the ground's taken whole, the texture stood smeared upright against the ground
            // beside it, a line along the contact (**Observed**, Sho Battai's walls at 17:30 in raw albedo).
            // The height is the smooth ground's: the displaced ripples moved the sample to and fro along the wall in teeth.
            vec2 foldOut = tobFoldOut(foldN);
            // Under the smooth ground (a displaced trough shows the face lower) the read goes on in under the face: held at the foot, the
            // face's height read one point of the ground and drew it as upright streaks (**Observed**, Squin's pebbled ground).
            vec2 sampleXz = vWorld.xz + foldOut * roughAbove;
            float invGy = 1.0 / max(nGround.y, 0.25);
            float dhDx = dWorldDx.y + dot(dWorldDx.xz, nGround.xz) * invGy;
            float dhDy = dWorldDy.y + dot(dWorldDy.xz, nGround.xz) * invGy;
            vec2 sDx = (dWorldDx.xz + foldOut * dhDx + tobFoldOutDelta(foldN, dNormalDx) * roughAbove) / 5000.0;
            vec2 sDy = (dWorldDy.xz + foldOut * dhDy + tobFoldOutDelta(foldN, dNormalDy) * roughAbove) / 5000.0;
            vec3 view = normalize(-eyeDelta);
            vec2 groundDx = tobGroundFootprint(dWorldDx, view, nGround).xz / 5000.0;
            vec2 groundDy = tobGroundFootprint(dWorldDy, view, nGround).xz / 5000.0;
            float widen = tobGroundWiden(sDx, sDy, groundDx, groundDy);
            sDx *= widen;
            sDy *= widen;

            vec4 gAlb;
            vec3 gNorm;
            float gAbsorb;
            groundSampleMaterial(sampleXz, gGeomN, dist, sDx, sDy, gAlb, gNorm, gAbsorb);
            groundBlendAbsorb = gAbsorb * w;

            float indirectShare = tobIndirectShare(w, albedo, gAlb.rgb);
            albedo = mix(albedo, gAlb.rgb, w);
            glossLit = mix(glossLit, clamp(gAlb.a, 0.0, 1.0), w);

            // The indirect and direct normals both track the albedo-weighted material share (indirectShare): A(w) * mix(L_face, L_ground,
            // indirectShare)
            // equals mix(A_face * L_face, A_ground * L_ground, w), keeping the lit transition monotonic on sunlit walls at low sun too (ending the
            // direct
            // normal early on wShape let the upper sand coat take the vertical wall's stronger low-sun N.L and form a bright band above a darker foot,
            // **Observed**, Sho Battai's walls at 17:30). Ground ripple detail fades out over wShape so shaded upper tails catch no stray bump glints.
            if (w > 0.01) atmoFillet = true;
            atmoFilletShare = indirectShare;

            vec3 blendGroundN = normalize(mix(gGeomN, gNorm, wShape));
            groundBandNormals(n, geomN, gGeomN, blendGroundN, indirectShare, turn, atmoSurfaceNormal, atmoIndirectNormal);
            return w;
        }
        #else
        const float groundBlendAbsorb = 0.0;
        #endif

        vec4 sampleMap(sampler2D map, vec2 uv, vec3 n)
        {
            if (!uTriplanar) return texture(map, uv);
            vec3 w = abs(normalize(n));
            w /= (w.x + w.y + w.z);
            vec3 p = vWorld * uTriplanarScale;
            return texture(map, p.zy * uTile) * w.x + texture(map, p.xz * uTile) * w.y + texture(map, p.xy * uTile) * w.z;
        }

        vec3 decodeNormal(vec4 t)
        {
            if (!uNormalSwizzled) return t.xyz * 2.0 - 1.0;
            vec2 xy = vec2(t.a, t.g) * 2.0 - 1.0;
            return vec3(xy, sqrt(max(0.0, 1.0 - dot(xy, xy))));
        }

        #ifdef TEXTURE_FEEDBACK
        layout(std430, set = 2, binding = 0) buffer TexFeedback { uint need[4096]; } texFeedback;
        void recordTexSlot(uint idx, uint req)
        {
            if (idx < 4096u && texFeedback.need[idx] < req) atomicMax(texFeedback.need[idx], req);
        }
        #endif

        void main()
        {
            if (uWireframe) { fragColour = vec4(uFlatColour, 1.0); return; }
            vec3 n = normalize(vNormal);
            if (!gl_FrontFacing) n = -n;
            vec2 uv = vUv * uTile;
            float blend = uHasDual ? 1.0 - vColour.a : 0.0; // vertex alpha 1 = first set, 0 = second (Kenshi objects.hlsl)

            vec4 base = vec4(0.72, 0.72, 0.72, 1.0);
            if (uHasDiffuse)
            {
                base = sampleMap(uDiffuse, uv, n);
                if (uHasDual) base = mix(base, sampleMap(uDiffuse2, uv, n), blend);
                if (uHasHead) base += texture(uHeadDiffuse, uv + vec2(0.0, 1.0));
            }
            float alpha = 1.0;
            vec4 nm = vec4(0.5, 0.5, 1.0, 1.0);
            if (uHasNormal)
            {
                nm = sampleMap(uNormal, uv, n);
                if (uHasDual) nm = mix(nm, sampleMap(uNormal2, uv, n), blend);
                if (uHasHead) nm += texture(uHeadNormal, uv + vec2(0.0, 1.0));
            }
            if (uAlphaSource == 1) alpha = base.a;
            else if (uAlphaSource == 2) alpha = nm.a;
            else if (uAlphaSource == 3) alpha = base[uAlphaChannel];
            if (uAlphaThreshold > 0.0 && alpha < uAlphaThreshold) discard;
            #ifdef TEXTURE_FEEDBACK
            vec2 fbUvDx = dFdxCoarse(uv);
            vec2 fbUvDy = dFdyCoarse(uv);
            #endif
            float gloss = uAlphaSource == 1 || uAlphaSource == 3 ? 0.3 : base.a; // diffuse alpha is shininess (fcs.def)
            vec3 albedo = uGreyChannel >= 0 ? vec3(base[uGreyChannel]) * uTint : base.rgb;
            if (uUseVertexColour) albedo *= vColour.rgb;

            vec3 geometricNormal = n;
            atmoSurfaceNormal = geometricNormal;
            if (uHasNormal && !uTriplanar && dot(vTangent.xyz, vTangent.xyz) > 1e-8)
            {
                vec3 t = normalize(vTangent.xyz - n * dot(n, vTangent.xyz));
                vec3 b = cross(n, t) * vTangent.w;
                vec3 tn = decodeNormal(nm);
                n = normalize(t * tn.x + b * tn.y + n * tn.z);
            }

            #if !defined(NO_GROUND_BLEND) || defined(TEXTURE_FEEDBACK)
            vec3 worldDx = dFdxCoarse(vWorld);
            vec3 worldDy = dFdyCoarse(vWorld);
            #endif
            #ifndef NO_GROUND_BLEND
            vec3 normalDx = dFdxCoarse(geometricNormal);
            vec3 normalDy = dFdyCoarse(geometricNormal);
            #endif
            #ifdef TEXTURE_FEEDBACK
            if (frame.texFeedbackSeed > 0.5)
            {
                int fbSeed = int(frame.texFeedbackSeed) - 1;
                if ((((int(gl_FragCoord.x) + (fbSeed & 15)) | (int(gl_FragCoord.y) + (fbSeed >> 4))) & 15) == 0)
                {
                    vec2 fbDx = fbUvDx;
                    vec2 fbDy = fbUvDy;
                    if (uTriplanar)
                    {
                        vec3 an = abs(geometricNormal);
                        vec3 wdX = worldDx * uTriplanarScale;
                        vec3 wdY = worldDy * uTriplanarScale;
                        if (an.x >= an.y && an.x >= an.z) { fbDx = wdX.zy * uTile; fbDy = wdY.zy * uTile; }
                        else if (an.y >= an.z) { fbDx = wdX.xz * uTile; fbDy = wdY.xz * uTile; }
                        else { fbDx = wdX.xy * uTile; fbDy = wdY.xy * uTile; }
                    }
                    float fbA = length(fbDx);
                    float fbB = length(fbDy);
                    float fbHi = max(fbA, fbB);
                    float fbLo = max(min(fbA, fbB), 1e-8);
                    float fbAniso = min(ceil(fbHi / fbLo), 8.0);
                    float fbUvLod = log2(max(fbHi / fbAniso, 1e-8));
                    uint fbReq = uint(clamp(ceil((1.0 - fbUvLod) * 15.0), 1.0, 255.0));
                    if (uHasDiffuse)
                    {
                        recordTexSlot(pc.diffuse, fbReq);
                        if (uHasDual || uAlphaSource == 4) recordTexSlot(pc.diffuse2, fbReq);
                    }
                    if (uHasNormal)
                    {
                        recordTexSlot(pc.normal, fbReq);
                        if (uHasDual) recordTexSlot(pc.normal2, fbReq);
                    }
                    #ifdef TEXTURE_FEEDBACK_METAL
                    if (pc.metalMap > 0u) recordTexSlot(pc.metalMap - 1u, fbReq);
                    #endif
                }
            }
            #endif
            // The weather's dust and wetness (objects.hlsl, triplanar.hlsl, foliage.hlsl; docs/formats/weather.md). uSurface: 1 DUST, 2 foliage shader (a fixed
            // absorbance), 4 no weather (an impostor bake), 8 interior (the dust of inside, no rain).
            float glossLit = gloss * uSpecular;
            vec3 baseAlbedo = albedo;
            float groundBlend = 0.0;
            if ((uSurface & 4u) == 0u)
            {
                bool inside = (uSurface & 8u) != 0u;
                float dustAmount = inside ? uWeatherDust.y : uWeatherDust.x;
                if (((uSurface & 1u) != 0u || ((uSurface & 16u) != 0u && uWeatherDust.w > 0.5)) && dustAmount > 0.0)
                {
                    float dust = dustCover(n, gloss, vWorld, dustAmount);
                    albedo = mix(albedo, dustColour(vWorld), dust);
                    n = normalize(mix(n, geometricNormal, clamp(dust * 0.5, 0.0, 1.0)));   // flatten the normal map
                }
                #ifndef NO_GROUND_BLEND
                bool groundBlendOn = (uSurface & (1u | 16u)) != 0u && !inside && !giInterior;
                float groundBlendBand = TOB_HEIGHT;
                if (groundBlendOn && uGroundBlend > 0.5 && uFogDistance > 0.0 && uAtmoParams.x > 0.5
                    && uAlphaSource != 4 && !uEmissive && (uSurface & (2u | 64u | 128u)) == 0u
                    && uGroundHasFine != 0 && uGroundFineCells.x > 0.0 && uAtmoMaps.w > 0.0)
                    groundBlend = groundBlendSurface(groundBlendBand, geometricNormal, worldDx, worldDy, normalDx, normalDy, n, albedo, glossLit);
                #endif
                if (uFogDistance > 0.0 && uAtmoParams.x > 0.5)
                {
                    // Absorbance (1 - gloss)(1 - metalness) for objects (the viewer has no metalness map), 0.9 for foliage; called dry too (objects.hlsl).
                    vec4 wetSurface = vec4(albedo, glossLit);
                    makeWet(wetSurface, inside ? 0.0 : uWeatherWet.x, (uSurface & 2u) != 0u ? 0.9 : 1.0 - glossLit + groundBlendAbsorb,
                        uWeatherWet.w - vWorld.y, 0.5);
                    albedo = wetSurface.rgb;
                    glossLit = wetSurface.a;
                }
            }

            vec3 l = normalize(uLightDir);
            vec3 v = normalize(uEye - vWorld);
            float diff = max(dot(n, l), 0.0);
            float hemi = 0.5 + 0.5 * n.y;
            vec3 ambient = mix(vec3(0.22, 0.20, 0.18), vec3(0.42, 0.45, 0.50), hemi);
            vec3 h = normalize(l + v);
            float spec = pow(max(dot(n, h), 0.0), 8.0 + 56.0 * gloss) * gloss * uSpecular * 0.5;
            vec3 sunLight = vec3(1.0, 0.97, 0.92);
            vec3 colour = albedo * (ambient + diff * sunLight) + spec * diff * sunLight;
            // World view, game sky: the game's deferred lighting (docs/formats/lighting.md); its gloss is diffuse alpha times `specular mult`.
            // Cut-out by the normal map's alpha (objects.hlsl TRANSPARENCY: FeatureAlpha, Building_Alpha): the nearer the cut-out's edge, the more light passes.
            atmoTranslucency = uAlphaSource == 2 && uAlphaThreshold > 0.0 ? clamp(1.0 - (nm.a - uAlphaThreshold) / max(1.0 - uAlphaThreshold, 1e-3), 0.0, 1.0) : 0.0;
            if (uFogDistance > 0.0 && uAtmoParams.x > 0.5) colour = kenshiLight(albedo, n, v, glossLit, vWorld);
            // The character editor's stage (WorldObjectRenderer.DrawStageProp, a fog distance of -2): its platform, lit as the characters on it.
            #ifndef OBJ_WORLD_ONLY
            if (uFogDistance < -1.5) colour = stageLight(albedo, n, v, normalize(uLightDir), glossLit, uFogDistance < -2.5);
            #endif
            if (uEmissive) colour += albedo * (1.0 - nm.a) * 3.2;
            if (uFogDistance > 0.0) colour = atmoApply(colour, uEye, vWorld);   // aerial perspective (AtmosphereShaders)
            fragColour = vec4(colour, 1.0);
        }
        """;
}