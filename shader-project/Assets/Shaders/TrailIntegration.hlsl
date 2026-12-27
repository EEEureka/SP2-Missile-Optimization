struct Segment
{
    float4 a, b;
    float4 planeA, planeB;
    float4 flowA, flowB;
    float4 profile, axisA, axisB, pattern;
    float4 cloudA, cloudB;
    float4 lightA, lightB;
};

StructuredBuffer<Segment> Trails;
StructuredBuffer<uint> SmokeBins;
Texture3D<float4> FlowField;
SamplerState samplerFlowField;
TEXTURE2D(_SP2SmokeLayer0);
TEXTURE2D(_SP2SmokeLayer1);
float _SP2SmokeToken0, _SP2SmokeToken1;
CBUFFER_START(UnityPerMaterial)
    float4 _SmokeEye, _SmokeForward, _SmokeRight, _SmokeUp;
    float4 _SmokeAmbient, _SmokeKey, _SmokeRange, _SmokeOffset, _SmokeSun;
    float4 _SmokeWater, _SmokeResolve, _SmokeTiles;
CBUFFER_END

// Specialize the common single-trail case so the compiler can drop all tile
// lookups and the outer loop, including the extra live registers they require.
#if defined(SP2_SMOKE_MULTI)
    #define SmokeGrid _SmokeTiles
#else
    #define SmokeGrid float4(0.,0.,0.,0.)
#endif

struct Varyings
{
    float4 positionCS : SV_POSITION;
    float2 ndc : TEXCOORD0;
    nointerpolation uint index : TEXCOORD1;
};

// Conservative projection of the endpoint spheres, including a camera inside the plume.
void Expand(float4 node, float pad, inout float2 lo, inout float2 hi)
{
    float3 p = node.xyz - _SmokeEye.xyz;
    float2 xy = float2(dot(p,_SmokeRight.xyz),dot(p,_SmokeUp.xyz));
    float2 invScale = float2(_SmokeRight.w,_SmokeUp.w);
    float z = dot(p,_SmokeForward.xyz);
    float2 center, extent;
    if (_SmokeAmbient.w > .5)
    {
        center = xy / invScale;
        extent = pad / invScale;
    }
    else
    {
        if (z <= pad) { lo = -1.; hi = 1.; return; }
        center = xy / (z * invScale);
        extent = pad * (1./invScale + abs(center)) / (z - pad);
    }
    center -= _SmokeOffset.xy;
    lo = min(lo, center-extent);
    hi = max(hi, center+extent);
}

Varyings Vert(uint vertexID : SV_VertexID)
{
    Varyings o;
    // A render graph can skip the optional close-up pass. Only use a layer
    // produced for this submission, never the texture from an earlier frame.
    float token = _SmokeResolve.x == 1. ? _SP2SmokeToken0 : _SP2SmokeToken1;
    bool resolve = _SmokeResolve.x > 0. && token == _SmokeResolve.y;
    if (resolve || SmokeGrid.z > 0.)
    {
        o.positionCS = vertexID < 3 ? GetFullScreenTriangleVertexPosition(vertexID) : float4(0,0,0,1);
        o.ndc = o.positionCS.xy;
        o.ndc.y *= _ProjectionParams.x < 0. ? -1. : 1.;
        o.index = resolve ? 0xffffffffu : 0u;
        return o;
    }
    o.index = vertexID / 6 + (uint)_SmokeRange.z;
    Segment seg = Trails[o.index];
    float2 lo = 1., hi = -1.;
    float pad = max(seg.a.w,seg.b.w) * 2.22;
    Expand(seg.a, pad, lo, hi);
    Expand(seg.b, pad, lo, hi);
    uint k = vertexID % 6;
    float2 corner = float2(k == 1 || k == 4 || k == 5, k == 2 || k == 3 || k == 5);
    o.ndc = clamp(lerp(lo, hi, corner), -1., 1.);
    o.positionCS = float4(o.ndc, .5, 1.);
    o.positionCS.y *= _ProjectionParams.x < 0. ? -1. : 1.;
    return o;
}

