// ModelLit's and GroundLit's lit pass in URP, after ModelLitURP.hlsl. The shader file declares the
// pass's pragmas; this is its code. Under MODEL_SPLAT (GroundLit) the base colour is the splat's
// layers mixed by the vertex's weights (TEXCOORD2) or a picture's, the vertex colours are always read, and the
// glTF maps a ground has none of are not sampled: it is a rough non-metal, lit by its vertex normal.
#ifndef ONEJS_MODEL_LIT_FORWARD_INCLUDED
#define ONEJS_MODEL_LIT_FORWARD_INCLUDED

#ifdef MODEL_SPLAT
    #include "ModelSplat.hlsl"
    // A splat mesh always carries colours: ModelBridge fills them white when a cart gives none.
    #ifndef _VERTEX_COLOR
        #define _VERTEX_COLOR 1
    #endif
#endif
#define _ENVIRONMENTREFLECTIONS_OFF 1

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
#include "OneJSFog.hlsl"

// The scene's waterline (ModelBridge.Waterline.cs): x the height in metres, y the strength, z 1 while
// there is one, 0 otherwise; and its colour, linear. Globals, so no material or variant changes.
float4 _OjWaterline;
half4 _OjWaterlineColor;

// A pixel's colour turned toward the waterline's below it, over a 3 cm edge so the line does not
// shimmer. Arithmetic rather than a branch on the pixel's height: 0 above and with none.
// An added mesh is left as it is, since turning what it adds toward a colour would brighten the water,
// and a premultiplied one turns as much as it covers (`cover`, its alpha; 1 for every other mesh).
half3 UnderWaterline(half3 color, float y, half cover) {
    if (_DstBlend == 1) return color;
    half under = (half)(_OjWaterline.y * _OjWaterline.z * saturate((_OjWaterline.x - y) * 33.0));
    return color + under * cover * (_OjWaterlineColor.rgb - color);
}

// A splat ground (GroundLit) does not reflect the sky: near roughness 1 it reflected about 1%,
// which cost GroundLit's forward variants 13 KB of the Play container. A cart wanting a glossy
// ground (wet stone, ice) is the reason to bring it back.
#ifndef MODEL_SPLAT
#include "OneJSSky.hlsl"

// The scene's sky, set by ModelBridge.ReflectSky while a cart asks for it to be reflected:
// _OjSkyReflect.x is 1 then and 0 otherwise. Globals, so no material or variant changes.
float4 _OjSkyReflect;
half4 _OjSkyTop, _OjSkyHorizon, _OjSkyBottom, _OjSkySunColor;
float4 _OjSkySunDir, _OjSkySunShape;

// What the sky adds to a lit surface over the ambient's flat average: URP's own environment term,
// with the sky along the reflected ray in place of _GlossyEnvironmentColor, weighted as URP weights
// it (EnvironmentBRDFSpecular) and darkened by the same occlusion. Diffuse, lights and shadows are
// left as UniversalFragmentPBR worked them out, and the fog follows.
half3 SkyReflection(InputData d, SurfaceData s) {
    BRDFData brdf;
    SurfaceData copy = s;
    InitializeBRDFData(copy, brdf);
    AmbientOcclusionFactor ao = CreateAmbientOcclusionFactor(d, s);
    float3 mirror = reflect(-d.viewDirectionWS, d.normalWS);
    // A rough surface's lobe leans from the mirror ray toward the normal (Frostbite's dominant
    // direction), since the half of it under the surface is hidden: a rough lake at a grazing
    // angle reflects the sky above it, not the colour below the horizon.
    float a = brdf.roughness;
    float lean = (1.0 - a) * (sqrt(1.0 - a) + a);
    float3 r = normalize(lerp(d.normalWS, mirror, lean));
    half fresnel = Pow4(1.0 - saturate(dot(d.normalWS, d.viewDirectionWS)));
    half3 sky = OneJSSkyReflected(r, brdf.perceptualRoughness, _OjSkyTop.rgb, _OjSkyHorizon.rgb, _OjSkyBottom.rgb,
        _OjSkySunColor.rgb, _OjSkySunDir, _OjSkySunShape.y);
    sky = lerp(sky, (half3)_OneJSFogColor.rgb, (half)OneJSFogSky(r, _WorldSpaceCameraPos));
    return (sky - _GlossyEnvironmentColor.rgb) * EnvironmentBRDFSpecular(brdf, fresnel) * ao.indirectAmbientOcclusion;
}
#endif
#ifndef MODEL_SPLAT
    #include "ModelSurface.hlsl"
    #include "ModelLeafLight.hlsl"

