#ifndef MOLECULARVIEWER_ATOM_IMPOSTOR_QUAD_INCLUDED
#define MOLECULARVIEWER_ATOM_IMPOSTOR_QUAD_INCLUDED

// Molecular Viewer — quad sizing for the sphere impostors.
//
// Pure view-space math with no pipeline dependencies: the impostor vertex stage calls
// it (AtomImpostorPass.hlsl) and so does a compute kernel from the test suite
// (ImpostorQuadProbe.compute), which is what lets the sizing be checked on the GPU —
// for coverage as well as for tightness.
//
// A billboard of half-size r is only right from a distance: the tangent rays leave
// the camera at asin(r/dist) while such a quad ends at atan(r/dist), and asin > atan,
// so closer than ~5 radii the silhouette spills over the quad and the sphere is cut
// flat — worst on the side away from the screen center, where perspective stretches
// it further.
//
// The quad lies on the plane z = -n (parallel to the image plane, n >= the near clip
// distance) and is the bounding box — cut to the plane's visible region — of every
// point whose ray hits the sphere in front of the camera. For a sphere of center c
// and radius r, the tangent lines through the camera (the view-space origin) meet
// that plane in a conic: solving |cross(P, c)|^2 = r^2 |P|^2 for P = (x, y, -n) and
// looking where the conic's tangent is vertical gives, per axis (a = the center's
// coordinate along it, d = -c.z):
//
//     x = (n * d * a +/- n * r * sqrt(d * d + a * a - r * r)) / (d * d - r * r)
//
// The two extremes do not both bound the visible silhouette. The conic also carries
// the lines that touch the sphere behind the camera: an extreme counts only when its
// tangent point lies in front (x * a + n * d > 0). Without that test an atom beside
// or behind the camera gets a box that spans the whole screen, all of it discarded
// by the fragment stage a pixel later.

// Range along one screen axis of the quad-plane points whose ray hits the sphere in
// front of the camera. d = -c.z, a = the center's coordinate along the axis,
// k = d * d + a * a - r * r, reach = half-extent of the visible region at depth n.
// The caller guarantees that the camera is outside the sphere and that d != r.
void ImpostorAxisRange(float a, float k, float d, float r, float n, float reach,
                       out float lo, out float hi)
{
    lo = -reach;
    hi = reach;
    if (k <= 0.0) return; // no extreme: the silhouette wraps around this axis

    float denom = d * d - r * r;
    float mid = n * d * a / denom, half = n * r * sqrt(k) / denom;
    float loConic = min(mid - half, mid + half), hiConic = max(mid - half, mid + half);
    bool loFront = loConic * a + n * d > 0.0;
    bool hiFront = hiConic * a + n * d > 0.0;

    if (loFront && hiFront) { lo = loConic; hi = hiConic; } // a closed ellipse between the two
    else if (hiFront) lo = hiConic;                         // a branch opening toward +axis
    else if (loFront) hi = loConic;                         // a branch opening toward -axis
    else { lo = reach; hi = -reach; }                       // the sphere is behind the camera
}

// View-space position of one corner (each component -1 or +1) of the quad carrying the
// silhouette of a sphere — center c, radius r — seen from the view-space origin.
// n = depth of the quad plane, reach = half-extent of the visible region at that depth
// (per axis). The corners collapse onto a line or a point (a zero-area quad) once an
// axis range misses the visible region: an atom the camera cannot see costs its six
// vertices and no fragments.
float3 ImpostorQuadCorner(float3 c, float r, float n, float2 reach, float2 corner)
{
    float2 lo = reach, hi = -reach; // empty until an axis bound opens it
    float d = -c.z, d2 = d * d, r2 = r * r;
    if (dot(c, c) > r2) // from inside the sphere every hit is behind the camera
    {
        if (abs(d2 - r2) <= 1e-4 * (d2 + r2)) // d == r: silhouette tangent to the camera
        {                                      // plane — a parabola, unbounded on both axes
            lo = -reach;
            hi = reach;
        }
        else
        {
            ImpostorAxisRange(c.x, d2 + c.x * c.x - r2, d, r, n, reach.x, lo.x, hi.x);
            ImpostorAxisRange(c.y, d2 + c.y * c.y - r2, d, r, n, reach.y, lo.y, hi.y);
        }
    }

    // Cut to the visible region. Each range is exact for the whole silhouette, but the
    // box of two ranges is not always the box of the visible part: a silhouette cut by
    // a screen edge keeps the width its cut-off extreme gave it, and a thin wedge
    // passing outside a corner can leave both ranges touching the screen. That stray
    // area — all discarded one step later — is the price of staying a closed form.
    lo = max(lo, -reach);
    hi = min(hi, reach);

    float2 size = max(hi - lo, 0.0);
    return float3(lo + size * max(corner, 0.0), -n);
}

#endif // MOLECULARVIEWER_ATOM_IMPOSTOR_QUAD_INCLUDED