bool ClipToPlane(float d, float slope, inout float begin, inout float end)
{
    if (abs(slope)<1.e-6) return d >= 0.;
    float t = -d/slope;
    if (slope>0.) begin=max(begin,t);
    else end=min(end,t);
    return end>begin;
}

float3 RotateNoise(float3 p)
{
    return p.x*float3(0,.8,.6)+p.y*float3(-.8,.36,-.48)+p.z*float3(-.6,-.48,.64);
}

float3 Lattice(float3 p, float lod)
{
    return FlowField.SampleLevel(samplerFlowField,(p+.5)/64.,lod).xyz;
}

float3 Value(float3 p)
{
    float3 f = frac(p);
    return Lattice(floor(p)+f*f*(3.-2.*f),0.);
}

float Square(float x) { return x*x; }

#if defined(SP2_SMOKE_CONTRAIL)
TEXTURE2D(_SmokeContrail);
SAMPLER(sampler_SmokeContrail);

// IceClouds stores two 25-frame veil loops above a non-looping mist row.
// The guard column is the next frame even at the end of each sequence.
float4 IceFrame(float2 uv, float row, float frame, float lod)
{
    float2 size = float2(1./26.,1./3.);
    float2 tile = float2(floor(frame),row) + lerp(3./128.,125./128.,saturate(uv));
    float4 a = SAMPLE_TEXTURE2D_LOD(_SmokeContrail,sampler_SmokeContrail,tile*size,lod);
    float4 b = SAMPLE_TEXTURE2D_LOD(_SmokeContrail,sampler_SmokeContrail,(tile+float2(1.,0.))*size,lod);
    return lerp(a,b,frac(frame));
}

// Give each sprite depth in the local cross section. Adjacent spans sample the
// same pair of overlapping sprites, including on either side of a flame plane.
float IceVeil(float2 c, float station, float age, float lod, out float3 albedo)
{
    float4 cloud = 0.;
    [unroll] for (int i=0; i<2; ++i)
    {
        float id = floor(station)+i;
        float seed = frac(id*.618034);
        float2 across = frac(float2(.75488,.56984)*id+float2(.3,.7))-.5;
        across *= rsqrt(max(.00001,dot(across,across)));
        float depth = dot(c,float2(-across.y,across.x));
        float along = station-id;
        float2 uv = .5 + float2(.29*dot(c,across),.435*along);
        float frame = 25.*frac(seed+age*(.10+.038*seed));
        float4 veil = IceFrame(uv,seed<.5 ? 2. : 1.,frame,lod);
        float weight = veil.a*exp(-1.68*depth*depth)*(1.-smoothstep(.8,1.,abs(along)));
        cloud += float4(veil.rgb,1.)*weight;
    }
    // The trail already supplies radial density. Divide out the mean falloff
    // of a Veil sprite so applying the atlas does not narrow a second time.
    albedo = cloud.a > .001 ? cloud.rgb/cloud.a : 1.;
    float envelope = exp(-1.68*dot(c,c));
    return clamp((cloud.a+.10)/(envelope+.10),.35,1.65);
}
#endif

