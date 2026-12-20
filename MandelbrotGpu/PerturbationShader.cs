namespace MandelbrotGpu;

internal static class PerturbationShader
{
    // EXTENDED_RANGE selects one of two kernels that follow the same steps. Ordinary doubles are many times
    // faster. Scaled values are only needed when squared differences would leave the range of a double.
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

        // The ordinary kernel reads unscaled values and ignores the exponents.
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
        // Where the view center lies relative to the reference, in the same units as uViewScale.
        uniform dvec2 uReferenceOffset;

        shared uint localMin;
        shared uint localMax;
        shared uint localActive;

        #if EXTENDED_RANGE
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
            // Compare |Z + delta|^2 to four without rounding away tiny perturbations at the boundary.
            ScaledComplex margin = ScaledComplex(dvec2(reference.escapeMargin, 0.0LF), reference.marginExponent);
            ScaledComplex crossTerm = normalized(dvec2(dot(reference.value, delta.value), 0.0LF),
                                                  reference.exponent + delta.exponent + 1);
            ScaledComplex deltaSquared = normalized(dvec2(dot(delta.value, delta.value), 0.0LF), 2 * delta.exponent);
            return addScaled(addScaled(margin, crossTerm), deltaSquared).value.x > 0.0LF;
        }

        // Follows one orbit to the end of the pass. Returns true if it escaped.
        bool followOrbit(inout OrbitState state, dvec2 parameterOffset, out float log2Radius)
        {
            ScaledComplex delta = normalized(state.delta, state.exponent);
            ScaledComplex deltaC = normalized(parameterOffset, uViewExponent);
            ScaledComplex actual;
            bool escaped;
            for (;;)
            {
                ReferenceSample sampleValue = referenceOrbit[state.origin + state.referenceIndex];
                ScaledComplex reference = ScaledComplex(sampleValue.value, sampleValue.exponent);
                actual = addScaled(reference, delta);
                escaped = hasEscaped(sampleValue, delta);
                if (escaped || state.iteration >= uPassEndIteration)
                    break;

                int count = state.origin == 0 ? uPrimaryCount : uSecondaryCount;
                ScaledComplex glitchThreshold = ScaledComplex(reference.value, reference.exponent - 10);
                if (state.referenceIndex + 1 >= count ||
                    smallerNorm(actual, glitchThreshold) || smallerNorm(actual, delta))
                {
                    // Re-express the current orbit as a delta from a zero-start reference.
                    state.origin = ACTIVE_FRACTAL == 1 ? uReferenceStride : 0;
                    state.referenceIndex = 0;
                    delta = actual;
                    reference = ScaledComplex(dvec2(0.0LF), 0);
                }

                delta = addScaled(addScaled(multiplyScaled(reference, delta, 1), multiplyScaled(delta, delta, 0)), deltaC);
                ++state.iteration;
                ++state.referenceIndex;
            }

            state.delta = delta.value;
            state.exponent = delta.exponent;
            log2Radius = float(actual.exponent) + 0.5 * log2(float(dot(actual.value, actual.value)));
            return escaped;
        }
        #else
        bool followOrbit(inout OrbitState state, dvec2 parameterOffset, out float log2Radius)
        {
            dvec2 delta = state.delta;
            double radiusSquared;
            bool escaped;
            for (;;)
            {
                ReferenceSample sampleValue = referenceOrbit[state.origin + state.referenceIndex];
                dvec2 reference = sampleValue.value;
                dvec2 actual = reference + delta;
                double deltaSquared = dot(delta, delta);
                radiusSquared = dot(actual, actual);
                // The margin is |Z|^2 - 4, so tiny perturbations at the boundary are not rounded away.
                escaped = sampleValue.escapeMargin + 2.0LF * dot(reference, delta) + deltaSquared > 0.0LF;
                if (escaped || state.iteration >= uPassEndIteration)
                    break;

                int count = state.origin == 0 ? uPrimaryCount : uSecondaryCount;
                // The last factor is 2^-20, the square of the 2^-10 that the scaled kernel uses.
                if (state.referenceIndex + 1 >= count || radiusSquared < deltaSquared ||
                    radiusSquared < dot(reference, reference) * 9.5367431640625e-7LF)
                {
                    state.origin = ACTIVE_FRACTAL == 1 ? uReferenceStride : 0;
                    state.referenceIndex = 0;
                    delta = actual;
                    reference = dvec2(0.0LF);
                }

                dvec2 term = 2.0LF * reference + delta;
                delta = dvec2(delta.x * term.x - delta.y * term.y, delta.x * term.y + delta.y * term.x) + parameterOffset;
                ++state.iteration;
                ++state.referenceIndex;
            }

            state.delta = delta;
            log2Radius = 0.5 * log2(float(radiusSquared));
            return escaped;
        }
        #endif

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
                dvec2 offset = (2.0LF * uv - 1.0LF) * dvec2(double(uWidth) / double(uHeight), 1.0LF) * uViewScale + uReferenceOffset;
        #if ACTIVE_FRACTAL == 1
                OrbitState state = OrbitState(offset, uViewExponent, 0, 0, 0, 0u);
                dvec2 parameterOffset = dvec2(0.0LF);
        #else
                OrbitState state = OrbitState(dvec2(0.0LF), 0, 0, 0, 0, 0u);
                dvec2 parameterOffset = offset;
        #endif
                if (uPersistState != 0 && uPassStartIteration > 0)
                    state = states[stateIndex];

                if (state.status == 0u)
                {
                    float log2Radius;
                    bool escaped = followOrbit(state, parameterOffset, log2Radius);
                    if (escaped && state.iteration < uMaxIterations)
                    {
                        float smoothIter = max(float(state.iteration) + 1.0 - log2(max(log2Radius, 1.000001)), 1e-4);
                        float value = log2(1.0 + smoothIter);
                        imageStore(uOutputImage, pixel, vec4(value, 0.0, 0.0, 0.0));
                        atomicMin(localMin, floatBitsToUint(value));
                        atomicMax(localMax, floatBitsToUint(value));
                        if (uPersistState != 0)
                            states[stateIndex].status = 1u;
                    }
                    else if (state.iteration >= uMaxIterations)
                    {
                        imageStore(uOutputImage, pixel, vec4(0.0));
                        if (uPersistState != 0)
                            states[stateIndex].status = 2u;
                    }
                    else
                    {
                        states[stateIndex] = state;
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
