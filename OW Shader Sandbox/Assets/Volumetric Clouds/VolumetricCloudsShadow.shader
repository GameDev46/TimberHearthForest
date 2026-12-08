Shader "Unlit/VolumetricCloudsShadow"
{
    Properties
    {
        _CloudNoiseTex ("Cloud Noise Texture", 3D) = "white" {}
        _BlueNoiseTex ("Blue Noise Texture", 2D) = "white" {}

        _ErosionStrength ("Erosion Strength", Float) = 0.5
        _BlueNoiseStrength ("Blue Noise Strength", Range(0, 1)) = 0.3

        _CloudTime ("Cloud Time", Float) = 0.0

        _OuterRadius ("Outer Radius", Float) = 80
        _InnerRadius ("Inner Radius", Float) = 10
        
        _SunStepSize ("Sun Step Size", Range(1, 100)) = 10

        _CloudScale ("Cloud Scale", Float) = 0.62
        _DensityMultiplier ("Density Multiplier", Float) = 1.16
        _DensityThreshold ("Density Threshold", Float) = 0.76
        _CloudSteepness ("Cloud Steepness", Float) = 50.0

        _TopBottomFadeFactor ("Top/Bottom Fade Factor", Range(0,1)) = 0.5
        _WarpStrength ("Warp Strength", Float) = 0.5
        _WarpScale ("Warp Scale", Float) = 100.0
        _WhispyFactor ("Whispy Factor", Float) = 20.0
        
        _LightAbsorptionTowardsSun ("Light Absorption Towards Sun", Float) = 0.4

        _SunDirection ("Sun Direction", Vector) = (0,1,0,0)

        _Offset ("Offset", Vector) = (0,0,0,0)
        _Center ("Center", Vector) = (0,0,0,0)
    }
    SubShader
    {
        Tags{ "RenderType"="Transparent" "Queue"="Transparent-400" "DisableBatching"="True" }
        Blend SrcAlpha OneMinusSrcAlpha
        ZWrite Off
        Cull Front
        ZTest Always

        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            struct appdata
            {
                float4 vertex : POSITION;
            };

            struct v2f
            {
                float4 position : SV_POSITION;
				float4 screenPos : TEXCOORD0;
				float3 ray : TEXCOORD1;
            };

            sampler2D_float _CameraDepthTexture;

            UNITY_DECLARE_TEX3D(_CloudNoiseTex);
            sampler2D _BlueNoiseTex;

            float _ErosionStrength;
            float _BlueNoiseStrength;

            float _CloudTime;

            float _OuterRadius;
            float _InnerRadius;
            
            float _SunStepSize;

            float _CloudScale;
            float _DensityMultiplier;
            float _DensityThreshold;
            float _CloudSteepness;

            float _TopBottomFadeFactor;
            float _WarpStrength;
            float _WarpScale;
            float _WhispyFactor;
            
            float _LightAbsorptionTowardsSun;

            float3 _SunDirection;

            float3 _Offset;
            float3 _Center;

            struct Ray {
                float3 origin;
                float3 dir;
            };

            struct HitInfo {
                bool didHit;
                float entryDist;
                float exitDist;
            };

            v2f vert(appdata v)
            {
                v2f o;
				// Convert the vertex positions from object space to clip space so they can be rendered correctly
				float3 worldPos = mul(unity_ObjectToWorld, v.vertex);
				o.position = UnityWorldToClipPos(worldPos);

				// Calculate the ray between the camera to the vertex
				o.ray = worldPos - _WorldSpaceCameraPos;
				// Calculate the screen position
				o.screenPos = ComputeScreenPos (o.position);

				return o;
            }

            float4 SampleCloudTex(float3 uvw)
            {
                return UNITY_SAMPLE_TEX3D_LOD(_CloudNoiseTex, frac(uvw), 0);
            }

            float2 Noise(float3 p)
            {
                // Sample the 3D noise texture (significantly faster then generating noise on the go)
                float3 uvw = p / max(_OuterRadius, 0.001);

                // Stretch along the x and z axis for jet streams
                float spinStrength = saturate(uvw.y * uvw.y * uvw.y);

                uvw.xz *= lerp(0.7, 0.4, spinStrength);
                uvw.y *= lerp(1.25, 1.45, spinStrength);

                float4 noise = SampleCloudTex(uvw + float3(0.873, -0.549, 0.891) * 0.008 * _CloudTime);
                float4 detailNoise = SampleCloudTex(uvw * 4.753 + float3(0.284, 0.716, 0.423));

                float base   = noise.r;
                float edge   = noise.g;
                float detail = noise.b;
                float warp   = noise.a;

                float density = base * 1.2 - detailNoise.r * 0.25;
                float erosion = (detail + detailNoise.b * 1.5) * edge * _ErosionStrength;

                density = saturate((density - erosion) * 1.12);
                return float2(density, detail);
            }

            float Sigmoid(float x, float steepness, float threshold)
            {
                return 1.0 / (1.0 + exp(-steepness * (x - threshold)));
            }

            float GetDensity(float3 worldPos, float sinAlpha, float cosAlpha)
            {
                // Sample noise
                float3 noiseSamplePos = (worldPos - _Center) * _CloudScale + _Offset;

                // Rotate the clouds around the planet
                float3x3 yRotationMatrix = float3x3(
                    cosAlpha, 0, sinAlpha,
                    0, 1, 0,
                    -sinAlpha, 0, cosAlpha
                );

                float3 rotatedNoiseSamplePos = mul(yRotationMatrix, noiseSamplePos);
                float2 noiseData = Noise(rotatedNoiseSamplePos);

                float density = noiseData.x;
                float detail = noiseData.y;

                //density = smoothstep(_DensityThreshold, 1.0, density * _DensityMultiplier);
                density = Sigmoid(density, _CloudSteepness, _DensityThreshold);

                // Fade the noise towards the edges of the inner and out sphere
                float height = length(worldPos - _Center);
                float h = (height - _InnerRadius) / (_OuterRadius - _InnerRadius);

                // Add extra "whispy" detail towards the top edges of the cloud
                height += detail * _WhispyFactor * h;

                // Recalculate h after adding whispy detail
                h = (height - _InnerRadius) / (_OuterRadius - _InnerRadius);

                // Fade the clouds towards the edge of inner and outer boundary
                float fadeFactor = smoothstep(0.0, _TopBottomFadeFactor, h) * smoothstep(1.0, 1-_TopBottomFadeFactor, h);
                density *= fadeFactor;

                return density;
            }

            HitInfo RaySphere(Ray ray, float3 sphereCenter, float sphereRadius)
            {
                HitInfo hitInfo;
                hitInfo.didHit = false;
                hitInfo.entryDist = 0.0;
                hitInfo.exitDist = 0.0;

                fixed3 oc = ray.origin - sphereCenter;

                float a = dot(ray.dir, ray.dir);
                float b = 2.0 * dot(oc, ray.dir);
                float c = dot(oc, oc) - sphereRadius * sphereRadius;

                float discriminant = b * b - 4 * a * c;

                if (discriminant < 0.0) return hitInfo;

                float sqrtD = sqrt(discriminant);

                float t0 = (-b - sqrtD) / (2.0 * a);
                float t1 = (-b + sqrtD) / (2.0 * a);

                // Ensure that t0 occurs before t1
                if (t0 > t1)
                {
                    float tmp = t0;
                    t0 = t1;
                    t1 = tmp;
                }

                // If both t0 and t1 are behind the camera then no intersection with the cloud sphere
                if (t1 < 0.0) return hitInfo;

                // If inside sphere then the "entry" is the camera
                hitInfo.entryDist = max(t0, 0.0);
                hitInfo.exitDist  = t1;

                hitInfo.didHit = true;
                return hitInfo;
            }
            
            // 0..1 blue noise
            float SampleBlueNoise(float2 screenUV)
            {
                // Blue noise implementation from https://blog.maximeheckel.com/posts/real-time-cloudscapes-with-volumetric-raymarching/
                // Blue noise texture from https://github.com/Calinou/free-blue-noise-textures/blob/master/128_128/HDR_LA_0.png

                float2 noiseUV = floor(screenUV * _ScreenParams.xy) / 128.0;
                return tex2Dlod(_BlueNoiseTex, float4(noiseUV, 0, 0)).r;
            }

            float MarchLight(float3 origin, float2 screenUv, float sinAlpha, float cosAlpha)
            {
                Ray sunRay;
                sunRay.origin = origin;
                sunRay.dir = normalize(_SunDirection);

                // Calculate the intersection point with the out sphere
                HitInfo hit = RaySphere(sunRay, _Center, _OuterRadius);
                if (!hit.didHit) return 1.0;

                // Calulate the sampling step size
                int numSteps = (hit.exitDist - hit.entryDist) / _SunStepSize;

                float blueNoise = SampleBlueNoise(screenUv) * _BlueNoiseStrength;
                hit.entryDist += blueNoise * _SunStepSize;
                
                float3 position = origin + sunRay.dir * hit.entryDist;
                float totalDensity = 0.0;

                // Step through the cloud towards the sun to calculate the total cloud density
                for (int i = 0; i < numSteps; i++)
                {
                    position += sunRay.dir * _SunStepSize;
                    totalDensity += max(0.0, GetDensity(position, sinAlpha, cosAlpha) * _SunStepSize);
                }

                // Calculate the light recieved to the point in the cloud
                float transmitance = exp(-totalDensity * _LightAbsorptionTowardsSun);
                return transmitance;
                // return _DarknessThreshold + transmitance * (1.0 - _DarknessThreshold);
            }

            float4 frag(v2f i) : SV_Target
            {
                float2 screenUv = i.screenPos.xy / i.screenPos.w;

                float depth = SAMPLE_DEPTH_TEXTURE(_CameraDepthTexture, screenUv);
                // Skip pixels which have no object to recieve shadow
                if (depth == 0.0) discard;

                depth = Linear01Depth(depth) * _ProjectionParams.z;

                float3 worldRay = normalize(i.ray);
                worldRay /= dot(worldRay, -UNITY_MATRIX_V[2].xyz);
                float3 groundWorldPos = _WorldSpaceCameraPos + worldRay * depth;

                // Stop clouds casting shadows on distant objects
                float centerDistance = distance(groundWorldPos, _Center);
                float shadowCullingRadius = _OuterRadius + 10.0;

                if (centerDistance > shadowCullingRadius) return float4(0.0, 0.0, 0.0, 0.0);

                // Used for turbulence in the GetDensity function, precalculated to avoid repeated calculations
                float lengthToAngle = 10.0 / _OuterRadius;
                float sinAlpha = sin(_CloudTime * lengthToAngle);
                float cosAlpha = cos(_CloudTime * lengthToAngle);

                float shadowAlpha = 1-MarchLight(groundWorldPos, screenUv, sinAlpha, cosAlpha);

                // Output shadow color blended smoothly by density alpha
                fixed4 finalShadow = float4(0.0, 0.0, 0.0, 1.0);
                finalShadow.a *= shadowAlpha;

                return finalShadow;
            }
            ENDCG
        }
    }
    //Fallback "Legacy Shaders/VertexLit"
}