// The large rolls use the original cross-section profile. Only this soft
// envelope grows with the plume. Fine strands use advected metre coordinates.
float Body(float a, float tag, float age, float rough, float2 c, float3 p, float footprint, bool detail)
{
    float3 q = float3(a*8.55+tag,c*.8+float2(tag*.791,tag*1.738));
    q.z += age*.048;
    float3 ed = Value(q+float3(0.,age*.035,0.));
    float3 n1 = Value(RotateNoise(q*2.12+ed*.54)+float3(.71,0.,age*.052));
    float3 n2 = Value(RotateNoise(RotateNoise(q*4.89+n1*.62+ed*1.25))+float3(0.,.48,age*.063));
    float2 u = c+rough*(ed.yz*.88+n1.xz*.48+n2.xy*.274);
    float grad = ed.x*.68+n1.y*.51+n2.z*.32;
    float strands = 0., filaments = 0.;
#if !defined(SP2_SMOKE_CONTRAIL)
    if (detail)
    {
        float3 r = p*1.05+float3(age*.072,.41,tag)+n2*.68;
        float lod = log2(footprint*1.05);
        float3 n3 = Lattice(r,max(0.,lod));
        float3 n4 = Lattice(RotateNoise(r*2.56+n3*.84),max(0.,lod+1.36));
        float3 n5 = Lattice(RotateNoise(RotateNoise(r)*5.84)+n4*.9,max(0.,lod+2.55));
        grad += n3.z*.52+n4.x*.29+n5.y*.168;
        u += rough*(n3.xy*.145+n4.zy*.067+n5.zx*.034);
        strands = n3.x*.43+n4.y*.28+n5.x*.15;
        float3 fine = Lattice(p*.53+n2*.65,max(0.,lod-1.));
        float d = length(u+rough*.32*fine.xy);
        filaments = exp(-Square((d-.71+rough*.236*fine.z)*10.5))*(.18+.53*max(0.,fine.x));
    }
#endif
    float dist = length(u);
    float cloud = smoothstep(-.22,.64,.46+.885*grad-dist*.786);
    float fibers = exp(-Square((dist-.73+grad*.38)*5.3))*max(0.,.28+grad*.35+strands);
    float core = exp(-dot(u,u)*3.67)*(.32+.84*smoothstep(-.34,.85,grad));
    float den = cloud*(.62+.47*grad)+core*.67+fibers*.79+filaments*(1.03-.59*rough);
    return max(den,0.)*(1.-smoothstep(1.32,2.13,length(c)));
}

float2 Smoke(float3 p, float2 c, float2 light, float a, float tag, float age, float footprint,
             float atlasLod, out float3 albedo)
{
    float rough = lerp(.163,.978,smoothstep(.025,.82,age));
    float3 spot = Value(float3(a*3.86,tag*2.45,age*.061+tag*1.5));
    float3 bend = Value(float3(a*1.52+tag,tag*.44,age*.027));
    float width = clamp(1.+spot.z*.16+bend.x*.105,.75,1.23);
    float2 uv = (c-rough*(spot.xy*.28+bend.zy*.46))/width;
    albedo = 1.;
    float den = Body(a,tag,age,rough,uv,p,footprint,true)*(1.-smoothstep(1.7,2.13,length(c)));
    if (den < .0002) return 0.;

    // Project sunlight onto the local cross-section. Sample the same cloud
    // on the way to the sun so the bright rim and shaded folds stay together.
    float2 L = light*rsqrt(max(.05,dot(light,light)));
    float oc = .21*den + .388*Body(a,tag,age,rough,uv+L*.305,p,footprint,false)
        + .59*Body(a,tag,age,rough,uv+L*.778,p,footprint,false)
        + .49*Body(a,tag,age,rough,uv+L*1.345,p,footprint,false);
#if defined(SP2_SMOKE_CONTRAIL)
    float station = a*6.2 + tag + rough*(spot.z*.23+bend.x*.12);
    // Keep a continuous centre between puffs as the two Veil sequences crossfade.
    den *= .36+.78*IceVeil(uv,station,age,atlasLod,albedo);
#endif
    return float2(den,oc)*(.89+.368*spot.x+.35*bend.y);
}

