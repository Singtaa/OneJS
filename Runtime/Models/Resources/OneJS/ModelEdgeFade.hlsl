// A mesh model's two fades by the eye. Its edge fade (onejs-play's `scene.mesh({ edgeFade })`, ModelBridge.SetMeshEdgeFade):
// a card seen nearly edge on is dithered away, so a crown of leaf cards shows no dark lines where
// its cards turn side on to the eye. By the triangle's own face, not the normal the cart gave,
// which a crown bends out from its centre and so says nothing about which way a card lies.
//
// In the lit pass and the camera's depth passes alike, so SSAO's depth normals match what is drawn;
// not in the shadow caster, whose eye is the sun's. The face is worked out from the screen
// derivatives of the unswayed world position, the same in every pass, so the passes discard the
// same pixels. A branch on a material value, so every pixel of a draw takes the same way.
//
// Its near fade (`scene.mesh({ nearFade })`, ModelBridge.SetMeshNearFade): what stands right before
// the eye is dithered away, so one leaf card half a metre off does not fill half the screen. By the
// pixel's own distance, so the far side of a crown the eye stands in stays whole. In the same passes
// and from the same unswayed position, for the same reasons; the shadow stays.
#ifndef ONEJS_MODEL_EDGE_FADE_INCLUDED
#define ONEJS_MODEL_EDGE_FADE_INCLUDED

// Interleaved gradient noise, as ModelRangeKept's, kept off 0 and 1 so what is wholly kept keeps every pixel.
float ModelFadeNoise(float2 pixel) {
    return 0.002 + 0.996 * frac(52.9829189 * frac(dot(pixel, float2(0.06711056, 0.00583715))));
}

// Below 0 for a pixel to clip (after the pass's last picture is read, see ModelRangeKept), of a face turned edge on: `edge` is where the fade starts and ends, in how
// squarely the face meets the eye (|N.V|, 0 edge on, 1 face on), each 0 for none. `pixel` is its
// place on the screen in pixels.
float ModelEdgeKept(float3 positionOS, float2 pixel, float2 edge) {
    if (edge.y <= 0) return 1;
    float3 p = ModelObjectToWorld(positionOS);
    float3 face = normalize(cross(ddy(p), ddx(p)));
    float facing = abs(dot(face, GetWorldSpaceNormalizeViewDir(p)));
    float keep = saturate((facing - edge.x) / max(edge.y - edge.x, 1e-4));
    return keep - ModelFadeNoise(pixel);
}

// Below 0 for a pixel to clip, as above, close to the eye: `near` is the distances in metres it is gone below and whole
// from, each 0 for none.
float ModelNearKept(float3 positionOS, float2 pixel, float2 near) {
    if (near.y <= 0) return 1;
    float metres = distance(ModelObjectToWorld(positionOS), GetCameraPositionWS());
    return saturate((metres - near.x) / max(near.y - near.x, 1e-4)) - ModelFadeNoise(pixel);
}

#endif
