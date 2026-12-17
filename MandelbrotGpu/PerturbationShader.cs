namespace MandelbrotGpu;

internal static class PerturbationShader
{
    internal const string Source = """
        layout(local_size_x = 8, local_size_y = 8) in;
        layout(binding = 0, r32f) writeonly uniform image2D uOutputImage;
        layout(std430, binding = 1) buffer MinMaxBuffer { uint bMinVal; uint bMaxVal; };

        struct OrbitState {
            dvec2 delta;
            int exponent;
            int referenceIndex;
            int origin;
            int iteration;
            uint status;
        };
        layout(std430, binding = 2) buffer OrbitStateBuffer { OrbitState states[]; };
        layout(std430, binding = 3) buffer ActiveCountBuffer { uint bActiveCount; };

        struct ReferenceSample {
            dvec2 value;
            double escapeMargin;
            int exponent;
            int marginExponent;
        };
        layout(std430, binding = 6) readonly buffer ReferenceOrbitBuffer { ReferenceSample referenceOrbit[]; };

        uniform int uWidth;
        uniform int uHeight;
        uniform ivec2 uTileOffset;
        uniform ivec2 uTileMax;
        uniform int uTileWidth;
        uniform int uMaxIterations;
        uniform int uPassStartIteration;
        uniform int uPassEndIteration;
        uniform int uPersistState;
        uniform double uViewScale;
        uniform int uViewExponent;
        uniform int uPrimaryCount;
        uniform int uSecondaryCount;
        uniform int uReferenceStride;

        shared uint localMin;
        shared uint localMax;
        shared uint localActive;

        struct ScaledComplex { dvec2 value; int exponent; };

        ScaledComplex normalized(dvec2 value, int exponent)
        {
            double largest = max(abs(value.x), abs(value.y));
            if (largest == 0.0LF)
                return ScaledComplex(dvec2(0.0LF), 0);

            int shift;
            frexp(largest, shift);
            // A value this small cannot grow to pixel scale within the iteration limit.
            if (exponent + shift < -2000000)
                return ScaledComplex(dvec2(0.0LF), 0);
            return ScaledComplex(ldexp(value, ivec2(-shift)), exponent + shift);
        }

        ScaledComplex addScaled(ScaledComplex a, ScaledComplex b)
        {
            if (all(equal(a.value, dvec2(0.0LF))))
                return b;
            if (all(equal(b.value, dvec2(0.0LF))))
                return a;
            int exponent = max(a.exponent, b.exponent);
            return normalized(ldexp(a.value, ivec2(max(a.exponent - exponent, -1074))) +
                              ldexp(b.value, ivec2(max(b.exponent - exponent, -1074))), exponent);
        }

        ScaledComplex multiplyScaled(ScaledComplex a, ScaledComplex b, int extraExponent)
        {
            return normalized(dvec2(a.value.x * b.value.x - a.value.y * b.value.y,
                                    a.value.x * b.value.y + a.value.y * b.value.x),
                              a.exponent + b.exponent + extraExponent);
        }

        ScaledComplex nextDelta(ScaledComplex reference, ScaledComplex delta, ScaledComplex deltaC)
        {
            if (uViewExponent >= -100 && delta.exponent >= -400 && delta.exponent <= 2 &&
                reference.exponent >= -400 && reference.exponent <= 4 && deltaC.exponent >= -400)
            {
                dvec2 z = ldexp(reference.value, ivec2(reference.exponent));
                dvec2 d = ldexp(delta.value, ivec2(delta.exponent));
                dvec2 c = ldexp(deltaC.value, ivec2(deltaC.exponent));
                dvec2 term = 2.0LF * z + d;
                return normalized(dvec2(d.x * term.x - d.y * term.y, d.x * term.y + d.y * term.x) + c, 0);
            }

            return addScaled(addScaled(multiplyScaled(reference, delta, 1),
                                       multiplyScaled(delta, delta, 0)), deltaC);
        }

        bool smallerNorm(ScaledComplex a, ScaledComplex b)
        {
            if (all(equal(b.value, dvec2(0.0LF))))
                return false;
            if (all(equal(a.value, dvec2(0.0LF))))
                return true;
            int shift = clamp(a.exponent - b.exponent, -4, 4);
            dvec2 aligned = ldexp(a.value, ivec2(shift));
            return dot(aligned, aligned) < dot(b.value, b.value);
        }

        bool hasEscaped(ReferenceSample reference, ScaledComplex delta)
        {
            // Compare |Z + delta|² to four without rounding away tiny perturbations at the boundary.
            ScaledComplex margin = ScaledComplex(dvec2(reference.escapeMargin, 0.0LF), reference.marginExponent);
            ScaledComplex crossTerm = normalized(dvec2(dot(reference.value, delta.value), 0.0LF),
                                                  reference.exponent + delta.exponent + 1);
            ScaledComplex deltaSquared = normalized(dvec2(dot(delta.value, delta.value), 0.0LF), 2 * delta.exponent);
            return addScaled(addScaled(margin, crossTerm), deltaSquared).value.x > 0.0LF;
        }

        void main()
        {
            if (gl_LocalInvocationIndex == 0u)
            {
                localMin = 0xFFFFFFFFu;
                localMax = 0u;
                localActive = 0u;
            }
            memoryBarrierShared();
            barrier();

            ivec2 pixel = ivec2(gl_GlobalInvocationID.xy) + uTileOffset;
            if (all(lessThan(pixel, min(ivec2(uWidth, uHeight), uTileMax))))
            {
                ivec2 tilePixel = pixel - uTileOffset;
                int stateIndex = tilePixel.y * uTileWidth + tilePixel.x;
                dvec2 uv = dvec2(pixel) / dvec2(max(ivec2(uWidth, uHeight) - 1, ivec2(1)));
                dvec2 offset = (2.0LF * uv - 1.0LF) * dvec2(double(uWidth) / double(uHeight), 1.0LF);
                ScaledComplex pixelOffset = normalized(offset * uViewScale, uViewExponent);
                ScaledComplex deltaC = pixelOffset;
                ScaledComplex delta = ScaledComplex(dvec2(0.0LF), 0);
        #if ACTIVE_FRACTAL == 1
                deltaC = ScaledComplex(dvec2(0.0LF), 0);
                delta = pixelOffset;
        #endif
                int iteration = 0;
                int origin = 0;
                int index = 0;
                bool done = false;
                if (uPersistState != 0 && uPassStartIteration > 0)
                {
                    OrbitState state = states[stateIndex];
                    done = state.status != 0u;
                    delta = ScaledComplex(state.delta, state.exponent);
                    index = state.referenceIndex;
                    origin = state.origin;
                    iteration = state.iteration;
                }

                if (!done)
                {
                    bool escaped = false;
                    ScaledComplex actual = delta;
                    for (;;)
                    {
                        ReferenceSample sampleValue = referenceOrbit[origin + index];
                        ScaledComplex reference = ScaledComplex(sampleValue.value, sampleValue.exponent);
                        actual = addScaled(reference, delta);
                        escaped = hasEscaped(sampleValue, delta);
                        if (escaped || iteration >= uPassEndIteration)
                            break;

                        int count = origin == 0 ? uPrimaryCount : uSecondaryCount;
                        ScaledComplex glitchThreshold = ScaledComplex(reference.value, reference.exponent - 10);
                        if (index + 1 >= count ||
                            smallerNorm(actual, glitchThreshold) || smallerNorm(actual, delta))
                        {
                            // Re-express the current orbit as a delta from a zero-start reference.
                            origin = ACTIVE_FRACTAL == 1 ? uReferenceStride : 0;
                            index = 0;
                            delta = actual;
                            reference = ScaledComplex(dvec2(0.0LF), 0);
                        }

                        delta = nextDelta(reference, delta, deltaC);
                        ++iteration;
                        ++index;
                    }

                    if (escaped && iteration < uMaxIterations)
                    {
                        float radiusLog2 = float(actual.exponent) + 0.5 * log2(float(dot(actual.value, actual.value)));
                        float smoothIter = max(float(iteration) + 1.0 - log2(max(radiusLog2, 1.000001)), 1e-4);
                        float value = log2(1.0 + smoothIter);
                        imageStore(uOutputImage, pixel, vec4(value, 0.0, 0.0, 0.0));
                        atomicMin(localMin, floatBitsToUint(value));
                        atomicMax(localMax, floatBitsToUint(value));
                        if (uPersistState != 0)
                            states[stateIndex].status = 1u;
                    }
                    else if (iteration >= uMaxIterations)
                    {
                        imageStore(uOutputImage, pixel, vec4(0.0));
                        if (uPersistState != 0)
                            states[stateIndex].status = 2u;
                    }
                    else
                    {
                        states[stateIndex] = OrbitState(delta.value, delta.exponent, index, origin, iteration, 0u);
                        atomicAdd(localActive, 1u);
                    }
                }
            }

            memoryBarrierShared();
            barrier();
            if (gl_LocalInvocationIndex == 0u)
            {
                if (localMin != 0xFFFFFFFFu)
                    atomicMin(bMinVal, localMin);
                if (localMax != 0u)
                    atomicMax(bMaxVal, localMax);
                if (localActive != 0u)
                    atomicAdd(bActiveCount, localActive);
            }
        }
        """;
}