// Once the plume has dispersed, its radius should only control the envelope.
// Sample the same metre scale in all three directions, including through turns.
float2 Dispersed(float3 p, float3 radial, float scale, float age, float footprint,
                 float atlasLod, out float3 albedo)
{
    albedo = 1.;
    float3 q = RotateNoise(p * (.083 * scale)) + float3(.016, -.023, .012) * age;
    float3 roll = Value(q);
    float3 curl = Value(RotateNoise(q*2.13 + roll*.61));
    float3 edge = Value(RotateNoise(q*4.47 + curl*.58 + roll*.77));
    float3 mist = Lattice(p*.84 + edge*.46, max(0.,log2(footprint*.84)));
    float3 offset = radial + .38*roll + .21*curl + .12*edge + .067*mist;
    float turbulence = .77*roll.z + .46*curl.y + .30*edge.x + .18*mist.y;
    float d = length(offset);
    float cloud = smoothstep(-.68,.66, .58 - d*.85 + turbulence*.76);
    float veil = exp(-3.1*d*d) * max(0.,.48 + turbulence*.52);
    float den = (cloud*(.72+.51*turbulence) + veil) * (1.-smoothstep(1.42,2.12,length(radial)));
#if defined(SP2_SMOKE_CONTRAIL)
    // The mist sequence ends transparent. Keep the lifetime fade in the shared profile.
    float4 wisps = IceFrame(.5+.24*offset.xy+.12*curl.zy,0.,24.*saturate(age*_SmokeSun.w),atlasLod);
    den *= .93+.42*wisps.a;
    albedo = lerp(1.,wisps.rgb,wisps.a);
#endif
    float shade = saturate(.48 - dot(offset,_SmokeSun.xyz)*.47);
    return max(0.,float2(den, .38*den + shade*.86));
}