// The scene's two shine pictures (ModelBridge.Shine.cs), held as their bytes, and in _OjShineOn
// 1 for each mode that has one (x add, y multiply). Globals, so no material or variant changes.
TEXTURE2D(_OjShineAdd); SAMPLER(sampler_OjShineAdd);
TEXTURE2D(_OjShineMultiply);
float4 _OjShineOn;

// A lit colour shone on (ModelBridge.Shine.cs): each picture read where the surface's normal
// points as the camera sees it, x right and y up mapped to 0 to 1, the matcap's lookup. `amount`
// is how much of each texel shines (the picture's alpha on an opaque surface), times the actor's
// share. Multiply takes the lit colour toward twice its picture, so mid grey leaves it as it is;
// add puts its picture on at 1.4 times its bytes, as the reference game's weapons do. Read at
// the top mip, since a view normal jumps across an edge and its derivatives with it.
half3 Shone(half3 color, float3 normalWS, half amount) {
    float3 n = mul((float3x3)UNITY_MATRIX_V, normalWS);
    float2 at = saturate(n.xy * 0.5 + 0.5);
    half multiply = (half)(_Shine.y * _OjShineOn.y) * amount;
    half add = (half)(_Shine.x * _OjShineOn.x) * amount;
    if (multiply > 0) color *= lerp((half3)1, 2 * SAMPLE_TEXTURE2D_LOD(_OjShineMultiply, sampler_OjShineAdd, at, 0).rgb, multiply);
    if (add > 0) color += 1.4 * add * SAMPLE_TEXTURE2D_LOD(_OjShineAdd, sampler_OjShineAdd, at, 0).rgb;
    return color;
}

// The camera's depth texture, as URP's DeclareDepthTexture.hlsl names it, without the loose
// _CameraDepthTexture_TexelSize uniform it adds, which Vulkan's compiler refuses beside the SRP
// Batcher's buffers. Read at the pixel's own coordinates: it is the size of the camera's target.
TEXTURE2D_X_FLOAT(_CameraDepthTexture);

// A see-through mesh's base colour faded by the opaque depth behind it (ModelSurface.hlsl): the
// camera's depth texture, which ModelBridge asks for while a mesh with either option lives.
half4 ModelDepthFade(half4 base, float3 positionWS, float4 positionCS) {
    if (_DepthFade.x <= 0 && _DepthFade.y <= 0) return base;
    float raw = LOAD_TEXTURE2D_X(_CameraDepthTexture, uint2(positionCS.xy)).r;
    float ortho = unity_OrthoParams.w;
    float sceneEye = ModelSceneEyeDepth(raw, _ZBufferParams, _ProjectionParams, ortho);
    float pixelEye = -TransformWorldToView(positionWS).z;
    float thickness = ModelThickness(sceneEye, pixelEye, length(positionWS - _WorldSpaceCameraPos), ortho);
    return ModelDepthFadeBy(base, thickness, _DepthFade, _DeepColor, _Premultiplied > 0);
}
#endif

#ifdef MODEL_SPLAT
// One splat layer: at the uvs, or with `perMetre` above 0 projected along each world axis at that
// many repeats a metre and blended by `planes` (SplatPlanes). The choice is a material value, so
// every pixel of a draw takes the same branch. All three projections are read, a plane SplatPlanes
// dropped at weight 0: a per-pixel branch that skipped its read compiled, for WebGL 2, to a compare
// mask in a float register, a NaN's bits a GPU may rewrite (ShaderWebGL2NaNTests). `farScale`
// (SplatFarScale) reads it coarser with distance: a bias of its log2 at the uvs, which keeps the
// hardware's own derivatives, and a factor on the gradients a projection already passes.
half4 SplatLayer(TEXTURE2D_PARAM(layer, layerSampler), float2 uv, float perMetre, float3 positionWS, float3 planes, float farScale) {
    if (perMetre <= 0) return SAMPLE_TEXTURE2D_BIAS(layer, layerSampler, uv, log2(farScale));
    float3 p = positionWS * perMetre;
    float3 dx = ddx(p) * farScale, dy = ddy(p) * farScale;
    return SAMPLE_TEXTURE2D_GRAD(layer, layerSampler, p.zy, dx.zy, dy.zy) * planes.x
        + SAMPLE_TEXTURE2D_GRAD(layer, layerSampler, p.xz, dx.xz, dy.xz) * planes.y
        + SAMPLE_TEXTURE2D_GRAD(layer, layerSampler, p.xy, dx.xy, dy.xy) * planes.z;
}
#endif