float4 Integrate(Segment seg, float3 origin, float3 ray, float cosine, float begin, float end, float jitter, float visibility)
{
    bool ortho = _SmokeAmbient.w > .5;
    float3 ab = seg.b.xyz-seg.a.xyz;
    float3 oa = origin-seg.a.xyz;
    float lengthAB = length(ab);
    float3 axis = ab/lengthAB;
    float2 maturity = float2(seg.cloudA.w,seg.cloudB.w);
    // At a tight bend, neighbouring cut planes can intersect inside a wide
    // plume. Gradually replace them with overlapping soft ends along the span.
    float3 planeA = lerp(seg.planeA.xyz,axis,maturity.x);
    float3 planeB = lerp(seg.planeB.xyz,axis,maturity.y);
    float2 band = lerp(float2(seg.axisA.w,seg.axisB.w),.44*float2(seg.a.w,seg.b.w),maturity);
    float da = dot(oa,planeA), db = dot(ab-oa,planeB);
    float fa = dot(ray,planeA), fb = -dot(ray,planeB);
    if (!ClipToPlane(da+band.x,fa,begin,end)) return 0.;
    if (!ClipToPlane(db+band.y,fb,begin,end)) return 0.;

    // Limit marching to the shaft. Closest approach avoids cancellation for distant thin trails.
    float3 q = cross(oa,axis), v = cross(ray,axis);
    float vv = dot(v,v);
    float r = max(seg.a.w,seg.b.w)*2.16;
    if (vv > 1.e-10)
    {
        float peak = -dot(q,v)/vv;
        float3 miss = q + peak*v;
        float chord = r*r - dot(miss,miss);
        if (chord <= 0.) return 0.;
        float halfLen = sqrt(chord/vv);
        begin = max(begin,peak-halfLen);
        end = min(end,peak+halfLen);
    }
    else if (dot(q,q) > r*r) return 0.;
    if (end <= begin) return 0.;

    // Both sides of a transparent flame must sample the same points. Split
    // only the optical thickness of the cell crossed by the flame plane.
    float from = max(0., _SmokeRange.x/cosine-begin);
    float to = min(end-begin, _SmokeRange.y/cosine-begin);
    if (to<=from) return 0.;
    float3 start = oa+begin*ray;
    float d0 = dot(start,planeA), d1 = dot(ab-start,planeB);
    float span = end-begin;
    // Let just the last cell grow as the clipped ray gets longer. Changing
    // the step count must not move the other samples along the entire ray.
    // Keep the close-up sampling grid stable even in a crowded view.
    // Reduce dither when a low-resolution pixel spans multiple display pixels.
    float radiusMean = .5*(seg.a.w+seg.b.w);
    float metresPerPixel = _SmokeOffset.w*(ortho ? 1. : .5*(begin+end)*cosine);
    float radiusPixels = radiusMean/max(.00001,metresPerPixel);
    float zoom = smoothstep(52.,240.,radiusPixels);
    // Keep all lighting probes and the visible surface detail. The back
    // layers contribute progressively less as the front becomes opaque.
    float quality = smoothstep(.01,.56,visibility);
    float focus = smoothstep(19.,44.,radiusPixels);
    float budget = SmokeGrid.z > 0. ? lerp(8.,lerp(13.,24.,focus)+4.*zoom,quality) : lerp(64.,28.,zoom);
    float limit = SmokeGrid.z > 0. ? lerp(14.,lerp(22.,36.,focus)+8.*zoom,quality) : lerp(96.,44.,zoom);
    if (SmokeGrid.z > 0.) jitter = lerp(jitter,.5,.85*zoom);
    // A full trail can have hundreds of thin spans even for one missile.
    // Ease down the ray depth budget there, keeping the native raster grid
    // and the same step size on either side of a transparent flame.
    if (SmokeGrid.w > 0.)
    {
        focus = smoothstep(3.,38.,radiusPixels);
        budget = lerp(11.,min(40.,budget),focus);
        limit = lerp(18.,min(60.,limit),focus);
    }
    else if (SmokeGrid.z <= 0.)
    {
        focus = smoothstep(3.,38.,radiusPixels);
        budget = min(budget,lerp(16.,64.,focus));
        limit = min(limit,lerp(24.,96.,focus));
    }
    // Space samples farther apart on lower presets. Keep the whole clipped
    // interval and integrate the true length of each cell, including the tail.
    // The same scale must be applied on both sides of a flame depth cut.
    budget = max(6., budget * _SmokeRange.w);
    limit = max(10., limit * _SmokeRange.w);
    float ds = clamp(4.28*radiusMean/budget,span/limit,span/4.);
    int steps = min(96,(int)ceil(span/ds));
    float3 result = 0.;
    float trans = 1.;
    band = max(band,.00001);
    float3 upA = cross(seg.planeA.xyz,seg.axisA.xyz);
    float3 upB = cross(seg.planeB.xyz,seg.axisB.xyz);
    bool hotSpan = seg.profile.z > 0. && min(seg.planeA.w,seg.planeB.w) < 1.;
    bool litSpan = max(seg.lightA.w,seg.lightB.w) > 0.;
    [loop] for (int j=(int)floor(from/ds); j<steps && j*ds<to && trans*visibility>.005; ++j)
    {
        float t = j*ds+jitter*min(ds,span-j*ds);
        // Adjacent spans carry the same blend distance and opposite signs.
        // Their optical thicknesses add up to one across the shared plane.
        float2 face = float2(d0+fa*t,d1+fb*t);
        float2 weight = smoothstep(-band,band,face);
        // Subtract both end tapers. Even when the transition regions overlap,
        // a chain of short spans adds up to the density of a single long one.
        float coverage = saturate(weight.x+weight.y-1.);
        if (coverage <= .0001) continue;
        float pa = max(0.,face.x), pb = max(0.,face.y);
        float u = pa/max(.000001,pa+pb);
        float radius = max(.0001,lerp(seg.a.w,seg.b.w,u));
        float3 relative = start+ray*t-u*ab;
        float3 radial = relative/radius;
        if (dot(radial,radial)>4.58) continue;
        float4 material = lerp(seg.flowA,seg.flowB,u);
        float age = max(0.,material.w);
        // A joint can clip a ray into two very different lengths. Choose
        // the same detail level on both sides at the same physical point.
        float pixelSize = _SmokeOffset.w*(ortho ? 1. : (begin+t)*cosine);
        float footprint = max(.001,max(pixelSize,radius*.028));
        float3 p = material.xyz+relative;
        float fade = lerp(maturity.x,maturity.y,u);
        float2 coeff = 0.;
        float3 albedo = 1.;
        float atlasLod = 0.;
#if defined(SP2_SMOKE_CONTRAIL)
        // Stop before a mip combines neighbouring frames in the sheet.
        atlasLod = clamp(log2(40.*pixelSize/radius),0.,4.);
#endif
        [branch] if (fade < 1.)
        {
            float3 side = lerp(seg.axisA.xyz,seg.axisB.xyz,u);
            float3 up = lerp(upA,upB,u);
            float2 c = float2(dot(radial,side),dot(radial,up));
            float2 sun = float2(dot(_SmokeSun.xyz,side),dot(_SmokeSun.xyz,up));
            float a = lerp(seg.pattern.x,seg.pattern.y,u)*(.0128*seg.pattern.w);
            float detail = 1.-smoothstep(.045,.23,pixelSize/max(.001,min(radius,7.)));
            float3 eddy = Lattice(p*.676,max(0.,log2(footprint*.676)));
            float3 fiber = Lattice(p*1.595+eddy*.78,max(0.,log2(footprint*1.595)));
            c += detail*(.143*eddy.yz+.062*fiber.xy);
            coeff = Smoke(p,c,sun,a,seg.pattern.z,age,footprint,atlasLod,albedo);
            coeff.x *= 1.+detail*(.63*eddy.x+.34*fiber.z);
        }
        [branch] if (fade > 0.)
        {
            float3 air = lerp(seg.cloudA.xyz,seg.cloudB.xyz,u)+relative;
            float3 oldAlbedo;
            coeff = lerp(coeff,Dispersed(air,radial,seg.pattern.w,age,footprint,atlasLod,oldAlbedo),fade);
            albedo = lerp(albedo,oldAlbedo,fade);
        }
        float heat = 0., core = 0.;
        [branch] if (hotSpan)
        {
            // Keep a continuous, hot centre as eddies move past the nozzle.
            // Its contribution vanishes with the existing distance and cooling fade.
            heat = seg.profile.z*(1.-smoothstep(.12,1.,seg.planeA.w*(1.-u)+seg.planeB.w*u));
            core = saturate(1.-1.45*dot(radial,radial));
            coeff.x = lerp(coeff.x,.94,.79*heat*core);
        }
        if (coeff.x < .0002) continue;
        float amount = lerp(seg.profile.x,seg.profile.y,u);
        float endFade = smoothstep(0.,1.,(seg.profile.w+u*lengthAB)/radius);
        float fill = lerp(.12 + .42*heat,1.,smoothstep(0.,.12,age));
        float tau = amount*1.60 * endFade * fill
            * lerp(1.,.36,smoothstep(.45,10.,age));
        float illumination = exp(-coeff.y*tau*2.05);
        float3 tint = _SmokeAmbient.rgb*(.87+.14*clamp(radial.y,-1.,1.)) + _SmokeKey.rgb*illumination;
        tint *= albedo;
        [branch] if (litSpan)
        {
            // Interpolate in the smoke's local frame. Keep the warm scattered light
            // separate from hot exhaust so even cold smoke can catch a passing lamp.
            float4 lamp = lerp(seg.lightA,seg.lightB,u);
            float incident = saturate(lamp.w + dot(lamp.xyz,relative));
            float scatter = incident / (1. + .32*coeff.x*tau);
            tint += float3(1.55,.94,.48) * scatter;
        }
        // Ease from warm emission into sunlit smoke without clipping the rim to white.
        tint = tint*(1.-.52*heat) + float3(3.,1.49,.26)*(heat*(.60+.40*core));
        float width = (min(to,(j+1)*ds)-max(from,j*ds))*coverage;
        float opacity = 1.-exp(-coeff.x*width*tau/radius);
        result += (trans*opacity)*tint;
        trans *= 1.-opacity;
    }
    float alpha = 1.-trans;
    if (_SmokeKey.w>.5 && alpha>.0001) result = pow(max(result/alpha,0.),1./2.2)*alpha;
    return float4(result,alpha);
}

float4 Frag(Varyings i) : SV_Target
{
    uint first = 0, count = 0;
    [branch] if (SmokeGrid.z != 0.)
    {
        uint2 tile = (uint2)clamp((i.ndc*.5+.5)*SmokeGrid.xy,0.,SmokeGrid.xy-1.);
        uint cell = 2u*(tile.y*(uint)SmokeGrid.x+tile.x);
        uint header = SmokeBins[cell];
        bool split = (header & 0x40000000u) != 0u;
        // The prepass includes a gutter through the flame regions so that
        // bilinear sampling at the boundary never picks up transparent black.
        if (_SmokeResolve.x >= 0. && split != (SmokeGrid.z < 0.)) discard;
        first = header & 0x3fffffffu;
        count = SmokeBins[cell+1];
        if (SmokeGrid.z > 0. && count == 0u) discard;
    }
    [branch] if (i.index == 0xffffffffu)
    {
        float2 uv = i.positionCS.xy/_ScaledScreenParams.xy;
        return _SmokeResolve.x == 1.
            ? SAMPLE_TEXTURE2D_LOD(_SP2SmokeLayer0,sampler_LinearClamp,uv,0.)
            : SAMPLE_TEXTURE2D_LOD(_SP2SmokeLayer1,sampler_LinearClamp,uv,0.);
    }
    float2 uv = (i.ndc + _SmokeOffset.xy) * float2(_SmokeRight.w,_SmokeUp.w);
    float3 off = _SmokeRight.xyz*uv.x + _SmokeUp.xyz*uv.y;
    bool ortho = _SmokeAmbient.w > .5;
    float3 ray = ortho ? _SmokeForward.xyz : normalize(_SmokeForward.xyz + off);
    float3 origin = _SmokeEye.xyz + (ortho ? off : 0.);
    float cosine = max(.0001, dot(ray,_SmokeForward.xyz));
    float nearZ = _SmokeEye.w, farZ = _SmokeForward.w;
    float2 depthPixel = i.positionCS.xy * (_SmokeResolve.x < 0. ? _SmokeResolve.zw : 1.);
    float depth = _SmokeOffset.z < .5 ? 0. : LoadSceneDepth(uint2(depthPixel));
    float sceneZ = ortho ? lerp(farZ,nearZ,depth) : nearZ*farZ / (nearZ+depth*(farZ-nearZ));
    float begin = nearZ / cosine;
    float end = sceneZ / cosine;
    if (end <= begin) discard;
    // The ocean is transparent. Clip the ray on the camera side of the
    // surface even when the opaque scene depth only contains the seabed.
    if (_SmokeWater.y != 0. && !ClipToPlane(origin.y*_SmokeWater.y+_SmokeWater.w,
                                            ray.y*_SmokeWater.y,begin,end)) discard;

    float jitter = .24 + .52 * frac(52.982*frac(dot(i.positionCS.xy,float2(.06711056,.00583715))));
    #if defined(SP2_SMOKE_MULTI)
    [branch] if (SmokeGrid.z <= 0.)
    #endif
        return Integrate(Trails[i.index],origin,ray,cosine,begin,end,jitter,1.);
    #if defined(SP2_SMOKE_MULTI)
    float4 result = 0.;
    [loop] for (uint k=0; k<count; ++k)
    {
        uint index = (uint)_SmokeRange.z + SmokeBins[first+k];
        float4 c = Integrate(Trails[index],origin,ray,cosine,begin,end,jitter,1.-result.w);
        result += (1.-result.w)*c;
        if (result.w > .985) break;
    }
    return result;
    #endif
}