struct Attributes {
    float4 positionOS : POSITION;
    float3 normalOS : NORMAL;
    float4 tangentOS : TANGENT;
    float2 uv : TEXCOORD0;
    float2 lightmapUV : TEXCOORD1;
    #ifdef _VERTEX_COLOR
        float4 color : COLOR;
    #endif
    #ifdef MODEL_SPLAT
        float4 weights : TEXCOORD2;
    #endif
    // How far the vertex may sway, read only where the model sways (_Sway): x alone for a plain
    // sway, trunk, limb, leaf and phase for a layered one.
    float4 sway : TEXCOORD3;
    #ifdef _OJ_SKIN
        float4 skinWeights : BLENDWEIGHTS;
        uint4 skinJoints : BLENDINDICES;
    #endif
    UNITY_VERTEX_INPUT_INSTANCE_ID
    MODEL_COPY_INPUT
};

struct Varyings {
    float4 positionCS : SV_POSITION;
    float2 uv : TEXCOORD0;
    float3 positionWS : TEXCOORD1;
    half3 normalWS : TEXCOORD2;
    half4 tangentWS : TEXCOORD3;
    float3 positionOS : TEXCOORD4;
    half3 vertexLight : TEXCOORD5;
    // The uv on the bake's sheet in xy, and the copy's draw range (CopyRange) in zw.
    float4 lightmapUVRange : TEXCOORD7;
    #ifdef _VERTEX_COLOR
        half4 color : TEXCOORD6;
    #endif
    #ifdef MODEL_SPLAT
        half4 weights : TEXCOORD8;
    #endif
    UNITY_VERTEX_INPUT_INSTANCE_ID
    MODEL_COPY_VARYING
};

Varyings Vert(Attributes v) {
    Varyings o = (Varyings)0;
    UNITY_SETUP_INSTANCE_ID(v);
    UNITY_TRANSFER_INSTANCE_ID(v, o);
    MODEL_COPY_SETUP_VERTEX(v, o)
    #ifdef _OJ_SKIN
        ModelSkinned(v.skinWeights, v.skinJoints, v.positionOS.xyz, v.normalOS, v.tangentOS.xyz);
    #endif
    float2 range = CopyRange();
    float3 positionWS = KeptInRange(SwayedWorld(v.positionOS.xyz, v.normalOS, v.sway), ModelRangeKeep(range));
    VertexNormalInputs n = ModelNormalInputs(v.normalOS, v.tangentOS);
    o.positionCS = TransformWorldToHClip(positionWS);
    o.positionWS = positionWS;
    o.normalWS = n.normalWS;
    o.tangentWS = half4(n.tangentWS, v.tangentOS.w * ModelOddNegativeScale());
    o.uv = TRANSFORM_TEX(v.uv, _BaseMap);
    o.lightmapUVRange = float4(ModelLightmapUV(v.lightmapUV, MODEL_ACTOR_LIGHTMAP_ST), range);
    o.positionOS = v.positionOS.xyz;
    #ifdef _VERTEX_COLOR
        o.color = v.color;
    #endif
    #ifdef MODEL_SPLAT
        o.weights = v.weights;
    #endif
    #ifdef _ADDITIONAL_LIGHTS_VERTEX
        o.vertexLight = VertexLighting(positionWS, n.normalWS);
    #endif
    return o;
}

half4 Frag(Varyings i, FRONT_FACE_TYPE face : FRONT_FACE_SEMANTIC) : SV_Target {
    UNITY_SETUP_INSTANCE_ID(i);
    MODEL_COPY_SETUP(i)
    // What the fades leave of this pixel, clipped below once the last picture is read (ModelRangeKept).
    float kept = ModelRangeKept(i.lightmapUVRange.zw, i.positionCS.xy);
    #ifndef MODEL_SPLAT
        kept = min(kept, ModelEdgeKept(i.positionOS, i.positionCS.xy, _LeafEdge.xy));
        kept = min(kept, ModelNearKept(i.positionOS, i.positionCS.xy, _LeafEdge.zw));
    #endif
    #ifdef MODEL_SPLAT
        float3 planes = SplatPlanes(i.normalWS);
        float farScale = SplatFarScale(i.positionWS, _WorldSpaceCameraPos, _SplatFar.x);
        half4 weights = i.weights;
        half4 ground = i.color;
        // A material value, so every pixel of a draw takes the same way, and a splat without a picture
        // reads neither texture and draws its vertices' paint as it always has.
        if (_SplatPicture.x > 0) {
            float2 at = i.uv * _SplatPictureFade.zw + _SplatPicture.z;
            half share;
            weights = SplatPictured(weights, SAMPLE_TEXTURE2D_LOD(_SplatWeights, sampler_SplatWeights, at, 0), _SplatChannels,
                SplatPictureKeep(i.positionWS, _WorldSpaceCameraPos, _SplatPictureFade, _SplatPicture.x), share);
            if (_SplatPicture.y > 0) ground.rgb = lerp(ground.rgb, SAMPLE_TEXTURE2D_LOD(_SplatColors, sampler_SplatWeights, at, 0).rgb, share);
        }
        half3 mixed = SplatMix(
            SplatLayer(TEXTURE2D_ARGS(_SplatLayer0, sampler_SplatLayer0), i.uv, _SplatTriplanar.x, i.positionWS, planes, farScale),
            SplatLayer(TEXTURE2D_ARGS(_SplatLayer1, sampler_SplatLayer1), i.uv, _SplatTriplanar.y, i.positionWS, planes, farScale),
            SplatLayer(TEXTURE2D_ARGS(_SplatLayer2, sampler_SplatLayer2), i.uv, _SplatTriplanar.z, i.positionWS, planes, farScale),
            SplatLayer(TEXTURE2D_ARGS(_SplatLayer3, sampler_SplatLayer3), i.uv, _SplatTriplanar.w, i.positionWS, planes, farScale),
            weights, _HeightBlend);
        // A material value, so every pixel of a draw takes the same branch, and a ground without
        // variation pays nothing for the noise.
        if (_SplatFar.y > 0) mixed *= SplatVariation(i.positionWS, _SplatFar.y);
        half4 base = half4(mixed, 1) * _BaseColor * ground;
    #else
        half4 picture = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, i.uv);
        // A flipbook cross-fades into its next frame. A material value, so every pixel of a draw
        // takes the same way, and a mesh without one reads one picture as before.
        if (_Flipbook.x > 0.5) picture = lerp(picture, SAMPLE_TEXTURE2D(_FrameNext, sampler_BaseMap, i.uv), (half)_Flipbook.y);
        half4 base = picture * _BaseColor;
    #endif
    #if defined(_VERTEX_COLOR) && !defined(MODEL_SPLAT)
        base *= i.color;
    #endif
    base.rgb = Painted(Tinted(base.rgb), i.uv);
    #ifndef MODEL_SPLAT
        // A premultiplied mesh's colour is multiplied by its picture's alpha alone (or not at all, for a
        // picture that comes multiplied), so its other alphas only say how much it covers.
        if (_Premultiplied == 1) base.rgb *= picture.a;
        base = ModelDepthFade(base, i.positionWS, i.positionCS);
    #endif
    float cut = ModelClip(i.positionOS, base.a, _AlphaClip, _Cutoff, Dissolved(), _DissolveScale);
    #ifdef MODEL_SPLAT
        half3 emission = ModelEdge(cut, _DissolveEdge.rgb);
    #else
        half3 emission = SAMPLE_TEXTURE2D(_EmissionMap, sampler_EmissionMap, i.uv).rgb * _EmissionColor.rgb
            + ModelEdge(cut, _DissolveEdge.rgb);
    #endif
    // An actor's flash rides with the emission, which both paths add after the light.
    emission += Flashed();

    InputData d = (InputData)0;
    d.positionWS = i.positionWS;
    // OneJS's own fog (OneJSFog.hlsl), per pixel.
    half fog = OneJSFogAmount(i.positionWS, _WorldSpaceCameraPos, -TransformWorldToView(i.positionWS).z, _ProjectionParams.y);
    // What fog turns a pixel toward: nothing, for one added to what is behind it (see _DstBlend).
    // A premultiplied one's covers by its alpha and adds the rest, so it fogs as much as it covers.
    half cover = _Premultiplied > 0 ? base.a : (half)1;
    half3 fogColor = _DstBlend == 1 ? (half3)0 : (half3)_OneJSFogColor.rgb * cover;

    if (_Unlit > 0.5) {
        clip(kept);
        half3 flat = lerp(UnderWaterline(base.rgb + emission, i.positionWS.y, cover), fogColor, fog);
        return half4(flat, OutputAlpha(base.a, IsSurfaceTypeTransparent(_Surface)));
    }

    SurfaceData s = (SurfaceData)0;
    s.albedo = base.rgb;
    s.alpha = base.a;
    s.emission = emission;
    // A double-sided material's back faces light as the side the viewer sees, or as the front
    // where the normals were bent for it (_KeepBackNormal).
    half3 normalWS = i.normalWS * IS_FRONT_VFACE(face, 1.0, 2.0 * _KeepBackNormal - 1.0);
    #ifdef MODEL_SPLAT
        s.metallic = _Metallic;
        s.smoothness = 1.0 - _Roughness;
        s.occlusion = 1.0;
        s.normalTS = half3(0, 0, 1);
        d.normalWS = NormalizeNormalPerPixel(normalWS);
    #else
        half4 mr = SAMPLE_TEXTURE2D(_MetallicRoughnessMap, sampler_MetallicRoughnessMap, i.uv);
        s.metallic = mr.b * _Metallic;
        // glTF roughness is perceptual roughness, which is what URP's smoothness inverts.
        s.smoothness = 1.0 - mr.g * _Roughness;
        // A mesh model's own normal map (_NormalFlow.z) reads at its own repeats, sliding by the
        // scene's clock, in a frame worked out per pixel; a glTF model's, at the base map's uvs in
        // the frame its tangents give. One read either way.
        bool ownFrame = _NormalFlow.z > 0.5;
        float2 normalUV = ownFrame ? ModelNormalUV(i.uv, _BaseMap_ST, _NormalMap_ST, _NormalFlow.xy, _OjWindClock.x) : i.uv;
        s.normalTS = UnpackNormalScale(SAMPLE_TEXTURE2D(_NormalMap, sampler_NormalMap, normalUV), _NormalScale);
        s.occlusion = lerp(1.0, SAMPLE_TEXTURE2D(_OcclusionMap, sampler_OcclusionMap, i.uv).r, _OcclusionStrength);
        float3 bitangent = i.tangentWS.w * cross(normalWS, i.tangentWS.xyz);
        half3x3 frame = half3x3(i.tangentWS.xyz, bitangent, normalWS);
        if (ownFrame) frame = ModelCotangentFrame(normalWS, i.positionWS, normalUV);
        d.normalWS = NormalizeNormalPerPixel(TransformTangentToWorld(s.normalTS, frame));
    #endif
    d.viewDirectionWS = GetWorldSpaceNormalizeViewDir(i.positionWS);
    #if defined(MAIN_LIGHT_CALCULATE_SHADOWS)
        // A shadow coordinate past the far plane reads as unshadowed, on either depth convention.
        bool receives = _ReceiveShadows > 0.5 && MODEL_ACTOR_SHADOWLESS == 0;
        d.shadowCoord = receives ? TransformWorldToShadowCoord(i.positionWS) : float4(0, 0, UNITY_RAW_FAR_CLIP_VALUE, 0);
    #endif
    #ifdef _ADDITIONAL_LIGHTS_VERTEX
        d.vertexLighting = i.vertexLight;
    #endif
    if (MODEL_ACTOR_LIGHTMAP_ST.x > 0) {
        d.bakedGI = BakedLight(i.lightmapUVRange.xy);
    } else {
        d.bakedGI = SampleSH(d.normalWS);
        #ifndef MODEL_SPLAT
            d.bakedGI *= _AmbientTint.rgb;
        #endif
    }
    clip(kept);
    d.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(i.positionCS);
    d.shadowMask = half4(1, 1, 1, 1);

    half4 color = UniversalFragmentPBR(d, s);
    // Every pixel of a frame takes the same way: off, color is what UniversalFragmentPBR gave.
    #ifndef MODEL_SPLAT
        if (_OjSkyReflect.x > 0.5) color.rgb += SkyReflection(d, s);
        // A material value, so every pixel of a draw takes the same way: a mesh that asks for
        // neither adds nothing to what UniversalFragmentPBR gave.
        if (_LeafLight.x > 0 || _LeafLight.y > 0) color.rgb += ModelLeafLight(d, s, _LeafLight.xyz, _LeafTint.rgb);
        // A material value, so every pixel of a draw takes the same way, and a model without
        // shine reads neither picture. Its picture's alpha says where on an opaque surface,
        // whose alpha is otherwise unused; a cut-out or see-through one's alpha is its cover,
        // so all of it shines.
        if (_Shine.x > 0 || _Shine.y > 0) {
            half where = _Surface == 0 && _AlphaClip < 0.5 && _Premultiplied == 0 ? picture.a : (half)1;
            color.rgb = Shone(color.rgb, d.normalWS, where * ActorShine());
        }
    #endif
    color.rgb = lerp(UnderWaterline(color.rgb, i.positionWS.y, cover), fogColor, fog);
    color.a = OutputAlpha(color.a, IsSurfaceTypeTransparent(_Surface));
    return color;
}

#endif
